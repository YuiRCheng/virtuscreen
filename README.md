# 虚拟屏控 · VirtuScreen

把两块实体屏一键切成一块 **1920×1080 的虚拟屏**（实体屏暂时关闭），再按一次原样恢复——单 exe、纯 C# WinForms，零额外运行时；**虚拟显示驱动（VDD）已内嵌，首次使用一键安装**。

A tiny Windows tool that switches your physical monitors to a single 1920×1080 virtual display (using the MTT Virtual Display Driver) and restores the exact original layout afterwards. Single exe, tray resident, global hotkeys, bilingual UI.

![screenshot](docs/screenshot.png)

## 功能

- **一键切换虚拟屏**：`Shift + [ + ] + 、`（可自定义）或控制面板「打开虚拟屏」→ 保存当前实体屏布局 → 只保留 1920×1080 虚拟屏（实体屏输出关闭）→ 再按同一快捷键原样恢复实体屏（分辨率、位置、主屏都不变）
- **直接关闭虚拟屏**：`Shift + [ + ] + Enter`（可自定义），只关不开
- **控制面板**：当前状态、活动屏幕列表、电源息屏/睡眠时间、操作按钮（打开 / 关闭虚拟屏、拉回窗口、保持亮屏）、全局快捷键设置；深 / 浅色主题、中 / 英双语
- **拉回窗口**：把落在虚拟屏区域或跑出实体屏的窗口移回主屏（切换后自动执行一次，也可手动）
- **保持亮屏**：阻止息屏 / 睡眠（`SetThreadExecutionState`，不影响电源计划）；托盘程序维持
- **托盘常驻**：托盘图标显示状态，右键菜单可操作；**双击 exe 直接打开控制面板**（后台常驻时）
- **自动恢复保证**：进入虚拟屏前保存完整拓扑与主屏身份，关闭 / 拔电 / 注销 / 程序退出都会恢复实体屏；重启后如果 VDD 还亮着会自动摘掉
- 单 exe 自包含：图标、托盘图标、VDD 驱动安装包全部内嵌在 exe 里，首次运行释放到 `%LOCALAPPDATA%\VirtualScreenToggle\`

## 运行要求

- Windows 10 / 11（x64）
- .NET Framework 4.x（系统自带，无需安装）
- 虚拟显示驱动（VDD）：**已内嵌在 exe 中**，首次点「打开虚拟屏」会提示一键安装（需要管理员权限 UAC，几秒钟）

## 使用

1. 下载仓库根目录的 `VirtualScreenToggle.exe` 双击运行
   - 如果后台托盘程序没在运行，它会常驻托盘（开机自启用：把快捷方式放进「启动」文件夹 `shell:startup`）
   - 如果后台已经在运行，再双击会直接打开控制面板
2. **首次使用**：点「打开虚拟屏」→ 弹窗提示未检测到虚拟显示驱动 → 选「是」→ UAC 确认 → 自动安装内置驱动（MTT VDD）→ 安装成功后自动打开虚拟屏
3. 之后：
   - 快捷键 `Shift + [ + ] + 、` 切换开 / 关，`Shift + [ + ] + Enter` 直接关闭（都可在面板里改）
   - 或托盘图标右键 / 双击
4. 想卸载驱动：设备管理器 → 显示适配器 → Virtual Display Driver → 卸载设备；或在管理员命令行 `pnputil /enum-drivers` 找到 `mttvdd.inf` 后 `pnputil /delete-driver oemXX.inf /uninstall /force`

## 一键安装 VDD 做了什么

只在检测不到 VDD 时、且你点了「打开虚拟屏」并确认后才会执行（弹 UAC 提权）：

1. 把内嵌的驱动文件释放到 `%LOCALAPPDATA%\VirtualScreenToggle\vdd\`
2. 从 `mttvdd.cat` 取出 SignPath 签名证书，导入 `LocalMachine\TrustedPublisher`
3. 若 `C:\VirtualDisplayDriver\vdd_settings.xml` 不存在，则写入默认设置文件（已存在则不覆盖）
4. 运行 `nefconw.exe install MttVDD.inf Root\MttVDD` 创建虚拟显示设备

驱动文件来自 MTT 的 [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver) v24.12.24 x64 官方签名发布包（MIT），`nefconw.exe` 来自 [nefarius/nefcon](https://github.com/nefarius/nefcon) v1.14.0（MIT），两者的许可证文本都在 `assets/vdd/` 里。因为涉及驱动安装，Windows Defender / 杀软可能弹提示，源码全部公开可自行审计。

> 如果你已经装过 VDD，程序会自动检测到，不会重复安装。

## 工作原理

- **切换显示**：用 Windows 的 CCD API（`QueryDisplayConfig` / `SetDisplayConfig`）把当前拓扑另存，只激活虚拟屏（识别设备名 `MttVDD` / `MTT1337` / `Virtual Display Driver`），并设成 1920×1080@60；关闭时恢复保存的实体屏拓扑并还原主屏设置
- **快捷键**：低级键盘钩子（独立线程 + 每 10 秒自愈重装），默认组合为 `Shift + [ + ] + 、` 和 `Shift + [ + ] + Enter`
- **主程序 = 托盘常驻**；控制面板是独立窗口，通过命名事件（`Local\VirtualScreenToggle.*`）指挥托盘程序干活
- **安全**：除了首次安装驱动，其余操作都不需要管理员权限，不修改电源计划；非虚拟屏模式下不会动显示设置

## 已知限制

- 虚拟屏固定 1920×1080@60
- 只支持 64 位 Windows 10/11
- 需要一块能正常工作的显卡和至少一块实体显示器（切换前会保存布局）
- 32 位程序、Hyper-V 虚拟化等特殊显示环境未测试

## 从源码构建

系统自带的 `csc.exe` 即可编译（需 Windows 上已有 .NET Framework 4.x）：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`build.ps1` 会把 `assets\`（icons、screenoff.ico、vdd\ 驱动与 nefconw）打成 `assets.zip` 并作为资源嵌入，输出 `dist\VirtualScreenToggle.exe`。

## 文件结构

```
virtuscreen/
├─ src/VirtualScreenToggle.cs   # 全部代码（显示切换 / 托盘 / 控制面板 / 快捷键 / VDD 检测与安装）
├─ assets/
│  ├─ icons/                    # 界面图标（265 个 PNG，内嵌进 exe）
│  ├─ screenoff.ico             # 程序 / 托盘图标
│  └─ vdd/                      # MTT VDD 驱动文件 + nefconw.exe + 许可证
├─ build.ps1
├─ docs/screenshot.png
└─ LICENSE (MIT)
```

## 致谢 / 许可证

- 本项目代码：[MIT](LICENSE)
- [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver)（MTT VDD）— MIT，见 `assets/vdd/LICENSE-VDD.txt`
- [nefcon](https://github.com/nefarius/nefcon) — MIT，见 `assets/vdd/LICENSE-nefcon.txt`
