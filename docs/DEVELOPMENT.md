# 开发说明

冰蓝桌面是基于 .NET 10 与 WPF（`net10.0-windows`）构建的 Windows 11 桌面伴侣，在一个应用宿主内统一桌面信息卡片、待办与周历、安全文件收纳盒、冰蓝总览卡、顶部信息条、冰蓝 Dock 和原生任务栏外观。面向普通用户的说明见 [使用说明](USER-GUIDE.md)。

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `src/BingLan.Core` | 核心状态模型、业务规则、主题导出/导入、持久化迁移与离线服务（无 WPF/Win32 依赖） |
| `src/BingLan.App` | WPF 界面、Win32/Shell/AppBar 适配、托盘面板、窗口协调、应用生命周期，以及内置原生辅件（`TrayContextNative`、`TaskbarGuard`、`ElevatedWindowHelper`） |
| `src/BingLan.Composition` | 自有轻量 C++/WinRT 组件，调用 Windows Composition 绘制 Dock、把手与浮层的实时毛玻璃和圆角裁剪，并承载事件驱动的本地 SMTC 媒体状态桥接（专用 MTA 线程、扁平 C ABI、退出前显式注销） |
| `src/BingLan.Taskbar.Xaml` | Windows 11 原生任务栏背景适配 DLL（静态链接 `/MT`，采用跨 Build 运行时节点结构校验、已知坏版本小黑名单与六项持久化崩溃熔断保护 `taskbar-xaml-guard.json`，支持手动重试、禁用与异常恢复；对每个 Explorer 进程只加载一次，加载后常驻，宿主重启或模式切回时经命名共享内存重连） |
| `tests/BingLan.SmokeTests` | 核心模型、迁移、规则与离线服务的无窗口烟雾测试 |
| `tests/BingLan.DockTests` | Dock 窗口分组、AppBar 几何、智能隐藏与交互规则测试 |
| `tests/BingLan.UiSmokeTests` | 真实 WPF 窗口、命中测试、DPI、主题与交互回归测试 |
| `tests/BingLan.InformationTests` | 桌面信息卡片、更新器与设置中心测试 |
| `tests/BingLan.NoteTests` | 普通便签与排版交互测试 |
| `installer/` | Inno Setup 安装脚本与自包含/免安装打包脚本，详见 [安装包说明](INSTALLER.md) |
| `scripts/Start-Preview.ps1` | 在 `%LOCALAPPDATA%\BingLan-Preview` 生成独立预览构建并使用隔离配置运行 |

## 技术与架构边界

- **运行环境**：由 [global.json](../global.json) 固定 .NET 10 SDK，目标框架 `net10.0-windows`；不引入 WinForms，当前零第三方 NuGet 依赖，Windows Composition 等现代 WinRT 能力当前通过原生 C++/WinRT DLL 接入（后续演进规则见 `AGENTS.md` §3）。最低支持 Windows 10 2004（Build 19041），Windows 11 原生特性（Mica、Composition 毛玻璃、XAML 任务栏适配）在不支持的系统或高对比度模式下自动回退。
- **单宿主与共享服务**：桌面模块共用单一进程与托盘图标，天气、性能、窗口追踪与持久化由共享服务集中管理，避免每个窗口独立轮询；仅在启用「完全隐藏原生任务栏」时运行无界面的轻量原生 `BingLan.TaskbarGuard.exe` 守护进程用于在宿主异常退出后调用主程序恢复原生任务栏，以及在用户手动启用「允许 Dock 控制管理员窗口」并确认一次 UAC 后按需运行轻量原生 `BingLan.ElevatedWindowHelper.exe`（仅处理顶层窗口还原/聚焦/最小化白名单，无启动项、随主进程退出）。
- **持久化与迁移**：当前核心用户状态保存在 `%LOCALAPPDATA%\BingLanWidgets\widgets.json`，`SchemaVersion` 按顺序递增并提供向前迁移，且迁移不得为已有用户自动创建新桌面卡片；纯向后兼容的可选字段（如 `DesktopComponentState.SpectrumOpacity`、`FileBoxState.CompactTitle`、总览卡本机隐藏偏好 `LauncherPreferencesState.HideSystemToolsInOverview` 与 `HiddenAppKeys`、常驻总览卡的图标与名称设置 `LauncherPreferencesState.Resident`，缺省时沿用默认值；其中 `SpectrumOpacity` 同步导出为 `ThemeComponentTokens.SpectrumOpacity`，总览卡支持隐藏单个应用或系统工具并在面板或设置中心恢复，隐藏偏好仅存本机且不进主题包）无需递增版本号；运行缓存（如任务栏 XAML 熔断记录 `taskbar-xaml-guard.json`）独立存放且不进主题包；保存采用临时文件原子替换并保留 `.bak` 与自动备份；主题导出自动剥离称呼、城市、待办、文件路径与本机偏好，并在清单可选字段 ThemeManifest.Source 写入官方出处（导入时清洗并在预览中显示，旧主题包缺省为空）（后续新增独立大模块的分文件规则见 `AGENTS.md` §4）。
- **计时卡片提醒状态机**：`FocusAssistantRules` 用「到点—结算」模型维护循环提醒：`FocusReminder.NextAt` 只表示下一次该响的时刻，到点由 `FireReminder` 记 `PendingAt` 并计 `FiredToday`；下一次响、跨天、暂停或关闭时由 `SettlePendingReminder` 补记一条「未打卡」（时间取本该响的那一刻）；提前打卡记「提前打卡」并同样占用当天次数。每天第一次、静默时段内到点（22:00–08:00）和关掉当天提醒后都停在 `AwaitingStart` 等用户点开始，`ScheduleNext` 不会把落在静默期内的时间排出来；倒计时与番茄钟不自动续跑，只有手动「再次」才重开。`UndoStreak` / `PauseStreak` 分别累计连续撤销打卡与连续暂停，达到阈值（3）时由卡片弹 `FocusRestartPromptWindow` 询问「从头开始」或「关闭这次提醒」。每秒路径只跑轻量的 `Tick`（跨天 + 补排程），`Normalize` 只在加载与保存前后做修复，避免每秒分配与重复解析日期。新增的持久字段在 schema 80 引入，缺失时按「无待打卡、运行中、连击为 0」回退，因此旧文件升级不需要改写。跨天提醒由 `ReminderCrossDay` / `ReminderCycleDays` 控制，`ReminderCycleLength` 给出结算周期（关时为 1 天）；`EnsureDay` 用 `DaysBetween` 按实际跳过的天数推进 `CycleDayIndex`，周期内跨夜只清连击、不动计数与待结算，周期用完才 `SettlePendingReminder` 并重开。同版引入的 `StartPromptAt`：新的一天或静默时段停住提醒时写入「当天 08:00 或当下」的提示时刻，到点由 `IsStartPromptDue` 触发一次纯提示（不计数、不写日志），随后清空，作用只是提醒用户该点「开始」。schema 81 把跨天从全局开关改为每条提醒自己的 `FocusReminder.CrossDay` / `CycleDays`（`ReminderCycleLength(FocusReminder)` 给出这条提醒的结算周期，关时为 1 天），`EnsureDay` 逐条按自己的周期判断，迁移时把 v80 的 `ReminderCrossDay` / `ReminderCycleDays` 从 `JsonExtensionData` 读出并复制到每条现有提醒后删除旧键。
- **模块边界**：可选桌面卡片与系统控制浮层的准入与媒体/歌词边界以 `AGENTS.md` §2 与 `docs/MVP-PRODUCT-DESIGN.md` §§6.2–6.4 为准；可选外设电量卡片（`PeripheralBatteryWidgetWindow`）、计时卡片（`FocusWidgetWindow`）、常驻总览卡（`ResidentLauncherWindow`，复用总览卡快照与图标缓存，只读启动应用）及顶栏媒体与歌词模块均默认关闭且以独立窗口/分部文件实现，不向 `InformationWidgetWindow` 追加新卡片代码；当前生产代码仍未内置在线曲库抓取型音乐播放器或剪贴板历史。
- **设置中心与首次引导**：设置中心采用四项一级导航（`桌面方案`、`桌面模块`、`外观主题`、`通用设置`）+「桌面模块」卡片网格 + 单层模块子页（带顶部返回面包屑）+ 水平分段标签结构，路由与兼容映射集中在 `BingLan.Core/Models/SettingsNavigationRules.cs`、`SettingsTabRules.cs`，界面与标签联动在 `SettingsWindow.ModulesHub.cs`、`SettingsWindow.Tabs.cs`；新安装（`OnboardingCompleted == false`）经 `OnboardingFlowRules` 与 `WidgetCoordinator.StartDesktopRuntime()` 先走完四步强制新人引导（默认「苹果式」，未完成前不提前铺开桌面表面，提前关闭需确认退出且不标记已完成），老用户升级不打断，可在「通用设置 → 常规 → 重新运行引导」重开（重开时只应用改动过的选项，保持默认走完不改现有桌面）；首次引导不提供主题导入，导入在引导完成后从「外观主题」或重开引导进行。
- **隐私与安全约束**：
  - 核心功能不需要管理员权限；
  - 文件收纳盒默认只记录路径，添加、排序和移除映射不修改磁盘原文件；重命名原文件是单独的菜单操作（规则在 `OriginalFileRenameRules`），改名后所有收纳盒的对应映射随之更新；Dock 固定的文件夹点击后以只读文件夹栈列出内容（`IceBlueDockWindow.FolderStack.cs`，规则在 `DockFolderStackRules`），后台读取、两级浏览、不修改原文件；
  - 天气城市由用户手动搜索选择（离线城市库优先，见 [城市数据来源与许可](CITY-DATA.md)），不使用 IP 或设备定位；
  - 默认无遥测；待办、文件路径、应用列表、窗口标题，以及剪贴板内容、正在播放的媒体元数据等本机敏感用户内容默认不上传（涉及联网的可选功能须由用户主动启用并在启用前说明发送范围），其中窗口标题、剪贴板内容、正在播放的媒体元数据等运行期敏感内容默认不明文保存到本地；若未来涉及剪贴板功能，须遵守密码管理器的排除标记（如 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`）；
  - 桌面组件默认停留在桌面层，不无条件 `Topmost` 压盖其他程序；待办仅做临期行底淡染，计时卡片的提示音（`-6 dBFS` 内存音频，不写磁盘）与短时非抢焦置顶提醒均默认关闭，且在全屏应用、免打扰（游戏模式）及 Windows 专注助手/勿扰（经 `SHQueryUserNotificationState` 检查 `QUNS_BUSY` / `QUNS_RUNNING_D3D_FULL_SCREEN` / `QUNS_PRESENTATION_MODE` / `QUNS_QUIET_TIME`）期间自动抑制（详见 `AGENTS.md` §5 与 `HOST-04`）；
  - 任务栏与桌面图标适配支持禁用、正常退出与异常崩溃恢复：Windows 11 在任务栏恢复常显后仍可能保留注册表 `StuckRects3` 中的自动隐藏位，清除失败时留下待清理标记（`taskbar-autohide-cleanup.flag`，规则在 `TaskbarStoredAutoHideCleanup`），在之后启动或切换模式时补清，用户自己重新开启自动隐藏则不改动，且不阻止切换其他模式；Windows 11 原生 XAML 透明不设 Build/UBR 白名单，由跨 Build 运行时节点结构校验、已知坏版本小黑名单与六项持久化崩溃熔断保护兜底；发版前须完成 `AGENTS.md` §7 (f) 故障注入真机验收（运行缓存 `taskbar-xaml-guard.json`：注入前原子写入尝试记录、15 秒稳定窗口内 Explorer 退出即熔断、按 `Build + UBR + Explorer/任务栏模块版本 + 自有 DLL 哈希` 命中 1 次即回退模糊直至键变化或设置页手动「重试透明」、单 Explorer PID 最多调用一次 `InitializeXamlDiagnosticsEx`；组件加载后在该 Explorer 进程内常驻并只订阅一次可视树变化，宿主重启或模式切走再切回时经命名共享内存 `Local\BingLan.Taskbar.Xaml.Resident.<explorerPid>` 握手重连而不再次加载，重连前同样写入尝试记录；Explorer 内已有无法重连的组件（如旧版本留下的映像）时回退模糊直至 Explorer 重启）；自动隐藏关闭与异常恢复时同步清理 Windows 11 `StuckRects3` 持久化位，并持续检测用户在 Windows 设置中的手动接管；
  - 顶栏可选能力约束：电源模块默认关闭，重启/关机走两步确认与非强制 Win32 链路（共用 `SeShutdownPrivilege` 作用域），睡眠调用 `SetSuspendState` 并在不支持时提供原生电源对话框回退；“显示桌面图标时隐藏顶栏”使用 Explorer 范围 WinEvent 事件驱动，在完全隐藏原生任务栏配置/运行/恢复期间自动让位；外设电量支持显式切换 `BatteryHub.exe`、固定路径只读的本机 MyFinder 缓存（`%LOCALAPPDATA%\MyFinderDeviceBattery\wireless-cache.json`，校验重解析点与打开句柄最终路径）或 Windows 原生 CfgMgr32 只读读取（`WindowsPeripheralBatteryReader`，按外设枚举器过滤，与独立外设电量卡片共用刷新计时与 `WM_DEVICECHANGE` 防抖监听），来源选择与路径均不进主题包；顶栏媒体与歌词模块默认关闭，仅在启用后通过 `BingLan.Composition` 原生事件驱动桥监听本地 SMTC 播放状态（不读封面流），本地 `.lrc` 目录经路径穿越与重解析点校验且不进主题包，在线歌词独立开关默认关闭，仅在用户开启后经 HTTPS 请求 `https://lrclib.net` 且只在内存中保留当前单曲歌词。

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
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.1.0
```

完整打包选项（含轻量框架依赖便携包）、安装卸载行为与第三方依赖详见 [安装包说明](INSTALLER.md) 与 [NOTICE](../NOTICE.md)。
