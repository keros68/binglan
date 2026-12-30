# 开发说明

冰蓝桌面是基于 .NET 10 与 WPF（`net10.0-windows`）构建的 Windows 11 桌面伴侣，在一个应用宿主内统一桌面信息卡片、待办与周历、安全文件收纳盒、冰蓝总览卡、顶部信息条、冰蓝 Dock 和原生任务栏外观。面向普通用户的说明见 [使用说明](USER-GUIDE.md)。

## 仓库结构

| 路径 | 说明 |
| --- | --- |
| `src/BingLan.Core` | 核心状态模型、业务规则、主题导出/导入、持久化迁移与离线服务（无 WPF/Win32 依赖） |
| `src/BingLan.App` | WPF 界面、Win32/Shell/AppBar 适配、托盘面板、窗口协调、应用生命周期，以及内置原生辅件（`TrayContextNative`、`TaskbarGuard`、`ElevatedWindowHelper`） |
| `src/BingLan.Composition` | 自有轻量 C++/WinRT 组件，调用 Windows Composition 绘制 Dock、把手与浮层的实时毛玻璃和圆角裁剪，并提供无线电开关的原生接口 |
| `src/BingLan.Taskbar.Xaml` | Windows 11 原生任务栏背景适配 DLL（静态链接 `/MT`，采用跨 Build 运行时节点结构校验、已知坏版本小黑名单与六项持久化崩溃熔断保护 `taskbar-xaml-guard.json`，支持手动重试、禁用与异常恢复；对每个 Explorer 进程只加载一次，加载后常驻，宿主重启或模式切回时经命名共享内存重连） |
| `tests/BingLan.SmokeTests` | 核心模型、迁移、规则与离线服务的无窗口烟雾测试 |
| `tests/BingLan.DockTests` | Dock 窗口分组、AppBar 几何、智能隐藏与交互规则测试 |
| `tests/BingLan.UiSmokeTests` | 真实 WPF 窗口、命中测试、DPI、主题与交互回归测试 |
| `tests/BingLan.InformationTests` | 桌面信息卡片、更新器与设置中心测试 |
| `tests/BingLan.NoteTests` | 普通便签与排版交互测试 |
| `installer/` | Inno Setup 安装脚本与自包含安装包、小安装包、免安装包的打包脚本，详见 [安装包说明](INSTALLER.md) |
| `scripts/Start-Preview.ps1` | 在 `%LOCALAPPDATA%\BingLan-Preview` 生成独立预览构建并使用隔离配置运行 |

## 技术与架构边界

- **运行环境**：由 [global.json](../global.json) 固定 .NET 10 SDK，目标框架 `net10.0-windows`；不引入 WinForms，当前零第三方 NuGet 依赖，Windows Composition 等现代 WinRT 能力当前通过原生 C++/WinRT DLL 接入（后续演进规则见 `AGENTS.md` §3）。最低可安装版本为 Windows 10 2004（Build 19041），不再为 Windows 10 做专门适配；只修复数据丢失、任务栏或桌面无法恢复，以及 Windows 11 上也能复现的问题。Windows 10 用户完成首次引导后会看到一次 `Windows10NoticeWindow` 提示，关闭后由 `AppState.Windows10NoticeAcknowledged` 记录，未关闭就退出则下次启动再次显示。Windows 11 原生特性（Mica、Composition 毛玻璃、XAML 任务栏适配）在不支持的系统或高对比度模式下自动回退。
- **单宿主与共享服务**：桌面模块共用单一进程与托盘图标，天气、性能、窗口追踪与持久化由共享服务集中管理，避免每个窗口独立轮询；仅在启用「完全隐藏原生任务栏」时运行无界面的轻量原生 `BingLan.TaskbarGuard.exe` 守护进程用于在宿主异常退出后调用主程序恢复原生任务栏，以及在用户手动启用「允许 Dock 控制管理员窗口」并确认一次 UAC 后按需运行轻量原生 `BingLan.ElevatedWindowHelper.exe`（仅处理顶层窗口还原/聚焦/最小化白名单，无启动项、随主进程退出）。
- **持久化与迁移**：当前核心用户状态保存在 `%LOCALAPPDATA%\BingLanWidgets\widgets.json`，`SchemaVersion` 按顺序递增并提供向前迁移，且迁移不得为已有用户自动创建新桌面卡片；纯向后兼容的可选字段（如 `DesktopComponentState.SpectrumOpacity`、`FileBoxState.CompactTitle`、总览卡本机隐藏偏好 `LauncherPreferencesState.HideSystemToolsInOverview` 与 `HiddenAppKeys`、常驻总览卡的图标与名称设置 `LauncherPreferencesState.Resident`，缺省时沿用默认值；其中 `SpectrumOpacity` 同步导出为 `ThemeComponentTokens.SpectrumOpacity`，总览卡支持隐藏单个应用或系统工具并在面板或设置中心恢复，隐藏偏好仅存本机且不进主题包）无需递增版本号；运行缓存（如任务栏 XAML 熔断记录 `taskbar-xaml-guard.json`）独立存放且不进主题包；保存采用临时文件原子替换并保留 `.bak` 与自动备份；主题导出自动剥离称呼、城市、待办、文件路径与本机偏好，并在清单可选字段 ThemeManifest.Source 写入官方出处（导入时清洗并在预览中显示，旧主题包缺省为空）（后续新增独立大模块的分文件规则见 `AGENTS.md` §4）。
  - 普通退出、更新、卸载入口与恢复重启在关闭窗口或启动接替程序前同步保存各屏状态。普通退出失败可另存、取消或再次确认放弃修改。系统结束会话时不弹窗。手动备份独立写入并回读校验，主题导入前仍要求主文件保存成功。
  - 恢复请求仅使用数据目录内的 `widgets.restore.json`。确认后启动的接替进程通过专属环境变量取得该文件的 SHA-256，启动时取出并清除，校验一致后先归档原件再恢复。后续普通启动保留现状，设置页提供重试和归档。无配置格式变化。
  - 文件夹监听通过后台读取卷标识和目录文件 ID 核对来源。清扫、导入和提交改名结果前排除过期事件。目录身份变化或暂时不可读时，重建相应监听，本次运行保留受影响的映射供核对。移除后重新添加的映射按新目录跟随改名。
- **配置版本 85**　`LauncherPreferences.ShowHiddenAppsInSidebar` 默认开启，只控制「已隐藏」入口。`DesktopComponentState.ShowAlongsideTopBar` 默认关闭，按屏记录用户手动开启卡片的选择。旧配置缺少这两个字段时使用默认值，主题包不包含这两项。
- **配置版本 84**　`LauncherPreferences.Categories` 保存总览卡用途分类的名称、顺序、删除状态和自建分类的应用归属。内置分类沿用枚举标识和 `LauncherAppCategoryOverrides`。自建分类使用稳定的 GUID。升级保留原有手动归类、隐藏偏好和「我的分组」，分类设置仅存本机，不进主题包。
- **配置版本 83**　`WindowPlacement.DisplayLayouts` 按显示环境记录位置。`Source` 保存来源屏幕标识的哈希、工作区和 DPI，仅用于本机恢复。`IsAutomatic` 区分自动记录和用户调整。旧版位置按原排列逐条迁移到能识别的本地屏幕，同一条记录只迁移一次。远程桌面和无法识别的屏幕不参与迁移。主题包不含屏幕标识或布局历史。
- **配置版本 82**　`AutomaticGameModeEnabled` 缺省开启。运行中的免打扰状态不持久化。`DockWidgetRules.ClockDisplayMode` 将日期与时间解析为单一模式。`ShowTrayClockWidget` 仅从旧配置读取，加载时由 `DockWidgetRules.RetireTrayClock` 按字段值改为时间和日期；顶栏没有托盘入口时同时打开控制中心按钮。顶栏与 Dock 的月历共用 `CalendarPanel`。`DockPinRules.Normalize` 统一保存为互斥选项。上述偏好不参与主题导出。
- **计时卡片**　每条循环提醒用本地日期和周期天数推进进度，间隔多日按经过的天数计算。待打卡时间用于结算漏打卡，早晨的开始提示不计次数。手动开始为默认值，自动开始仍受夜间静默、暂停和「今天不再提醒」限制。使用记录只保存在本地。
- **模块边界**：可选桌面卡片与系统控制浮层的准入与媒体边界以 `AGENTS.md` §2 与 `docs/MVP-PRODUCT-DESIGN.md` §§6.2–6.4 为准；可选外设电量卡片（`PeripheralBatteryWidgetWindow`）、计时卡片（`FocusWidgetWindow`）、常驻总览卡（`ResidentLauncherWindow`，复用总览卡快照与图标缓存，只读启动应用）均默认关闭且以独立窗口/分部文件实现，不向 `InformationWidgetWindow` 追加新卡片代码；冰蓝不接入播放器的曲目信息、歌词或播放控制。系统音量和桌面音频频谱独立工作。
- **设置中心与首次引导**：设置中心采用四项一级导航（`桌面方案`、`桌面模块`、`外观主题`、`通用设置`）+「桌面模块」卡片网格 + 单层模块子页（带顶部返回面包屑）+ 水平分段标签结构，路由与兼容映射集中在 `BingLan.Core/Models/SettingsNavigationRules.cs`、`SettingsTabRules.cs`，界面与标签联动在 `SettingsWindow.ModulesHub.cs`、`SettingsWindow.Tabs.cs`；新安装（`OnboardingCompleted == false`）经 `OnboardingFlowRules` 与 `WidgetCoordinator.StartDesktopRuntime()` 先走完四步强制新人引导（默认「苹果式」，未完成前不提前铺开桌面表面，提前关闭需确认退出且不标记已完成），老用户升级不打断，可在「通用设置 → 常规 → 重新运行引导」重开（重开时只应用改动过的选项，保持默认走完不改现有桌面）；首次引导不提供主题导入，导入在引导完成后从「外观主题」或重开引导进行。
- **隐私与安全约束**：
  - 核心功能不需要管理员权限；
  - 开机启动由 `StartupRegistration` 读写。安装版首次引导沿用当前状态，免安装版仅在没有既有启动项或系统选择时默认勾选。读取失败时禁用开关并跳过写入，写入失败时仍可完成引导。设置页回读实际状态。注销时若无法确认开机启动已开启，冰蓝会恢复桌面图标。
  - 分组收纳盒的显示方式（`FileBoxState.GroupLayout`，组内同步）：空或 `Tabs` 为竖排标签，`Sections` 为分区；两个独立盒新合成时默认分区，并入已有分组沿用原方式。分区显示时当前分区仍由 `FileList` 承载全部操作，其余分区只读排在上下（`FileBoxWindow.Sections.cs`），双击打开、右键先切换再弹标准菜单、拖入调用 `AddMappingsToBoxAsync`；收起的分区（`IsSectionCollapsed`）不生成磁贴。
  - 文件夹收纳盒（`FileBoxState.SourceFolder`）只读显示一个文件夹的内容：磁贴来自文件夹列举，不写回 `Items`；跳过、排序与上限规则在 `FolderViewRules`；不参与整理、合并与“发送到文件收纳盒”；共享的 `FolderViewWatchService` 只监视当前显示的目录（非递归，统一 0.6 秒去抖），独立于自动刷新开关。盒内浏览位置仅保留在窗口中，返回止于 `SourceFolder`。目录切换后丢弃旧目录的异步结果，重解析点交给资源管理器打开。
  - Dock 控制中心（`DockControlCenterPanel*.cs`，磁贴布局规则在 `DockControlCenterRules`）借用 Dock 的 `NonActivatingPopupMenu`，系统控制复用顶栏的 `ITopBarEnvironment`，顶栏关闭时也可用。位置由本机偏好 `ControlCenterOnLeft` 决定。可选磁贴 `notification-center` 通过 `ShellSurfaceService` 打开 Windows 通知中心（Windows 11 用 Win+N，Windows 10 用 Win+A），不订阅通知。面板打开期间通过 `AudioEndpointVolumeInterop` 监听默认音频设备与音量变化，拖动时原位更新数字，写入结束后回读校准。WLAN 与蓝牙开关经 `BingLan.Composition` 的 `RadioBridge.cpp`（`Windows.Devices.Radios`，扁平 C ABI，每次调用在独立 MTA 线程上限时等待），外接屏亮度经 `MonitorBrightnessInterop`（dxva2 DDC/CI，拖动时只写最新值）；
  - 顶栏「模块编排」中的「冰蓝菜单」与其他模块共用拖放、隐藏、恢复和移动操作，独立开关与位置下拉框同步更新。预览与顶栏按 `TopBarRules.ArrangeOrder` 排列。菜单默认在左侧最前，位置按所选一侧的完整模块顺序计算，包含隐藏项。菜单开关和位置保存在本机的 `ShowAppMenuButton`、`AppMenuSide` 和 `AppMenuIndex` 中。位置不计居中的搜索条。可选字段 `AppMenuBeforeCenteredSearch` 记录搜索图标与菜单相邻时菜单是否在前。这些偏好不随主题导出。
  - Dock 固定桌面程序的「以管理员身份运行」复用总览卡的 `LauncherElevationRules` 和 `WindowCommandService.LaunchAsAdministratorAsync`，沿用固定项参数和工作目录。仅右键明确选择时向 Windows 请求本次提权。
  - Dock 仅为系统回收站固定项提供清空操作。后台 STA 调用 SHEmptyRecycleBinW，保留 Windows 确认和进度窗口。多个 Dock 共用一次进行中的请求。
  - 音频频谱的 SpectrumFollowsDock 是各屏幕独立的本机布局选项，默认关闭，不随主题导出。开启后使用同屏底部 Dock 的静止上沿，收起后使用安全工作区底边。位置变化复用桌面组件的临时避让，保留手动位置。
  - 总览卡「我的分组」通过 `DockShortcuts.CreatePin` 在后台读取用户选择的本机程序或快捷方式。分组复用 `LauncherGroupMember.FallbackPin` 保存启动信息。同一程序按路径、参数和工作目录区分入口，保留参数大小写。
  - Dock 按安装目录和启动参数把 WPS 的 `ksolaunch.exe` 与 `office6` 中对应的程序关联。主入口可匹配 `wps.exe` 或 `wpsoffice.exe`。窗口和后台状态共用匹配规则，结束进程按路径规则判断。Dock、总览卡、收纳盒和诊断页通过 `ShellLauncher.CreateSelectInExplorerRequest` 定位文件。
  - 配置版本 87 的本机设置 `Dock.InnerPaddingDip` 适用于所有屏幕，每侧 0～12 DIP，缺省为 5 DIP。`DockLayoutMetrics.Thickness` 按设定图标尺寸、按钮留白、边框和两侧内边距计算底板厚度，窗口布局与 AppBar 预留共用该值。
  - 配置版本 88 的本机设置 `Dock.FlushWithMaximizedWindows` 默认为关闭，各屏共用，按实际停靠位置和预留状态生效。开启时，`FloatingDockGeometry.OuterGapPixels` 将底部预留区内的留白全部放在 Dock 下方。AppBar 预留高度、智能隐藏和侧边停靠保持不变。
  - 共享 CPU 采样优先使用 PDH 的 `% Processor Time`，保留未经截断的原始百分比。计数器不可用或读数超出 0–100% 时，使用同期 `GetSystemTimes` 的非空闲时间比例。
  - 总览卡和 Dock 的应用选择器通过 `DockShortcuts` 读取开始菜单快捷方式，并行枚举 Windows `shell:AppsFolder` 中的包应用。两处按 AppUserModelID 去重，共享两分钟的名称和应用标识缓存。读取失败或列表为空时，15 秒后可在下次请求时重试。总览卡单独缓存快捷方式，每次打开时合入包应用。首次读取包应用最多额外等待 500 毫秒，刷新期间沿用上一轮可用结果。有 `calc.exe` 时计算器只列一次。
  - Dock 优先读取自定义图标和窗口标识对应的图标。窗口使用独立标识且 Windows 应用目录中没有对应图标时，使用同组窗口共同的进程注册标识补图。图标来源变化时更新多屏共享缓存，窗口分组、显示名称和启动目标保持不变。
  - Dock 和顶栏消息共用 `WindowCommandService.RevealOrLaunchAsync`。Windows 10 沿用原生入口。Windows 11 x64 的顶栏和 Dock 控制中心共用冰蓝托盘面板。主任务栏与外壳进程一致，且常显区或折叠区有同进程的传统工具栏、没有同进程 XAML 折叠区时，`ClassicTrayPanel` 在打开和刷新时读取两处工具栏，不做预热或自动展开。面板优先复用 Dock 中唯一匹配的运行图标，缺图时先显示名称首字，再按当前会话的本地运行程序和缓存名称在后台补图。同名冲突不猜测，刷新或关闭后丢弃旧结果。操作前复核资源管理器实例、工具栏、按钮编号、位置和名称，名称与图像不决定点击目标。读取失败或缺项时可手动打开 Windows 托盘。
  - Windows 11 的 XAML 托盘中，左键点击“蓝牙设备”时，冰蓝核对当前按钮、图标注册与资源管理器的蓝牙菜单窗口。归属明确时，菜单在图标旁打开。传统托盘、同名冲突或无法确认归属时，保留图标的默认左键动作。
  - 完全隐藏要求本机会话支持冰蓝托盘，且顶栏托盘或 Dock 控制中心至少有一个可用。按实际窗口判断，支持逐屏开启。关闭最后一个入口时，先恢复原生任务栏，再应用待关闭的窗口或按钮。
  - 完全隐藏生效后，若恢复守护异常退出，按进程实例与 RunId 核对会话，先恢复 Windows 任务栏。确认恢复成功后等待 2 秒，设置和托盘入口仍有效时重新应用完全隐藏。每次手动开启最多自动重启守护两次，启动成功不会重置次数。恢复未完成时保留记录并继续恢复。退出、关闭功能或切换请求时取消旧的重启。诊断记录退出码、运行时长与重试结果。
  - 完全隐藏时，遮罩、自动隐藏设置和各屏输入状态的准备期限为 3 秒，就绪后再给 Windows 最多 1.5 秒确认隐藏。菜单输入使用单独的 1.5 秒期限。连续未完成的切换合计以 4.5 秒为限，在下一次核对时判定超时并恢复。定时复查不会重置确认期限。
  - 收到自动唤醒或显示器变化通知后 30 秒内，若隐藏准备或确认超时，先恢复 Windows 任务栏，确认恢复后等待 2 秒，再按当前设置和托盘可用性重试。相邻通知间隔不足 30 秒时共用两次重试机会，与守护退出分别计数。若通知晚于超时，或上一轮重试已用尽，新一轮通知可重新触发恢复。普通设置广播不刷新期限，菜单输入超时不触发重试。
  - 完全隐藏期间，展开和收起传统原生托盘都先恢复任务栏输入。冰蓝只跟踪自己展开的面板，按资源管理器进程、启动时间、窗口和隐藏事件核对。切换应用或点击外部时收起，避开正在操作的菜单。
  - `ClassicTrayOverflow` 先在已确认进程的所有顶层窗口和仅接收消息的窗口查编号 0、1，再查同一安装目录下去重的注册编号。查找和复核都检查目标进程的所有窗口，点击前再核对图标位置、账号归属和资源管理器身份。用 `Shell_NotifyIconGetRect` 与传统工具栏的实时按钮位置交叉核对，按需展开折叠区再读取。仅调用唯一匹配的按钮，由 `TrayReader` 和 `WindowCommandService` 确认目标窗口已还原且本身或所属弹窗取得前台。消息窗口枚举中断时，从头再查一次。仍无法确认归属时，可切换已核实的可见窗口，隐藏账号保留手动选择入口。
  - 传统托盘图标可显示为按钮或菜单项。操作前通过 UI Automation 和 MSAA 核对目标，再向同一个 `ToolbarWindow32` 发送一组按下和松开消息。完全隐藏时先在保持隐藏的情况下临时启用任务栏输入。右键按当前按钮位置匹配唯一的实时注册窗口，匹配结果只用于跟踪菜单。缺少注册快照时，按需查询常用编号 0 和 1，超过 200 毫秒丢弃不完整结果。无法识别归属时观察新弹出的菜单，不重复发送点击。Windows 11 上，传统工具栏未匹配到已注册图标时，先核对任务栏常显区的实时按钮，再按需展开折叠区。匹配须唯一，调用前复核资源管理器、账号和图标位置。详细诊断中的 `Dock.Wake path=PinnedFallback` 记录匹配结果，不记录图标名称。
  - 传统托盘每完成一次图标注册查询即可延长等待，连续两秒没有进展时停止等待。首次查找、展开折叠区后重读、点击前复核各限八秒。同一阶段的重试共用该阶段的时限。用户在菜单中手动选择时重新复核。取消或超时后不使用未完成的结果。点击已发出但回执超时，只确认目标窗口是否出现，不重复点击。
  - 额外编号取自系统提供的 `HKCU\Control Panel\NotifyIconSettings`。没有这些记录时仍查 0、1，其他编号和仅用 GUID 注册的图标由用户在原生托盘选择。已核实的提醒进程有唯一默认图标时，额外编号只查该进程。查询超时不凭部分结果自动点击。
  - 传统和 XAML 托盘共用消息窗口枚举。遇到失效句柄时，在 250 毫秒内从头重读一次。无法完成时停止跨进程推断账号归属。传统托盘自动收起时，准备阶段最多尝试三次。回到面板或在面板内点击会取消待重试的外部点击。系统开关已触发时不自动重复操作，收到隐藏事件立即结束本次跟踪。
  - Windows 11 x64 使用 XAML 托盘时，顶栏和 Dock 控制中心共用 `TrayPanelWindow` 与 `TrayReader`。打开或刷新时合并两个区域的实时按钮。折叠区尚无可用按钮、读取出错、实时注册图标数多于按钮数或有注册图标未匹配时，前台面板按需调用 `TrayOverflowController.BootstrapAsync`，收起原生折叠区后重新读取。同名按钮与注册项按一对一核对数量，不改变点击目标。重读后按钮已齐、仅个别身份未确认时，不重复展开或提示加载失败。仅缺缩略图时不自动展开。自动补齐失败后，同一批图标可用「加载隐藏图标」重试。完全隐藏时，`TaskbarVisibilityMask` 仅对未分层且未穿透的 Windows 11 任务栏增加透明穿透。写入前在对应窗口上标记原本未设置的两个样式位。临时显示、正常退出及守护进程触发的恢复只撤销冰蓝添加的样式位。预设分层、穿透或不支持时沿用窗口隐藏。
  - Dock 小组件（`IceBlueDockWindow.Widgets.cs`、`IceBlueDockWindow.InfoWidgets.cs`，占格与文字规则在 `DockWidgetRules`）按格计入 Dock 长度；天气与日期共用整分钟计时，CPU 与网速监听共享性能采样（`WidgetCoordinator.UpdateSamplingMode` 在它们开启时运行采样）；
  - 卡片格子（尺寸、样式、每屏卡片大小）的规则在 `CardTileRules`，卡片右键菜单与设置中心共用 `SetTile` / `SetStyle`，格子视图在 `Windows/TileCards/`；
  - “晴雪”布局（`SnowLayoutRules`）除位置外还设置卡片开关、格子尺寸和样式，应用前的状态存入 `DesktopExperienceState.BeforeSnow`，换布局时恢复。顶栏显示同类信息时，晴雪的卡片仍显示。布局编号按数字保存，`DesktopLayoutPreset` 只在末尾追加；
  - “作者同款”（`AuthorLookRules`，数据在 `Assets/author-look.json`）只含卡片、Dock、顶栏和时钟的外观与位置，不含应用、文件、城市或显示器。应用前的外观存入可空字段 `AppState.BeforeAuthorLook`，撤销时写回；添加的收纳盒按编号移除。多屏独立桌面开启时不可应用；
  - 卡片壁纸与配色由 `WallpaperFrostService` 按显示器共享。磨砂模式在后台生成宽高各为原屏幕 1/4 的模糊图。只需自动字色时，宽高各取 1/16 并跳过模糊。壁纸、注册表 `Control Panel\Desktop` 或显示器变化会触发重算，显示桌面时检查动态壁纸。文件收纳盒、待办和普通便签按物理窗口与主要覆盖屏幕的交集取 9×9 个样点，拖动结束后更新字色。静态壁纸不可用时使用材质配色。系统高对比度和手动字色优先。单卡字色是否跟随全局沿用保存颜色与共享颜色相等的判断，运行时配色不写回设置或主题。
  - 文件收纳盒默认只记录路径，添加、排序和移除映射不修改磁盘原文件；重命名原文件是单独的菜单操作（规则在 `OriginalFileRenameRules`），改名后所有收纳盒的对应映射随之更新；Dock 固定的文件夹点击后以只读文件夹栈列出内容（`IceBlueDockWindow.FolderStack.cs`，规则在 `DockFolderStackRules`），后台读取、两级浏览、不修改原文件；
  - 「未归类」同盒拖放由 `FileBoxWindow.FolderMove` 区分中央悬停与边缘排序。`UnclaimedDesktopRules` 在悬停和确认后校验个人桌面的直接子项。`ShellFileOperation` 在确认后核对悬停时记录的目录标识，移动期间阻止目标目录改名。预检发现同名项时整批停止。移动在 STA 线程调用 `SHFileOperation` 并启用系统撤销，执行期间发生冲突时由系统另取文件名，冰蓝通过原文件句柄核对最终路径并提示新名称。桌面监听同步移动与撤销后的内容。
  - 文件收纳盒的“全部文档”勾选 `FileMappingService.DocumentTypes` 中的所有类型。各盒只保存选中的扩展名和自定义扩展名（`FileBoxState.CollectExtensions`）。自动整理和新文件自动入盒按盒子顺序匹配，已有映射保持原位。
  - 天气城市由用户手动搜索选择（离线城市库优先，见 [城市数据来源与许可](CITY-DATA.md)），不使用 IP 或设备定位；
  - 默认无遥测；待办、文件路径、应用列表、窗口标题，以及剪贴板内容、正在播放的媒体元数据等本机敏感用户内容默认不上传（涉及联网的可选功能须由用户主动启用并在启用前说明发送范围），其中窗口标题、剪贴板内容、正在播放的媒体元数据等运行期敏感内容默认不明文保存到本地；若未来涉及剪贴板功能，须遵守密码管理器的排除标记（如 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`）；
  - 桌面组件默认停留在桌面层，不无条件 `Topmost` 压盖其他程序；待办仅做临期行底淡染，计时卡片的提示音（`-6 dBFS` 内存音频，不写磁盘）与短时非抢焦置顶提醒均默认关闭，且在全屏应用、免打扰（游戏模式）及 Windows 专注助手/勿扰（经 `SHQueryUserNotificationState` 检查 `QUNS_BUSY` / `QUNS_RUNNING_D3D_FULL_SCREEN` / `QUNS_PRESENTATION_MODE` / `QUNS_QUIET_TIME`）期间自动抑制（详见 `AGENTS.md` §5 与 `HOST-04`）；
  - 任务栏与桌面图标适配支持禁用、正常退出与异常崩溃恢复：Windows 11 在任务栏恢复常显后仍可能保留注册表 `StuckRects3` 中的自动隐藏位，清除失败时留下待清理标记（`taskbar-autohide-cleanup.flag`，规则在 `TaskbarStoredAutoHideCleanup`），在之后启动或切换模式时补清，用户自己重新开启自动隐藏则不改动，且不阻止切换其他模式；Windows 11 透明和模糊共用 XAML 组件。透明仅调整背景控件的不透明度，模糊仅替换该控件内的背景填充，退出时恢复仍由冰蓝控制的属性。两种模式不设 Build/UBR 白名单，由跨 Build 运行时节点结构校验、已知坏版本小黑名单与六项持久化崩溃熔断保护兜底；发版前须完成 `AGENTS.md` §7 (f) 故障注入真机验收（运行缓存 `taskbar-xaml-guard.json`：注入前原子写入尝试记录、15 秒稳定窗口内 Explorer 退出即熔断、按 `Build + UBR + Explorer/任务栏模块版本 + 自有 DLL 哈希` 命中 1 次即保持系统默认直至键变化或设置页手动「重试」、单 Explorer PID 最多调用一次 `InitializeXamlDiagnosticsEx`；组件加载后在该 Explorer 进程内常驻并只订阅一次可视树变化，宿主重启或模式切走再切回时经命名共享内存 `Local\BingLan.Taskbar.Xaml.Resident.<explorerPid>` 握手重连而不再次加载，重连前同样写入尝试记录；Explorer 内已有无法重连的组件（如旧版本留下的映像）时保持系统默认直至 Explorer 重启）；自动隐藏关闭与异常恢复时同步清理 Windows 11 `StuckRects3` 持久化位，并持续检测用户在 Windows 设置中的手动接管；
  - 顶栏可选能力约束：电源模块默认关闭，重启/关机走两步确认与非强制 Win32 链路（共用 `SeShutdownPrivilege` 作用域），睡眠调用 `SetSuspendState` 并在不支持时提供原生电源对话框回退；“显示桌面图标时隐藏顶栏”通过 Explorer 的 WinEvent 和冰蓝的图标切换操作触发，按实际图标状态决定是否收起顶栏。启用完全隐藏时，先恢复 Windows 任务栏及原有触边行为，再收起顶栏。图标隐藏后先打开顶栏，再按当前设置启用完全隐藏；外设电量使用 Windows 原生 CfgMgr32（`WindowsPeripheralBatteryReader`），与外设电量卡片共用 60 秒刷新和 `WM_DEVICECHANGE` 防抖。蓝牙设备按物理容器查询 `System.Devices.Connected`，每轮每个容器只查一次。明确断开的设备不显示，明确在线的设备不按电量时间过期。状态未知时，最近五分钟的电量记录须有蓝牙 LE 主节点或 HID 节点佐证，音频设备还可匹配同名音频端点。仅有配对或 GATT 服务节点不能证明在线。配置版本 89 的本机设置 `TopBar.OctansBatteryPath` 默认空，选定文件后每次刷新最多读取末尾 64 KiB，按本次开机的采样时间过滤 Octans v3 的 2.4G 读数。仅在名称和类型一对一匹配时合并，优先使用确认在线的 Windows 有效电量。推断在线或读数失效时采用新鲜的接收器读数。路径不进入主题，旧版第三方程序字段保持未启用。
  - 配置版本 90 保留顶栏菜单编号 14。读取旧配置、同款撤销快照和主题时，忽略播放模块的编号 13 和旧名称，保留其他模块的次序。菜单索引按原位置之前的有效模块数调整。
  - 完全隐藏空闲巡检：`TaskbarFullHideController` 通过代次号维护 AppBar 标志校验缓存，过渡期保持 500 毫秒核对、稳定隐藏后降频至 5 秒（保留 30 秒兜底复核并在 Shell/显示器变化及新建副任务栏 `EVENT_OBJECT_SHOW` 时立即重验），`TaskbarFullHideWindows` 优先按 `FindWindowExW` 结合资源管理器进程校验发现主/副任务栏。
  - 缩略图与旋转位图生成：`ShellIconProvider.LoadRasterImageFile` 解码前预读宽高与 EXIF 方向（隔离损坏元数据并在色彩配置异常时自动忽略 ICC 重试），裁方缩略图按原始短边对齐目标像素并受 16MP 解码像素预算约束，非裁方旋转图生成独立的冻结位图。
  - 被动任务栏焦点守卫：`TaskbarMinimizeFocusGuard` 在 600 毫秒窗口内忽略远离任务栏的指针微动、延后未松开的快捷键复核，并覆盖空桌面最后一个应用关闭或隐藏到托盘后被动落入任务栏的焦点归还（保留光标静止下的新键盘输入取消与 `Win+T` / `Win+B` 导航）。
  - 启动工作目录与环境变量同步：`ShellLauncher` 在后台线程为无附加参数的本机盘符程序/脚本补齐所在目录（排除快捷方式、普通文档与 UNC 网络路径），并在启动前限时等待在途 `EnvironmentSyncService` 刷新；普通启动仅记录 `userenv.dll!CreateEnvironmentBlock` 基线快照、收到 `WM_SETTINGCHANGE("Environment")` 时按前后系统快照差量更新与删除（保留父终端临时变量），仅在应用内更新重拉起（`--update-ready-event=`）时执行一次全量对齐清理旧残留。
  - 原生二进制构建：5 个原生 C++ 二进制统一附带跟随 `$(Version)` 的 `VERSIONINFO`、`/Brepro` 确定性编译及 `/GUARD:CF /CETCOMPAT`。

### 代码组织

- **窗口与协调器**　`WidgetCoordinator`、`SettingsWindow`、`TopBarWindow`、`IceBlueDockWindow`、`FileBoxWindow`、`TodoWidgetWindow`、`WidgetWindowBase` 按主题分成多个 `partial` 文件，命名为 `类名.主题.cs`。主文件保留字段、构造函数和公共入口。带初始值的实例字段和静态字段放在主文件，因为跨 `partial` 文件的初始化顺序没有保证。新功能写入对应主题文件，没有合适主题时新建。
- **AppBar**　`AppBarController` 管理 Dock 和顶栏的注册、Shell 通知与重试。收到 `TaskbarCreated` 后，先排队释放本窗口的旧预留，待 Explorer 响应后再按当前设置注册。`DockAppBarController` 和 `TopBarAppBarController` 分别处理摆放位置和预留失败后的行为。
- **Win32 声明**　窗口、钩子等通用函数放在 `NativeMethods`，AppBar、图标和显示器相关函数放在 `DockNativeMethods`。只有参数结构或 `SetLastError` 不同时才另行声明。
- **显示器与坐标**　当前工作区用 `MonitorCatalog.GetLiveWorkingArea`，判断坐标是否在矩形内用 `PixelRect.ContainsPoint`（右、下边界不含）。
- **测试锁定的成员**　UI 测试通过反射按名称访问部分私有成员，编译器不会检查。改名或移到其他类之前先在 `tests/` 中搜索该名称。

### 显示变化与布局恢复

`FullScreenWatcher` 汇总前台全屏和各屏仍可见的全屏画面。`FullScreenAvoidanceRules.ResolveGameMode` 区分关闭、自动开启、手动开启和本次暂停。自动开启时复用各屏的全屏避让，保持工作区预留和原生任务栏状态。手动模式才全局收起桌面工具栏。关闭自动免打扰不影响同屏避让、前台快捷键保护和分辨率切换时的布局保护。

`DisplayProfile` 按物理显示器组合、主屏、共用或独立桌面、本地或远程会话区分布局。屏幕身份缺失或重复时单独记录。像素排列和 DPI 一致时恢复原坐标，变化时按来源工作区和缩放换算。首次使用新屏时，优先参考同一桌面模式下最近使用的本地布局。独立桌面在各自工作区内避让已归位的卡片。隐藏卡片改尺寸时保留原位置，使用所属屏幕的 DPI。

`DisplayLayoutRules.Capture` 更新使用顺序，保留用户摆好的坐标。隐藏期间仍保存卡片内容，跳过窗口坐标。隐藏时修改外观，窗口重新显示后先应用新设置，再保存状态。独立桌面在切屏、刷新信息卡或应用组件设置后，按各屏工作区避让，再记录位置。苹果式桌面按同屏顶栏模块隐藏重复的信息卡。设置开关反映去重后的状态，手动开启卡片后优先采用该屏的选择。验收时先应用「作者同款」，开启每屏独立桌面，在副屏显示顶栏时开关「时间日期」，复查主屏、重启和混合缩放下的卡片位置。

卡片因顶栏、Dock 或任务栏临时移位时，调整尺寸会保留避让前的角点。切屏期间提交尺寸修改时，按显示器身份查找目标屏，用该屏的已存位置和缩放计算新尺寸。首次进入目标环境时按来源工作区换算位置。

升级后在低分辨率下自动保存，仍可在切回高分辨率时恢复旧位置。手动拖动、缩放、设置尺寸、应用预设、重置和导入主题后，当前环境以这次调整为准，其他环境的记录保留。最近 12 条的限制只用于旧版按排列保存的记录。

显示变化或会话断开时，`WindowScreenRecovery` 暂停自动写入坐标，等待连续两次读取的环境一致，并在窗口恢复后复核。设备变化时复查显示器身份，以识别同分辨率换屏。暂时读不到显示器时，先有限重试，再等待新的显示通知或位置保存请求。游戏全屏时，分辨率变化引起的重排延后到退出全屏，实际插拔屏幕仍按连接状态处理。Windows 远程桌面使用主桌面的卡片，暂时收起各副屏窗口，保留本地屏幕归属。

实机验收时，在同一进程内用笔记本屏（2560×1600，150%）与外接屏（3840×2160，175%）分别单独显示，设置不同的卡片位置与大小。再切换双屏扩展、主屏、仅外接屏、仅笔记本屏，逐次核对工作区、卡片和最大化窗口边界。换用分辨率和缩放相同的另一台显示器，分别移动卡片并往返核对。连接 Windows 远程桌面，调整窗口大小、移动卡片并修改便签，返回本地后确认位置恢复且便签内容保留。对比独占全屏降至 1920×1080 再退出、游戏全屏时切到另一屏、重启冰蓝及 Explorer 后的位置。分别检查共用和每屏独立桌面。

隐藏组件后接入外屏并将其设为主屏，再显示组件，核对原屏位置和尺寸。降低分辨率并刷新天气、性能卡的可见性，确认有空间时两张卡片能错开。让顶栏推开卡片，在设置中只改宽度，收起顶栏后核对原角点和新宽度。

### 每屏 Dock 的窗口范围

`ScreenSurfacePreferences.DockOnlyThisScreen` 只保存在本机，默认关闭。任一启用的 Dock 需要筛选时，`DockRuntime` 在共享窗口快照中记录 `MonitorFromWindow` 返回的显示器句柄。各屏在窗口分组前筛选，点击重试沿用同一范围。图标缓存和卸载检查仍使用全局列表。

双屏验收时，在不同缩放的两屏各打开同一应用的一个窗口，分别检查预览、激活、最小化、拖动换屏和关闭窗口。再检查切换主屏、断开重连、全屏退出和 Explorer 重启后的归属。关闭筛选或恢复此屏默认设置后，确认全局窗口列表恢复。

### Dock 拖动固定

从运行区拖动图标时，只有固定区的图标接受放置。拖动提示和松手处理共用 `CanPlacePinDrag`。在原图标、其他运行项、分隔线或空白处松开，固定列表和顺序保持不变。外部文件和快捷方式仍按文件拖放规则处理。

### 窗口切换与诊断

最近窗口复用 Dock 的窗口快照、预览窗口与激活命令。开启时只在内存中按窗口句柄和进程号保留当前 Dock 的激活顺序，最多展示六个窗口。关闭面板时注销 DWM 缩略图。开关由本机 `DockState.ShowRecentWindowsButton` 保存。

应用内更新通过本地命名事件分别报告启动确认和首次保存失败，失败恢复见[安装包说明](INSTALLER.md)。诊断摘要包含固定应用运行时的位置设置、各屏 Dock 的位置和实际预留范围。开启详细录制后，`Dock.Frames` 记录放大、收起和展开的渲染回调间隔，`Dock.Input` 记录刚展开或全屏下拦截的误触，`Taskbar.Mask` 记录完全隐藏期间的任务栏保护结果。`Taskbar.Minimize` 记录窗口最小化后的焦点判断与恢复请求，`Taskbar.FullHide` 记录任务栏显示状态切换时的前台类型与菜单状态。

### 天气图标

`WeatherService` 在同一次 Open-Meteo 请求中读取实况和逐小时的 `is_day`。当前小时以实况为准，其余时段按各自的标记显示。`WeatherIconRules` 在缺少标记或显示整日预报时使用日间图标。天气卡片、Dock 和外观预览共用 `WeatherGlyph`，系统高对比度下使用单色轮廓。

### 时钟刷新

顶栏待办清单读取第一张待办卡。满宽顶栏和胶囊共用「新增待办」按钮，确认后写入今日列表。已有卡片窗口通过 `TodoWidgetWindow.AddDatedItem` 同步列表和周历。没有窗口时直接更新待办数据，保持桌面卡片的显示设置。

桌面时钟和顶栏共用 `InformationWidgetState.ShowSeconds`，Dock 单独使用 `DockState.ShowClockSeconds`。两项均为本机可选字段，缺省关闭。各窗口复用已有计时器，按系统时间对齐到下一秒或下一分钟。格子在同一分钟内只更新时间文字和秒针，保留月历与待办标记。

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
- `.github/workflows/mirror-r2.yml`：GitHub 正式发布（`published` / `edited`）或手动触发时，校验 `SHA256SUMS.txt` 后同步安装包、小安装包、免安装版与 `latest.json`（其中只列完整安装包） 到 Cloudflare R2（`dl.binglan.win`），供客户端优先直连更新并在异常时回退 GitHub。

### 快捷方式与总览卡分类

文件收纳盒和总览卡通过 `ShellLauncher` 请求系统打开文件。只有默认操作返回 `ERROR_NO_ASSOCIATION`（1155）且原路径指向存在的 `.lnk` 时，才在后台 STA 线程通过 `ShellExecuteExW` 和 `SEE_MASK_INVOKEIDLIST` 请求原快捷方式的默认操作一次。显式动词、外加参数、指定凭据和错误对话框不适用。取消、拒绝访问和路径失效均不重试。兼容重试时，同一路径一次只允许一个请求，所有路径最多同时执行两个，超限立即提示，不排队。正常启动仍允许主动多开。`ShellLaunch` 记录兼容操作的结果和错误码。

总览卡「已固定」页与独立星标共用 `LauncherPreferencesState.FavoriteKeys`，按保存顺序展示可见应用。固定页隐藏常用星标，高度随图标行数变化，最多与普通总览卡等高。搜索和其他页面使用原高度。合并入口以首个匹配键定位，移动时一并移动别名，未匹配或已隐藏的记录保留。独立收藏满 64 个键后提示用户先移除收藏。固定页拖放仅在当前面板内排序，其他页面保留文件拖出。默认页和上次停留页枚举在末尾追加 `Pinned`，原有取值不变。

总览卡「应用」页支持 Ctrl 逐个选择和 Shift 连选，批量归类、恢复自动分类、隐藏或恢复显示均只保存一次。隐藏数超过上限时整批不变。关闭「已隐藏」侧栏入口时，正在浏览的隐藏页回到全部应用，隐藏记录保留。

「应用」页的「用途分类」旁提供「管理」入口，右键分类也可改名、移动和删除。普通总览卡和常驻总览卡共用 `LauncherCategoryLayout`，可右键应用更改类别。删除内置分类时保留原归类，显示时归入「其他应用」。删除自建分类后，用途分类没有其他手动指定记录的成员归入「其他应用」。合并快捷方式时，任一入口的手动归类优先于删除分类产生的归属，恢复自动分类会清除所有入口的归类记录。恢复默认分类保留自建分类、手动归类和隐藏偏好。已隐藏应用按实际归属显示，不计入可见分类的数量。仅改分类时复用常驻卡最近一次应用扫描，右键或键盘打开菜单时才生成当前应用的菜单项。重新升级时，保留旧版通过扩展字段写回的分类数据。同一应用存在两种手动归类时，优先采用旧版能直接编辑的内置类别。

### 顶栏配色与窗口避让

满宽顶栏的文字与图标共用 `TopBarState.InkMode`。配置版本 86 缺省为自动，主题包通过可选的 `TopBarInkMode` 保存选择。自动模式下，低不透明度顶栏按合成背景的相对亮度选色，达到 0.48 用深色，否则用白色。首次采样立即生效，之后连续两次采样指向另一种字色才切换。预留顶栏被窗口遮挡时暂停取色，露出后立即重新采样。固定字色时停止取色，弹出面板按自己的背景配色。

预留顶栏只对同屏新开的普通窗口做一次避让。验收时将顶栏固定在左侧竖屏，从主屏打开默认最大化的文档，检查窗口边框跨过两屏交界时主屏仍然贴顶。再在副屏打开贴顶的普通窗口，检查它是否避让顶栏。

窗口上方出现空隙时，对比刚打开和重新最大化后的截图及工作区。详细录制中的 `TopBar.Layout` 会记录前台窗口和顶栏是否同屏（`sameScreen`）、窗口所在屏幕和工作区的上边界、窗口上边界、最大化状态、顶栏下边界和预留状态。`action=nudge` 表示已请求移动新开的普通窗口。

顶栏选择「始终显示」时，在同一屏幕依次切换资源管理器、微信和浏览器，分别测试最大化和普通窗口。对照 `TopBar.Layout` 中的 `explorerFolder`、`reserved`、`visible`、`topmost` 和 `reason`，区分预留失效、窗口重叠、全屏避让和层级变化。

每个满宽信息条在唤醒、解锁、显示器或 DPI 变化以及临时回退智能隐藏后，借用前台检查计时器核对工作区。依次等待 1.5、3、6 秒，确认预留后停止。恢复时重新识别显示器及被占用的屏幕边缘。手动选择智能隐藏会取消检查。

主屏底部 Dock 成功预留工作区后，显示器或 DPI 改变、唤醒、解锁及预留丢失都可触发副屏检查。两次采样间隔 1.5 秒，显示器布局、窗口身份、最大化状态及边界须保持不变。仅处理高度与主屏 Dock 内边缘按两屏缩放比换算后吻合的过矮窗口。左右边界对齐时仅修正高度。两边同时偏移，且偏移量符合副屏横坐标重复缩放时，按副屏工作区恢复位置与高度。

双屏回归时，主屏用 100% 缩放、副屏用 125% 缩放，底部 Dock 预留空间并完全隐藏系统任务栏。浏览器最大化后休眠再唤醒，检查顶栏恢复、主屏工作区上边界与最大化窗口可见顶边对齐，副屏工作区不变。切换为智能隐藏再重复，确认顶边没有新增预留。

在 125% 缩放下，从全屏游戏切回最大化的资源管理器，再打开文件夹右键菜单。窗口贴合当前工作区、上沿仅伸入系统边框宽度时，常显顶栏应保持可见（`reason=explorer-frame`）。切回全屏游戏或将普通窗口拖入顶栏时，顶栏应退让。

### 显示桌面与壁纸排查

应用在后台恢复或调整窗口顺序时，冰蓝检查桌面组件与应用窗口的相对位置。若有组件遮挡应用，只将常驻组件放回应用下方，保持当前焦点和主动浮起的组件。检查由系统窗口事件触发，不新增定时轮询。

验收时让时钟与浏览器窗口重叠，依次测试最小化后恢复、后台打开窗口、最大化还原和退出全屏。每次切换后先等待，不点击窗口，检查时钟是否遮挡标签栏或地址栏。另行检查临时浮起的收纳盒能否保持在前台。

内部复现时，启用「本次运行录制详细诊断日志（重启自动关闭）」。`Desktop.Toggle` 记录 Dock 按钮或控制中心发起的显示桌面请求、系统调用耗时和回退结果。`Desktop.State` 记录桌面窗口类型、遮挡数量、层级和恢复动作。前台应用使枚举跳过或枚举未到达桌面时，遮挡和层级计数标为 `unknown`。每次重新开启详细日志后，首次桌面状态评估都会记录。详细录制时，Desktop.Layer 在组件回落后及下一次稳定检查时记录实际高于桌面的窗口数量。系统调用返回仅表示命令已返回，壁纸是否可见须单独观察。日志不记录窗口标题、壁纸路径或屏幕内容。

在 Windows 11 上记录系统内部版本、显示器数量和缩放比例。覆盖单屏 100% 与 125%、双屏混合缩放，对照 Dock、控制中心和系统 Win+D，分别在桌面图标显示与隐藏、全屏退出、Explorer 重启后重复切换。分别检查 Windows 静态壁纸、第三方壁纸程序运行中和程序退出后保留原图的情况。背景变黑时，记录收纳盒和 Dock 是否仍可操作，以及再次显示桌面后壁纸是否恢复。

### 启动与总览卡性能

Release 发布到 `win-x64` 时使用 .NET 的 [ReadyToRun](https://learn.microsoft.com/dotnet/core/deploying/ready-to-run) 预编译。预览脚本使用同一目标和本机桌面运行库。测量启动时，应分别对照自包含版和依赖本机运行库的版本，记录运行库版本及压缩包大小。

取得单实例锁后，后台线程加载配置，界面线程同时创建接收热键消息的窗口。配置就绪后才注册热键。创建窗口失败时须等待读取和可能的恢复操作结束，配置加载失败时释放已建窗口。

总览卡并行读取开始菜单和本地入口。首次打开早于空闲预热时，进程可用的逻辑处理器多于两个才提前开始扫描，与面板创建并行。其他情况仍在读取列表时开始扫描。两条路径复用同一份扫描任务。同一份目录中的重复快捷方式只解析一次，合并时保留各来源的名称、启动参数与顺序。直接打开分组页时，先显示路径存在且启动标识匹配的本地成员。切换标签、输入新查询、输入法组合和关闭窗口时，检查迟到的结果不会覆盖当前界面。

隔离预览的 `%TEMP%\BingLanWidgets-InteractiveQa\startup.log` 中，`Desktop.FirstContentRendered` 记录从进程创建到首个桌面窗口触发 WPF 内容呈现事件的时间。`Launcher.Open` 按请求标识记录命令送达、内容呈现、输入焦点、首项可命中和完整列表生成。各项独立计时，缺少记录时不能推断耗时。计时不包含物理按键到命令送达的延迟。

在 PowerShell 7 中启动独立预览并采样 30 分钟。采样器会核对进程路径，原进程退出即停止。

```powershell
$preview = .\scripts\Start-Preview.ps1 | Where-Object { $_ -is [System.Diagnostics.Process] }
.\scripts\Measure-Process.ps1 -AttachProcessId $preview.Id -ExpectedExecutable $preview.Path -DurationSeconds 1800
```

分别测基础桌面、仅 Dock、顶栏与 Dock 同开，长测设为 28800 秒。样本和汇总保存在 `%TEMP%\BingLan-Verify` 下。确认 `Completed` 为真后，比较整机占比 CPU、总工作集、私有工作集、私有提交、句柄与进程 I/O。工作集预算按总工作集判断。

版本对照按[常驻内存测量方案](MEMORY-PLAN.md)固定场景和操作时间，用 [Compare-Memory.ps1](../scripts/Compare-Memory.ps1) 计算各轮中位数、同版波动和配对差值。

### 窗口交互实机检查

- 将「已固定」设为默认页，核对多行图标跨行拖放、边缘滚动、Esc 取消和重新打开后的顺序。确认搜索可找到未固定应用，清空搜索回到「已固定」。
- 将总览卡从主屏拖到不同缩放的副屏，操作搜索、切换分类、双击空白区居中，确认仍在当前屏幕。断开副屏后重新打开，核对窗口可见。
- 自动隐藏模式下分别测试系统原先已开启自动隐藏和由冰蓝开启两种情况。休眠恢复后只恢复由冰蓝开启的自动隐藏。核验结束后在 Windows 设置里手动关闭，确认冰蓝尊重用户选择。
- Windows 11 23H2（22631.4169）主屏 3440×1440 100%、副屏竖向 1080×1920 125%，Dock 底部预留工作区。开启完全隐藏后休眠，唤醒时让主屏晚于副屏就绪。核对两屏任务栏重新隐藏、最大化窗口边界及退出后的任务栏恢复。若出现隐藏超时，核对 `Taskbar.FullHide` 的 `display recovery queued` 和 `restart active`，等待期间关闭完全隐藏应取消重启。再覆盖全屏往返、热插拔和 Explorer 重启。

记录 Windows 内部版本、各屏分辨率和缩放、Dock 模式与任务栏模式。测试异常时保留同一时段的详细诊断日志。手动运行 `ui-smoke.yml` 时，顶栏避让和全屏快捷键分别报告结果。两项都需要可交互的桌面。

- 将底部 Dock 设为始终显示，底部留白设为 12 DIP。打开「贴合最大化窗口」后，核对 Dock 上沿与最大化窗口下沿相接，窗口高度不变。关闭后上方恢复 6 DIP 间距。双屏混合缩放、退出全屏及 Explorer 重启后复查，侧边停靠和智能隐藏时切换开关应保持原位。

- 在底部、左侧、右侧停靠时分别把 Dock 内边距设为 0、5、12 DIP，检查运行标记、按钮点击、悬停放大和最大化窗口边界。双屏混合缩放、退出全屏、Explorer 重启后复查预留与智能隐藏。用同一安装目录的 `ksolaunch.exe` 启动 WPS，核对固定区与运行区合计仅一个主入口，表格和演示仍可独立固定。

- Windows 11 x64 关闭顶栏，只在一块屏幕开启 Dock 控制中心。开启完全隐藏，确认托盘可用。添加「通知中心」后验证点击打开、移开焦点收起、任务栏恢复隐藏，普通通知横幅不唤出任务栏。依次关闭控制中心、关闭最后一个 Dock、拔掉该屏，确认任务栏恢复。重新开启入口后验证完全隐藏恢复。覆盖混合缩放、全屏免打扰、Explorer 重启和正常退出。Windows 10 核对「通知中心」打开操作中心。
- Windows 11 23H2 单屏 200% 下，先隐藏顶栏托盘，再从设置中心或首次引导选择苹果式。核对托盘和完全隐藏同时启用，其他模块开关不变。手动关闭托盘后重启，确认设置保留，按提示恢复托盘后核对完全隐藏状态。分别测试键盘 Win 键和 Dock 开始按钮。
- Windows 11 上从完全隐藏的苹果式分别切到冰蓝混合和 Windows 原生，检查任务栏可见性、点击、托盘和原有自动隐藏状态。启用「显示桌面图标时隐藏顶栏」，通过桌面右键菜单、双击和设置切换图标，检查顶栏与任务栏的恢复顺序。覆盖快速反向切换、Explorer 重启和恢复失败重试，确认恢复期间保留顶栏入口。
- 在单屏及不同缩放的双屏上切换最大化、还原和最小化。核对工作区与底部预留条，切换智能隐藏后预留释放。分别检查原生任务栏自动隐藏和完全隐藏，确认最小化不会意外唤出。Explorer 重启及退出后核对恢复情况。
- Windows 11 23H2 双屏，主屏 3440×1440、100%，竖屏 1080×1920、125%。开启底部 Dock 预留和任务栏完全隐藏。分别关闭再打开主屏、休眠后唤醒及锁屏后解锁，保持冰蓝进程不变。确认 Dock 回到主屏底部，原窗口与新窗口最大化后都贴合工作区。在副屏同时保留最大化的微信和资源管理器、贴靠窗口及普通窗口。显示器恢复后等待 5 秒，检查半高及半高同时向右偏移 860 像素两种情况。确认前两者铺满副屏工作区，贴靠窗口、普通窗口及前台焦点不变。恢复期间手动还原微信或再次切屏，确认旧的恢复请求失效。再将 QQ 分别留在常显区和折叠区，从 Dock 唤回，检查目标账号、窗口焦点和任务栏收起情况。
- 在 Windows 10 和 11 上分别切换桌面与 Dock 的「显示秒」。检查 12/24 小时制、数字与指针表盘、顶栏月历和横竖 Dock。双屏混合缩放、全屏返回及 Explorer 重启后，确认时间与系统同步、数字完整，关闭开关后恢复原格式。
- 在独占全屏和无边框游戏中沿屏幕底边连续点击，切出再切回，确认没有打开 Dock 应用。打开最近窗口后切入游戏，检查面板收起。对比开关前后空闲 CPU、工作集、GPU 和动画回调间隔。
- 原生任务栏放在顶部时，记录游戏名、全屏模式和任务栏隐藏方式。保持系统自动隐藏设置一致，对比冰蓝运行和正常退出后从顶边下拉的结果。详细录制中的 `Taskbar.Edge` 记录全屏状态变化时的全屏屏幕数、完全隐藏状态和底边防误触条数量。
- 浏览器最大化时从顶边中间唤出顶栏，停留一秒，再快速移向关闭按钮。首次点击应送达浏览器。沿顶边移回后检查日历和音量。顶边空闲的测试机可运行 `dotnet run --project tests/BingLan.UiSmokeTests -c Release -- --topbar-reserved-flyout-tests`，测试使用真实窗口和鼠标，同时核对跨进程最大化窗口的位置与高度恢复，以及移动后旧请求失效。
- 运行 `dotnet run --project tests/BingLan.UiSmokeTests -c Release -- --fullscreen-hotkey-tests`，验证普通无边框窗口铺满工作区与真正全屏两种状态的区别，并检查快捷键不会抢走全屏焦点。仅铺满工作区时另行识别《英雄联盟》对局进程，以及 `HKCU\System\GameConfigStore` 中 Windows 记录的游戏（按完整路径匹配，后台读取，不上传也不保存）。不按商店安装目录判断，其中也有普通软件。
- 分别测试微信与 QQ 音乐同时驻留、微信多账号、YY 最小化和关闭到托盘。核对目标窗口、歌词状态和进程数量。对旧版配置检查文件收纳盒新建入口及原文件路径。
- Windows 10 原生任务栏自动隐藏时，分别测试收到微信消息后不操作、点击 Dock 上有未读提醒的微信。记录首次弹出时间、读完后是否收回，退出冰蓝后保持系统自动隐藏再对照。详细日志中核对 `Dock.Attention` 的提醒和点击顺序、`Tray` 是否展开原生折叠区。点击提醒后切换失败时，`Dock.Focus` 不应出现 `action=flash-taskbar`。覆盖单屏 100%、双屏混合缩放、全屏退出及 Explorer 重启。
- Windows 10 微信有未读时，对比 Dock 和系统托盘能否打开同一账号。分别测试单账号、双开且只有折叠区账号收到消息、两个账号同时收到消息。确认唤回目标正确且未启动新实例。折叠区展开后仍缺少目标图标时，`Dock.Wake` 的 `path=ClassicRetry` 记录一次延迟重读。
- 传统托盘覆盖 Windows 10 和 Windows 11 21H2（22000.2538）。主屏横向、副屏位于左侧且竖向，均为 100% 缩放，再用混合缩放复测。Windows 11 x64 分别从顶栏和 Dock 控制中心打开并刷新托盘，确认冰蓝面板合并显示常显区和折叠区项目，原生托盘不会自行展开。检查带账号和版本号的名称、同名冲突、仅在后台运行的应用和缺图时的首字。确认补图前后按钮顺序与焦点不变，验证单击时指针保持原位、右键仅弹出当前应用的菜单、键盘操作及手动打开 Windows 托盘。Windows 10 检查原生入口。验证微信与 QQ 普通最小化、收进托盘、多账号选择和原生入口回退。任务栏完全隐藏时分别立即和等待 10 秒后再次点击入口、点击桌面、切换应用，检查面板收起和任务栏恢复。核对右键菜单、用户自行重新展开的面板、前台全屏应用不受干扰。重启资源管理器后复测。详细录制中的 `Tray`、`Dock.Wake` 和 `Dock.Focus` 分别记录托盘入口、图标唤回和窗口还原结果。
- Windows 11 x64 使用 XAML 托盘时，分别在原生任务栏可见和完全隐藏时重启资源管理器。首次从顶栏、Dock 或控制中心打开托盘，核对常显和折叠图标是否齐全、无重复，补齐后面板仍可操作。再次打开和刷新时检查原生折叠区不会反复弹出。切换到其他应用时检查焦点未被抢回。
- Windows 10 和 11 上分别测试微信、QQ、TIM、飞书、企业微信、钉钉的常显及折叠图标。单击 Dock 优先恢复已有窗口，窗口关闭到托盘后按图标唤回，找不到对应图标或唤回失败时打开托盘面板。检查后台进程未重复启动。对支持多开的应用，分别在固定和未固定时将所有窗口收进托盘，右键选择「启动新实例」，确认可以再打开一个实例。切换缩放、重启资源管理器后重复测试。
- 对支持多开的聊天软件，分别将两个账号置于前台后关闭到托盘，交换顺序复测。交替使用两款软件，检查最近账号分别记录。普通点击只恢复最近使用的账号，有消息提醒时只恢复对应账号。检查前台窗口和原有进程，确认没有新登录窗口。两个窗口都隐藏时启动冰蓝，检查无使用记录时可点选账号。覆盖顶栏关闭、Dock 智能隐藏、一个图标常显另一个折叠、两个图标都折叠和账号退出后重新登录。

## 打包与发布

应用内更新以当前可执行文件同目录的卸载程序识别安装版。镜像安装包达到 8 MiB 时最多分成 8 段、两路并发下载。相同下载任务中可在短暂中断后续传，切换至 GitHub 时继续校验字节范围。下载界面显示平均速度并允许取消。免安装版也可检查更新，从发布页下载 ZIP 后手动覆盖原目录。两种版本使用同一默认个人数据目录。

```powershell
pwsh -NoProfile -File .\installer\build.ps1 -Version 1.7.5
```

完整打包选项（含小安装包与轻量框架依赖便携包）、安装卸载行为与第三方依赖详见 [安装包说明](INSTALLER.md) 与 [NOTICE](../NOTICE.md)。
