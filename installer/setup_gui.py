"""
Straygun-Setup.exe: single-file installer for Straygun.

Bundles Straygun.exe, DCS-straygun.lua, settings.xml and Setup.ps1 and runs Setup.ps1
(the actual install / migrate / uninstall logic) while showing its output.

  Straygun-Setup.exe               window with Install / Uninstall
  Straygun-Setup.exe /S            silent install (autostart on)
  Straygun-Setup.exe /S /NOAUTOSTART
  Straygun-Setup.exe /UNINSTALL    silent uninstall
"""
import os
import subprocess
import sys
import threading

VERSION = "3.4"
CREATE_NO_WINDOW = 0x08000000


def bundle_dir():
    return getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(__file__)))


def setup_cmd(*args):
    ps1 = os.path.join(bundle_dir(), "Setup.ps1")
    return ["powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-File", ps1, *args, *test_args()]


def test_args():
    # testing only: point the installer at a fake Saved Games folder
    sg = os.environ.get("STRAYGUN_TEST_SAVEDGAMES")
    return ["-SavedGamesRoot", sg] if sg else []


def run_setup(args, on_line=None):
    """Run Setup.ps1, stream its output to on_line, return exit code."""
    p = subprocess.Popen(setup_cmd(*args), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                         stdin=subprocess.DEVNULL, cwd=os.environ.get("TEMP", None),
                         creationflags=CREATE_NO_WINDOW, text=True, encoding="utf-8", errors="replace")
    for line in p.stdout:
        if on_line:
            on_line(line.rstrip())
    return p.wait()


def silent(argv):
    flags = {a.upper().lstrip("/-") for a in argv}
    if "UNINSTALL" in flags:
        args = ["-Uninstall"]
    else:
        args = ["-NoAutostart"] if "NOAUTOSTART" in flags else ["-Quiet"]
    sys.exit(run_setup(args))


def gui():
    import tkinter as tk
    from tkinter import ttk, scrolledtext

    root = tk.Tk()
    root.title(f"Straygun {VERSION} Setup")
    root.geometry("640x430")
    root.minsize(520, 360)
    try:
        root.iconbitmap(os.path.join(bundle_dir(), "straygun.ico"))
    except Exception:
        pass

    frm = ttk.Frame(root, padding=12)
    frm.pack(fill="both", expand=True)
    ttk.Label(frm, text=f"Straygun {VERSION}", font=("Segoe UI", 14, "bold")).pack(anchor="w")
    ttk.Label(frm, wraplength=600, justify="left", text=(
        "Drives the master caution lamp on the Bamseco A10C UFC from DCS World. "
        "Replaces Raygun 2.5 / Raygun-Open. Installs per user, no admin rights needed. "
        "Export.lua is backed up before any change.")).pack(anchor="w", pady=(2, 8))

    autostart = tk.BooleanVar(value=True)
    ttk.Checkbutton(frm, text="Start Straygun automatically with Windows", variable=autostart).pack(anchor="w")

    out = scrolledtext.ScrolledText(frm, height=14, font=("Consolas", 9), state="disabled")
    out.pack(fill="both", expand=True, pady=8)

    btns = ttk.Frame(frm)
    btns.pack(fill="x")
    status = ttk.Label(btns, text="")
    status.pack(side="left")
    b_close = ttk.Button(btns, text="Close", command=root.destroy)
    b_close.pack(side="right")
    b_uninst = ttk.Button(btns, text="Uninstall")
    b_uninst.pack(side="right", padx=6)
    b_inst = ttk.Button(btns, text="Install")
    b_inst.pack(side="right")

    def write(line):
        def do():
            out.configure(state="normal")
            out.insert("end", line + "\n")
            out.see("end")
            out.configure(state="disabled")
        root.after(0, do)

    def start(args, label):
        for b in (b_inst, b_uninst, b_close):
            b.state(["disabled"])
        out.configure(state="normal"); out.delete("1.0", "end"); out.configure(state="disabled")
        status.configure(text=f"{label}...")

        def work():
            try:
                rc = run_setup(args, write)
            except Exception as e:
                write(f"ERROR: {e}")
                rc = 1

            def done():
                status.configure(text="Finished." if rc == 0 else f"Failed (code {rc}), see log above.")
                for b in (b_inst, b_uninst, b_close):
                    b.state(["!disabled"])
            root.after(0, done)
        threading.Thread(target=work, daemon=True).start()

    b_inst.configure(command=lambda: start(["-Autostart" if autostart.get() else "-NoAutostart"], "Installing"))
    b_uninst.configure(command=lambda: start(["-Uninstall"], "Uninstalling"))
    b_inst.focus_set()
    root.mainloop()


if __name__ == "__main__":
    if any(a.upper().lstrip("/-") in ("S", "SILENT", "UNINSTALL", "NOAUTOSTART") for a in sys.argv[1:]):
        silent(sys.argv[1:])
    else:
        gui()
