# VirtuScreen

Switch your physical monitors to a single **1920×1080 virtual display** with one click (physical outputs are turned off), and press again to restore everything exactly as it was — single exe, pure C# WinForms, no extra runtime; the **virtual display driver (VDD) is embedded and installs with one click on first use**.

![screenshot](docs/screenshot.png)

## Features

- **One-click toggle**: `Shift + [ + ] + 、` (customizable) or the console's "Open virtual display" → saves the current physical monitor layout → keeps only the 1920×1080 virtual display (physical outputs off) → press the same hotkey again to restore the physical monitors exactly (resolution, positions and primary display unchanged)
- **Close only**: `Shift + [ + ] + Enter` (customizable) — closes the virtual display without opening it
- **Control panel**: current state, active screen list, display-off / sleep timeouts, action buttons (open / close virtual display, bring windows back, keep awake), global hotkey settings; dark / light theme, English / Chinese UI
- **Bring windows back**: moves windows that landed in the virtual-display area or went off the physical screens back to the primary display (runs once automatically after switching, and can be triggered manually)
- **Keep awake**: prevents display-off / sleep (`SetThreadExecutionState`, without touching power plans); maintained by the tray process
- **Tray resident**: the tray icon shows the state and its right-click menu offers actions; **double-click the exe to open the console directly** (when the background process is running)
- **Automatic restore guarantee**: saves the full topology and primary-display identity before entering the virtual display; closing / unplugging / logging off / exiting the app all restore the physical monitors; on reboot, if the VDD is still active it is detached automatically
- Single self-contained exe: app icon, tray icon and the VDD driver package are all embedded in the exe, extracted to `%LOCALAPPDATA%\VirtualScreenToggle\` on first run

## Requirements

- Windows 10 / 11 (x64)
- .NET Framework 4.x (built into Windows, nothing to install)
- Virtual display driver (VDD): **embedded in the exe** — the first time you click "Open virtual display" you are prompted to install it with one click (requires admin UAC, takes a few seconds)

## Usage

1. Download `VirtualScreenToggle.exe` from the repo root and double-click it
   - If the tray process isn't running, it starts and stays in the tray (to start with Windows, put a shortcut in your Startup folder `shell:startup`)
   - If the tray process is already running, double-clicking opens the console directly
2. **First use**: click "Open virtual display" → a dialog says no virtual display driver was found → click Yes → confirm UAC → the embedded driver (MTT VDD) installs automatically → the virtual display opens automatically
3. Afterwards:
   - Hotkey `Shift + [ + ] + 、` toggles on/off, `Shift + [ + ] + Enter` closes directly (both configurable in the panel)
   - Or right-click / double-click the tray icon
4. To uninstall the driver: Device Manager → Display adapters → Virtual Display Driver → Uninstall device; or in an admin terminal run `pnputil /enum-drivers`, find `mttvdd.inf`, then `pnputil /delete-driver oemXX.inf /uninstall /force`

## What the one-click VDD install does

Only runs when no VDD is detected, after you clicked "Open virtual display" and confirmed (triggers UAC elevation):

1. Extracts the embedded driver files to `%LOCALAPPDATA%\VirtualScreenToggle\vdd\`
2. Extracts the SignPath signing certificate from `mttvdd.cat` and imports it into `LocalMachine\TrustedPublisher`
3. Writes the default settings file to `C:\VirtualDisplayDriver\vdd_settings.xml` if it does not exist (never overwrites an existing one)
4. Runs `nefconw.exe install MttVDD.inf Root\MttVDD` to create the virtual display device

The driver files come from MTT's [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) v24.12.24 x64 officially signed release (MIT); `nefconw.exe` comes from [nefarius/nefcon](https://github.com/nefarius/nefcon) v1.14.0 (MIT). Both license texts are in `assets/vdd/`. Because it installs a driver, Windows Defender or other AV may prompt — all source is public for you to audit.

> If you already have a VDD installed, the app detects it automatically and does not reinstall it.

## How it works

- **Switching displays**: uses the Windows CCD API (`QueryDisplayConfig` / `SetDisplayConfig`) to save the current topology, activate only the virtual display (matched by device name `MttVDD` / `MTT1337` / `Virtual Display Driver`) and set it to 1920×1080@60; on close it restores the saved physical topology and primary-display setting
- **Hotkeys**: low-level keyboard hook (dedicated thread + self-healing reinstall every 10 seconds); default combos are `Shift + [ + ] + 、` and `Shift + [ + ] + Enter`
- **Main program = tray resident**; the control panel is a separate window that commands the tray process through named events (`Local\VirtualScreenToggle.*`)
- **Security**: apart from the first driver install, no admin rights are needed; power plans are not modified; display settings are untouched outside virtual-display mode

## Known limitations

- Virtual display is fixed at 1920×1080@60
- 64-bit Windows 10 / 11 only
- Requires a working GPU and at least one physical monitor (the layout is saved before switching)
- Untested: 32-bit apps, Hyper-V virtualized or other special display environments

## Build from source

The built-in `csc.exe` is enough (requires .NET Framework 4.x on Windows):

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` zips `assets\` (icons, screenoff.ico, vdd\ driver + nefconw) into `assets.zip`, embeds it as a resource, and outputs `dist\VirtualScreenToggle.exe`.

## Project layout

```
virtuscreen/
├─ src/VirtualScreenToggle.cs   # all code (display switching / tray / console / hotkeys / VDD detection & install)
├─ assets/
│  ├─ icons/                    # UI icons (265 PNGs, embedded in the exe)
│  ├─ screenoff.ico             # app / tray icon
│  └─ vdd/                      # MTT VDD driver files + nefconw.exe + licenses
├─ build.ps1
├─ docs/screenshot.png
└─ LICENSE (MIT)
```

## Credits / License

- This project's code: [MIT](LICENSE)
- [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) (MTT VDD) — MIT, see `assets/vdd/LICENSE-VDD.txt`
- [nefcon](https://github.com/nefarius/nefcon) — MIT, see `assets/vdd/LICENSE-nefcon.txt`
