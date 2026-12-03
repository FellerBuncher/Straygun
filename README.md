# Straygun

**Master caution lamp support for the Buddy-Fox A10C UFC in DCS World, for all modules.**

Straygun is a community replacement for **Raygun 2.5** by Bamseco Oy, which is discontinued. When the master caution or master warning lamp lights up in your DCS cockpit, Straygun lights the lamp on your physical A10C UFC panel.

Raygun supported about 15 aircraft. Straygun covers every DCS module that has a master caution or master warning lamp, about 50 aircraft types, and fixes several bugs in the original.

## Quick start

1. Download **`Straygun-Setup.exe`** from the [Releases](../../releases) page.
2. Run it and click **Install**. You don't need admin rights.
3. A tray icon appears. Right-click it and choose **Test (blink)**; the lamp on your UFC should blink.
4. Start DCS and fly. The lamp now follows your aircraft's master caution.

Windows SmartScreen may warn that the file is unsigned. Choose **More info → Run anyway**.

If you used Raygun 2.5 before, you don't need to uninstall it first. The installer takes over your existing setup, keeps your `settings.xml`, and disables the old `Raygun.exe` so the two don't conflict.

## Using it

Straygun runs in the system tray. The icon shows the lamp state:

| Icon | Meaning |
|---|---|
| Grey | Lamp off |
| Amber | Lamp lit |
| Red | UFC not connected |

Right-click the icon for:
- **Auto (follow DCS)**: the normal mode.
- **Force light ON** / **Force light OFF**: override DCS.
- **Test (blink)**: check that the UFC responds.
- **Open log**
- **Exit**

If the cockpit's master caution flashes, the UFC lamp flashes too: 167 ms on, 167 ms off by default, the same rate as the A-10C cockpit. Straygun times the flash itself instead of copying every cockpit blink. This keeps USB traffic to the UFC, which DCS is also reading as a game controller, low. A steady cockpit lamp stays steady.

Straygun reconnects by itself if you unplug and replug the UFC. You can choose during installation whether it starts with Windows.

## Supported aircraft

Where an aircraft has several lamps, for example one in each cockpit, the UFC lamp lights if any of them is lit.

| Aircraft | Lamps watched |
|---|---|
| A-10C / A-10C II | master caution |
| A-29B | warning + caution |
| A-4E-C (mod) | caution ladder, oil low, LAWS, fire |
| AH-64D | pilot + CPG master warning and master caution |
| AJS37 Viggen | huvudvarning L/R |
| AV-8B | master caution + master warning |
| C-101CC | front caution |
| C-130J-30 | master warning + caution |
| CH-47F | pilot + copilot master caution |
| F-14A/B (all variants) | pilot + RIO master caution |
| F-15E | front + rear master caution |
| F-16C, and the F-16D/F-16I mods | master caution |
| F-4E | pilot + WSO master caution |
| F-5E | master caution |
| F/A-18C, and the EA-18G / FA-18E/F mods | master caution |
| JF-17 | master warning |
| Ka-50 / Ka-50 III | master caution |
| L-39C/ZA | front + rear master caution |
| M-2000C / M-2000D | PANNE amber + red |
| MB-339 | master caution |
| MH-60R / UH-60L (mods) | master caution |
| MiG-21bis | master caution (SORC) |
| MiG-29 Fulcrum (full-fidelity) | master caution |
| SA342 Gazelle (all variants) | ALARME lamp |
| T-45 (VNAO mod) | master alert |
| UH-1H | master caution |

All other aircraft use DCS's general master-warning signal:
- Flaming Cliffs: F-15C, Su-27/33, MiG-29A/S/G, J-11A, Su-25/T and A-10A.
- Most mods.
- Aircraft whose cockpit has no master lamp: the WWII warbirds, Yak-52, Christen Eagle, MiG-15/19, F-86, Mi-8, Mi-24, Mirage F1, OH-58D and C-101EB.

In aircraft with no master lamp, the UFC lamp will mostly light only on damage.

The lamp numbers come from the [DCS-BIOS](https://github.com/DCS-Skunkworks/dcs-bios) cockpit maps.

## Troubleshooting

| Problem | What to check |
|---|---|
| Tray icon is red | The UFC isn't detected. Check the USB cable, then use **Test (blink)**. |
| Test blinks, but nothing happens in DCS | Check that `Saved Games\DCS\Scripts\Export.lua` contains the `DCS-straygun.lua` line, then rerun the installer to repair it. Look in `Saved Games\DCS\Logs\dcs.log` for lines starting with `STRAYGUN.EXPORT`: they show the detected aircraft and any error. |
| Message: "Cannot listen on UDP port 8124" | Another copy of Straygun, or the old Raygun.exe, is already running. Close it from the tray or Task Manager. |
| Lamp stays on after leaving DCS | Choose **Auto** in the tray menu, or restart Straygun. |

Straygun writes a log to `%LOCALAPPDATA%\Programs\Straygun\Straygun.log`. You can open it from the tray menu.

## Install, update and uninstall

| Action | How |
|---|---|
| Install, update or repair | Run `Straygun-Setup.exe` and click **Install**. It is safe to run again at any time. |
| Uninstall | Windows Settings → Apps → **Straygun**, or run `Straygun-Setup.exe` and click **Uninstall**. |
| Silent install | `Straygun-Setup.exe /S` (autostart on), or `Straygun-Setup.exe /S /NOAUTOSTART` |
| Silent uninstall | `Straygun-Setup.exe /UNINSTALL` |

<details>
<summary>What the installer changes</summary>

- It copies `Straygun.exe` to `%LOCALAPPDATA%\Programs\Straygun`. On an update it keeps your existing `settings.xml`.
- For every `Saved Games\DCS*` folder (release and openbeta):
  - It copies `DCS-straygun.lua` into `Scripts\`.
  - It adds one loader line to `Scripts\Export.lua`, but only if that line is missing. A timestamped `.bak` copy is made before any change. Lines from other tools (SRS, Tacview, DCS-BIOS, Stream Deck and so on) are left alone.
  - It replaces an old Raygun line in place, if there is one, and renames an old `Raygun.exe` to `Raygun-2.5.exe.disabled`.
- It creates a Start menu shortcut, an optional autostart shortcut and an Apps & features entry.

Uninstalling removes all of this again. It also makes a backup of Export.lua before removing the line.
</details>

## Settings

`settings.xml` sits next to `Straygun.exe` and uses the same format as Raygun 2.5's file, so an old file works unchanged. You normally don't need to change it.

| Setting | Default | Meaning |
|---|---|---|
| `Controller/VendorID`, `ProductID` | `0x10C4`, `0x8BE0` | USB IDs of the UFC |
| `Controller/LigthOn`, `LigthOff` | `0x01,0x00,…` / `0x00,0x00,…` | HID bytes sent for lamp on/off (the "Ligth" spelling is from the original) |
| `Controller/BlinkSpeedInMilliseconds` | `167` | How long the lamp stays on, and then off, while flashing (minimum 100). Set 400 for a slower, calmer flash. Raygun 2.5 had this setting but never used it. |
| `Game/Host`, `Game/Port` | `127.0.0.1`, `8124` | Where Straygun listens for DCS |

## How it works

```
DCS ─ Export.lua → DCS-straygun.lua ─ UDP 127.0.0.1:8124 "<id>:*:404=1.0" ─► Straygun.exe ─ USB HID ─► UFC lamp
```

- **DCS side:** `DCS-straygun.lua` reads the cockpit lamp state 10 times a second. It sends `404=1.0` (on), `404=0.0` (off) or `404=0.5` (flashing) whenever the state changes, plus once a second as a keep-alive. This is the same message format Raygun used, with the flashing state added.
- **Device:** the A10C UFC is a USB HID device: VID `0x10C4`, PID `0x8BE0`, "Bamseco Oy – A10C UFC". Its buttons work as a normal game controller and need no software.
- **Lamp command:** a HID output report with ID **4** followed by 5 bytes. On is `04 01 00 00 00 00`, off is `04 00 00 00 00 00`.

The protocol was worked out from Raygun 2.5 so the hardware stays usable now that its maker has stopped supporting it. Straygun contains no Bamseco code or binaries.

## Building from source

Requirements: Windows and [uv](https://docs.astral.sh/uv/). uv fetches Python, PyInstaller, hidapi, pystray and Pillow automatically.

```powershell
.\build.ps1
```

This writes `dist\Straygun-Setup.exe`, with `Straygun.exe` and the DCS script bundled inside.

| Folder | Contents |
|---|---|
| `src\` | the tray app (`straygun.py`), its icon and the default `settings.xml` |
| `dcs\` | the DCS export script (`DCS-straygun.lua`) |
| `installer\` | `Setup.ps1` (install, update and uninstall logic) and `setup_gui.py` (the setup window) |

To run the app without building it: `uv run --with hidapi --with pystray --with pillow python src\straygun.py --console`

## Credits

- **Bamseco Oy** made the A10C UFC hardware and the original Raygun.
- **Matt Cahill, Miguel21 and PB0_Grizzlie** were credited in the original Raygun export script.
- **[DCS-BIOS](https://github.com/DCS-Skunkworks/dcs-bios)** (DCS-Skunkworks) provided the cockpit lamp maps for all modules.

## License

Straygun is licensed under the [GNU General Public License v2.0](LICENSE).

Straygun is not affiliated with Bamseco Oy or Eagle Dynamics. DCS World is a trademark of Eagle Dynamics SA.
