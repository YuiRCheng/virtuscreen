**English** | [简体中文](#简体中文)

# VirtuScreen

Switch your physical monitors to a single **1920×1080 virtual display** with one click (physical outputs are turned off), and press again to restore everything exactly as it was — single exe, pure C# WinForms, no extra runtime; the **virtual display driver (VDD) is embedded and installs with one click on first use**.

![screenshot](docs/screenshot-en.png)

## Features

- **One-click toggle**: `Shift + [ + ] + 、` (customizable) or the console's "Open virtual display" → saves the current physical monitor layout → keeps only the 1920×1080 virtual display (physical outputs off) → press the same hotkey again to restore the physical monitors exactly (resolution, positions and primary display unchanged)
- **Close only**: `Shift + [ + ] + Enter` (customizable) — closes the virtual display without opening it
- **Control panel**: current state, active screen list, display-off / sleep timeouts, action buttons (open / close virtual display, bring windows back, keep awake), global hotkey settings; theme: follow system / light / dark, English / Chinese UI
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
├─ docs/screenshot-en.png
└─ LICENSE (MIT)
```

## Credits / License

- This project's code: [MIT](LICENSE)
- [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) (MTT VDD) — MIT, see `assets/vdd/LICENSE-VDD.txt`
- [nefcon](https://github.com/nefarius/nefcon) — MIT, see `assets/vdd/LICENSE-nefcon.txt`

---

## 简体中文

# VirtuScreen（虚拟屏控）

一键把物理显示器切换为单个 **1920×1080 虚拟显示器**（物理输出关闭），再按一次即可完全恢复原样——单 exe、纯 C# WinForms、无需额外运行时；**虚拟显示驱动（VDD）已内嵌，首次使用一键安装**。

![screenshot](docs/screenshot.png)

## 功能

- **一键切换**：`Shift + [ + ] + 、`（可自定义）或控制台的「打开虚拟显示器」→ 保存当前物理显示器布局 → 只保留 1920×1080 虚拟显示器（物理输出关闭）→ 再按同一热键恢复物理显示器（分辨率、位置与主显示器均不变）
- **仅关闭**：`Shift + [ + ] + Enter`（可自定义）——只关闭虚拟显示器而不打开
- **控制面板**：当前状态、活动显示器列表、息屏/睡眠超时、操作按钮（开/关虚拟显示器、召回窗口、保持唤醒）、全局热键设置；主题：跟随系统 / 浅色 / 深色、中英文界面
- **召回窗口（Bring windows back）**：把跑到虚拟显示器区域或超出物理屏幕的窗口移回主显示器（切换后自动执行一次，也可手动触发）
- **保持唤醒**：阻止息屏/睡眠（`SetThreadExecutionState`，不改电源计划）；由托盘进程维持
- **托盘常驻**：托盘图标显示状态，右键菜单可操作；**双击 exe 直接打开控制台**（后台进程在运行时）
- **自动恢复保障**：进入虚拟显示器前保存完整拓扑与主显示器标识；关闭/拔插/注销/退出应用都会恢复物理显示器；重启后若 VDD 仍处于启用状态会自动分离
- 单个自包含 exe：应用图标、托盘图标与 VDD 驱动包全部内嵌在 exe 里，首次运行解压到 `%LOCALAPPDATA%\VirtualScreenToggle\`

## 环境要求

- Windows 10 / 11（x64）
- .NET Framework 4.x（系统自带，无需安装）
- 虚拟显示驱动（VDD）：**已内嵌在 exe 中**——首次点「打开虚拟显示器」会提示一键安装（需要管理员 UAC，几秒钟）

## 使用

1. 从仓库根目录下载 `VirtualScreenToggle.exe` 并双击运行
   - 若托盘进程未运行，会启动并常驻托盘（要开机自启，把快捷方式放进启动文件夹 `shell:startup`）
   - 若托盘进程已在运行，双击会直接打开控制台
2. **首次使用**：点「打开虚拟显示器」→ 提示未找到虚拟显示驱动 → 点「是」→ 确认 UAC → 内嵌驱动（MTT VDD）自动安装 → 虚拟显示器自动打开
3. 之后：
   - 热键 `Shift + [ + ] + 、` 切换开关，`Shift + [ + ] + Enter` 直接关闭（都可在面板里改）
   - 或右键 / 双击托盘图标操作
4. 卸载驱动：设备管理器 → 显示适配器 → Virtual Display Driver → 卸载设备；或在管理员终端运行 `pnputil /enum-drivers` 找到 `mttvdd.inf` 再 `pnputil /delete-driver oemXX.inf /uninstall /force`

## 一键安装 VDD 做了什么

仅当未检测到 VDD 且你点击「打开虚拟显示器」并确认后执行（触发 UAC 提权）：

1. 把内嵌的驱动文件释放到 `%LOCALAPPDATA%\VirtualScreenToggle\vdd\`
2. 从 `mttvdd.cat` 提取 SignPath 签名证书并导入 `LocalMachine\TrustedPublisher`
3. 若不存在则写入默认设置文件 `C:\VirtualDisplayDriver\vdd_settings.xml`（绝不覆盖已有文件）
4. 运行 `nefconw.exe install MttVDD.inf Root\MttVDD` 创建虚拟显示设备

驱动文件来自 MTT 的 [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) v24.12.24 x64 官方签名版（MIT）；`nefconw.exe` 来自 [nefarius/nefcon](https://github.com/nefarius/nefcon) v1.14.0（MIT）。两份许可证文本在 `assets/vdd/`。因为要装驱动，Windows Defender 或其他杀软可能提示——全部源码公开可供审计。

> 如果已经装过 VDD，应用会自动检测并不会重复安装。

## 工作原理

- **切换显示器**：使用 Windows CCD API（`QueryDisplayConfig` / `SetDisplayConfig`）保存当前拓扑，只激活虚拟显示器（按设备名 `MttVDD` / `MTT1337` / `Virtual Display Driver` 匹配）并设为 1920×1080@60；关闭时恢复保存的物理拓扑与主显示器设置
- **热键**：低级键盘钩子（独立线程 + 每 10 秒自愈重装）；默认组合为 `Shift + [ + ] + 、` 与 `Shift + [ + ] + Enter`
- **主程序 = 托盘常驻**；控制面板是独立窗口，通过命名事件（`Local\VirtualScreenToggle.*`）向托盘进程发命令
- **安全**：除了首次安装驱动，不需要管理员权限；不修改电源计划；退出虚拟显示模式之外不改动显示设置

## 已知限制

- 虚拟显示器固定 1920×1080@60
- 仅支持 64 位 Windows 10 / 11
- 需要可用的 GPU 和至少一台物理显示器（切换前会保存原布局）
- 未测试：32 位应用、Hyper-V 虚拟化或其他特殊显示环境

## 从源码构建

系统自带 `csc.exe` 足够（需要 Windows 的 .NET Framework 4.x）：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` 会把 `assets\`（图标、screenoff.ico、vdd\ 驱动与 nefconw）打包成 `assets.zip` 并作为资源内嵌，输出 `dist\VirtualScreenToggle.exe`。

## 项目结构

```
virtuscreen/
├─ src/VirtualScreenToggle.cs   # 全部代码（显示切换 / 托盘 / 控制台 / 热键 / VDD 检测与安装）
├─ assets/
│  ├─ icons/                    # UI 图标（265 张 PNG，内嵌进 exe）
│  ├─ screenoff.ico             # 应用 / 托盘图标
│  └─ vdd/                      # MTT VDD 驱动文件 + nefconw.exe + 许可证
├─ build.ps1
├─ docs/screenshot.png
└─ LICENSE (MIT)
```

## 致谢 / 许可证

- 本项目代码：[MIT](LICENSE)
- [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver)（MTT VDD）— MIT，见 `assets/vdd/LICENSE-VDD.txt`
- [nefcon](https://github.com/nefarius/nefcon) — MIT，见 `assets/vdd/LICENSE-nefcon.txt`
