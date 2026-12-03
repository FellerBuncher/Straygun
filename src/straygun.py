"""
Straygun 3.6: replacement for Bamseco's Raygun 2.5 (A-10C UFC master caution light).

Reverse-engineered behaviour of the original Raygun.exe:
  * listens for UDP datagrams on 127.0.0.1:8124 (sent by DCS-straygun.lua)
  * a datagram containing "404=1.0" turns the light ON, "404=0.0" turns it OFF
  * the light is driven by a HID *output report* with report ID 4 followed by
    5 data bytes: ON = 01 00 00 00 00, OFF = 00 00 00 00 00
  * device: USB VID 0x10C4 / PID 0x8BE0 ("Bamseco Oy", "A10C UFC")

Reads the same settings.xml as the original (optional).

Usage:
  Straygun.exe             tray icon (Auto / Force ON / Force OFF / Test / Exit)
  Straygun.exe --console   run without tray, log to console
  Straygun.exe --test      blink the light a few times and exit
  Straygun.exe --on|--off  force the light and exit
"""
import argparse
import logging
import os
import socket
import sys
import threading
import time
import xml.etree.ElementTree as ET

import hid

VERSION = "3.6"
REPORT_ID = 0x04
DEFAULTS = {
    "vid": 0x10C4,
    "pid": 0x8BE0,
    "light_on": [0x01, 0x00, 0x00, 0x00, 0x00],
    "light_off": [0x00, 0x00, 0x00, 0x00, 0x00],
    "host": "127.0.0.1",
    "port": 8124,
    "game_on": "404=1.0",
    "game_off": "404=0.0",
    "game_flash": "404=0.5",
    "blink_ms": 167,  # half-period of the UFC flash: 167 ms on, 167 ms off (the A-10C cockpit rate, ~3 Hz)
}
MIN_BLINK_MS = 100  # never flash faster than this (keeps USB writes to the UFC low)

log = logging.getLogger("straygun")


def app_dir():
    if getattr(sys, "frozen", False):
        return os.path.dirname(sys.executable)
    return os.path.dirname(os.path.abspath(__file__))


def load_settings(path):
    s = dict(DEFAULTS)
    if not os.path.isfile(path):
        return s
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as e:
        log.warning("cannot parse %s: %s (using defaults)", path, e)
        return s

    def get(xpath):
        el = root.find(xpath)
        return el.text.strip() if el is not None and el.text else None

    def bytes_list(txt):
        return [int(x.strip(), 16) for x in txt.split(",") if x.strip()]

    # "LigthOn"/"LigthOff" is the original (misspelled) tag name; accept both.
    for key, xpath, conv in [
        ("vid", "Controller/VendorID", lambda v: int(v, 16)),
        ("pid", "Controller/ProductID", lambda v: int(v, 16)),
        ("light_on", "Controller/LigthOn", bytes_list),
        ("light_on", "Controller/LightOn", bytes_list),
        ("light_off", "Controller/LigthOff", bytes_list),
        ("light_off", "Controller/LightOff", bytes_list),
        ("host", "Game/Host", str),
        ("port", "Game/Port", int),
        ("game_on", "Game/LightOn", str),
        ("game_off", "Game/LightOff", str),
        ("game_flash", "Game/LightFlash", str),
        # Raygun 2.5 read this setting but never used it; Straygun uses it for the flash rate
        ("blink_ms", "Controller/BlinkSpeedInMilliseconds", int),
        ("blink_ms", "Game/BlinkSpeedInMilliseconds", int),
    ]:
        v = get(xpath)
        if v:
            try:
                s[key] = conv(v)
            except ValueError as e:
                log.warning("bad value for %s: %r (%s)", xpath, v, e)
    return s


class Light:
    """Owns the HID handle; reconnects transparently if the UFC is unplugged. Thread-safe."""

    def __init__(self, cfg):
        self.cfg = cfg
        self.dev = None
        self.state = None  # last state successfully written
        self.lock = threading.RLock()
        self.next_try = 0.0  # opening scans all HID devices, so retry a missing UFC only every few s

    RETRY_INTERVAL = 5.0

    @property
    def connected(self):
        return self.dev is not None

    def open(self, force=False):
        with self.lock:
            if self.dev is not None:
                return True
            if not force and time.monotonic() < self.next_try:
                return False
            try:
                d = hid.device()
                d.open(self.cfg["vid"], self.cfg["pid"])
                self.dev = d
                log.info("controller connected: %s %s", d.get_manufacturer_string(), d.get_product_string())
                self.state = None
                return True
            except (OSError, IOError):
                self.next_try = time.monotonic() + self.RETRY_INTERVAL
                return False

    def set(self, on, force=False):
        with self.lock:
            if not force and on == self.state:
                return
            if not self.open():
                return
            payload = self.cfg["light_on"] if on else self.cfg["light_off"]
            try:
                if self.dev.write([REPORT_ID] + list(payload)) < 0:
                    raise OSError("write failed")
                self.state = on
                log.info("light %s", "ON" if on else "OFF")
            except (OSError, IOError, ValueError) as e:
                log.warning("controller write failed (%s); will reconnect", e)
                self.close()

    def close(self):
        with self.lock:
            if self.dev is not None:
                try:
                    self.dev.close()
                except Exception:
                    pass
                log.info("controller disconnected")
            self.dev = None
            self.state = None


FLASH = "flash"


def parse(datagram, cfg):
    """True (on), False (off), FLASH, or None if the packet says nothing about the lamp.

    Packet format from DCS-straygun.lua:  <simid>:*:<id>=<value>[:<id>=<value>...]\\n
    """
    tokens = [t.strip() for t in datagram.decode("utf-8", "replace").split(":")]
    if cfg["game_on"] in tokens:
        return True
    if cfg["game_off"] in tokens:
        return False
    if cfg["game_flash"] in tokens:
        return FLASH
    return None


class Bridge:
    """UDP listener -> light. mode: 'auto' follows DCS, 'on'/'off' force the lamp."""

    MIN_WRITE_INTERVAL = 0.25  # s; the UFC is also DCS's game controller, so keep USB writes rare

    def __init__(self, cfg):
        self.cfg = cfg
        self.light = Light(cfg)
        self.mode = "auto"
        self.game_state = False
        self.last_packet = 0.0
        self.last_write = 0.0
        self.pending = False
        self.stop = threading.Event()
        self.lock = threading.Lock()           # serialises lamp writes from apply() and the flasher
        self.flash_wake = threading.Event()    # wakes the flasher when flashing starts
        self.flasher_active = False
        self.blink_s = max(MIN_BLINK_MS, int(cfg.get("blink_ms", DEFAULTS["blink_ms"]))) / 1000.0
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind((cfg["host"], cfg["port"]))  # raises if another instance runs
        self.sock.settimeout(self.MIN_WRITE_INTERVAL)

    @property
    def game_active(self):
        return time.time() - self.last_packet < 5

    def set_mode(self, mode):
        self.mode = mode
        log.info("mode: %s", mode)
        self.apply(force=True)

    def wanted(self):
        """True, False or FLASH, from the tray mode and the last state DCS reported."""
        return {"on": True, "off": False}.get(self.mode, self.game_state)

    def apply(self, force=False):
        with self.lock:
            want = self.wanted()
            if want == FLASH:
                self.pending = False
                if not self.flasher_active:  # wake it only when flashing starts, so repeated
                    self.flash_wake.set()    # "flashing" messages don't disturb the rhythm
                return
            if not force and want == self.light.state:
                self.pending = False
                return
            now = time.monotonic()
            if not force and now - self.last_write < self.MIN_WRITE_INTERVAL:
                self.pending = True  # coalesce: the latest state is written on the next tick
                return
            self.pending = False
            self.last_write = now
            self.light.set(want, force=force)

    def flasher(self):
        """Blinks the UFC lamp while DCS reports a flashing caution: blink_s on, blink_s off."""
        phase = False
        while not self.stop.is_set():
            with self.lock:
                flashing = not self.stop.is_set() and self.wanted() == FLASH
                self.flasher_active = flashing
                if flashing:
                    phase = not phase
                    self.last_write = time.monotonic()
                    self.light.set(phase)
            self.flash_wake.wait(self.blink_s if flashing else 1.0)
            self.flash_wake.clear()

    def run(self):
        log.info("Straygun %s listening on udp://%s:%d (flash %d ms)", VERSION, self.cfg["host"],
                 self.cfg["port"], int(self.blink_s * 1000))
        threading.Thread(target=self.flasher, daemon=True).start()
        self.light.open()
        self.apply(force=True)
        while not self.stop.is_set():
            try:
                data, _ = self.sock.recvfrom(4096)
            except socket.timeout:
                if self.pending:
                    self.apply()
                elif not self.light.connected and self.light.open():
                    self.apply(force=True)
                continue
            except (ConnectionResetError, OSError):
                if self.stop.is_set():
                    break
                continue
            self.last_packet = time.time()
            state = parse(data, self.cfg)
            if state is not None:
                self.game_state = state
                self.apply()
        with self.lock:
            self.light.set(False, force=True)
            self.light.close()

    def shutdown(self):
        self.stop.set()
        self.flash_wake.set()
        try:
            self.sock.close()
        except OSError:
            pass

    def blink(self, times=3):
        def run():
            for i in range(times * 2):
                self.light.set(i % 2 == 0, force=True)
                time.sleep(0.4)
            self.apply(force=True)
        threading.Thread(target=run, daemon=True).start()


def make_icon(color):
    from PIL import Image, ImageDraw
    img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((2, 2, 62, 62), 12, fill=(40, 40, 40, 255))
    d.ellipse((12, 12, 52, 52), fill=color, outline=(0, 0, 0, 255), width=3)
    return img


def run_tray(bridge, log_path):
    import pystray
    from pystray import MenuItem as Item, Menu

    icons = {
        "lit": make_icon((255, 170, 0, 255)),
        "idle": make_icon((90, 90, 90, 255)),
        "nodev": make_icon((200, 40, 40, 255)),
    }

    def status_text(_=None):
        dev = "UFC connected" if bridge.light.connected else "UFC NOT connected"
        game = "DCS active" if bridge.game_active else "waiting for DCS"
        if bridge.wanted() == FLASH:
            game += ", caution flashing"
        return f"{dev} | {game}"

    def mode_item(label, mode):
        return Item(label, lambda: bridge.set_mode(mode), checked=lambda _: bridge.mode == mode, radio=True)

    def quit_app(icon):
        bridge.shutdown()
        icon.stop()

    icon = pystray.Icon(
        "Straygun", icons["idle"], f"Straygun {VERSION}",
        menu=Menu(
            Item(status_text, None, enabled=False),
            Menu.SEPARATOR,
            mode_item("Auto (follow DCS)", "auto"),
            mode_item("Force light ON", "on"),
            mode_item("Force light OFF", "off"),
            Menu.SEPARATOR,
            Item("Test (blink)", lambda: bridge.blink()),
            Item("Open log", lambda: os.startfile(log_path)),
            Item("Exit", quit_app),
        ),
    )

    def updater():
        last = None
        next_priority = time.monotonic() + 60
        while not bridge.stop.is_set():
            if time.monotonic() >= next_priority:  # some "game booster" tools reset it
                lower_priority()
                next_priority = time.monotonic() + 60
            key = "nodev" if not bridge.light.connected else ("lit" if bridge.light.state else "idle")
            if key != last:
                icon.icon = icons[key]
                last = key
            icon.title = f"Straygun {VERSION}\n{status_text()}"
            time.sleep(0.5)

    threading.Thread(target=bridge.run, daemon=True).start()
    threading.Thread(target=updater, daemon=True).start()
    icon.run()


def lower_priority():
    """Run below normal priority so Straygun never competes with DCS for CPU time."""
    try:
        import ctypes
        BELOW_NORMAL_PRIORITY_CLASS = 0x00004000
        k32 = ctypes.windll.kernel32
        k32.SetPriorityClass(k32.GetCurrentProcess(), BELOW_NORMAL_PRIORITY_CLASS)
    except Exception:
        pass


def message_box(text):
    try:
        import ctypes
        ctypes.windll.user32.MessageBoxW(None, text, "Straygun", 0x30)
    except Exception:
        print(text, file=sys.stderr)


def main():
    here = app_dir()
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--settings", default=os.path.join(here, "settings.xml"))
    ap.add_argument("--console", action="store_true", help="no tray icon, log to console")
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--test", action="store_true", help="blink the light and exit")
    g.add_argument("--on", action="store_true", help="turn light on and exit")
    g.add_argument("--off", action="store_true", help="turn light off and exit")
    a = ap.parse_args()

    log_path = os.path.join(here, "Straygun.log")
    from logging.handlers import RotatingFileHandler
    handlers = [RotatingFileHandler(log_path, maxBytes=512 * 1024, backupCount=1, encoding="utf-8")]
    if sys.stderr is not None:
        handlers.append(logging.StreamHandler())
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s", handlers=handlers)
    lower_priority()
    cfg = load_settings(a.settings)

    if a.test or a.on or a.off:
        light = Light(cfg)
        if not light.open():
            message_box("A-10C UFC (VID %04X PID %04X) not found." % (cfg["vid"], cfg["pid"]))
            sys.exit(1)
        if a.test:
            for i in range(6):
                light.set(i % 2 == 0, force=True)
                time.sleep(0.5)
            light.set(False, force=True)
        else:
            light.set(a.on, force=True)
        light.close()
        return

    try:
        bridge = Bridge(cfg)
    except OSError as e:
        message_box(f"Cannot listen on UDP port {cfg['port']} ({e}).\n\n"
                    "Straygun (or the old Raygun) is probably already running.")
        sys.exit(1)

    if a.console:
        try:
            bridge.run()
        except KeyboardInterrupt:
            bridge.shutdown()
            bridge.light.set(False, force=True)
            bridge.light.close()
    else:
        run_tray(bridge, log_path)


if __name__ == "__main__":
    main()
