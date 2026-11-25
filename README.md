# Straygun 3.1

Straygun is a replacement for **Raygun 2.5** by Bamseco Oy, which is discontinued. It drives the master caution lamp on the Bamseco **A10C UFC** panel from DCS World, for every DCS module that has a master caution or master warning lamp.

## Install / reinstall / uninstall

| Action | How |
|---|---|
| Install or repair | Run `Straygun-Setup.exe` and click **Install**. It is safe to run again at any time. No admin rights are needed. |
| Uninstall | Use Windows Settings → Apps → *Straygun*, or run `Straygun-Setup.exe` and click **Uninstall**. |

The installer does the following:
- It copies `Straygun.exe` to `%LOCALAPPDATA%\Programs\Straygun`. On a reinstall it keeps your existing `settings.xml`.
- For every `Saved Games\DCS*` folder (release and openbeta):
  - It copies `DCS-straygun.lua` into `Scripts\`.
  - It adds the loader line to `Scripts\Export.lua`, but only if that line is missing. A timestamped `.bak` is made before any change. Other tools' lines are left alone, and DCSNavLink's "keep last" block stays last.
  - It renames an old `Raygun.exe` 2.5 in `Scripts\` to `Raygun-2.5.exe.disabled`, because both programs would claim the same UDP port.
- It creates a Start menu shortcut, plus an autostart shortcut if you choose one. It also registers an entry in Apps & features.
- Finally it starts the program.

Uninstalling reverses these steps: it removes the Export.lua line (after making a backup), the Lua file, the shortcuts and the program folder.

It also upgrades an earlier *Raygun-Open* install: it replaces the old Export.lua line in place, carries over `settings.xml` and autostart, and removes the old program folder.

Unattended options: `Straygun-Setup.exe /S` (silent install, autostart on), `Straygun-Setup.exe /S /NOAUTOSTART`, `Straygun-Setup.exe /UNINSTALL`.

The setup exe is a small wrapper around `installer\Setup.ps1`, which does the actual work. The script can also be run on its own: `powershell -ExecutionPolicy Bypass -File Setup.ps1 [-Uninstall] [-Autostart|-NoAutostart]`.

## Using it

Straygun runs as a tray icon. The icon is grey when the lamp is off, amber when it is lit, and red when the UFC is not connected. Right-click the icon for:
- **Auto (follow DCS)**, **Force light ON**, **Force light OFF**
- **Test (blink)**
- **Open log**

Command line: `Straygun.exe --test | --on | --off | --console`.

## Supported aircraft

The lamp argument numbers come from the DCS-BIOS cockpit maps. Where an aircraft has several lamps, they are OR'ed together, so the UFC lamp lights if any of them is lit.

| Aircraft | Lamps watched |
|---|---|
| A-10C / A-10C II | master caution (404) |
| A-29B | warning + caution |
| A-4E-C (mod) | caution ladder, oil low, LAWS, fire |
| AH-64D | pilot + CPG master warning & master caution |
| AJS37 Viggen | huvudvarning L/R |
| AV-8B | master caution + master warning |
| C-101CC | front caution |
| C-130J-30 | master warning + caution |
| CH-47F | pilot + copilot master caution |
| F-14A/B (all variants) | pilot + RIO master caution |
| F-15E | front + rear master caution |
| F-16C and the F-16D/F-16I mods | master caution |
| F-4E | pilot + WSO master caution |
| F-5E | master caution |
| F/A-18C, and the EA-18G / FA-18E/F mods | master caution |
| JF-17 | master warning |
| Ka-50 / Ka-50 III | master caution LED (decoded separately from the button position) |
| L-39C/ZA | front + rear master caution |
| M-2000C / M-2000D | PANNE amber + red |
| MB-339 | master caution |
| MH-60R / UH-60L (mods) | master caution |
| MiG-21bis | master caution (SORC) |
| MiG-29 Fulcrum (full-fidelity) | master caution |
| SA342 Gazelle (all variants) | ALARME lamp |
| T-45 (VNAO mod) | master alert |
| UH-1H | master caution |

Everything else uses DCS's generic `LoGetMCPState().MasterWarning` flag. That includes Flaming Cliffs (F-15C, Su-27/33, MiG-29A/S/G, J-11A, Su-25/T, A-10A) and most mods. Aircraft whose cockpit has no master lamp also fall back to this flag: the WWII warbirds, Yak-52, Christen Eagle, MiG-15/19, F-86, Mi-8, Mi-24, Mirage F1, OH-58D and the C-101EB. In those aircraft the UFC lamp will mostly light only on damage.

## How it works (reverse-engineered protocol)

```
DCS ─ Export.lua → DCS-straygun.lua ─ UDP 127.0.0.1:8124 "<id>:*:404=1.0" ─► Straygun.exe ─ HID ─► UFC lamp
```

- **Device:** USB VID `0x10C4`, PID `0x8BE0`, "Bamseco Oy – A10C UFC".
- **Lamp command:** a HID output report with ID **4** followed by 5 bytes. ON is `04 01 00 00 00 00` and OFF is `04 00 00 00 00 00`.
- **Configuration:** the bytes, VID/PID, host and port can be changed in `settings.xml`. This is the same format the original used, including its "LigthOn" spelling.

## Building

Run `build.ps1`, which needs [uv](https://docs.astral.sh/uv/). It writes `dist\Straygun-Setup.exe`, with `Straygun.exe` and the DCS script bundled inside.

| Folder | Contents |
|---|---|
| `src\` | the tray app (`straygun.py`), its icon and the default `settings.xml` |
| `dcs\` | the DCS export script `DCS-straygun.lua` |
| `installer\` | `Setup.ps1` (install, migrate and uninstall logic) and `setup_gui.py` (the setup window) |
