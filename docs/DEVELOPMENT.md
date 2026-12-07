# 开发说明

冰蓝桌面是基于 .NET 10 与 WPF（`net10.0-windows`）构建的 Windows 11 桌面伴侣，在一个应用宿主内统一桌面信息卡片、待办与周历、安全文件收纳盒、冰蓝总览卡、顶部信息条、冰蓝 Dock 和原生任务栏外观。面向普通用户的说明见 [使用说明](USER-GUIDE.md)。

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `src/BingLan.Core` | 核心状态模型、业务规则、主题导出/导入、持久化迁移与离线服务（无 WPF/Win32 依赖） |
| `src/BingLan.App` | WPF 界面、Win32/Shell/AppBar 适配、托盘面板、窗口协调与应用生命周期 |
| `src/BingLan.Composition` | 自有轻量 C++/WinRT 组件，调用 Windows Composition 绘制 Dock 与把手的实时毛玻璃和圆角裁剪 |
| `src/BingLan.Taskbar.Xaml` | Windows 11 原生任务栏背景适配 DLL（静态链接 `/MT`，支持禁用与异常恢复；当前实现仍含 Build/UBR 校验，后续向运行时结构校验与崩溃熔断演进） |
| `tests/BingLan.SmokeTests` | 核心模型、迁移、规则与离线服务的无窗口烟雾测试 |
| `tests/BingLan.DockTests` | Dock 窗口分组、AppBar 几何、智能隐藏与交互规则测试 |
| `tests/BingLan.UiSmokeTests` | 真实 WPF 窗口、命中测试、DPI、主题与交互回归测试 |
| `tests/BingLan.InformationTests` | 桌面信息卡片、更新器与设置中心测试 |
| `tests/BingLan.NoteTests` | 普通便签与排版交互测试 |
| `installer/` | Inno Setup 安装脚本与自包含/免安装打包脚本，详见 [安装包说明](INSTALLER.md) |
| `scripts/Start-Preview.ps1` | 在 `%LOCALAPPDATA%\BingLan-Preview` 生成独立预览构建并使用隔离配置运行 |

## 技术与架构边界

- **运行环境**：由 [global.json](../global.json) 固定 .NET 10 SDK，目标框架 `net10.0-windows`；不引入 WinForms，当前零第三方 NuGet 依赖，现代 Windows/WinRT 能力优先通过统一轻量原生 C++/WinRT 桥接或经实测评审的官方组件接入。最低支持 Windows 10 2004（Build 19041），Windows 11 原生特性（Mica、Composition 毛玻璃、XAML 任务栏适配）在不支持的系统或高对比度模式下自动回退。
- **单宿主与共享服务**：桌面模块共用单一进程与托盘图标，天气、性能、窗口追踪与持久化由共享服务集中管理，避免每个窗口独立轮询；仅在启用「完全隐藏原生任务栏」时运行无界面的轻量原生 `BingLan.TaskbarGuard.exe` 守护进程用于在宿主异常退出后调用主程序恢复原生任务栏，以及在用户手动启用「允许 Dock 控制管理员窗口」并确认一次 UAC 后按需运行轻量原生 `BingLan.ElevatedWindowHelper.exe`（仅处理顶层窗口还原/聚焦/最小化白名单，无启动项、随主进程退出）。
- **持久化与迁移**：当前核心用户状态保存在 `%LOCALAPPDATA%\BingLanWidgets\widgets.json`，`SchemaVersion` 按顺序递增并提供向前迁移，且迁移不得为已有用户自动创建新桌面卡片；纯向后兼容的可选字段（如 `DesktopComponentState.SpectrumOpacity`、`FileBoxState.CompactTitle`，缺省时沿用默认值，其中 `SpectrumOpacity` 同步导出为 `ThemeComponentTokens.SpectrumOpacity`）无需递增版本号；后续新增独立大模块允许在同数据目录下采用独立小 JSON 与独立版本号（纳入统一备份与恢复）；保存采用临时文件原子替换并保留 `.bak` 与自动备份。主题导出自动剥离称呼、城市、待办、文件路径与本机偏好。
- **可选桌面卡片与媒体边界**：新增可选桌面卡片须同时满足六项准入条件：仅使用本机数据或有文档说明的 HTTPS 接口（不抓取未公开第三方网站、不用明文 HTTP、不随包附带下载辅助程序）；默认关闭且迁移不自动创建；复用共享服务与统一计时机制，不单独后台轮询；纯业务规则放在 `BingLan.Core` 并附带自动化测试，Win32/WPF 代码留在 `BingLan.App`；界面放在独立窗口或专属 `partial` 文件，不继续向 `InformationWidgetWindow` 追加新卡片代码；不重复造低增益的既有能力（如 Win+V 剪贴板历史、完整在线音乐播放器仍不做；能显著改善桌面一致性或避免弹坏全隐藏任务栏的轻量交互允许引入）。媒体能力排除在线曲库抓取/下载型播放器与外挂下载辅助程序，允许纯本地 Windows SMTC 正在播放展示与基础播控，以及默认关闭、需主动启用的歌词显示（本地 `.lrc` 或有文档说明的公开 HTTPS 歌词接口，启用前明确说明发送的曲目元数据）。
- **隐私与安全约束**：
  - 核心功能不需要管理员权限；
  - 文件收纳盒默认只记录路径，添加、排序和移除映射不修改磁盘原文件；
  - 天气城市由用户手动搜索选择（离线城市库优先，见 [城市数据来源与许可](CITY-DATA.md)），不使用 IP 或设备定位；
  - 默认无遥测；待办、文件路径、应用列表、窗口标题，以及剪贴板内容、正在播放的媒体元数据等本机敏感用户内容默认不上传（涉及联网的可选功能须由用户主动启用并在启用前说明发送范围），其中窗口标题、剪贴板内容、正在播放的媒体元数据等运行期敏感内容默认不明文保存到本地；若未来涉及剪贴板功能，须遵守密码管理器的排除标记（如 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`）；
  - 桌面组件默认停留在桌面层，不无条件 `Topmost` 压盖其他程序；允许默认关闭、有时限且不抢占焦点的本地轻提醒短暂浮起（如可选计时/专注卡片及后续待办到期轻提示），且全屏应用或免打扰（游戏模式）期间不得置顶显示；
  - 任务栏与桌面图标适配支持禁用、正常退出与异常崩溃恢复；
  - 顶栏可选能力约束：电源模块默认关闭，重启/关机走两步确认与非强制 Win32 链路（共用 `SeShutdownPrivilege` 作用域），睡眠调用 `SetSuspendState` 并在不支持时提供原生电源对话框回退；“显示桌面图标时隐藏顶栏”使用 Explorer 范围 WinEvent 事件驱动，在完全隐藏原生任务栏配置/运行/恢复期间自动让位；外设电量当前支持显式切换 `BatteryHub.exe` 或固定路径只读的本机 MyFinder 缓存（`%LOCALAPPDATA%\MyFinderDeviceBattery\wireless-cache.json`，校验重解析点与打开句柄最终路径），并规划接入 Windows 原生设备电量读取（CfgMgr32）作为无额外依赖的默认主来源；来源选择与路径均不进主题包。

## 构建与运行

构建依赖：

- .NET 10 SDK
- PowerShell 7（`pwsh`）
- Visual Studio 2022 C++ x64 生成工具与 Windows SDK（用于编译 `BingLan.Composition`、`BingLan.Taskbar.Xaml`、`BingLan.TrayContextNative`、`BingLan.TaskbarGuard` 和 `BingLan.ElevatedWindowHelper`）
- Inno Setup 6（仅打安装包时需要）

构建整个解决方案：

```powershell
dotnet build .\BingLan.slnx -c Release
```

启动独立隔离配置的本地预览版（不影响已安装正式版数据）：

```powershell
pwsh -NoProfile -File .\scripts\Start-Preview.ps1
```

也可以直接运行并指定隔离测试模式：

```powershell
dotnet run --project .\src\BingLan.App\BingLan.App.csproj -c Release -- --interactive-qa
```

## 测试与 CI

在仓库根目录运行测试：

```powershell
# 无窗口单元测试（可在日常开发机直接运行）
dotnet run --project .\tests\BingLan.SmokeTests\BingLan.SmokeTests.csproj -c Release
dotnet run --project .\tests\BingLan.DockTests\BingLan.DockTests.csproj -c Release

# 以下三套测试会创建真实 WPF 窗口并模拟焦点/输入
dotnet run --project .\tests\BingLan.NoteTests\BingLan.NoteTests.csproj -c Release
dotnet run --project .\tests\BingLan.InformationTests\BingLan.InformationTests.csproj -c Release
dotnet run --project .\tests\BingLan.UiSmokeTests\BingLan.UiSmokeTests.csproj -c Release
```

定位单条 UI 测试时可设置环境变量 `BINGLAN_UI_TEST_FILTER` 按名称过滤。

GitHub Actions 工作流说明：

- `.github/workflows/ci.yml`：推送到 `main` 或发起 PR 时执行 Release 构建以及 `SmokeTests`、`DockTests`、`NoteTests`、`InformationTests`。
- `.github/workflows/ui-smoke.yml`：手动触发，在 Windows runner 上运行 `UiSmokeTests`、`InformationTests`、`NoteTests`。
- `.github/workflows/release.yml`：推送 `v*` 标签后运行全部五套测试，打包安装版、免安装版及 `SHA256SUMS.txt` 并创建草稿 Release。
- `.github/workflows/mirror-r2.yml`：GitHub 正式发布（`published` / `edited`）或手动触发时，校验 `SHA256SUMS.txt` 后同步安装包、免安装版与 `latest.json` 到 Cloudflare R2（`dl.binglan.win`），供客户端优先直连更新并在异常时回退 GitHub。

## 打包与发布

应用内更新以当前可执行文件同目录的卸载程序识别安装版。免安装版也可检查更新，从发布页下载 ZIP 后手动覆盖原目录。两种版本使用同一默认个人数据目录。

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 0.9.14
```

完整打包选项（含轻量框架依赖便携包）、安装卸载行为与第三方依赖详见 [安装包说明](INSTALLER.md) 与 [NOTICE](../NOTICE.md)。
