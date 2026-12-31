using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Themes;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;

internal static class Program
{
    private const int WmNcHitTest = 0x0084;
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x00080000L;
    private const long WsExTopmost = 0x00000008L;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmWindowCornerDoNotRound = 1;
    private const int HtTransparent = -1;
    private const int HtClient = 1;
    private const int WmSettingChange = 0x001A;
    private const int SpiSetWorkArea = 0x002F;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);

    [DllImport("shell32.dll")]
    private static extern nint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint window, nint region);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    private const int SwHide = 0;
    private const int SwMinimize = 6;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint window);

    private const uint GwHwndNext = 2;

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        nint window,
        int attribute,
        out int value,
        int valueSize);

    [STAThread]
    private static int Main()
    {
        if (Environment.GetCommandLineArgs().Contains("--clash-close-to-tray"))
            return TrayOverflowExperimentTests.ClashCloseToTray();

        if (Environment.GetCommandLineArgs().Contains("--tray-read-probe"))
            return TrayOverflowExperimentTests.ReadLiveSnapshot();

        if (Environment.GetCommandLineArgs().Contains("--classic-tray-click-tests"))
        {
            ClassicTrayClickTests.Run();
            Console.WriteLine("通过：传统托盘工具栏左右键、目标校验与取消");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--tray-action-tests"))
        {
            TrayOverflowExperimentTests.ActionLifetime();
            Console.WriteLine("通过：托盘图标读取与恢复、菜单定位及操作生命周期");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--windows-index-search-tests"))
        {
            TopBarWindowTests.WindowsIndexQueryRules();
            Console.WriteLine("通过：Windows 索引查询规则、取消与超时");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--dock-picker-icon-tests"))
        {
            DockFileSystemTests.PickerPrefersShortcutIcon();
            Console.WriteLine("通过：添加到 Dock 的快捷方式图标与程序图标回退");
            return 0;
        }

        // Async UI handlers (e.g. file-box background icon loads) rely on the Dispatcher
        // synchronization context to resume on this thread; the harness drives the message
        // loop manually via Pump() instead of Application.Run(), so it must be installed here.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

        if (Environment.GetCommandLineArgs().Contains("--taskbar-guard-tests"))
        {
            TaskbarGuardRecoveryTests.Run(Pump, PumpUntil);
            Console.WriteLine("通过：完全隐藏守护退出事件、安全恢复与旧会话隔离");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--taskbar-xaml-tests"))
        {
            BugFixRegressionTests.RunTaskbarXamlTests(Pump, PumpUntil);
            Console.WriteLine("通过：XAML 透明与模糊协议、重连、恢复和持久化崩溃保护");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--taskbar-notification-tests"))
        {
            TestRepeatedTaskbarCreatedDoesNotReconnectXaml();
            Console.WriteLine("通过：任务栏创建广播先返回、后台探测与同一 Explorer 合并通知");
            return 0;
        }

        if (Environment.GetCommandLineArgs().Contains("--dock-background-tests"))
        {
            DockInteractionPerformanceTests.TestBackgroundRefresh(PumpUntil);
            Console.WriteLine("通过：Dock 后台进程扫描、实时窗口归属和缓存复用");
            return 0;
        }

        var failures = new List<string>();
        AppContext.SetSwitch(BingLan.App.App.SuppressCoordinatorStartupSwitch, true);
        var app = new BingLan.App.App();
        app.InitializeComponent();
        BingLan.App.App.UseSoftwareRendering();
        if (Environment.GetCommandLineArgs().Contains("--memory-tests"))
        {
            Run("分组盒重建列表时图标仍走后台提取", TestFileBoxReloadIconsOffUiThread, failures);
            Run("内存优化回归", () => MemoryOptimizationTests.Run(ShowAndPump, Pump, PumpUntil), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--topbar-reserved-flyout-probe"))
        {
            return TopBarWindowTests.RunReservedFlyoutProbe(app);
        }
        if (Environment.GetCommandLineArgs().Contains("--topbar-reserved-flyout-tests"))
        {
            Run("常显顶栏在最大化和边缘重叠时的日历与音量",
                () => TopBarWindowTests.ReservedBarFlyoutsStayOpen(ShowAndPump, Pump), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--fullscreen-hotkey-probe"))
        {
            return FullScreenHotkeyTests.RunProbe(app);
        }
        if (Environment.GetCommandLineArgs().Contains("--fullscreen-hotkey-tests"))
        {
            Run("全屏窗口保持前台：总览卡与收纳盒快捷键",
                () => FullScreenHotkeyTests.Run(Pump, PumpUntil), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--file-box-selection-tests"))
        {
            Run("分组盒 Ctrl/Shift 多选与选中保持", TestFileBoxMultiSelect, failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--shell-surface-tests"))
        {
            Run("系统入口选择与 Dock 开始菜单开关", () => ShellSurfaceTests.Run(ShowAndPump, Pump, PumpUntil), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--first-run-tests"))
        {
            Run("首次引导完成后每种卡片只有一张", FirstRunCardsTests.Run, failures);
            Run("作者同款应用与撤销", AuthorLookWindowTests.Run, failures);
            Run("展开待办时隐藏被盖住的卡片", TodoUnfoldTests.Run, failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--frosted-card-tests"))
        {
            Run("磨砂卡片底图跟随位置并可退回半透明", FrostedCardTests.Run, failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--multi-screen-tests"))
        {
            Run("多屏档案、旧档迁移、混合缩放和拓扑恢复", () => MultiScreenUiTests.Run(ShowAndPump, Pump), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--screen-surface-settings-tests"))
        {
            Run("选中屏幕的 Dock、顶栏和离线档案设置", ScreenSurfaceSettingsTests.Run, failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }
        if (Environment.GetCommandLineArgs().Contains("--multi-screen-settings-preview"))
        {
            var startWithSharedDesktop = Environment.GetCommandLineArgs().Contains("--shared-desktop");
            if (Environment.GetCommandLineArgs().Contains("--simulated-monitors"))
            {
                var monitors = MultiScreenUiTests.CreateDualMonitors(@"\\.\DISPLAY1");
                MonitorIdentityResolver.ResolveOverrideForTests = () => monitors;
            }
            var dataDirectory = Path.Combine(Path.GetTempPath(), "BingLan-MultiScreen-Preview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataDirectory);
            var seed = LocalStateStore.CreateDefault();
            seed.OnboardingCompleted = true;
            seed.LauncherEnabled = false;
            seed.MultiScreen = new MultiScreenState
            {
                IsEnabled = !startWithSharedDesktop,
                RootMonitorKey = startWithSharedDesktop ? null : "DISPLAY#PREVIEW_ROOT#OFFLINE"
            };
            var note = NoteService.CreateDefaultWidget();
            note.Title = "原屏预览便签";
            note.Content = "原屏档案中的预览内容";
            seed.NoteWidgets.Add(note);
            const string archivedKey = "DISPLAY#PREVIEW_ARCHIVED#OFFLINE";
            ScreenProfileAccessor.EnsureScreenProfile(seed, archivedKey, displayLabel: "离线预览屏幕");
            var archivedNote = NoteService.CreateDefaultWidget();
            archivedNote.Title = "离线档案预览便签";
            archivedNote.Content = "关联档案后应保留的预览内容";
            archivedNote.ScreenKey = archivedKey;
            seed.NoteWidgets.Add(archivedNote);
            seed.MultiScreen.SurfacePreferences[archivedKey] = new ScreenSurfacePreferences
            {
                DockEnabled = false,
                TopBarEnabled = false,
                DockEdge = DockEdge.Left,
                TopBarHeight = 40
            };
            File.WriteAllText(Path.Combine(dataDirectory, "widgets.json"), System.Text.Json.JsonSerializer.Serialize(seed));

            using var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory);
            app.Dispatcher.BeginInvoke(() =>
            {
                coordinator.Start();
                typeof(WidgetCoordinator).GetMethod("OpenSettings",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    binder: null, types: Type.EmptyTypes, modifiers: null)!.Invoke(coordinator, null);
                app.Windows.OfType<SettingsWindow>().Single().Closed += (_, _) => app.Shutdown();
            });
            return app.Run();
        }
        if (Environment.GetCommandLineArgs().Contains("--shell-surfaces-preview"))
        {
            ShellSurfacePreview.Run(app);
            return 0;
        }
        if (Environment.GetCommandLineArgs().Contains("--dock-glass-preview"))
        {
            DockGlassPreview.Run(app);
            return 0;
        }
        if (Environment.GetCommandLineArgs().Contains("--appearance-preview"))
        {
            AppearancePreview.Run(app);
            return Environment.ExitCode;
        }

        if (Environment.GetCommandLineArgs().Contains("--appearance-tests"))
        {
            try
            {
                AppearancePreviewTests.Run(ShowAndPump, Pump);
                Console.WriteLine("外观试选独立回归检查通过。");
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                return 1;
            }
        }

        if (Environment.GetCommandLineArgs().Contains("--launcher-capture"))
        {
            Run("Dock 入口和启动面板外观预览",
                () => LauncherPreviewCapture.Run(app, ShowAndPump, Pump, PumpUntil), failures);
            failures.ForEach(Console.Error.WriteLine);
            return failures.Count == 0 ? 0 : 1;
        }

        Run("待办真实控件编辑与勾选", TestTodoControls, failures);
        Run("行程行不显示勾选框并显示时间", TestTodoEventRow, failures);
        Run("倒数日行不显示勾选框并显示剩余天数", TestTodoCountdownRow, failures);
        Run("待办截止时间设置、取消与分钟刷新", TestTodoDeadlineEditor, failures);
        Run("待办到点提醒弹窗与日期按钮", () => TodoReminderToastTests.Run(Pump), failures);
        Run("待办正文右键可设置截止时间与倒数日", TestTodoTextContextMenu, failures);
        Run("今日待办字号缩放覆盖列表、周历、当日浮层与编辑窗", TestTodoFontScale, failures);
        Run("今日待办字体覆盖列表、周历、当日浮层与编辑窗", TestTodoFontFamily, failures);
        Run("今日待办字号缩放与字体跟随设置页", TestTodoFontScaleFollowsSetting, failures);
        Run("周历与底部统计跟随文字颜色，当日浮层保持固定配色", TestTodoTextColorFollowsAppearance, failures);
        Run("磨砂卡片底图跟随位置并可退回半透明", FrostedCardTests.Run, failures);
        Run("首次引导完成后每种卡片只有一张", FirstRunCardsTests.Run, failures);
        Run("作者同款应用与撤销", AuthorLookWindowTests.Run, failures);
        Run("展开待办时隐藏被盖住的卡片", TodoUnfoldTests.Run, failures);
        Run("新建与启动时待办卡立即使用组件外观", TestTodoTakesComponentLookOnCreate, failures);
        Run("组件设置隐藏不生效的信息密度与字体选项", TestComponentEditorHidesUnusedOptions, failures);
        Run("逐像素透明 HWND 与单一可调圆角", TestUnifiedCornerAndSettings, failures);
        Run("卡片自己跟随指针拖动，锁定后不动，边缘不缩放", TestNativeHitTesting, failures);
        Run("分组盒图标按宽度均分成整列", TestFileBoxTilesFillRow, failures);
        Run("分组盒盒间转移与 Ctrl 复制映射", () => FileBoxTransferTests.Run(ShowAndPump, Pump), failures);
        Run("未归类批量移入文件夹及同名保护", FileBoxTransferTests.TestNativeFolderMove, failures);
        Run("未归类文件夹悬停、返回排序与取消移动", () => FileBoxTransferTests.TestFolderHover(ShowAndPump, PumpUntil), failures);
        Run("文件盒长文件名两行不被裁切", () => FileTileNameFitTests.Run(ShowAndPump, Pump), failures);
        Run("文件夹收纳盒只读显示文件夹内容", () => FolderViewWindowTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("分组收纳盒分区显示：顺序、收起不建磁贴、切换与改回标签页", () => FileBoxSectionTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("文件收纳盒向上展开、标题位置与折叠保存", () => FileBoxExpansionWindowTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("快捷入口显示系统位置图标", TestQuickPlaces, failures);
        Run("快捷入口拖放排序、编辑和选中屏保存", QuickPlaceReorderTests.Run, failures);
        Run("新建卡片不会重置 Dock 与卡片颜色", TestNewCardKeepsAppBrushes, failures);
        Run("卡片显示后与切换窗口后位于普通窗口下方", TestCardsStayBehindWindows, failures);
        Run("Dock 确认已打开和已最小化的窗口真正取得前台", TestDockFocusConfirmsForeground, failures);
        Run("开始菜单应用列表可直接固定到 Dock", TestStartMenuApps, failures);
        Run("添加到 Dock 的快捷方式图标与程序图标回退", DockFileSystemTests.PickerPrefersShortcutIcon, failures);
        Run("固定项保留快捷方式的启动参数与工作目录", TestPinKeepsShortcutArguments, failures);
        Run("快捷方式默认 Shell 操作请求", ShortcutDefaultActionTests.Run, failures);
        Run("常驻总览卡分类、归属与搜索", LauncherPanelWindowTests.CategoryCatalog, failures);
        Run("总览卡跨屏后按当前屏幕重新定位", LauncherPanelPlacementTests.Run, failures);
        Run("Dock 回收站严格匹配、原生确认与后台防重复调用", RecycleBinTests.Run, failures);
        Run("Dock 拖入路径在后台解析且保留真实类型与快捷方式参数", DockFileSystemTests.PrepareDroppedPaths, failures);
        Run("总览卡补充索引结果归一快捷方式并过滤卸载与开始菜单目录", DockFileSystemTests.NormalizeSupplementalEntries, failures);
        Run("Dock 后台检查保留缺失文件与程序的失败提示", () => DockFileSystemTests.LaunchMissingTargets(PumpUntil), failures);
        Run("应用列表打开时其他窗口仍可用且按钮可见", TestAppPickerKeepsAppUsable, failures);
        Run("内置开源字体从程序中加载并带对应字重", TestBundledFonts, failures);
        Run("自动隐藏任务栏边缘不被组件占用", TestTaskbarRevealEdgeGuard, failures);
        Run("任务栏 XAML 恢复边界与取消", TestTaskbarXamlRecovery, failures);
        Run("任务栏 XAML 连接未结束时保留恢复记录", TestUnconfirmedTaskbarXamlRecovery, failures);
        Run("同一 Explorer 重发任务栏创建消息不重连 XAML", TestRepeatedTaskbarCreatedDoesNotReconnectXaml, failures);
        Run("工作区变化后卡片让出任务栏或 Dock 占用的边缘", TestCardLeavesReservedEdge, failures);
        Run("隐藏期间丢失显示器后卡片在显示前被拉回", TestHiddenCardRecoversFromLostMonitor, failures);
        Run("隐藏卡片带着越界位置重新显示时自动收拢到工作区", TestReShownCardRecoversIntoWorkArea, failures);
        Run("预设布局在同步状态捕获时完整应用", TestApplyPlacementDuringCapture, failures);
        Run("窗口位置尺寸关闭后重载", TestWindowPersistence, failures);
        Run("桌面分组盒导入入口、排序和图标网格", TestFileBoxWindow, failures);
        Run("分组盒后台排序不盖过后续排序", TestFileBoxMetadataSortRespectsLatestRequest, failures);
        Run("桌面分组盒失效状态与系统入口菜单", TestFileBoxInvalidStateAndSystemEntries, failures);
        Run("原文件删除后映射自动从分组盒清除", TestFileMappingWatchClearsDeletedMapping, failures);
        Run("桌面新文件触发自动收纳，非桌面目录不触发", TestFileMappingWatchImportTrigger, failures);
        Run("分组盒自动刷新开关默认关闭并按需写回", TestFileBoxAutomationToggle, failures);
        Run("网格对齐与亮边开关默认关闭并写回整体风格", TestGridSnapToggle, failures);
        Run("待办关联文件拖放、移除与临期高亮", TestTodoLinkedFilesAndDueSoon, failures);
        Run("桌面分组盒显示名称与盒间转移", TestFileBoxRenameAndTransfer, failures);
        Run("分组盒删除原文件：默认关闭、确认后移到回收站", TestFileBoxDeleteOriginal, failures);
        Run("分组盒 Ctrl/Shift 多选与选中保持", TestFileBoxMultiSelect, failures);
        Run("分组盒多选批量移除、转移与删除到回收站", TestFileBoxBatchOperations, failures);
        Run("标题栏按钮可设为仅悬停或选中时显示", TestHeaderToolsOnHover, failures);
        Run("桌面分组盒图标与列表视图切换", TestFileBoxViewModeSwitch, failures);
        Run("托盘框选新建分组盒，Esc 与误触取消", TestBoxMarqueeCreateFileBox, failures);
        Run("分组盒重建列表时图标仍走后台提取", TestFileBoxReloadIconsOffUiThread, failures);
        Run("分组盒导入跳过已有路径并合并重叠请求", TestFileBoxImportPreparesOnlyNewPaths, failures);
        Run("卡片图标取高分辨率帧而非 32px 拉伸", TestIconProviderReturnsHighResolutionFrames, failures);
        Run("旧图标不被 Jumbo 透明占位缩成小点", TestSmallShellIconFrames, failures);
        Run("屏幕阅读器名称、Tab 顺序与实际 DPI 边界", TestAccessibilityAndKeyboardNavigation, failures);
        Run("高对比度系统色切换与冰蓝材质恢复", TestHighContrastThemeSwitch, failures);
        Run("今日列表与周历按日期映射", TestTodoTodayCalendarMapping, failures);
        Run("待办默认保留昨日未完成事项", TestTodoDefaultCarryOver, failures);
        Run("今日列表拖拽换序即时更新可见切片", TestTodoTodayListDragReorder, failures);
        Run("待办切换按钮标出当前视图", TestTodoViewButtonShowsCurrentView, failures);
        Run("待办卡片收起成标题条并记住展开高度", TestTodoCollapseFoldsToTitleBar, failures);
        Run("待办切到周历再切回列表恢复原尺寸", TestTodoViewToggleRestoresSize, failures);
        Run("周历跨月不断行，每月 1 日标出月份", TestTodoWeekRowsStayContinuous, failures);
        Run("贴屏卡片切周历后完整留在工作区", TestTodoViewSwitchStaysInWorkArea, failures);
        Run("单实例门禁占用与释放", TestSingleInstanceGate, failures);
        Run("预览标记选择交互测试模式", TestPreviewStartupMode, failures);
        Run("启动读取配置失败时释放热键窗口", TestStartupLoadFailureReleasesHotkeyWindow, failures);
        Run("冰蓝托盘通知打开并恢复同一设置窗口", TestTrayActivation, failures);
        Run("缺失本机标题字体安全回退", TestUnavailableTitleFontFallback, failures);
        Run("桌面模式同时设置 Dock 与任务栏", TestDesktopModeSelection, failures);
        Run("Dock 距底高度与最大化让出设置即时生效", TestDockPlacementSettings, failures);
        Run("启动面板总开关独立于 Dock 且可搜索", TestLauncherEnabledSettings, failures);
        Run("启动面板关闭后隐藏入口并阻止唤出", TestLauncherEnabledCoordinator, failures);
        Run("设置旧入口映射到新页面与分区", TestSettingsDeepLinks, failures);
        Run("桌面方案摘要、恢复默认与顶栏底栏示意图跳转", TestSchemeSummaryAndRestore, failures);
        Run("设置搜索索引、键盘选择与跳转展开", TestSettingsSearchJump, failures);
        Run("设置页跳转只刷新一次桌面组件列表", TestSettingsModuleNavigation, failures);
        Run("设置首页「我想…」任务入口跳转与回退", TestSettingsHomeQuickActions, failures);
        Run("桌面组件页选中态、顶部固定操作栏、双向改名与列表溢出提示", TestDesktopComponentsPageUsabilityD1, failures);
        Run("收纳盒悬停切标签保留原标签的设置名称", TestFileBoxTabSwitchCommitsSettingsTitle, failures);
        Run("设置中心切换分组收纳盒的分区显示与标签页", TestFileBoxSectionLayoutSettingsToggle, failures);
        Run("Dock 悬停放大运行中切换与归位后不再被动画时钟锁死", TestDockHoverMagnificationRuntimeToggle, failures);
        Run("Dock 悬停控制中心不放大相邻应用", () => ShellSurfaceTests.ControlCenterHover(PumpUntil), failures);
        Run("独立外观折叠与未跟随全局的部分", TestComponentOwnLookAndOverrides, failures);
        Run("设置中心深色配色只作用于设置窗口", TestSettingsDarkPalette, failures);
        Run("窗口动态资源在整套配色就绪后更新", TestWindowPaletteUpdatesTogether, failures);
        Run("小工作区下设置窗口不越界且各页底部控件可滚动可见", TestSettingsWindowSmallWorkAreaScrollsAllPages, failures);
        Run("系统入口选择与 Dock 开始菜单开关", () => ShellSurfaceTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("传统托盘工具栏左右键、目标校验与取消", ClassicTrayClickTests.Run, failures);
        Run("托盘调用门控、迟到会话与宿主清理", () => TrayOverflowExperimentTests.Run(Pump), failures);
        Run("待办按 Enter 提交后文字写入状态", TestTodoEnterCommitsText, failures);
        Run("待办勾选后各行仍可被辅助技术访问", TestTodoRowsStayAccessible, failures);
        Run("托盘隐藏与显示桌面组件", TestTrayToggleDesktop, failures);
        Run("只开顶栏时共享采样保持运行并保留隐藏组件", TestTopBarOnlyKeepsSamplerAlive, failures);
        Run("音频频谱独立透明表面与宿主生命周期", () => AudioSpectrumHostTests.Run(ShowAndPump, Pump), failures);
        Run("格子卡回到记住的位置时保持格子尺寸", () => TileRestoreTests.Run(ShowAndPump, Pump), failures);
        Run("Shell 隐藏或最小化组件后自动恢复显示", TestShellHideAndMinimizeRecovery, failures);
        Run("显示桌面时组件提升到任务栏下方、恢复后回落", TestDesktopSurfaceRaiseAndLower, failures);
        Run("普通窗口静默恢复或重排后桌面组件自动回落", TestDesktopCardOrderRecovery, failures);
        Run("显示桌面判定每次事件突发只执行一次，不遗留计时器", TestDesktopSurfaceWatcherChecksOncePerBurst, failures);
        Run("桌面层级诊断区分未统计和实际为零", TestDesktopDiagnosticCounts, failures);
        Run("桌面回落诊断只在录制时采样并按时停止", DesktopLayerDiagnosticTests.Run, failures);
        Run("完全隐藏守护退出事件、安全恢复与旧会话隔离", () => TaskbarGuardRecoveryTests.Run(Pump, PumpUntil), failures);
        Run("PR-2 回归：后台 WinEvent 泵、总览卡回收、坏目录容错与混合 DPI 坐标", () => BugFixRegressionTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("组件恢复默认位置", TestResetComponentPlacement, failures);
        Run("被占用屏幕边缘推开的卡片不改写保存位置，边缘空出后回到原位", TestReservedEdgeDisplacementReturns, failures);
        Run("音频频谱跟随底部 Dock 并恢复手动位置", TestSpectrumDockPlacement, failures);
        Run("清爽桌面开关", TestCleanDesktopToggle, failures);
        Run("清爽桌面孤儿隐藏态恢复按钮", TestCleanDesktopOrphanRestore, failures);
        Run("双击桌面空白处开关、置灰说明、搜索同义词与 Raw Input 生命周期", TestDoubleClickDesktopSettingAndWatcherLifecycle, failures);
        Run("设置行分隔线对齐标题", TestSettingsRowDividersAlignWithTitles, failures);
        Run("待办周历周数设置面板", TestTodoWeekCountSettingPanel, failures);
        Run("待办日期编辑在保存与父窗口关闭时提交", TestTodoDayEditorPersistence, failures);
        Run("空白待办在光标离开后自动删除", TestTodoBlankRowsPruned, failures);
        Run("周历当日浮层点击别处自动关闭", TestTodoDayPeekClosesOnOutsideClick, failures);
        Run("正在编辑的待办可拖选文字，Esc 不被上浮吞掉", TestTodoEditingTextKeepsSelection, failures);
        Run("待办日期编辑对话框独占并保留条目", TestTodoDayEditorExclusive, failures);
        Run("待办详情浮层随内容与尺寸保持可见", TestTodoPeekBounds, failures);
        Run("周历小格至少完整显示一条待办，\"+N\" 只计放不下的条目", TestTodoCellOverflow, failures);
        Run("整体风格与清爽桌面恢复提示", TestStyleSettingsAndRestoreNotice, failures);
        Run("外观草稿取消、对比、限定应用与竖屏预览", () => AppearancePreviewTests.Run(ShowAndPump, Pump), failures);
        Run("内存优化回归：动态缓存、图标去重、待办共享菜单与懒加载", () => MemoryOptimizationTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("便签尺寸输入后自动生效", TestAppearancePanelSizeAppliesOnItsOwn, failures);
        Run("首次使用引导完成时应用设置，重开引导只应用改动", TestOnboardingWizard, failures);
        Run("首次体验使用临时卡片且退出不应用正式方案", () => OnboardingTrialTests.Run(ShowAndPump), failures);
        Run("开机启动受限时引导可完成，设置显示实际状态", TestStartupAccessFailure, failures);
        Run("卡片拖动吸附到相邻卡片且不会被系统吸附成半屏", () => SnapMoveTests.Run(ShowAndPump, Pump), failures);
        Run("远程桌面与本机控制台的切换事件", DisplaySessionTests.TestConnectionReasons, failures);
        Run("隐藏切屏后重新显示和信息卡刷新顺序", DisplaySessionTests.TestCardRecovery, failures);
        Run("切屏期间修改尺寸保留目标屏位置和缩放", DisplaySessionTests.TestResizeDuringDisplayChange, failures);
        Run("显示器排列切换后卡片回到该排列下的位置", () => DisplayLayoutWindowTests.Run(ShowAndPump, Pump), failures);
        Run("多屏独立卡片方案、负Y混合DPI落点、跨屏迁移与热拔插彻底销毁", () => MultiScreenUiTests.Run(ShowAndPump, Pump), failures);
        Run("Dock 隐藏把手的窗口样式、拖动与显隐", () => DockHandleTests.Run(ShowAndPump, Pump), failures);
        Run("息屏、无人唤醒与节能通知只在状态切换时生效", PerformanceSamplingServiceTests.SessionPower, failures);
        Run("Dock 只绘制最新读数，息屏和隐藏时停止调度", () => ShellSurfaceTests.DockSampling(ShowAndPump, Pump), failures);
        Run("息屏和隐藏时暂停 Dock 秒钟", () => ShellSurfaceTests.ClockStopsWhenHidden(ShowAndPump), failures);
        Run("控制中心调节只向同屏信息岛报告成功结果", () => ShellSurfaceTests.ControlActivity(ShowAndPump, PumpUntil), failures);
        Run("顶栏性能更新与共享系统数据按需刷新", () => TopBarWindowTests.PerformanceProjection(ShowAndPump, Pump), failures);
        Run("分段玻璃原生表面切换与释放", DockSegmentedGlassTests.NativeLifetime, failures);
        Run("智能隐藏 Dock 在非前台任务栏展开和折回时让位、恢复", () => ShellSurfaceTests.PassiveTaskbarYield(ShowAndPump), failures);
        Run("非前台测试窗口连续滑出和收回时读取实际遮挡", () => ShellSurfaceTests.PassiveTaskbarOverlap(ShowAndPump), failures);
        Run("横竖 Dock 分段与整条切换保持长度和命中区域", DockInteractionPerformanceTests.SegmentedLayout, failures);
        Run("Dock 外部文件拖放按缩略图选择目标并支持取消", () => DockFileDragTests.Run(ShowAndPump), failures);
        Run("Dock 合并悬停输入并保留未变图标与徽标", DockInteractionPerformanceTests.Run, failures);
        Run("Dock 跨屏共享后台运行点且不阻塞窗口更新", () => DockInteractionPerformanceTests.TestBackgroundRefresh(PumpUntil), failures);
        Run("控制中心跟随按钮展开，打断关闭和减少动画", () => DockMorphAnimatorTests.AnchoredPanel(ShowAndPump, PumpUntil), failures);
        Run("Dock 形变动画的收敛点、完成与打断", () => DockMorphAnimatorTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("Dock 原生玻璃形变、层级、回退与窗口清理", () => DockGlassSurfaceTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("界面卡顿写入本地日志：卡住时的任务与恢复时长", () => UiDiagnosticsTests.Run(Pump, PumpUntil), failures);
        Run("Dock 最大化状态钩子的过滤与即时通知", () => MaximizeStateWatcherTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("顶端信息条的窗口样式、模块与点击深链", () => TopBarWindowTests.Run(Pump), failures);
        Run("顶栏预留失败后自动恢复工作区", () => TopBarWindowTests.RecoverReservationAfterFallback(ShowAndPump, Pump), failures);
        Run("顶栏各模块在不同高度下垂直对齐", TopBarWindowTests.ModulesShareOneCenterLine, failures);
        Run("动态信息岛固定宽度、点击目标和中英文文本", () => TopBarWindowTests.ActivityClock(ShowAndPump, Pump), failures);
        Run("总览创建关联待办和计时后的保存与重载", () => LauncherActionsTests.CoordinatorActions(Pump), failures);
        Run("总览命令执行后交出焦点", () => LauncherActionsTests.QuickActionHandoff(ShowAndPump, Pump), failures);
        Run("总览快捷动作、文件暂存与输入法边界", () => LauncherActionsTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("顶栏索引返回后复用相同结果并保持快捷方式选择", TopBarWindowTests.SearchIndexRefreshPreservesSelection, failures);
        Run("顶栏搜索重新激活后忽略排队的失焦关闭", () => TopBarWindowTests.SearchPopupIgnoresStaleDeactivation(Pump), failures);
        Run("Explorer 图标查询超时不积压重复调用", BugFixRegressionTests.TestDesktopVisibilityTimeoutKeepsShellSerialized, failures);
        Run("文件盒旧批次不能覆盖手动刷新的图标", FileTileProbeTests.Run, failures);
        Run("启动面板浏览、搜索、启动参数与失效文件", () => LauncherPanelWindowTests.Run(ShowAndPump, Pump, PumpUntil), failures);
        Run("主题导入对话框显示名称与预览图", TestThemeImportDialogShowsNameAndPreview, failures);
        Run("三种材质与 0/12/32 圆角真实窗口无白边或锯齿", TestMaterialCornerEdgesNoWhiteHalo, failures);
        Run("空状态引导与卡片折叠增删动效", TestWp6EmptyStateAndCardMotion, failures);
        Run("悬停弹出设置入口时右侧标题栏按钮不漂移", TestHeaderButtonsStayStationaryWhenSettingsDotShows, failures);
        Run("分组盒开启鼠标离开 5 秒后自动收起并点击标题条展开", TestFileBoxAutoCollapseInteraction, failures);

        if (failures.Count > 0)
        {
            Console.Error.WriteLine(string.Join(Environment.NewLine, failures));
            return 1;
        }

        Console.WriteLine(Environment.GetEnvironmentVariable("BINGLAN_UI_TEST_FILTER") is { Length: > 0 }
            ? "所选 WPF UI 烟雾测试通过。" : "全部 WPF UI 烟雾测试通过。");
        return 0;
    }

    private static void TestUnifiedCornerAndSettings()
    {
        var state = new TodoWidgetState { CornerRadius = 12d };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        var appearancePanel = new WidgetAppearancePanel();
        var appearanceHost = new Window
        {
            Content = appearancePanel,
            Width = 420,
            Height = 700,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            var exStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            Assert(window.AllowsTransparency, "正式组件没有启用逐像素透明窗口");
            Assert((exStyle & WsExLayered) != 0, "正式组件缺少 WS_EX_LAYERED");
            Assert(
                window.BackdropResult.Mode == WidgetBackdropMode.LayeredTint,
                "逐像素正式路径不应重新启用矩形 WCA 背景");
            Assert(window.NativeStyleError is null, $"原生样式失败：{window.NativeStyleError}");
            Assert(window.NativeShapeError is null, $"原生圆角失败：{window.NativeShapeError}");
            Assert(
                GetDwmAttribute(handle, DwmwaWindowCornerPreference) == DwmWindowCornerDoNotRound,
                "正式组件没有关闭第二层 DWM 圆角");
            AssertWindowRegionCleared(handle);
            AssertLayeredClip(window, 12d, "默认圆角");
            AssertAntialiasedCorner(window);

            var surface = Require<Border>(window, "Surface");
            Assert(surface.Background == Brushes.Transparent, "可见描边不能再绘制第二层背景");
            Assert(surface.BorderThickness == window.WidgetBorderThickness &&
                   surface.BorderThickness == new Thickness(1),
                "默认毛玻璃表面应带 1px 描边");
            Assert(surface.CornerRadius == new CornerRadius(12d), "默认描边圆角未复用宿主值");
            Assert(
                Near(surface.ActualWidth, window.ActualWidth) &&
                Near(surface.ActualHeight, window.ActualHeight),
                "组件表面仍被旧阴影留白内缩");
            AssertAppearanceBrush(
                window.WidgetBackgroundBrush,
                Color.FromArgb(168, 255, 255, 255),
                SystemColors.WindowColor,
                "Pogget 默认主体材质");
            AssertAppearanceBrush(
                window.WidgetHeaderBrush,
                Color.FromArgb(247, 91, 155, 213),
                SystemColors.ControlColor,
                "Pogget 默认标题材质");
            var titleEditor = Require<TextBox>(window, "TitleEditor");
            Assert(
                titleEditor.FontFamily.Source == WidgetAppearanceRules.DefaultTitleFontFamily &&
                titleEditor.FontWeight == FontWeights.Bold &&
                titleEditor.FontStyle == FontStyles.Normal,
                "标题没有采用微软雅黑、粗体、非斜体默认值");
            Assert(
                ReferenceEquals(Require<Grid>(window, "BodySurface").Background, window.WidgetBackgroundBrush),
                "主体没有复用宿主材质 Brush");
            var titleBar = Require<Border>(window, "TitleBarSurface");
            Assert(
                titleBar.Background == Brushes.Transparent &&
                titleBar.Margin == new Thickness(0) &&
                Near(titleBar.Height, 48d),
                "标题行未并入 48 DIP 卡片本体");
            var accentTag = Require<Border>(window, "TitleAccentTag");
            Assert(
                ReferenceEquals(accentTag.Background, window.WidgetHeaderBrush),
                "标题色标没有复用宿主材质 Brush");
            Assert(
                titleBar.CornerRadius == window.HeaderCornerRadius &&
                Near(window.HeaderCornerRadius.TopLeft, 8d),
                "默认标题区派生圆角未设为 8 DIP");
            Assert(
                Near(window.ItemCornerRadius.TopLeft, 8d),
                "默认内容项圆角未设为 8 DIP");

            var liveCapturePath = Environment.GetEnvironmentVariable("BINGLAN_UI_CAPTURE");
            if (!string.IsNullOrWhiteSpace(liveCapturePath))
            {
                SaveLivePreview(window, liveCapturePath);
            }

            appearancePanel.Attach(window);
            ShowAndPump(appearanceHost);
            var backgroundSlider = Require<Slider>(appearancePanel, "BackgroundOpacitySlider");
            var headerSlider = Require<Slider>(appearancePanel, "HeaderOpacitySlider");
            var slider = Require<Slider>(appearancePanel, "CornerRadiusSlider");
            var fontPicker = Require<ComboBox>(appearancePanel, "TitleFontFamilyPicker");
            var boldToggle = Require<CheckBox>(appearancePanel, "TitleFontBoldToggle");
            var italicToggle = Require<CheckBox>(appearancePanel, "TitleFontItalicToggle");
            Assert(fontPicker.Items.OfType<string>().Contains("Segoe UI"),
                "本机字体选择器没有列出 Segoe UI");
            var appearanceChangeNotified = false;
            window.WidgetChanged += _ => appearanceChangeNotified = true;
            var clipBeforeMaterialChange = window.Clip;
            backgroundSlider.Value = 0.46d;
            headerSlider.Value = 0.74d;
            var backgroundEditor = Require<TextBox>(appearancePanel, "BackgroundColorEditor");
            backgroundEditor.Text = "#C1D2E3";
            backgroundEditor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            var headerEditor = Require<TextBox>(appearancePanel, "HeaderColorEditor");
            headerEditor.Text = "#91A2B3";
            headerEditor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            var textColorEditor = Require<TextBox>(appearancePanel, "TextColorEditor");
            textColorEditor.Text = "#FFFFFF";
            textColorEditor.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Pump();
            Assert(state.Appearance.BackgroundOpacity == 0.46d, "主体透明度没有实时写回状态");
            Assert(state.Appearance.HeaderOpacity == 0.74d, "标题栏透明度没有实时写回状态");
            Assert(state.Appearance.BackgroundColor == "#C1D2E3", "主体颜色没有实时写回状态");
            Assert(state.Appearance.HeaderColor == "#91A2B3", "标题栏颜色没有实时写回状态");
            Assert(state.Appearance.TextColor == "#FFFFFF", "卡片文字颜色没有实时写回状态");
            AssertAppearanceBrush(
                window.WidgetBackgroundBrush,
                Color.FromArgb(117, 22, 32, 44),
                SystemColors.WindowColor,
                "F3 浅底配白字实时整卡深色渲染");
            AssertAppearanceBrush(
                window.WidgetHeaderBrush,
                Color.FromArgb(189, 145, 162, 179),
                SystemColors.ControlColor,
                "实时标题材质");
            AssertAppearanceBrush(
                window.WidgetTextBrush,
                Color.FromArgb(255, 255, 255, 255),
                SystemColors.WindowTextColor,
                "实时卡片文字颜色");
            var blackTextButton = Require<Button>(appearancePanel, "BlackTextColorButton");
            blackTextButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(state.Appearance.TextColor == "#000000", "黑色文字快捷项没有生效");
            AssertAppearanceBrush(
                window.WidgetBackgroundBrush,
                Color.FromArgb(117, 193, 210, 227),
                SystemColors.WindowColor,
                "切回黑字后恢复用户选择的浅色底色");
            var whiteTextButton = Require<Button>(appearancePanel, "WhiteTextColorButton");
            whiteTextButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(state.Appearance.TextColor == "#FFFFFF", "白色文字快捷项没有生效");
            Assert(state.Appearance.BackgroundColor == "#C1D2E3", "F3 整卡深色渲染不应改写持久保存的浅色底色");
            AssertAppearanceBrush(
                window.WidgetBackgroundBrush,
                Color.FromArgb(117, 22, 32, 44),
                SystemColors.WindowColor,
                "切回白字后实时恢复 F3 整卡深色渲染");
            Assert(ReferenceEquals(clipBeforeMaterialChange, window.Clip),
                "调色不应生成第二份外轮廓");
            Assert(appearanceChangeNotified, "材质设置没有触发现有防抖保存链路");

            appearanceChangeNotified = false;
            var clipBeforeTypographyChange = window.Clip;
            fontPicker.SelectedItem = "Segoe UI";
            boldToggle.IsChecked = false;
            boldToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            italicToggle.IsChecked = true;
            italicToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(
                state.Appearance.TitleFontFamily == "Segoe UI" &&
                !state.Appearance.TitleFontBold &&
                state.Appearance.TitleFontItalic,
                "标题字体设置没有实时写回状态");
            Assert(
                titleEditor.FontFamily.Source == "Segoe UI" &&
                titleEditor.FontWeight == FontWeights.Normal &&
                titleEditor.FontStyle == FontStyles.Italic,
                "标题字体设置没有即时更新可见标题");
            Assert(ReferenceEquals(clipBeforeTypographyChange, window.Clip),
                "切换标题字体不应生成第二份外轮廓");
            Assert(appearanceChangeNotified, "标题字体设置没有触发现有防抖保存链路");

            var radiusChangeNotified = false;
            window.WidgetChanged += _ => radiusChangeNotified = true;
            slider.Value = 3d;
            Pump();
            window.CaptureState();
            Assert(window.WidgetCornerRadius == 3d, "圆角滑块没有更新宿主");
            Assert(radiusChangeNotified, "圆角滑块没有触发现有防抖保存链路");
            Assert(state.CornerRadius == 3d, "圆角滑块没有写回待办状态");
            Assert(surface.CornerRadius == new CornerRadius(3d), "圆角滑块没有同步可见描边");
            Assert(
                Near(titleBar.CornerRadius.TopLeft, 3d * 8d / 12d) &&
                Near(window.ItemCornerRadius.TopLeft, 3d * 8d / 12d),
                "圆角滑块没有按同一比例同步标题栏与内容卡片圆角");
            AssertLayeredClip(window, 3d, "3 DIP 圆角");
            AssertClipPoint(window, new Point(8, 8), true, "3 DIP 固定采样点");

            var resetAppearance = FindVisualChildren<Button>(appearancePanel)
                .Single(x => Equals(x.Content, "恢复冰蓝默认"));
            resetAppearance.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            window.CaptureState();
            Assert(window.WidgetCornerRadius == 12d, "恢复默认圆角菜单没有工作");
            Assert(state.CornerRadius == 12d, "默认圆角没有写回待办状态");
            Assert(state.Appearance.BackgroundColor == "#FFFFFF" &&
                   state.Appearance.BackgroundOpacity == 0.66d &&
                   state.Appearance.HeaderColor == "#5B9BD5" &&
                   state.Appearance.HeaderOpacity == 0.97d &&
                   state.Appearance.TextColor == WidgetAppearanceRules.DefaultTextColor &&
                   state.Appearance.TitleFontFamily == WidgetAppearanceRules.DefaultTitleFontFamily &&
                   state.Appearance.TitleFontBold &&
                   !state.Appearance.TitleFontItalic,
                "恢复冰蓝默认没有重置完整材质");
            Assert(
                titleEditor.FontFamily.Source == WidgetAppearanceRules.DefaultTitleFontFamily &&
                titleEditor.FontWeight == FontWeights.Bold &&
                titleEditor.FontStyle == FontStyles.Normal,
                "恢复冰蓝默认没有重置标题字体");
            window.WidgetCornerRadius = 100d;
            Pump();
            Assert(window.WidgetCornerRadius == 32d, "正式宿主没有钳制最大圆角");
            AssertLayeredClip(window, 32d, "32 DIP 圆角");
            AssertClipPoint(window, new Point(8, 8), false, "32 DIP 固定采样点");

            window.WidgetCornerRadius = 0d;
            Pump();
            AssertWindowRegionCleared(handle);
            Assert(window.Clip is null, "直角模式没有移除逐像素圆角 Clip");
            Assert(surface.CornerRadius == new CornerRadius(0d), "直角模式仍保留 WPF 描边圆角");

            window.WidgetCornerRadius = 12d;
            window.Width += 40d;
            Pump();
            AssertLayeredClip(window, 12d, "调整大小后的圆角");
        }
        finally
        {
            appearanceHost.Close();
            Close(window);
        }
    }

    private static void TestTodoEventRow()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "普通待办");
        var meeting = TodoService.Add(state, "看牙");
        TodoService.SetKind(state, meeting.Id, TodoItemKind.Event);
        TodoService.SetTime(state, meeting.Id, new TimeOnly(14, 0));
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var boxes = FindVisualChildren<CheckBox>(window)
                .Where(x => x.IsVisible)
                .Select(x => x.DataContext)
                .ToList();
            Assert(boxes.Count == 1 && ReferenceEquals(boxes[0], state.Items.Single(x => x.Text == "普通待办")),
                "只有待办应显示勾选框，行程不应显示");
            Assert(FindVisualChildren<TextBlock>(window).Any(x => x.IsVisible && x.Text == "14:00"),
                "行程行应显示 HH:mm 时间");
            Assert(state.Items[0].Id == meeting.Id, "行程应排在当天待办之前");
            Assert(FindVisualChildren<TextBlock>(window).Any(x => x.IsVisible && x.Text == "0/1 已完成"),
                "完成计数不应包含行程");
            Assert(TodoWidgetWindow.CompletionSummary([meeting]) == "1 项行程", "只有行程时应显示行程数");

            Assert(TodoWidgetWindow.TryParseEventTime("9:05", out var parsed) && parsed == new TimeOnly(9, 5),
                "应接受 H:mm 时间");
            Assert(TodoWidgetWindow.TryParseEventTime("14：30", out parsed)
                && parsed == new TimeOnly(14, 30), "应接受全角冒号输入");
            Assert(TodoWidgetWindow.TryParseEventTime("  ", out parsed) && parsed is null, "留空应清除时间");
            Assert(!TodoWidgetWindow.TryParseEventTime("25:00", out _), "非法时间不应提交");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoCountdownRow()
    {
        var state = new TodoWidgetState();
        var todo = TodoService.Add(state, "普通待办");
        var deadline = TodoService.Add(state, "交签证材料");
        TodoService.SetKind(state, deadline.Id, TodoItemKind.Countdown);
        TodoService.SetDeadline(state, deadline.Id, DateTime.Today.AddDays(15));
        var meeting = TodoService.Add(state, "看牙");
        TodoService.SetKind(state, meeting.Id, TodoItemKind.Event);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var boxes = FindVisualChildren<CheckBox>(window)
                .Where(x => x.IsVisible)
                .Select(x => x.DataContext)
                .ToList();
            Assert(boxes.Count == 1 && ReferenceEquals(boxes[0], todo),
                "只有待办应显示勾选框，倒数日与行程不应显示");
            Assert(FindVisualChildren<TextBlock>(window).Any(x => x.IsVisible && x.Text == "还剩 15 天"),
                "倒数日行应显示剩余天数");
            Assert(FindVisualChildren<TextBlock>(window).Any(x => x.IsVisible && x.Text == "0/1 已完成"),
                "完成计数不应包含倒数日");
            Assert(TodoWidgetWindow.CompletionSummary([deadline]) == "1 项倒数日",
                "只有倒数日时应显示倒数日数");
            Assert(TodoWidgetWindow.CompletionSummary([meeting, deadline]) == "1 项行程、1 项倒数日",
                "行程与倒数日应分别计数");

            var today = new DateTime(2026, 11, 5);
            Assert(TodoWidgetWindow.TryParseTargetDate("2026-12-31", out var parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受完整日期");
            Assert(TodoWidgetWindow.TryParseTargetDate("2026/12/31", out parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受斜杠完整日期");
            Assert(TodoWidgetWindow.TryParseTargetDate("2026年12月31日", out parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受中文完整日期");
            Assert(TodoWidgetWindow.TryParseTargetDate("12/31", out parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受月/日缩写");
            Assert(TodoWidgetWindow.TryParseTargetDate("12月31日", out parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受中文月日");
            Assert(TodoWidgetWindow.TryParseTargetDate("12／31", out parsed, today)
                && parsed == new DateTime(2026, 12, 31), "应接受全角分隔符");
            Assert(TodoWidgetWindow.TryParseTargetDate("1-1", out parsed, today)
                && parsed == new DateTime(2027, 1, 1), "已过的月日应滚动到明年");
            Assert(TodoWidgetWindow.TryParseTargetDate("  ", out parsed, today) && parsed is null,
                "留空应清除目标日期");
            Assert(!TodoWidgetWindow.TryParseTargetDate("24-12-31", out _, today),
                "两位年份不应当作公元24年");
            Assert(!TodoWidgetWindow.TryParseTargetDate("13月40日", out _, today), "非法日期不应提交");
            Assert(TodoWidgetWindow.TryParseTargetDate("2月29日", out parsed, today)
                && parsed == new DateTime(2028, 2, 29), "月日缩写应找到下一个有效闰日");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoTextContextMenu()
    {
        var state = new TodoWidgetState();
        var item = TodoService.Add(state, "正文菜单测试");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var text = FindVisualChildren<TextBox>(Require<ItemsControl>(window, "TodoList"))
                .Single(box => ReferenceEquals(box.DataContext, item));
            var menu = text.ContextMenu;
            Assert(menu is not null, "事项正文必须有事项菜单，不能回退到文本框默认编辑菜单");
            var handle = new WindowInteropHelper(window).Handle;
            TopBarWindowTests.ForceForeground(handle);
            text.Focus();
            PumpUntil(() => text.IsKeyboardFocused && DockNativeMethods.GetForegroundWindow() == handle,
                "正文菜单测试需要前台窗口和输入焦点");
            Assert(ShellSurfaceNativeMethods.SendChord(Array.Empty<ushort>(), 0x5D), "系统应接受菜单键");
            PumpUntil(() => menu!.IsOpen, "正文菜单键应打开事项菜单");
            Assert(ReferenceEquals(menu!.DataContext, item), "菜单必须操作当前事项");
            var deadline = menu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, "设置截止时间…"));
            var countdown = menu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, "设为倒数日"));
            Assert(deadline.IsVisible && countdown.IsVisible, "正文菜单应显示截止时间与倒数日入口");
            var editing = menu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, "编辑文本"));
            Assert(editing.Items.OfType<MenuItem>().Select(x => x.Command)
                .SequenceEqual(new RoutedCommand[] { ApplicationCommands.Cut, ApplicationCommands.Copy,
                    ApplicationCommands.Paste, ApplicationCommands.SelectAll })
                && editing.Items.OfType<MenuItem>().All(x => ReferenceEquals(x.CommandTarget, text)),
                "正文菜单应保留四项文本编辑命令并指向当前文本框");
            menu.IsOpen = false;
            deadline.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(window.DeadlinePopup?.IsOpen == true, "菜单入口应实际打开截止时间设置");
            FindVisualChildren<Button>(window.DeadlinePopup!.Child).Single(x => Equals(x.Content, "取消"))
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(item.DeadlineDate is null && item.Kind == TodoItemKind.Todo, "取消应保留原事项");
            menu.PlacementTarget = text;
            menu.IsOpen = true;
            Pump();
            menu.IsOpen = false;
            countdown.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(window.DeadlinePopup?.IsOpen == true, "倒数日菜单应打开目标时间设置");
            FindVisualChildren<Button>(window.DeadlinePopup!.Child).Single(x => Equals(x.Content, "取消"))
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(item.Kind == TodoItemKind.Todo, "取消倒数日设置不能转换事项类型");

            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var cell = Require<ItemsControl>(window, "WeekRows").Items.OfType<WeekRowView>()
                .SelectMany(row => row.Days).Single(day => day.Date == DateTime.Today);
            var calendarRow = FindVisualChildren<Border>(window).First(x => ReferenceEquals(x.DataContext, item)
                && x.ContextMenu is not null && x.IsVisible);
            calendarRow.ContextMenu!.PlacementTarget = calendarRow;
            calendarRow.ContextMenu.IsOpen = true;
            Pump();
            Assert(calendarRow.ContextMenu.Items.OfType<MenuItem>().Any(x => x.IsVisible
                && Equals(x.Header, "设置截止时间…")), "周历事项菜单也应保留截止时间入口");
            calendarRow.ContextMenu.IsOpen = false;
            Pump();
            typeof(TodoWidgetWindow).GetMethod("OpenDayPeek",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [cell, null]);
            Pump();
            var peekText = FindVisualChildren<TextBox>(window).Single(x => x.Name == "PeekText"
                && ReferenceEquals(x.DataContext, item));
            var peekRow = FindVisualChildren<Border>(window).Single(x => x.Name == "PeekRowBorder"
                && ReferenceEquals(x.DataContext, item));
            Assert(peekText.ContextMenu is not null && ReferenceEquals(peekText.ContextMenu, peekRow.ContextMenu),
                "当日详情正文也应复用事项菜单");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoDeadlineEditor()
    {
        var state = new TodoWidgetState();
        var item = TodoService.Add(state, "提交报告");
        TodoService.SetCompleted(state, item.Id, true);
        var completedAt = item.CompletedDate;
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.OpenDeadlineEditor(item, convertToCountdown: true);
            Pump();
            var popup = window.DeadlinePopup!;
            Assert(popup.IsOpen, "设置窗口应保持打开");
            ClickAction(popup, "取消");
            Assert(item.Kind == TodoItemKind.Todo && item.IsCompleted && item.CompletedDate == completedAt,
                "取消转换不应改变类型、完成状态和时间戳");
            window.OpenDeadlineEditor(item, convertToCountdown: true);
            Pump();
            popup = window.DeadlinePopup!;
            FindVisualChildren<DatePicker>(popup.Child).Single().RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(popup.Child)!, 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert(!popup.IsOpen && item.Kind == TodoItemKind.Todo && item.IsCompleted, "Esc 应取消且保持原状态");

            TodoService.SetCompleted(state, item.Id, false);
            Pump();
            window.OpenDeadlineEditor(item);
            Pump();
            popup = window.DeadlinePopup!;
            var picker = FindVisualChildren<DatePicker>(popup.Child).Single();
            picker.IsDropDownOpen = true;
            Pump();
            Assert(popup.IsOpen && picker.IsDropDownOpen, "打开内嵌日历不应关闭截止时间编辑器");
            picker.SelectedDate = DateTime.Today.AddDays(2);
            picker.IsDropDownOpen = false;
            Pump();
            Assert(popup.IsOpen, "选择日历日期后编辑器应继续保留");
            picker.Text = "2026-13-40";
            ClickAction(popup, "确定");
            Assert(popup.IsOpen && item.DeadlineDate is null, "非法日期不应回退后悄悄保存旧日期");
            picker.IsDropDownOpen = true;
            Pump();
            picker.SelectedDate = DateTime.Today.AddDays(2);
            picker.IsDropDownOpen = false;
            FindVisualChildren<CheckBox>(popup.Child).Single().IsChecked = true;
            var time = FindVisualChildren<TextBox>(popup.Child).Single(x => System.Windows.Automation.AutomationProperties.GetName(x) == "截止时间");
            time.Text = "25:61";
            ClickAction(popup, "确定");
            Assert(popup.IsOpen && item.DeadlineDate is null, "非法时间应保留编辑且不写入");
            time.Text = "14：30";
            Pump();
            if (Environment.GetEnvironmentVariable("BINGLAN_TODO_CAPTURE") is { Length: > 0 } capture)
            {
                CaptureElement((FrameworkElement)popup.Child, Path.Combine(capture, "editor.png"));
            }
            ClickAction(popup, "确定");
            Assert(item.Kind == TodoItemKind.Todo && item.DeadlineDate == DateTime.Today.AddDays(2)
                && item.DeadlineTime == new TimeOnly(14, 30),
                $"设置截止时间应保留待办类型并写入分钟，实际 {item.Kind} / {item.DeadlineDate} / {item.DeadlineTime}，日期 {picker.Text}/{picker.SelectedDate}，输入 {string.Join('|', FindVisualChildren<TextBox>(picker).Select(x => x.Text))}，弹窗 {popup.IsOpen}，提示 {string.Join('；', FindVisualChildren<TextBlock>(popup.Child).Select(x => x.Text))}");
            Assert(FindVisualChildren<CheckBox>(window).Any(x => x.IsVisible && ReferenceEquals(x.DataContext, item)),
                "有截止时间的待办仍应可以勾选");
            window.Width = 226;
            Pump();
            var label = FindVisualChildren<TextBlock>(window).Single(x => x.IsVisible && ReferenceEquals(x.DataContext, item) && x.Text == item.CountdownLabel);
            var editor = FindVisualChildren<TextBox>(window).Single(x => x.IsVisible && ReferenceEquals(x.DataContext, item));
            Assert(label.TranslatePoint(new Point(), window).Y >= editor.TranslatePoint(new Point(), window).Y + editor.ActualHeight - 1,
                "窄卡片的倒计时应位于事项下方");
            var notifications = 0;
            item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TodoItemState.CountdownLabel)) notifications++; };
            typeof(TodoWidgetWindow).GetMethod("TodayRefreshTimer_Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [null, EventArgs.Empty]);
            Pump();
            Assert(notifications > 0, "同一天的分钟刷新也应通知倒计时绑定");
            if (Environment.GetEnvironmentVariable("BINGLAN_TODO_CAPTURE") is { Length: > 0 } captureList)
            {
                CaptureElement(window, Path.Combine(captureList, "list.png"));
            }
            window.OpenDeadlineEditor(item);
            Pump();
            ClickAction(window.DeadlinePopup!, "清除");
            Assert(item.DeadlineDate is null && item.DeadlineTime is null, "清除应同时移除截止日期和时间");
            window.OpenDeadlineEditor(item, convertToCountdown: true);
            Pump();
            popup = window.DeadlinePopup!;
            FindVisualChildren<DatePicker>(popup.Child).Single().SelectedDate = DateTime.Today.AddDays(1);
            ClickAction(popup, "确定");
            Assert(item.Kind == TodoItemKind.Countdown && item.Date == item.DeadlineDate, "确认后才转换类型并移动到目标日");
            window.OpenDeadlineEditor(item);
            Pump();
            var pendingPopup = window.DeadlinePopup!;
            Close(window);
            Assert(!pendingPopup.IsOpen, "关闭卡片应关闭日期设置窗口");
        }
        finally
        {
            if (window.IsLoaded) Close(window);
        }

        static void ClickAction(Popup popup, string caption)
        {
            var button = FindVisualChildren<Button>(popup.Child).Single(x => Equals(x.Content, caption));
            button.Focus();
            Pump();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        static void CaptureElement(FrameworkElement element, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }
    }

    private static void TestTodoControls()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "原待办");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var title = Require<TextBox>(window, "TitleEditor");
            Assert(Near(title.FontSize, 19d) && title.FontWeight == FontWeights.Bold,
                "标题没有采用 Pogget 字体层级");
            Assert(title.IsReadOnly && !title.IsHitTestVisible,
                "普通桌面状态下标题应是拖动区域，不直接进入编辑");
            var settingsButton = FindVisualChildren<Button>(window)
                .Single(x => Equals(x.Content, "•••"));
            Assert(settingsButton.Visibility == Visibility.Collapsed,
                "普通桌面状态仍显示设置控件");
            Assert(
                !FindVisualChildren<Button>(window).Any(x =>
                    Equals(x.ToolTip, "拖动组件") || Equals(x.ToolTip, "关闭组件")) &&
                !FindVisualChildren<Thumb>(window).Any(x => Equals(x.ToolTip, "拖动调整卡片宽高")),
                "桌面卡片不应带拖动、关闭或缩放手柄");
            window.ApplySelection(true);
            Pump();
            Assert(settingsButton.Visibility == Visibility.Visible,
                "选中卡片后没有显示统一设置入口");
            window.ApplySelection(false);

            var titleCenter = title.TranslatePoint(
                new Point(title.ActualWidth / 2d, title.ActualHeight / 2d),
                window);
            Assert(window.CanStartDragAt(titleCenter), "未编辑时标题应可拖动卡片");
            Assert(window.TryBeginTitleEditAt(titleCenter), "双击标题没有进入标题编辑");
            Pump();
            Assert(
                window.IsTitleEditing && !title.IsReadOnly && title.IsHitTestVisible && title.Focusable,
                "双击标题后标题框不可编辑");
            Assert(!window.CanStartDragAt(titleCenter), "编辑标题时标题不应再拖动卡片");
            title.Text = "  直接编辑标题  ";
            PressKey(title, Key.Enter);
            Pump();
            Assert(
                !window.IsTitleEditing && title.IsReadOnly &&
                state.Title == "直接编辑标题" && title.Text == "直接编辑标题",
                "Enter 没有提交标题并结束编辑");

            PressKey(title, Key.F2);
            Pump();
            Assert(window.IsTitleEditing, "F2 没有进入标题编辑");
            title.Text = "放弃的标题";
            PressKey(title, Key.Escape);
            Pump();
            Assert(
                !window.IsTitleEditing && state.Title == "直接编辑标题" && title.Text == "直接编辑标题",
                "Esc 没有放弃标题修改");

            window.BeginTitleEdit();
            title.Text = "";
            window.EndTitleEdit(commit: true);
            Assert(state.Title == "待办便签", "空标题没有回退到默认标题");

            var todoCard = FindVisualChildren<Border>(window)
                .Single(x => Equals(x.Tag, "Interactive"));
            Assert(
                todoCard.CornerRadius == window.ItemCornerRadius &&
                Near(todoCard.CornerRadius.TopLeft, 8d),
                "待办卡片没有复用宿主派生圆角");
            window.WidgetCornerRadius = 3d;
            Pump();
            Assert(
                todoCard.CornerRadius == window.ItemCornerRadius &&
                Near(todoCard.CornerRadius.TopLeft, 3d * 8d / 12d),
                "待办卡片没有随外圆角同步变化");
            window.WidgetCornerRadius = WidgetAppearanceRules.DefaultCornerRadius;
            Pump();
            var checkBox = FindVisualChildren<CheckBox>(window).Single();
            checkBox.IsChecked = true;
            Pump();
            Assert(state.Items.Single().IsCompleted, "勾选框未更新完成状态");

            var add = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(state.Items.Count == 2, "新增按钮未创建待办");
            // 写入文字模拟用户已输入：空白行会在卡片失去光标（如前台被抢走）时被删除。
            state.Items.Single(x => x.Text != "原待办").Text = "新增待办";
            Pump();

            WidgetWindowBase? settingsTarget = null;
            window.OpenAppSettingsRequested += target => settingsTarget = target;
            settingsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(ReferenceEquals(settingsTarget, window),
                "设置按钮没有把当前卡片传给统一设置 App");

            var deleteButtons = FindVisualChildren<Button>(window)
                .Where(x => Equals(x.Content, "×"))
                .ToList();
            Assert(deleteButtons.Count == 2, "每条待办都应有自己的删除按钮");
            Assert(
                deleteButtons.All(x => x.ActualWidth >= 32d && x.ActualHeight >= 32d),
                "待办删除按钮的点击区域小于 32 DIP");
            deleteButtons.Single(x => x.DataContext is TodoItemState { Text: "原待办" })
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(
                state.Items.Count == 1 && state.Items[0].Text != "原待办",
                "“×”没有只删除所在的整条待办");
            SavePreview(window, Path.Combine(Path.GetTempPath(), "BingLan-TodoPreview.png"));
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestAccessibilityAndKeyboardNavigation()
    {
        TestTodoAccessibility();
        TestFileBoxAccessibility();
        TestSettingsAccessibility();
    }

    private static void TestTodoDefaultCarryOver()
    {
        var state = new TodoWidgetState();
        var yesterday = DateTime.Today.AddDays(-1);
        var item = TodoService.Add(state, "昨日未完成事项", yesterday);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            var checkbox = FindVisualChildren<CheckBox>(list)
                .Single(control => control.IsVisible && ReferenceEquals(control.DataContext, item));
            checkbox.IsChecked = true;
            Pump();
            Assert(!list.Items.Contains(item), "完成后应从今日列表移除昨天的未完成事项");
            Assert(item.IsCompleted && TodoService.ItemsForDate(state, yesterday).Contains(item),
                "完成后应保留事项在原日历日期的记录");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoTodayCalendarMapping()
    {
        var state = new TodoWidgetState { CarryOverIncomplete = false };
        var yesterdayOpen = TodoService.Add(state, "昨日未完成任务", DateTime.Today.AddDays(-1));
        var yesterdayCompleted = TodoService.Add(state, "昨日完成任务", DateTime.Today.AddDays(-1));
        yesterdayCompleted.IsCompleted = true;
        TodoService.StampCompletion(yesterdayCompleted);
        var first = TodoService.Add(state, "今天的第一项", DateTime.Today);
        var second = TodoService.Add(state, "今天的第二项", DateTime.Today);
        var tomorrow = TodoService.Add(state, "明天的任务", DateTime.Today.AddDays(1));
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            List<Guid> TodayOrder() => list.Items.OfType<TodoItemState>()
                .Where(x => TodoService.BelongsToTodayList(x, DateTime.Today)
                    && list.ItemContainerGenerator.ContainerFromItem(x) is UIElement row
                    && row.Visibility == Visibility.Visible)
                .Select(x => x.Id).ToList();
            Assert(TodayOrder().SequenceEqual([first.Id, second.Id]),
                "重新打开列表时，昨日完成和未完成任务均不得出现在今日列表");
            Assert(
                TodoService.ItemsForDate(state, DateTime.Today.AddDays(-1)).Select(x => x.Id)
                    .SequenceEqual([yesterdayOpen.Id, yesterdayCompleted.Id]),
                "昨日任务应保留在昨日周历，供后续重新安排");

            var viewMode = Require<Button>(window, "ViewModeButton");
            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var weekHost = Require<Grid>(window, "WeekHost");
            var weeklyFirstCheck = FindVisualChildren<CheckBox>(weekHost)
                .First(cb => cb.IsVisible && cb.DataContext is TodoItemState item && item.Id == first.Id);
            weeklyFirstCheck.IsChecked = true;
            Pump();
            Assert(first.IsCompleted && TodoService.ItemsForDate(state, DateTime.Today).Any(x => x.Id == first.Id && x.IsCompleted),
                "周历勾选应修改今日列表使用的同一任务记录");

            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(TodayOrder().SequenceEqual([second.Id, first.Id]),
                "从周历切回今日列表后应反映周历勾选后的完成排序");
            foreach (var item in new[] { first, second })
            {
                if (list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement row)
                {
                    throw new InvalidOperationException("今日列表应生成可见任务行");
                }
                var renderedText = FindVisualChildren<TextBox>(row).Single().Text;
                Assert(renderedText == item.Text,
                    $"今日列表行文本与任务记录不一致：期望 {item.Text}，实际 {renderedText}");
            }

            var previewPath = Environment.GetEnvironmentVariable("BINGLAN_TODO_ORDER_PREVIEW");
            if (!string.IsNullOrWhiteSpace(previewPath))
            {
                SavePreview(window, previewPath);
            }

            var firstCheck = FindVisualChildren<CheckBox>(list)
                .First(cb => cb.DataContext is TodoItemState item && item.Id == second.Id);
            firstCheck.IsChecked = true;
            Pump();
            Assert(TodayOrder().SequenceEqual([first.Id, second.Id]),
                "列表新勾选的任务应移动到今日已完成区末尾");
            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(
                FindVisualChildren<CheckBox>(weekHost)
                    .Any(cb => cb.IsVisible && cb.DataContext is TodoItemState item && item.Id == second.Id && cb.IsChecked == true),
                "列表勾选应立即映射到周历今天格");
            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var secondListCheck = FindVisualChildren<CheckBox>(list)
                .First(cb => cb.DataContext is TodoItemState item && item.Id == second.Id);
            secondListCheck.IsChecked = false;
            Pump();
            Assert(TodayOrder().SequenceEqual([second.Id, first.Id]),
                "取消完成应将任务移回未完成区末尾");

            var add = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var added = state.Items.Single(x => x.Id != first.Id && x.Id != second.Id
                && x.Id != yesterdayOpen.Id && x.Id != yesterdayCompleted.Id && x.Id != tomorrow.Id);
            Assert(added.Date == DateTime.Today && TodoService.ItemsForDate(state, DateTime.Today).Any(x => x.Id == added.Id),
                "今日列表新增任务应写入今天日期并映射到周历今天格");
            // 模拟用户已在新行输入文字；没写内容的空白行在光标离开后会被删除。
            added.Text = "新增的任务";
            Assert(TodayOrder().SequenceEqual([second.Id, added.Id, first.Id]),
                "列表新增未完成任务应排在今日已完成任务之前");

            // 模拟午夜刷新：当前列表的任务改为昨天，明日任务改为今天；刷新后旧行必须折叠，新行必须出现。
            first.Date = DateTime.Today.AddDays(-1);
            second.Date = DateTime.Today.AddDays(-1);
            added.Date = DateTime.Today.AddDays(-1);
            typeof(TodoWidgetWindow)
                .GetField("_todayScopeDate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(window, DateTime.Today.AddDays(-1));
            tomorrow.Date = DateTime.Today;
            typeof(TodoWidgetWindow)
                .GetMethod("TodayRefreshTimer_Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [null, EventArgs.Empty]);
            Pump();
            Assert(TodayOrder().SequenceEqual([tomorrow.Id])
                    && list.Items.Count == 1
                    && list.ItemContainerGenerator.ContainerFromItem(first) is null
                    && list.ItemContainerGenerator.ContainerFromItem(added) is null
                    && list.ItemContainerGenerator.ContainerFromItem(tomorrow) is UIElement tomorrowRow
                    && tomorrowRow.Visibility == Visibility.Visible,
                "跨天刷新后旧日期行必须移出今日切片，只有新当天日期行显示");

            var clear = Require<Button>(window, "ClearCompletedButton");
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(state.Items.Any(x => x.Id == yesterdayCompleted.Id),
                "清理今日已完成不得删除历史日期的已完成任务");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoTodayListDragReorder()
    {
        var state = new TodoWidgetState();
        var first = TodoService.Add(state, "第一条普通待办", DateTime.Today);
        var second = TodoService.Add(state, "第二条普通待办", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        try
        {
            ShowAndPump(window);
            var list = Require<ItemsControl>(window, "TodoList");
            Assert(list.Items.Cast<TodoItemState>().Select(x => x.Id).SequenceEqual([first.Id, second.Id]),
                "初始今日列表顺序应为第一条在前、第二条在后");

            const System.Reflection.BindingFlags Private =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var secondContainer = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(second);
            typeof(TodoWidgetWindow).GetField("_peekDragList", Private)!.SetValue(window, list);
            typeof(TodoWidgetWindow).GetField("_peekDragCell", Private)!.SetValue(window, null);
            typeof(TodoWidgetWindow).GetField("_peekDragItem", Private)!.SetValue(window, second);
            typeof(TodoWidgetWindow).GetField("_peekDragContainer", Private)!.SetValue(window, secondContainer);
            typeof(TodoWidgetWindow).GetMethod("ArmPeekDrag", Private)!.Invoke(window, null);
            var pressPoint = secondContainer.TranslatePoint(new Point(60, 10), list);
            typeof(TodoWidgetWindow).GetField("_peekPressPoint", Private)!.SetValue(window, pressPoint);
            var draggingValue = Enum.Parse(
                typeof(TodoWidgetWindow).GetNestedType("PeekDragPhase", Private)!,
                "Dragging");
            typeof(TodoWidgetWindow).GetField("_peekDragPhase", Private)!.SetValue(window, draggingValue);
            typeof(TodoWidgetWindow).GetMethod("DoPeekDragMove", Private)!
                .Invoke(window, [new Point(60, 10 - secondContainer.ActualHeight)]);
            typeof(TodoWidgetWindow).GetMethod("SettlePeekDrag", Private)!.Invoke(window, null);
            Pump();

            Assert(state.Items.Select(x => x.Id).SequenceEqual([second.Id, first.Id])
                    && list.Items.Cast<TodoItemState>().Select(x => x.Id).SequenceEqual([second.Id, first.Id]),
                "普通今日待办拖拽松手后可见列表切片与持久化顺序应立即同步翻转");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestHighContrastThemeSwitch()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState());
        var note = new NoteWidgetWindow(new NoteWidgetState());
        using var sampler = new WindowsPerformanceSamplingService();
        var information = new InformationWidgetWindow(
            new InformationWidgetState(),
            sampler,
            new WeatherService());
        var fileBox = new FileBoxWindow(new FileBoxState());
        var settings = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { });
        var appearancePanel = new WidgetAppearancePanel();
        var appearanceHost = new Window
        {
            Content = appearancePanel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false
        };
        var widgetWindows = new WidgetWindowBase[] { todo, note, information, fileBox };

        try
        {
            foreach (var window in widgetWindows)
            {
                ShowAndPump(window);
            }
            ShowAndPump(settings);
            ShowAndPump(appearanceHost);

            AccessibilityThemeManager.SetHighContrastForTesting(true);
            Pump();
            Assert(AccessibilityThemeManager.IsHighContrastEnabled,
                "模拟高对比度没有激活统一主题状态");
            AssertThemeResourcesOpaque();
            foreach (var window in widgetWindows)
            {
                AssertWidgetHighContrast(window);
                AssertVisibleBrushesOpaque(window, window.GetType().Name);
            }
            AssertSettingsHighContrast(settings);
            AssertVisibleBrushesOpaque(settings, "设置窗口");
            AssertVisibleBrushesOpaque(appearancePanel, "外观面板");
            SavePreview(
                todo,
                Path.Combine(Path.GetTempPath(), "BingLan-HighContrast-Todo.png"));
            SaveElementPreview(
                settings.Content as FrameworkElement ??
                    throw new InvalidOperationException("设置窗口内容不可用于高对比度截图"),
                settings.Background,
                Path.Combine(Path.GetTempPath(), "BingLan-HighContrast-Settings.png"));

            if (!SystemParameters.HighContrast)
            {
                AccessibilityThemeManager.SetHighContrastForTesting(false);
                Pump();
                Assert(!AccessibilityThemeManager.IsHighContrastEnabled,
                    "退出模拟高对比度后统一主题状态没有恢复");
                AssertAppearanceBrush(
                    todo.WidgetBackgroundBrush,
                    Color.FromArgb(168, 255, 255, 255),
                    SystemColors.WindowColor,
                    "退出高对比度后的待办主体材质");
                AssertAppearanceBrush(
                    todo.WidgetHeaderBrush,
                    Color.FromArgb(247, 91, 155, 213),
                    SystemColors.ControlColor,
                    "退出高对比度后的待办标题材质");
                AssertBrushColor(
                    settings.Background,
                    settings.IsBackdropActive ? Colors.Transparent : Color.FromRgb(243, 246, 250),
                    "退出高对比度后的设置背景（Mica 时透明，否则为冰蓝页面色）");
                AssertResourceBrushColor(
                    "SettingsPanelBorderBrush",
                    Color.FromRgb(226, 232, 240));
                AssertResourceBrushColor(
                    "AppearanceInputTextBrush",
                    Color.FromRgb(36, 49, 70));
                Assert(
                    todo.BackdropResult.Detail.Contains("半透明材质", StringComparison.Ordinal),
                    "退出高对比度后组件没有恢复半透明材质说明");
            }
        }
        finally
        {
            AccessibilityThemeManager.RestoreSystemModeForTesting();
            foreach (var window in widgetWindows)
            {
                if (PresentationSource.FromVisual(window) is not null)
                {
                    Close(window);
                }
            }
            if (settings.IsVisible)
            {
                settings.Close();
            }
            if (appearanceHost.IsVisible)
            {
                appearanceHost.Close();
            }
            Pump();
        }
    }

    private static void TestTodoAccessibility()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "检查今日计划");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.ApplySelection(true);
            Pump();
            var buttons = FindVisibleChildren<Button>(window).ToList();
            var expectedOrder = new Control[]
            {
                buttons.Single(button => Equals(button.ToolTip, "设置")),
                buttons.Single(button => Equals(button.ToolTip, "新增待办")),
                FindVisibleChildren<CheckBox>(window).Single(),
                FindVisibleChildren<TextBox>(window).Single(textBox => textBox.Name != "TitleEditor"),
                buttons.Single(button => Equals(button.ToolTip, "删除待办")),
                buttons.Single(button => Equals(button.Content, "隐藏已完成"))
            };
            AssertAccessibleControls(window, "待办组件");
            AssertTabOrderContains(window, expectedOrder, "待办组件");
            ReportDpi(window, "待办组件");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestFileBoxAccessibility()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-a11y-file-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var path = Path.Combine(temp, "键盘测试.txt");
        File.WriteAllText(path, "accessibility");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [path]);
        var window = new FileBoxWindow(state);
        ShowAndPump(window);
        try
        {
            window.ApplySelection(true);
            PumpUntil(
                () => Require<ItemsControl>(window, "FileList").Items.Count == 1,
                "文件盒无障碍测试项没有生成");
            var tile = FindVisualChildren<Button>(window)
                .Single(button => button.DataContext is FileBoxWindow.FileTile);
            Assert(tile.Focusable, "文件映射卡片不能通过键盘聚焦");
            var tilePeer = UIElementAutomationPeer.CreatePeerForElement(tile) ??
                throw new InvalidOperationException("文件映射卡片没有 UI Automation Peer");
            Assert(
                tilePeer.GetPattern(PatternInterface.Invoke) is not null,
                "文件映射卡片没有向屏幕阅读器提供调用操作");

            var buttons = FindVisualChildren<Button>(window).ToList();
            var expectedOrder = new Control[]
            {
                Require<Button>(window, "AddButton"),
                Require<Button>(window, "SortButton"),
                buttons.Single(button => Equals(button.ToolTip, "设置")),
                tile,
                Require<Button>(window, "AutoOrganizeButton")
            };
            AssertAccessibleControls(window, "桌面分组盒");
            AssertTabOrderContains(window, expectedOrder, "桌面分组盒");
            ReportDpi(window, "桌面分组盒");
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestSettingsAccessibility()
    {
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { });
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        ShowAndPump(window);
        try
        {
            var navigation = Require<ListBox>(window, "SettingsNavigationList");
            ListBoxItem SelectNav(string tag)
            {
                var item = navigation.Items.OfType<ListBoxItem>()
                    .First(candidate => Equals(candidate.Tag, tag));
                navigation.SelectedItem = item;
                Pump();
                return item;
            }

            AssertAccessibleControls(window, "设置-桌面方案页");

            var layoutNavigationItem = SelectNav("Appearance");
            AssertAccessibleControls(window, "设置-外观主题页");
            AssertTabOrderContains(
                window,
                [
                    layoutNavigationItem,
                    Require<RadioButton>(window, "GlassLightRadio")
                ],
                "设置-外观主题页");
            Require<RadioButton>(window, "AppearanceLayoutTabRadio").IsChecked = true;
            Pump();
            AssertTabOrderContains(
                window,
                [
                    Require<Button>(window, "ApplyLayoutButton"),
                    Require<RadioButton>(window, "QuietInformationPresetRadio")
                ],
                "设置-外观主题布局页");

            _ = SelectNav("Modules");
            AssertAccessibleControls(window, "设置-桌面模块网格页");
            window.ShowComponentSettings(DesktopComponentKind.TimeDate);
            Pump();
            AssertAccessibleControls(window, "设置-桌面卡片详情页");
            AssertTabOrderContains(
                window,
                [
                    Require<CheckBox>(window, "SelectedComponentVisibleCheckBox"),
                    Require<CheckBox>(window, "SelectedComponentLockedCheckBox"),
                    Require<TextBox>(window, "GreetingNameEditor"),
                    Require<CheckBox>(window, "Use24HourClockCheckBox")
                ],
                "设置-桌面卡片内容页");
            Require<RadioButton>(window, "ComponentLookTabRadio").IsChecked = true;
            Pump();
            AssertTabOrderContains(
                window,
                [
                    Require<Slider>(window, "SelectedComponentFontScaleSlider"),
                    Require<TextBox>(window, "SelectedComponentTextColorEditor"),
                    Require<TextBox>(window, "SelectedComponentBackgroundColorEditor"),
                    Require<Slider>(window, "SelectedComponentOpacitySlider"),
                    Require<Slider>(window, "SelectedComponentCornerRadiusSlider"),
                    Require<TextBox>(window, "SelectedComponentWidthEditor"),
                    Require<TextBox>(window, "SelectedComponentHeightEditor")
                ],
                "设置-桌面卡片外观页");

            window.ShowSettingsPage("Dock");
            Pump();
            AssertAccessibleControls(window, "设置-冰蓝 Dock 子页");
            window.ShowSettingsPage("Taskbar");
            Pump();
            AssertAccessibleControls(window, "设置-Windows 任务栏子页");
            window.ShowSettingsPage("Launcher");
            Pump();
            AssertAccessibleControls(window, "设置-冰蓝总览子页");
            _ = SelectNav("General");
            AssertAccessibleControls(window, "设置-通用设置页");
            Require<RadioButton>(window, "GeneralBackupTabRadio").IsChecked = true;
            Pump();
            AssertAccessibleControls(window, "设置-备份与诊断标签");

            // 键盘上下键在 4 项精简导航间移动时跳过不可点击的分隔线。
            var lastMainNav = SelectNav("Appearance");
            lastMainNav.Focus();
            Pump();
            PressKey(navigation, Key.Down);
            Pump();
            Assert(navigation.SelectedItem is ListBoxItem { Tag: "General" },
                "外观主题按 ↓ 应跳过分隔线落到通用设置");
            PressKey(navigation, Key.Up);
            Pump();
            Assert(navigation.SelectedItem is ListBoxItem { Tag: "Appearance" },
                "通用设置按 ↑ 应跳过分隔线回到外观主题");

            ReportDpi(window, "设置窗口");
            ReportHighContrast();
        }
        finally
        {
            window.Close();
            Pump();
        }
    }

    private static void TestNativeHitTesting()
    {
        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 150, Top = 120, Width = 310, Height = 360 }
        };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.SetWidgetTitleFontFamily("Segoe UI");
            window.SetWidgetTitleFontBold(false);
            window.SetWidgetTitleFontItalic(true);
            Pump();
            var width = window.ActualWidth;
            var height = window.ActualHeight;
            // The whole surface is client area: the card moves itself, so dragging works
            // even when Windows is set to drag only a window outline.
            AssertHit(window, new Point(45, height - 28), HtClient, "空白区");
            AssertHit(window, new Point(width - 2, height / 2), HtClient, "右边缘不缩放");
            AssertHit(window, new Point(0, 0), HtTransparent, "透明左上角");
            var blank = new Point(45, height - 28);
            Assert(window.CanStartDragAt(blank), "未锁定卡片的空白区应可拖动");
            Assert(window.CanStartDragAt(new Point(width - 2, height / 2)), "未锁定卡片的边缘应可拖动");
            var addButton = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            Assert(
                !window.CanStartDragAt(addButton.TranslatePoint(new Point(4, 4), window)),
                "按钮上按下不应拖动卡片");

            var handle = new WindowInteropHelper(window).Handle;
            GetWindowRect(handle, out var before);
            Assert(window.BeginDrag(1000, 600), "未锁定卡片没有开始拖动");
            window.DragTo(1001, 601);
            Pump();
            GetWindowRect(handle, out var jitter);
            Assert(jitter.Left == before.Left && jitter.Top == before.Top, "按下后的轻微抖动不应移动卡片");
            window.DragTo(1137, 683);
            Pump();
            GetWindowRect(handle, out var moved);
            Assert(
                moved.Left == before.Left + 137 && moved.Top == before.Top + 83 &&
                moved.Right - moved.Left == before.Right - before.Left,
                $"卡片没有跟随指针移动：期望 {before.Left + 137},{before.Top + 83}，实际 {moved.Left},{moved.Top}");
            window.EndDrag();
            Pump();

            Assert(window.ResizeEdgesAt(blank) == ResizeEdges.None, "空白区应移动而不是改大小");
            Assert(
                window.ResizeEdgesAt(new Point(width - 2, height - 2)) == (ResizeEdges.Right | ResizeEdges.Bottom),
                "右下角应同时调整宽高");
            Assert(window.ResizeEdgesAt(new Point(2, height / 2)) == ResizeEdges.Left, "左边缘应调整宽度");

            GetWindowRect(handle, out var beforeResize);
            Assert(window.BeginDrag(1500, 900, ResizeEdges.Right | ResizeEdges.Bottom), "右下角没有开始调整大小");
            window.DragTo(1560, 940);
            Pump();
            GetWindowRect(handle, out var resized);
            Assert(
                resized.Left == beforeResize.Left && resized.Top == beforeResize.Top &&
                resized.Right - resized.Left == beforeResize.Right - beforeResize.Left + 60 &&
                resized.Bottom - resized.Top == beforeResize.Bottom - beforeResize.Top + 40,
                "拖动右下角应只改变宽高，左上角不动");
            window.DragTo(500, 300);
            Pump();
            GetWindowRect(handle, out var smallest);
            var dpi = VisualTreeHelper.GetDpi(window);
            Assert(
                smallest.Right - smallest.Left >= (int)Math.Floor(window.MinWidth * dpi.DpiScaleX) &&
                smallest.Bottom - smallest.Top >= (int)Math.Floor(window.MinHeight * dpi.DpiScaleY),
                "调整大小不应小于卡片的最小尺寸");
            window.EndDrag();
            Pump();
            window.CaptureState();
            Assert(Near(state.Placement.Width, window.ActualWidth), "调整后的宽度没有写回状态");

            state.IsLocked = true;
            window.ApplyPlacement(state.Placement, state.IsLocked);
            Pump();
            Assert(!window.CanStartDragAt(blank), "锁定后空白区不应拖动");
            Assert(!window.BeginDrag(1000, 600), "锁定后不应开始拖动");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestStartMenuApps()
    {
        var apps = BingLan.App.Dock.DockShortcuts.ReadStartMenuApps();
        Console.WriteLine($"信息：开始菜单中可固定的应用 {apps.Count} 个");
        Assert(apps.All(app => app.ExecutablePath is { } path
                ? File.Exists(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                : PackagedAppRules.IsPackageEntry(app.AppUserModelId) && !string.IsNullOrWhiteSpace(app.DisplayName)),
            "应用列表应包含本地程序或有名称的 Windows 包应用");
        Assert(apps.Select(app => app.ExecutablePath ?? app.AppUserModelId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == apps.Count,
            "同一个程序只应列出一次");
        Assert(!apps.Any(app => app.DisplayName.Contains("卸载") || app.DisplayName.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)),
            "卸载程序不应列出");
        Assert(apps.Any(app => app.DisplayName == "文件资源管理器"
                && string.Equals(Path.GetFileName(app.ExecutablePath), "explorer.exe", StringComparison.OrdinalIgnoreCase)),
            "应用列表应包含文件资源管理器");
    }

    // Regression for user feedback that some pinned apps never start: a shortcut that
    // only works with its arguments and working directory (AutoCAD, game launchers)
    // must keep them when pinned, and launching must honour both. cmd.exe expands
    // %CD% at run time and writes it to a file, proving it got the arguments verbatim
    // and started in the shortcut's folder.
    private static void TestPinKeepsShortcutArguments()
    {
        var directory = Path.Combine(Path.GetTempPath(), "BingLanPinArgs", Path.GetRandomFileName());
        Directory.CreateDirectory(directory);
        try
        {
            var marker = Path.Combine(directory, "launched.txt");
            // WScript.Shell saves through the ANSI code page, which cannot hold Chinese on an
            // English Windows such as the cloud test machine; the name is not under test.
            var shortcutPath = Path.Combine(directory, "program-with-arguments.lnk");
            var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
            dynamic shell = Activator.CreateInstance(shellType)!;
            var shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            shortcut.Arguments = $"/c echo %CD%>\"{marker}\"";
            shortcut.WorkingDirectory = directory;
            shortcut.Save();

            var pin = DockShortcuts.CreatePin(shortcutPath);
            Assert(pin is not null, "指向程序的快捷方式应能固定");
            Assert(pin!.Arguments == $"/c echo %CD%>\"{marker}\"", "固定项丢失了快捷方式的启动参数");
            Assert(
                string.Equals(pin.WorkingDirectory, directory, StringComparison.OrdinalIgnoreCase),
                $"固定项丢失了快捷方式的工作目录，实际：{pin.WorkingDirectory}");

            var launch = WindowCommandService.LaunchAsync(pin);
            PumpUntil(() => launch.IsCompleted, "固定项启动应在后台完成");
            var result = launch.Result;
            Assert(result.Succeeded, $"固定项启动失败：{result.Message}");
            Assert(WaitForFileContent(marker, out var content), "被固定的程序没有运行（未写出结果文件）");
            Assert(
                string.Equals(content.Trim(), directory, StringComparison.OrdinalIgnoreCase),
                $"程序没有在快捷方式的工作目录中启动，实际：{content.Trim()}");

            // Exercise the fallback directly, without changing Windows file associations.
            File.Delete(marker);
            var action = ShortcutDefaultAction.OpenAsync(shortcutPath, string.Empty, System.Diagnostics.ProcessWindowStyle.Normal);
            PumpUntil(() => action.IsCompleted, "快捷方式的默认操作应在后台完成");
            Assert(action.Result is null, $"系统默认操作打开快捷方式失败：{action.Result?.Message}");
            Assert(WaitForFileContent(marker, out var viaShortcut)
                && string.Equals(viaShortcut.Trim(), directory, StringComparison.OrdinalIgnoreCase),
                "原快捷方式的系统默认操作应保留启动参数和工作目录");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // The just-launched cmd may hold the file open for a moment; leaving a
                // temp folder behind is preferred over failing the test during cleanup.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool WaitForFileContent(string path, out string content)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (File.Exists(path))
            {
                try
                {
                    content = File.ReadAllText(path);
                    return true;
                }
                catch (IOException)
                {
                    // Still being written.
                }
            }
            Thread.Sleep(100);
        }

        content = string.Empty;
        return false;
    }

    private static void TestBundledFonts()
    {
        Assert(InstalledFontCatalog.Names.Take(InstalledFontCatalog.BundledNames.Count)
                .SequenceEqual(InstalledFontCatalog.BundledNames),
            "内置字体应排在字体列表最前面");
        foreach (var (name, file) in new[]
                 {
                     ("得意黑", "SMILEYSANS-OBLIQUE.TTF"),
                     ("Jost 极细", "JOST-200-THIN.TTF"),
                     ("Jost", "JOST-400-BOOK.TTF"),
                     ("Quicksand 细", "QUICKSAND-LIGHT.TTF")
                 })
        {
            var family = InstalledFontCatalog.Create(name);
            var weight = InstalledFontCatalog.WeightOf(name, FontWeights.Normal);
            var typeface = new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal);
            Assert(typeface.TryGetGlyphTypeface(out var glyphs), $"{name} 没有加载到字形");
            Assert(
                string.Equals(Path.GetFileName(glyphs.FontUri.LocalPath), file, StringComparison.OrdinalIgnoreCase),
                $"{name} 应来自 {file}，实际 {glyphs.FontUri}");
        }
        Assert(InstalledFontCatalog.WeightOf("Jost 极细", FontWeights.Bold) == FontWeights.ExtraLight
            && InstalledFontCatalog.WeightOf("Segoe UI", FontWeights.Bold) == FontWeights.Bold,
            "内置字体带自己的字重，系统字体用调用方的字重");

        var card = new TodoWidgetWindow(new TodoWidgetState());
        ShowAndPump(card);
        try
        {
            card.SetWidgetTitleFontFamily("得意黑");
            card.SetWidgetTitleFontBold(false);
            Pump();
            var title = Require<TextBox>(card, "TitleEditor");
            Assert(new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch)
                    .TryGetGlyphTypeface(out var titleGlyphs)
                && titleGlyphs.CharacterToGlyphMap.ContainsKey('冰'),
                "卡片标题选用得意黑后应能显示中文");
        }
        finally
        {
            Close(card);
        }
    }

    private static void TestAppPickerKeepsAppUsable()
    {
        var card = new TodoWidgetWindow(new TodoWidgetState());
        ShowAndPump(card);
        IReadOnlyList<DockPinnedApp>? chosen = null;
        AppPickerDialog.Open(null, [], apps => chosen = apps);
        Pump();
        var picker = System.Windows.Application.Current.Windows.OfType<AppPickerDialog>().Single();
        try
        {
            Assert(card.IsEnabled, "应用列表打开时卡片不应被禁用");
            AppPickerDialog.Open(null, [], _ => { });
            Pump();
            Assert(System.Windows.Application.Current.Windows.OfType<AppPickerDialog>().Count() == 1,
                "重复打开应切回已开的应用列表");

            foreach (var name in new[] { "固定所选", "取消", "浏览程序文件…" })
            {
                var button = FindVisualChildren<Button>(picker).Single(candidate => Equals(candidate.Content, name));
                Assert(button.IsVisible && button.ActualHeight >= 30, $"“{name}”按钮应可见");
                var text = ((SolidColorBrush)button.Foreground).Color;
                var back = ((SolidColorBrush)button.Background).Color;
                Assert(text != back && !(text.R > 240 && text.G > 240 && text.B > 240 && back.A < 40),
                    $"“{name}”按钮的文字不应是透明底上的白字");
            }

            var search = FindVisualChildren<TextBox>(picker).Single();
            var searchText = ((SolidColorBrush)search.Foreground).Color;
            Assert(search.IsVisible && search.BorderThickness.Left >= 1 && !(searchText.R > 240 && searchText.G > 240 && searchText.B > 240),
                "搜索框应有边框且文字不是白色");

            FindVisualChildren<Button>(picker).Single(candidate => Equals(candidate.Content, "固定所选"))
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(chosen is null && picker.IsVisible, "未勾选时点击固定不应关闭列表");
        }
        finally
        {
            picker.Close();
            Close(card);
            Pump();
        }
    }

    private static void TestCardsStayBehindWindows()
    {
        var card = new TodoWidgetWindow(new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 300, Top = 300, Width = 300, Height = 300 }
        });
        var other = new Window { Left = 350, Top = 350, Width = 300, Height = 300, ShowInTaskbar = false, Title = "普通窗口" };
        ShowAndPump(other);
        ShowAndPump(card);
        try
        {
            var cardHandle = new WindowInteropHelper(card).Handle;
            var otherHandle = new WindowInteropHelper(other).Handle;
            Assert(IsAbove(otherHandle, cardHandle), "卡片显示后不应压在已打开的普通窗口上面");

            card.Activate();
            Pump();
            Assert(card.IsActive, "卡片应能被激活以接收输入");
            Assert(IsAbove(otherHandle, cardHandle), "点击卡片时卡片应固定在桌面层，不浮到普通窗口上面");
            var dialog = new Window { Left = 380, Top = 380, Width = 200, Height = 120, ShowInTaskbar = false, Owner = card, Title = "卡片对话框" };
            ShowAndPump(dialog);
            dialog.Activate();
            Pump();
            var dialogHandle = new WindowInteropHelper(dialog).Handle;
            Assert(IsAbove(dialogHandle, otherHandle), "卡片打开的对话框应显示在普通窗口上面");
            Assert(IsAbove(otherHandle, cardHandle), "对话框打开时卡片本身仍应在普通窗口下面");
            dialog.Close();
            Pump();
            other.Activate();
            Pump();
            Assert(IsAbove(otherHandle, cardHandle), "切换到其他窗口后卡片应回到下方");
        }
        finally
        {
            Close(card);
            other.Close();
            Pump();
        }
    }

    // True when `upper` is earlier than `lower` in the top-down window order.
    private static void TestDockFocusConfirmsForeground()
    {
        var source = new Window { Title = "模拟当前前台软件", Width = 360, Height = 220 };
        var target = new Window { Title = "模拟 Dock 目标软件", Width = 320, Height = 200, ShowActivated = false };
        ShowAndPump(source);
        try
        {
            ShowAndPump(target);
            var sourceHandle = new WindowInteropHelper(source).Handle;
            var targetHandle = new WindowInteropHelper(target).Handle;
            NativeMethods.GetWindowThreadProcessId(targetHandle, out var processId);
            var owners = new HashSet<uint> { processId };
            Assert(!WindowCommandService.EnsureRevealedWindowFocusedAsync(0, owners).GetAwaiter().GetResult()
                && !WindowCommandService.EnsureRevealedWindowFocusedAsync(targetHandle, new HashSet<uint> { 0 }).GetAwaiter().GetResult()
                && !WindowCommandService.EnsureRevealedWindowFocusedAsync(targetHandle, owners, new CancellationToken(true)).GetAwaiter().GetResult(),
                "托盘唤回不能把无效窗口、非目标进程或已取消的请求算作成功");
            foreach (var minimized in new[] { false, true })
            {
                if (minimized)
                {
                    target.WindowState = WindowState.Minimized;
                }
                source.Activate();
                PumpUntil(() => DockNativeMethods.GetForegroundWindow() == sourceHandle
                    && NativeMethods.IsIconic(targetHandle) == minimized, "测试窗口前台或最小化状态未就绪");

                var focus = WindowCommandService.FocusAsync(
                    new TrackedWindow(targetHandle, processId, target.Title, null, null, false, minimized),
                    restore: minimized);
                PumpUntil(() => focus.IsCompleted, "Dock 切换窗口未完成");
                Assert(focus.GetAwaiter().GetResult().Succeeded
                    && DockNativeMethods.GetForegroundWindow() == targetHandle
                    && !NativeMethods.IsIconic(targetHandle), "Dock 报告成功时目标窗口应已经可见且取得前台");
            }
            target.WindowState = WindowState.Minimized;
            source.Activate();
            PumpUntil(() => DockNativeMethods.GetForegroundWindow() == sourceHandle && NativeMethods.IsIconic(targetHandle),
                "托盘唤回测试窗口未就绪");
            var wake = WindowCommandService.EnsureRevealedWindowFocusedAsync(targetHandle, owners);
            PumpUntil(() => wake.IsCompleted, "未完成托盘唤回确认");
            Assert(wake.GetAwaiter().GetResult() && DockNativeMethods.GetForegroundWindow() == targetHandle
                && !NativeMethods.IsIconic(targetHandle), "托盘唤回应确认窗口已还原并取得前台");
            target.Hide();
            var hidden = WindowCommandService.EnsureRevealedWindowFocusedAsync(targetHandle, owners);
            PumpUntil(() => hidden.IsCompleted, "未完成隐藏窗口检查");
            Assert(!hidden.GetAwaiter().GetResult(), "仍然隐藏的窗口不能算作已唤回");
        }
        finally
        {
            target.Close();
            source.Close();
            Pump();
        }
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        for (var window = GetWindow(upper, GwHwndNext); window != 0; window = GetWindow(window, GwHwndNext))
        {
            if (window == lower)
            {
                return true;
            }
        }
        return false;
    }

    private static void TestFileBoxTilesFillRow()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tiles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var paths = Enumerable.Range(1, 6).Select(index =>
        {
            var path = Path.Combine(temp, $"文件{index}.txt");
            File.WriteAllText(path, "冰蓝");
            return path;
        }).ToArray();
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, paths);
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        ShowAndPump(window);
        try
        {
            PumpUntil(
                () => Enumerable.Range(0, 6).All(index => list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement),
                "分组盒图标容器未生成");
            var tiles = Enumerable.Range(0, 6)
                .Select(index => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(index)!)
                .ToArray();
            var lefts = tiles.Select(tile => Math.Round(tile.TranslatePoint(new Point(), list).X)).ToArray();
            var columns = lefts.Distinct().Count();
            var rowRight = tiles.Max(tile => tile.TranslatePoint(new Point(tile.ActualWidth, 0), list).X);
            Assert(columns == 5, $"默认宽度的分组盒应排成 5 列，实际 {columns} 列");
            Assert(
                Math.Abs(rowRight - list.ActualWidth) < 1d,
                $"整行图标应填满宽度，右侧留白 {list.ActualWidth - rowRight:0.#} DIP");

            window.Width = 300;
            Pump();
            var narrowColumns = tiles
                .Select(tile => Math.Round(tile.TranslatePoint(new Point(), list).X))
                .Distinct()
                .Count();
            Assert(narrowColumns == 4, $"变窄后应改为 4 列，实际 {narrowColumns} 列");

            window.Height = 320;
            Pump();
            var boxCollapsedSummary = Require<TextBlock>(window, "CollapsedSummaryText");
            Assert(boxCollapsedSummary.Visibility == Visibility.Collapsed, "展开状态下分组盒不应显示折叠摘要");
            window.SetCollapsed(true);
            Pump();
            Assert(state.IsCollapsed && Math.Abs(window.ActualHeight - 48) < 1 && !list.IsVisible,
                "折叠后分组盒只剩标题条");
            Assert(boxCollapsedSummary.Visibility == Visibility.Visible
                && boxCollapsedSummary.Text == $"{state.Items.Count} 项"
                && !boxCollapsedSummary.Text.Contains("文件", StringComparison.Ordinal),
                "折叠后分组盒标题右侧应仅显示条目数量摘要");
            Assert(Require<Button>(window, "AddButton").Visibility == Visibility.Collapsed
                && Require<Button>(window, "SortButton").Visibility == Visibility.Collapsed,
                "折叠后分组盒应隐藏添加与排序按钮");
            window.SetCollapsed(false);
            Pump();
            Assert(!state.IsCollapsed && Math.Abs(window.ActualHeight - 320) < 1 && list.IsVisible,
                "展开后恢复折叠前的高度");
            Assert(boxCollapsedSummary.Visibility == Visibility.Collapsed
                && Require<Button>(window, "AddButton").Visibility == Visibility.Visible
                && Require<Button>(window, "SortButton").Visibility == Visibility.Visible,
                "展开后分组盒应隐藏折叠摘要并恢复添加与排序按钮");
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestNewCardKeepsAppBrushes()
    {
        var resources = System.Windows.Application.Current.Resources;
        var original = resources["DockSurfaceBrush"];
        var custom = new SolidColorBrush(Color.FromArgb(0x2B, 0x12, 0x34, 0x56));
        resources["DockSurfaceBrush"] = custom;
        var card = new TodoWidgetWindow(new TodoWidgetState());
        try
        {
            Assert(ReferenceEquals(resources["DockSurfaceBrush"], custom),
                "新建卡片后 Dock 底色不应被重置为默认");
        }
        finally
        {
            card.CanClose = true;
            card.Close();
            resources["DockSurfaceBrush"] = original;
        }
    }

    private static void TestQuickPlaces()
    {
        var window = new QuickPlacesWindow();
        ShowAndPump(window);
        try
        {
            var names = FindVisualChildren<Button>(window)
                .Select(button => System.Windows.Automation.AutomationProperties.GetName(button))
                .ToArray();
            Assert(names.SequenceEqual(["此电脑", "桌面", "文档", "下载", "图片", "回收站"]),
                $"快捷入口应依次是六个系统位置，实际：{string.Join("、", names)}");
            var component = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.QuickLaunch);
            component.FontScale = 1.5;
            component.CornerRadius = 20;
            component.Appearance.TextColor = "#FF8800";
            window.ApplyComponent(component);
            Pump();
            var surface = ((Grid)window.Content).Children.OfType<Border>().Single();
            Assert(ReferenceEquals(surface.BorderBrush, window.WidgetBorderBrush)
                && surface.BorderThickness == new Thickness(1)
                && surface.CornerRadius == new CornerRadius(component.CornerRadius)
                && !surface.IsHitTestVisible,
                "快捷入口描边应跟随共享材质与卡片圆角，且不拦截图标操作");
            var first = FindVisualChildren<Button>(window).First();
            Assert(Math.Abs(first.FontSize - 33) < 0.01
                && first.Foreground is SolidColorBrush { Color: { R: 0xFF, G: 0x88, B: 0x00 } },
                "快捷入口图标应跟随组件的字号缩放和文字颜色");

            double ShownWidth() => first.TransformToAncestor(window)
                .TransformBounds(new Rect(0, 0, first.ActualWidth, first.ActualHeight)).Width;
            window.Width = 300;
            window.Height = 60;
            Pump();
            var small = ShownWidth();
            window.Width = 600;
            window.Height = 120;
            Pump();
            Assert(ShownWidth() > small * 1.6, "放大卡片后图标应跟着变大");

            window.SetItems(
            [
                new QuickPlaceState { Icon = "music", Name = "网易云音乐", Target = @"C:\Apps\cloudmusic.exe" },
                new QuickPlaceState { Icon = "downloads", Name = "下载", Target = @"F:\Downloads" }
            ]);
            Pump();
            var custom = FindVisualChildren<Button>(window).ToArray();
            Assert(custom.Length == 2
                && System.Windows.Automation.AutomationProperties.GetName(custom[0]) == "网易云音乐"
                && Equals(custom[1].Tag, @"F:\Downloads")
                && Math.Abs(custom[0].FontSize - 33) < 0.01,
                "快捷入口应按自定义列表显示，并保留字号缩放");
            Assert(QuickPlacesWindow.Resolve("known:downloads") is { Length: > 0 }
                && QuickPlacesWindow.Resolve(@"F:\Downloads") == @"F:\Downloads",
                "系统文件夹在点击时查找，自定义路径原样打开");

            var lightComponent = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.QuickLaunch);
            window.ApplyStyle(new DesktopStyleState { Glass = GlassMode.Light, CardShadow = CardShadow.None });
            window.ApplyComponent(lightComponent);
            Pump();
            Assert(FindVisualChildren<Button>(window).All(button => button.Effect is null)
                && ((UIElement)window.Content).Effect is null
                && window.IconShadowEffect is null,
                "浅色玻璃默认深色图标不应带独立硬编码阴影");

            var nakedExperience = DesktopExperienceRules.CreateDefault();
            var clearTimeDate = nakedExperience.GetComponent(DesktopComponentKind.TimeDate);
            clearTimeDate.Appearance.BackgroundOpacity = WidgetAppearanceRules.MinimumBackgroundOpacity;
            clearTimeDate.Appearance.TextColor = "#FFFFFF";
            using var sampler = new WindowsPerformanceSamplingService();
            var timeWindow = new InformationWidgetWindow(
                new InformationWidgetState(),
                sampler,
                new WeatherService(),
                nakedExperience,
                DesktopComponentKind.TimeDate);
            var greetingWindow = new InformationWidgetWindow(
                new InformationWidgetState(),
                sampler,
                new WeatherService(),
                nakedExperience,
                DesktopComponentKind.Greeting);
            ShowAndPump(timeWindow);
            ShowAndPump(greetingWindow);
            try
            {
                var timeText = Require<TextBlock>(timeWindow, "TimeText");
                var dateText = Require<TextBlock>(timeWindow, "DateText");
                var greetingText = Require<TextBlock>(greetingWindow, "GreetingText");

                Assert(CountDropShadowLayers(timeText, timeWindow, out var timeShadow) == 1 && timeShadow is not null,
                    "默认时间文字沿视觉树到窗口只能有 1 层对比度阴影");
                Assert(CountDropShadowLayers(dateText, timeWindow, out var dateShadow) == 1 && dateShadow is not null,
                    "默认日期文字沿视觉树到窗口只能有 1 层对比度阴影");
                Assert(CountDropShadowLayers(greetingText, greetingWindow, out var greetingShadow) == 1 && greetingShadow is not null,
                    "默认问候语文字沿视觉树到窗口只能有 1 层对比度阴影");

                AssertSameShadowParameters(timeShadow!, dateShadow!, "日期文字阴影与时间文字一致");
                AssertSameShadowParameters(timeShadow!, greetingShadow!, "问候语文字阴影与时间文字一致");

                var clearWithSoft = new DesktopStyleState { Glass = GlassMode.Clear, CardShadow = CardShadow.Soft };
                timeWindow.ApplyStyle(clearWithSoft);
                greetingWindow.ApplyStyle(clearWithSoft);
                Pump();
                Assert(CountDropShadowLayers(timeText, timeWindow, out _) == 1
                    && CountDropShadowLayers(dateText, timeWindow, out _) == 1
                    && CountDropShadowLayers(greetingText, greetingWindow, out _) == 1,
                    "切换无底板材质时时间、日期、问候语仍只能各保留 1 层阴影");

                foreach (var cardShadow in new[] { CardShadow.None, CardShadow.Soft })
                {
                    var clearStyle = new DesktopStyleState { Glass = GlassMode.Clear, CardShadow = cardShadow };
                    var clearLook = DesktopStyleRules.ComponentLook(
                        DesktopComponentKind.QuickLaunch,
                        clearStyle,
                        QuickPlacesWindow.ClearBarOpacity);
                    var clearComponent = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.QuickLaunch);
                    clearComponent.Appearance.BackgroundColor = clearLook.BackgroundColor;
                    clearComponent.Appearance.BackgroundOpacity = clearLook.BackgroundOpacity;
                    clearComponent.Appearance.TextColor = clearLook.TextColor;
                    window.ApplyStyle(clearStyle);
                    window.ApplyComponent(clearComponent);
                    Pump();

                    Assert(
                        FindVisualChildren<Button>(window).All(button =>
                            CountDropShadowLayers(button, window, out var iconShadow) == 1
                            && iconShadow is not null
                            && MatchesShadowParameters(timeShadow!, iconShadow)),
                        $"无底板下快捷入口白线图标（CardShadow.{cardShadow}）应只有 1 层阴影且参数与裸文字完全一致");
                }

                var isolatedClearComponent = DesktopExperienceRules.CreateDefaultComponent(DesktopComponentKind.QuickLaunch);
                isolatedClearComponent.Appearance.BackgroundColor = "#FFFFFF";
                isolatedClearComponent.Appearance.BackgroundOpacity = WidgetAppearanceRules.MinimumBackgroundOpacity;
                isolatedClearComponent.Appearance.TextColor = "#FFFFFF";
                window.ApplyStyle(new DesktopStyleState { Glass = GlassMode.Light, CardShadow = CardShadow.None });
                window.ApplyComponent(isolatedClearComponent);
                Pump();
                Assert(AccessibilityThemeManager.IsHighContrastEnabled || surface.BorderThickness == new Thickness(0),
                    "快捷入口单卡无底板时应移除描边");
                Assert(
                    FindVisualChildren<Button>(window).All(button =>
                        CountDropShadowLayers(button, window, out var isolatedIconShadow) == 1
                        && isolatedIconShadow is not null
                        && MatchesShadowParameters(timeShadow!, isolatedIconShadow)),
                    "单卡无底板配白线图标同样应使用与裸文字一致的 1 层阴影");

                isolatedClearComponent.Appearance.TextColor = WidgetAppearanceRules.DefaultTextColor;
                window.ApplyComponent(isolatedClearComponent);
                Pump();
                Assert(window.IconShadowEffect is null,
                    "无底板配深色图标且全局关闭阴影时不应强加阴影");
            }
            finally
            {
                Close(greetingWindow);
                Close(timeWindow);
            }
        }
        finally
        {
            Close(window);
        }
    }

    private static int CountDropShadowLayers(
        DependencyObject leaf,
        DependencyObject root,
        out System.Windows.Media.Effects.DropShadowEffect? singleShadow)
    {
        var shadows = new List<System.Windows.Media.Effects.DropShadowEffect>();
        for (DependencyObject? current = leaf; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement element && element.Effect is System.Windows.Media.Effects.DropShadowEffect dropShadow)
            {
                shadows.Add(dropShadow);
            }
            if (ReferenceEquals(current, root))
            {
                break;
            }
        }

        singleShadow = shadows.Count == 1 ? shadows[0] : null;
        return shadows.Count;
    }

    private static bool MatchesShadowParameters(
        System.Windows.Media.Effects.DropShadowEffect expected,
        System.Windows.Media.Effects.DropShadowEffect actual) =>
        expected.Color == actual.Color
        && Math.Abs(expected.Opacity - actual.Opacity) < 0.001d
        && Math.Abs(expected.BlurRadius - actual.BlurRadius) < 0.001d
        && Math.Abs(expected.ShadowDepth - actual.ShadowDepth) < 0.001d
        && Math.Abs(expected.Direction - actual.Direction) < 0.001d;

    private static void AssertSameShadowParameters(
        System.Windows.Media.Effects.DropShadowEffect expected,
        System.Windows.Media.Effects.DropShadowEffect actual,
        string message)
    {
        Assert(
            MatchesShadowParameters(expected, actual),
            $"{message}：预期 Color={expected.Color}, Opacity={expected.Opacity:0.###}, Blur={expected.BlurRadius:0.###}, Depth={expected.ShadowDepth:0.###}, Dir={expected.Direction:0.###}；实际 Color={actual.Color}, Opacity={actual.Opacity:0.###}, Blur={actual.BlurRadius:0.###}, Depth={actual.ShadowDepth:0.###}, Dir={actual.Direction:0.###}");
    }

    private static void TestCardLeavesReservedEdge()
    {
        var area = SystemParameters.WorkArea;
        if (area.Bottom >= SystemParameters.PrimaryScreenHeight - 0.5d)
        {
            Console.WriteLine("信息：主显示器底边没有被任务栏或 Dock 占用，跳过占用边缘检查");
            return;
        }

        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = area.Left + 200, Top = area.Top + 200, Width = 300, Height = 240 }
        };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.Top = area.Bottom - 100d;
            Pump();
            Assert(window.Top + window.ActualHeight > area.Bottom + 1d, "测试卡片没有进入被占用的屏幕边缘");

            var handle = new WindowInteropHelper(window).Handle;
            SendMessage(handle, WmSettingChange, SpiSetWorkArea, 0);
            Pump();
            Assert(
                window.Top + window.ActualHeight <= area.Bottom + 1d,
                $"工作区变化后卡片仍被任务栏或 Dock 盖住：底边 {window.Top + window.ActualHeight}，工作区底边 {area.Bottom}");
            Assert(Near(window.Left, area.Left + 200d), "卡片让出底边时不应水平移动");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestHiddenCardRecoversFromLostMonitor()
    {
        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 100, Top = 100, Width = 300, Height = 240 }
        };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;

            // Park the card fully beyond every monitor, as it would sit after the monitor
            // it was on is unplugged, then hide it the way the desktop toggle does.
            NativeMethods.SetWindowPos(
                handle,
                0,
                (int)(SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth) + 300,
                100,
                300,
                240,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
            Pump();
            window.Hide();
            Pump();
            Assert(!window.IsVisible, "卡片应已隐藏");

            WindowScreenRecovery.EnsureOnScreen(window);
            Pump();

            Assert(GetWindowRect(handle, out var rect), "应能读取卡片位置");
            var recovered = MonitorCatalog.GetAll().Any(monitor =>
                monitor.WorkingArea.Left < rect.Right && rect.Left < monitor.WorkingArea.Right
                && monitor.WorkingArea.Top < rect.Bottom && rect.Top < monitor.WorkingArea.Bottom);
            Assert(recovered, "隐藏期间丢失显示器后，卡片在显示前就应被拉回工作区");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestReShownCardRecoversIntoWorkArea()
    {
        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 140, Top = 120, Width = 300, Height = 240 }
        };
        DisplayLayoutRules.Remember(state.Placement, "other-arrangement", new PixelRect(2400, 300, 2700, 540));
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            Assert(GetWindowRect(handle, out var initial), "应能读取卡片初始位置");
            Assert(
                MonitorCatalog.GetAll().Any(monitor =>
                    initial.Left >= monitor.WorkingArea.Left
                    && initial.Right <= monitor.WorkingArea.Right
                    && initial.Top >= monitor.WorkingArea.Top
                    && initial.Bottom <= monitor.WorkingArea.Bottom),
                "本就在工作区内的卡片首次显示不应越界");

            window.HideFromApp();
            Pump();
            Assert(!window.IsVisible, "卡片应已隐藏");

            var offscreenPlacement = new WindowPlacement
            {
                Left = SystemParameters.WorkArea.Right + 400d,
                Top = SystemParameters.WorkArea.Bottom + 300d,
                Width = 300,
                Height = 240
            };
            DisplayLayoutRules.Remember(offscreenPlacement, "other-arrangement", new PixelRect(2400, 300, 2700, 540));
            window.ApplyPlacement(offscreenPlacement, isLocked: false);
            window.Show();
            Pump();

            Assert(window.IsVisible, "隐藏卡片应重新显示");
            Assert(GetWindowRect(handle, out var recovered), "重新显示后应能读取卡片位置");
            var insideWorkArea = MonitorCatalog.GetAll().Any(monitor =>
                recovered.Left >= monitor.WorkingArea.Left
                && recovered.Right <= monitor.WorkingArea.Right
                && recovered.Top >= monitor.WorkingArea.Top
                && recovered.Bottom <= monitor.WorkingArea.Bottom);
            Assert(insideWorkArea,
                $"带越界位置的隐藏卡片重新显示后应完整落入工作区，实际 ({recovered.Left},{recovered.Top})-({recovered.Right},{recovered.Bottom})");
            Assert(
                DisplayLayoutRules.TryRecall(offscreenPlacement, "other-arrangement", out var kept)
                && kept == new PixelRect(2400, 300, 2700, 540),
                "重新显示时的工作区收拢不应丢弃其他显示器排列的记忆位置");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoViewButtonShowsCurrentView()
    {
        var state = new TodoWidgetState();
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var viewMode = Require<Button>(window, "ViewModeButton");
            Assert(Equals(viewMode.Content, "列表"), "列表视图下按钮应标出当前视图“列表”");
            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Equals(viewMode.Content, "周历"), "切到周历后按钮应标出当前视图“周历”");
            Assert(Require<Grid>(window, "WeekHost").Visibility == Visibility.Visible, "切到周历后正文应可见");
            viewMode.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Equals(viewMode.Content, "列表"), "切回列表后按钮应标出当前视图“列表”");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoViewToggleRestoresSize()
    {
        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 120, Top = 120, Width = 286, Height = 336 }
        };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.Width = 286;
            window.Height = 336;
            Pump();
            var toggle = Require<Button>(window, "ViewModeButton");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(window.ActualWidth >= 520 - 0.5, "切到周历应撑到周历最小宽度");
            window.Width = 600;
            window.Height = 520;
            Pump();
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Near(window.ActualWidth, 286) && Near(window.ActualHeight, 336), "切回列表应回到列表原来的尺寸");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Near(window.ActualWidth, 600) && Near(window.ActualHeight, 520), "再切到周历应回到周历上次的尺寸");
        }
        finally
        {
            Close(window);
        }

        // 从周历打开、还没记过列表尺寸的卡片，切到列表时回到新卡片的默认大小。
        var weekly = new TodoWidgetWindow(new TodoWidgetState
        {
            WeeklyView = true,
            Placement = new WindowPlacement { Left = 120, Top = 120, Width = 700, Height = 520 }
        });
        ShowAndPump(weekly);
        try
        {
            Require<Button>(weekly, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var defaults = new WindowPlacement();
            Assert(Near(weekly.ActualWidth, defaults.Width) && Near(weekly.ActualHeight, defaults.Height),
                "没记过列表尺寸时，切回列表应回到默认卡片大小");
        }
        finally
        {
            Close(weekly);
        }
    }

    private static void TestTodoWeekRowsStayContinuous()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState { WeeklyView = true, WeeklyWeekCount = 5 });
        ShowAndPump(todo);
        try
        {
            var rows = Require<ItemsControl>(todo, "WeekRows").Items.OfType<WeekRowView>().ToList();
            Assert(rows.Count == 5 && rows.All(row => row.Days.Count == 7), "5 周周历应正好 5 行，每行 7 天");
            var days = rows.SelectMany(row => row.Days).ToList();
            Assert(days[0].Date.DayOfWeek == DayOfWeek.Monday
                && days.Zip(days.Skip(1)).All(pair => pair.Second.Date == pair.First.Date.AddDays(1)),
                "跨月时不断行：每行从周一到周日连续排列");
            var first = days.First(day => day.Date.Day == 1);
            Assert(first.DayNumber == $"{first.Date.Month}月1日", "每月 1 日标出月份");
        }
        finally
        {
            Close(todo);
        }
    }

    private static void TestWp6EmptyStateAndCardMotion()
    {
        var originalAnimationSetting = CardMotionAnimator.AreSystemAnimationsEnabled;
        var originalMotion = CardMotionAnimator.Motion;
        var tempDir = Path.Combine(Path.GetTempPath(), $"BingLan-wp6-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var sampleFile = Path.Combine(tempDir, "示例文档.txt");
        File.WriteAllText(sampleFile, "wp6");

        TodoWidgetWindow? todo = null;
        FileBoxWindow? box = null;
        try
        {
            CardMotionAnimator.AreSystemAnimationsEnabled = () => false;
            CardMotionAnimator.Motion = MotionLevel.Standard;
            var todoState = new TodoWidgetState
            {
                Placement = new WindowPlacement { Width = 286d, Height = 336d }
            };
            todo = new TodoWidgetWindow(todoState);
            ShowAndPump(todo);
            todo.Activate();
            Pump();

            var todoEmpty = Require<StackPanel>(todo, "TodoEmptyState");
            var todoFooter = Require<Border>(todo, "TodoFooterBorder");
            var todoList = Require<ItemsControl>(todo, "TodoList");
            var todoOverlay = Require<Canvas>(todo, "TodoMotionOverlay");
            var todoBody = Require<Grid>(todo, "BodySurface");
            Assert(todoState.Items.Count == 0, "新建待办卡应保持空列表");
            Assert(todoEmpty.IsVisible, "空待办卡应显示空状态引导");
            Assert(
                !string.IsNullOrWhiteSpace(Require<TextBlock>(todo, "TodoEmptyTitleText").Text) &&
                !string.IsNullOrWhiteSpace(Require<TextBlock>(todo, "TodoEmptyGuideText").Text),
                "空待办引导文案不能为空");
            Assert(todoFooter.Visibility == Visibility.Collapsed, "空待办状态下应隐藏底部统计栏");

            Require<Button>(todo, "AddTodoButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(!todoEmpty.IsVisible, "点击 + 新增待办后应隐藏空状态引导");
            Assert(todoFooter.Visibility == Visibility.Visible, "有待办条目后应显示底部统计栏");
            Assert(todoState.Items.Count == 1, "点击 + 应新增一条待办");
            var firstEditor = FindVisualChildren<TextBox>(todoList).Single();
            PumpUntil(
                () => firstEditor.IsFocused
                    || firstEditor.IsKeyboardFocused
                    || ReferenceEquals(FocusManager.GetFocusedElement(todo), firstEditor),
                "空待办点击 + 后应立即聚焦到文本输入");

            Require<Button>(todo, "CollapseButton").Focus();
            FocusManager.SetFocusedElement(todo, Require<Button>(todo, "CollapseButton"));
            PumpUntil(
                () => todoState.Items.Count == 0 && todoEmpty.IsVisible,
                "空白待办失去焦点后应清理并恢复空状态引导");
            Assert(todoFooter.Visibility == Visibility.Collapsed, "恢复空状态后底部统计栏应隐藏");

            var boxState = new FileBoxState
            {
                Placement = new WindowPlacement { Width = 366d, Height = 306d }
            };
            box = new FileBoxWindow(boxState);
            ShowAndPump(box);

            var boxEmpty = Require<StackPanel>(box, "FileBoxEmptyState");
            var boxList = Require<ItemsControl>(box, "FileList");
            var boxOverlay = Require<Canvas>(box, "FileBoxMotionOverlay");
            var boxBody = Require<Grid>(box, "BodySurface");
            Assert(boxEmpty.IsVisible, "空分组盒应显示空状态引导");
            Assert(
                !string.IsNullOrWhiteSpace(Require<TextBlock>(box, "FileBoxEmptyTitleText").Text) &&
                !string.IsNullOrWhiteSpace(Require<TextBlock>(box, "FileBoxEmptyGuideText").Text),
                "空分组盒引导文案不能为空");

            var firstAddTask = box.AddMappingsAsync([sampleFile]);
            PumpUntil(() => firstAddTask.IsCompleted, "分组盒添加首条映射未完成");
            Assert(firstAddTask.GetAwaiter().GetResult() == 1, "分组盒应加入测试文件映射");
            Pump();
            Assert(!boxEmpty.IsVisible, "分组盒存在条目后应隐藏空状态引导");

            // 系统开启“动画效果”时，折叠/展开与增删条目播放 120-200ms 过渡并释放动画时钟。
            CardMotionAnimator.AreSystemAnimationsEnabled = () => true;
            todo.Activate();
            Pump();
            Require<Button>(todo, "AddTodoButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            todoState.Items.Single().Text = "待办动画条目";
            Pump();
            var animatedTodoRow = (ContentPresenter)todoList.ItemContainerGenerator.ContainerFromIndex(0)!;
            PumpUntil(
                () => animatedTodoRow.Opacity == 1d && !animatedTodoRow.HasAnimatedProperties,
                "待办条目入场动画应在过渡结束后清理动画属性");

            Require<Button>(todo, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(todo.IsFoldAnimating, "系统动画开启时待办收起应启动过渡动效");
            PumpUntil(
                () => !todo.IsFoldAnimating && Near(todo.ActualHeight, 48d),
                "系统动画开启时待办收起未正常完成");
            Pump();
            Assert(!todoBody.HasAnimatedProperties && double.IsNaN(todoBody.Height), "待办收起后应清理正文动画属性");

            Require<Button>(todo, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(todo.IsFoldAnimating, "系统动画开启时待办展开应启动过渡动效");
            PumpUntil(
                () => !todo.IsFoldAnimating && Near(todo.ActualHeight, 336d),
                "系统动画开启时待办展开未正常完成");
            Pump();
            Assert(!todoBody.HasAnimatedProperties && double.IsNaN(todoBody.Height), "待办展开后应清理正文动画属性");

            Require<Button>(box, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(box.IsFoldAnimating, "系统动画开启时分组盒收起应启动过渡动效");
            PumpUntil(
                () => !box.IsFoldAnimating && Near(box.ActualHeight, 48d),
                "系统动画开启时分组盒收起未正常完成");
            Pump();
            Assert(!boxBody.HasAnimatedProperties && double.IsNaN(boxBody.Height), "分组盒收起后应清理正文动画属性");

            Require<Button>(box, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(box.IsFoldAnimating, "系统动画开启时分组盒展开应启动过渡动效");
            PumpUntil(
                () => !box.IsFoldAnimating && Near(box.ActualHeight, 306d),
                "系统动画开启时分组盒展开未正常完成");
            Pump();
            Assert(!boxBody.HasAnimatedProperties && double.IsNaN(boxBody.Height), "分组盒展开后应清理正文动画属性");

            FindVisualChildren<Button>(todoList)
                .Single(x => Equals(x.Content, "×"))
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(todoOverlay.Children.Count == 1, "系统动画开启时删除待办应播放退场残影");
            PumpUntil(() => todoOverlay.Children.Count == 0, "删除待办的退场残影应在过渡结束后移除");
            PumpUntil(
                () => !todoEmpty.HasAnimatedProperties && todoEmpty.Opacity == 1d,
                "恢复空状态引导的淡入过渡应清理动画属性");

            void AssertDirectTransitions(string scenario)
            {
                Require<Button>(todo, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(!todo.IsFoldAnimating, $"{scenario}时待办收起不应启动过渡");
                Pump();
                Assert(
                    Near(todo.ActualHeight, 48d) && !todoBody.HasAnimatedProperties,
                    $"{scenario}时待办应直接收起且无动画时钟");

                Require<Button>(todo, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(!todo.IsFoldAnimating, $"{scenario}时待办展开不应启动过渡");
                Pump();
                Assert(
                    Near(todo.ActualHeight, 336d) && !todoBody.HasAnimatedProperties,
                    $"{scenario}时待办应直接展开且无动画时钟");

                Require<Button>(box, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(!box.IsFoldAnimating, $"{scenario}时分组盒收起不应启动过渡");
                Pump();
                Assert(
                    Near(box.ActualHeight, 48d) && !boxBody.HasAnimatedProperties,
                    $"{scenario}时分组盒应直接收起且无动画时钟");

                Require<Button>(box, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(!box.IsFoldAnimating, $"{scenario}时分组盒展开不应启动过渡");
                Pump();
                Assert(
                    Near(box.ActualHeight, 306d) && !boxBody.HasAnimatedProperties,
                    $"{scenario}时分组盒应直接展开且无动画时钟");

                Require<Button>(todo, "AddTodoButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                todoState.Items.Single().Text = "无动画待办";
                Pump();
                var staticTodoRow = (ContentPresenter)todoList.ItemContainerGenerator.ContainerFromIndex(0)!;
                Assert(
                    !staticTodoRow.HasAnimatedProperties && staticTodoRow.Opacity == 1d,
                    $"{scenario}时新增待办不应附加动画属性");
                FindVisualChildren<Button>(todoList)
                    .Single(x => Equals(x.Content, "×"))
                    .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert(todoOverlay.Children.Count == 0, $"{scenario}时删除待办不应生成退场残影");
                Pump();
                Assert(
                    todoEmpty.IsVisible && !todoEmpty.HasAnimatedProperties && todoEmpty.Opacity == 1d,
                    $"{scenario}时恢复空状态引导不应附加动画属性");

                var tilePresenter = (ContentPresenter)boxList.ItemContainerGenerator.ContainerFromIndex(0)!;
                var tileButton = FindVisualChildren<Button>(tilePresenter)
                    .Single(button => button.DataContext is FileBoxWindow.FileTile);
                var tileMenu = tileButton.ContextMenu ?? throw new InvalidOperationException("找不到文件项右键菜单");
                tileMenu.DataContext = tileButton.DataContext;
                var removeMenuItem = tileMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "从收纳盒移除（不删文件）"));
                removeMenuItem.DataContext = tileButton.DataContext;
                removeMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert(boxOverlay.Children.Count == 0, $"{scenario}时移除分组盒映射不应生成退场残影");
                Pump();
                Assert(
                    boxEmpty.IsVisible && !boxEmpty.HasAnimatedProperties && boxEmpty.Opacity == 1d,
                    $"{scenario}时恢复分组盒空状态不应附加动画属性");

                var reAddTask = box.AddMappingsAsync([sampleFile]);
                PumpUntil(() => reAddTask.IsCompleted, $"{scenario}分组盒重新添加映射未完成");
                Pump();
                var reAddedPresenter = (ContentPresenter)boxList.ItemContainerGenerator.ContainerFromIndex(0)!;
                Assert(
                    !reAddedPresenter.HasAnimatedProperties && reAddedPresenter.Opacity == 1d,
                    $"{scenario}时分组盒新增图标不应附加动画属性");
            }

            // 系统关闭“动画效果”而应用动效为开启时直接切换。
            CardMotionAnimator.AreSystemAnimationsEnabled = () => false;
            CardMotionAnimator.Motion = MotionLevel.Standard;
            AssertDirectTransitions("系统关+应用开");

            // 系统开启“动画效果”而应用动效为关闭时同样直接切换。
            CardMotionAnimator.AreSystemAnimationsEnabled = () => true;
            CardMotionAnimator.Motion = MotionLevel.Off;
            AssertDirectTransitions("系统开+应用关");
        }
        finally
        {
            CardMotionAnimator.AreSystemAnimationsEnabled = originalAnimationSetting;
            CardMotionAnimator.Motion = originalMotion;
            if (todo is not null) Close(todo);
            if (box is not null) Close(box);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private static void TestTodoCollapseFoldsToTitleBar()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-ui-{Guid.NewGuid():N}");
        var state = new AppState
        {
            TodoWidgets = [new TodoWidgetState
            {
                Placement = new WindowPlacement { Left = 120, Top = 120, Width = 286, Height = 336 },
                Items =
                [
                    new TodoItemState { Text = "秘密事项一", Order = 0, Date = DateTime.Today },
                    new TodoItemState { Text = "秘密事项二", Order = 1, Date = DateTime.Today },
                    new TodoItemState { Text = "已完成事项", Order = 2, Date = DateTime.Today, IsCompleted = true }
                ]
            }],
            FileBoxes = []
        };
        var window = new TodoWidgetWindow(state.TodoWidgets[0]);
        ShowAndPump(window);
        try
        {
            window.Height = 336;
            Pump();
            var todoSummary = Require<TextBlock>(window, "CollapsedSummaryText");
            Assert(todoSummary.Visibility == Visibility.Collapsed, "展开状态下待办卡片不应显示折叠摘要");
            Require<Button>(window, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(
                () => Near(window.ActualHeight, 48) && !window.IsFoldAnimating,
                "等待待办卡片完成收起动画");
            // 收起隐藏的是正文的整层 Grid，所以断言要考虑祖先的 IsVisible。
            Assert(!Require<ScrollViewer>(window, "ListHost").IsVisible, "收起后正文列表应隐藏");
            Assert(Require<Button>(window, "ViewModeButton").Visibility == Visibility.Collapsed, "收起后视图切换按钮应隐藏");
            Assert(Require<Button>(window, "AddTodoButton").Visibility == Visibility.Collapsed, "收起后新增按钮应隐藏");
            Assert(todoSummary.Visibility == Visibility.Visible
                && todoSummary.Text == "2 项未完成"
                && !todoSummary.Text.Contains("秘密", StringComparison.Ordinal),
                "收起后待办标题右侧应仅显示未完成数量摘要");
            window.SetWidgetBackgroundOpacity(0.15d);
            Pump();
            Assert(((SolidColorBrush)window.WidgetSecondaryTextBrush).Color.A == byte.MaxValue,
                "底不透明度低于 0.2 时通用次要文字画刷应提升为主墨色");
            window.SetWidgetBackgroundOpacity(0.20d);
            Pump();
            Assert(((SolidColorBrush)window.WidgetSecondaryTextBrush).Color.A < byte.MaxValue,
                "底不透明度不低于 0.2 时通用次要文字画刷应保留次墨色");
            window.SetWidgetBackgroundOpacity(WidgetAppearanceRules.DefaultBackgroundOpacity);
            Pump();
            Assert(state.TodoWidgets[0].IsCollapsed, "收起状态应写入待办状态");
            Assert(Near(state.TodoWidgets[0].ExpandedHeight, 336), "收起时应记住展开高度");
            window.CaptureState();
            new LocalStateStore(temp).Save(state);
        }
        finally
        {
            Close(window);
        }

        var loaded = new LocalStateStore(temp).Load().TodoWidgets.Single();
        Assert(loaded.IsCollapsed && Near(loaded.ExpandedHeight, 336), "折叠状态与展开高度应持久化");
        var restored = new TodoWidgetWindow(loaded);
        ShowAndPump(restored);
        try
        {
            Assert(Near(restored.ActualHeight, 48), "重启后收起的卡片应以标题条打开");
            var restoredSummary = Require<TextBlock>(restored, "CollapsedSummaryText");
            Assert(restoredSummary.Visibility == Visibility.Visible && restoredSummary.Text == "2 项未完成",
                "重启后收起的待办卡片应在标题右侧显示未完成数量摘要");
            Require<Button>(restored, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(
                () => Near(restored.ActualHeight, 336) && !restored.IsFoldAnimating,
                "等待待办卡片完成展开动画");
            Assert(Require<ScrollViewer>(restored, "ListHost").IsVisible, "展开后正文应恢复显示");
            Assert(Require<Button>(restored, "ViewModeButton").Visibility == Visibility.Visible, "展开后视图切换按钮应恢复");
            Assert(restoredSummary.Visibility == Visibility.Collapsed, "展开后待办折叠摘要应隐藏");

            var todoList = Require<ItemsControl>(restored, "TodoList");
            while (FindVisualChildren<CheckBox>(todoList).FirstOrDefault(c => c.IsChecked != true) is { } nextCheck)
            {
                nextCheck.IsChecked = true;
                Pump();
            }
            Require<Button>(restored, "CollapseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(
                () => Near(restored.ActualHeight, 48) && !restored.IsFoldAnimating,
                "等待全部完成后的待办卡片完成收起");
            Assert(restoredSummary.Visibility == Visibility.Visible && restoredSummary.Text == "已全部完成",
                "待办全部完成后折叠摘要应显示已全部完成");
        }
        finally
        {
            Close(restored);
        }
    }

    private static void TestTodoViewSwitchStaysInWorkArea()
    {
        var state = new TodoWidgetState();
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            // 把卡片贴着主显示器工作区右下角放下，模拟停在屏幕边缘的布局，
            // 再切到更大的周历：卡片必须完整留在工作区内，不能挂出屏幕。
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight;
            Pump();
            var handle = new WindowInteropHelper(window).Handle;
            Assert(GetWindowRect(handle, out var originRect), "应能读取切换前卡片位置");
            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Pump();

            Assert(GetWindowRect(handle, out var rect), "应能读取卡片位置");
            var primary = MonitorCatalog.GetAll().First(monitor => monitor.IsPrimary);
            Assert(
                rect.Left >= primary.WorkingArea.Left && rect.Right <= primary.WorkingArea.Right + 2
                && rect.Top >= primary.WorkingArea.Top && rect.Bottom <= primary.WorkingArea.Bottom + 2,
                $"切到周历后卡片应完整留在主工作区内：({rect.Left},{rect.Top})-({rect.Right},{rect.Bottom})，"
                + $"工作区 ({primary.WorkingArea.Left},{primary.WorkingArea.Top})-({primary.WorkingArea.Right},{primary.WorkingArea.Bottom})");
            Assert(window.ActualWidth >= 520, "周历视图应保持可读的最小宽度");
            Assert(Math.Abs(rect.Right - originRect.Right) <= 4,
                $"右侧待办切到周历时应保持右边缘贴齐：原右沿 {originRect.Right}，展开后 {rect.Right}");

            // 再切回列表：卡片必须回到原本右侧位置，不能被挤在偏左位置。
            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Pump();
            Assert(GetWindowRect(handle, out var restoredRect), "应能读取切回列表后的卡片位置");
            Assert(
                Math.Abs(restoredRect.Left - originRect.Left) <= 4
                && Math.Abs(restoredRect.Top - originRect.Top) <= 4,
                $"切回列表后卡片应回到原右侧位置：原 ({originRect.Left},{originRect.Top})，切回后 ({restoredRect.Left},{restoredRect.Top})");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestWindowPersistence()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-ui-{Guid.NewGuid():N}");
        var state = new AppState
        {
            TodoWidgets = [new TodoWidgetState()],
            FileBoxes = []
        };
        var window = new TodoWidgetWindow(state.TodoWidgets[0]);
        ShowAndPump(window);
        try
        {
            window.Left = 222;
            window.Top = 177;
            window.Width = 333;
            window.Height = 299;
            window.WidgetCornerRadius = 24;
            window.SetWidgetBackgroundColor("#D4E5F6");
            window.SetWidgetBackgroundOpacity(0.41d);
            window.SetWidgetHeaderColor("#8293A4");
            window.SetWidgetHeaderOpacity(0.86d);
            window.SetWidgetTextColor("#223042");
            window.SetWidgetTitleFontFamily("Segoe UI");
            window.SetWidgetTitleFontBold(false);
            window.SetWidgetTitleFontItalic(true);
            Pump();
            window.CaptureState();
            new LocalStateStore(temp).Save(state);
        }
        finally
        {
            Close(window);
        }

        try
        {
            var loaded = new LocalStateStore(temp).Load().TodoWidgets.Single();
            Assert(Near(loaded.Placement.Left, 222) && Near(loaded.Placement.Top, 177), "位置未重载");
            Assert(Near(loaded.Placement.Width, 333) && Near(loaded.Placement.Height, 299), "尺寸未重载");
            Assert(Near(loaded.CornerRadius, 24), "圆角未重载");
            Assert(loaded.Appearance.BackgroundColor == "#D4E5F6" &&
                   loaded.Appearance.BackgroundOpacity == 0.41d &&
                   loaded.Appearance.HeaderColor == "#8293A4" &&
                   loaded.Appearance.HeaderOpacity == 0.86d &&
                   loaded.Appearance.TextColor == "#223042" &&
                   loaded.Appearance.TitleFontFamily == "Segoe UI" &&
                   !loaded.Appearance.TitleFontBold &&
                   loaded.Appearance.TitleFontItalic,
                "材质外观未重载");

            var restoredWindow = new TodoWidgetWindow(loaded);
            ShowAndPump(restoredWindow);
            try
            {
                Assert(Near(restoredWindow.WidgetCornerRadius, 24), "重建窗口未应用保存的圆角");
                AssertAppearanceBrush(
                    restoredWindow.WidgetBackgroundBrush,
                    Color.FromArgb(105, 212, 229, 246),
                    SystemColors.WindowColor,
                    "重建窗口主体材质");
                AssertAppearanceBrush(
                    restoredWindow.WidgetTextBrush,
                    Color.FromArgb(255, 34, 48, 66),
                    SystemColors.WindowTextColor,
                    "重建窗口卡片文字颜色");
                var restoredTitle = Require<TextBox>(restoredWindow, "TitleEditor");
                Assert(
                    restoredTitle.FontFamily.Source == "Segoe UI" &&
                    restoredTitle.FontWeight == FontWeights.Normal &&
                    restoredTitle.FontStyle == FontStyles.Italic,
                    "重建窗口未应用保存的标题字体");
            }
            finally
            {
                Close(restoredWindow);
            }
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void TestTaskbarXamlRecovery()
    {
        var unrelated = "Local\\BingLan.Unrelated." + Guid.NewGuid().ToString("N");
        using (var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(unrelated, 32))
        using (var view = mapping.CreateViewAccessor())
        {
            view.Write(8, 123);
            Assert(TaskbarXamlSession.Restore(unrelated) == TaskbarXamlRestoreResult.Unconfirmed,
                "恢复记录不得写入其他映射");
            Assert(view.ReadInt32(8) == 123, "其他映射内容应保持不变");
        }
        Assert(!TaskbarXamlSession.IsValidMappingName(TaskbarXamlSession.MappingPrefix + "not-a-guid"),
            "畸形会话名称必须拒绝");
        var missing = TaskbarXamlSession.MappingPrefix + Guid.NewGuid().ToString("N");
        Assert(TaskbarXamlSession.Restore(missing) == TaskbarXamlRestoreResult.Missing,
            "映射缺失时没有仍可注册的 XAML 会话");
        using var session = new TaskbarXamlSession(Path.GetTempPath());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var attempt = session.StartAsync(1, cancellation.Token);
        Pump();
        Assert(attempt.IsCanceled, "已取消的启用请求不得加载 Explorer 组件");
        Assert(!session.IsActive, "取消后不能报告透明已启用");
    }

    private static void TestUnconfirmedTaskbarXamlRecovery()
    {
        using var session = new TaskbarXamlSession(Path.GetTempPath());
        using var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(session.MappingName);
        using var view = mapping.CreateViewAccessor();
        using var cancellation = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        var finishConnection = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = session.StartAsync(1, cancellation.Token, () =>
        {
            entered.Set();
            finishConnection.Task.Wait(TimeSpan.FromSeconds(15));
            return 0;
        });
        try
        {
            PumpUntil(() => entered.IsSet, "连接必须先进入 native 调用");
            cancellation.Cancel();
            PumpUntil(() => start.IsCanceled, "取消必须及时结束宿主的等待");
            view.Write(16, 1);
            Assert(session.Restore() == TaskbarXamlRestoreResult.Unconfirmed && session.HasPendingConnection,
                "native 调用尚未返回时，停止标记不足以确认恢复");
            finishConnection.TrySetResult();
            Assert(session.Restore() == TaskbarXamlRestoreResult.Restored && !session.HasPendingConnection,
                "native 调用结束且收到停止确认后可以恢复");
        }
        finally
        {
            finishConnection.TrySetResult();
        }

        var directory = Path.Combine(Path.GetTempPath(), "BingLanTaskbarRecovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            const uint previousExplorer = 1234;
            var explorerRunning = true;
            var transparencyEnabled = true;
            var canWriteTransparency = false;
            var checkpointPath = Path.Combine(directory, "taskbar-recovery.json");
            var checkpoint = new BingLan.Core.Taskbar.TaskbarCheckpoint
            {
                XamlSessionName = TaskbarXamlSession.MappingPrefix + Guid.NewGuid().ToString("N"),
                XamlExplorerProcessId = previousExplorer,
                OriginalSystemTransparency = false
            };
            File.WriteAllText(checkpointPath, checkpoint.Serialize());
            var ops = new TaskbarPlatformOps
            {
                IsProcessRunning = pid => pid == previousExplorer && explorerRunning,
                GetAutoHide = () => false,
                IsSystemTransparencyEnabled = () => transparencyEnabled,
                TryWriteSystemTransparency = enabled =>
                {
                    if (!canWriteTransparency) return false;
                    transparencyEnabled = enabled;
                    return true;
                }
            };
            Assert(!TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops)
                && BingLan.Core.Taskbar.TaskbarCheckpoint.Parse(File.ReadAllText(checkpointPath)) is
                    { XamlSessionName: null, XamlExplorerProcessId: null },
                "旧 Explorer 仍在运行但映射已不存在时，仅保留失败的系统透明回滚记录");
            canWriteTransparency = true;
            Assert(TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops)
                && !File.Exists(checkpointPath) && !transparencyEnabled,
                "映射已不存在时可以恢复原系统透明效果并清除检查点");

            transparencyEnabled = true;
            using (var failedSession = new TaskbarXamlSession(Path.GetTempPath()))
            using (var failedMapping = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(failedSession.MappingName))
            using (var failedView = failedMapping.CreateViewAccessor())
            {
                checkpoint.XamlSessionName = failedSession.MappingName;
                File.WriteAllText(checkpointPath, checkpoint.Serialize());
                failedView.Write(16, 2);
                Assert(!TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops)
                    && BingLan.Core.Taskbar.TaskbarCheckpoint.Parse(File.ReadAllText(checkpointPath)) is
                        { XamlRestoreFailed: true, XamlExplorerProcessId: previousExplorer },
                    "明确的原生恢复失败必须记入检查点");
            }
            Assert(!TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops) && transparencyEnabled,
                "明确的原生恢复失败在释放映射后仍须等待旧 Explorer 退出");
            explorerRunning = false;
            Assert(TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops)
                && !File.Exists(checkpointPath) && !transparencyEnabled,
                "报告恢复失败的旧 Explorer 已退出后，应恢复系统透明效果并清除检查点");

            checkpoint.SchemaVersion = 3;
            checkpoint.XamlExplorerProcessId = null;
            transparencyEnabled = true;
            explorerRunning = true;
            File.WriteAllText(checkpointPath, checkpoint.Serialize());
            Assert(TaskbarAdapter.RecoverFromCheckpoint(checkpointPath, ops)
                && !File.Exists(checkpointPath) && !transparencyEnabled,
                "旧版检查点没有连接保护标记时，仍按原有协议恢复");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void TestRepeatedTaskbarCreatedDoesNotReconnectXaml()
    {
        const uint explorer = 1234;
        var dispatcherThread = Environment.CurrentManagedThreadId;
        var probeThread = 0;
        var probeCount = 0;
        var taskbarIdentityReads = 0;
        var notifications = 0;
        using var probeEntered = new ManualResetEventSlim();
        using var allowProbe = new ManualResetEventSlim();
        using var session = new TaskbarXamlSession(Path.GetTempPath());
        using var adapter = new TaskbarAdapter(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "taskbar-recovery.json"),
            ops: new TaskbarPlatformOps
            {
                IsTaskbarResponsive = () =>
                {
                    probeThread = Environment.CurrentManagedThreadId;
                    if (Interlocked.Increment(ref probeCount) == 1)
                    {
                        return false;
                    }
                    probeEntered.Set();
                    return allowProbe.Wait(TimeSpan.FromSeconds(3));
                },
                ReadTaskbarIdentity = () =>
                {
                    taskbarIdentityReads++;
                    return (1, explorer);
                },
                ReadEnvironment = _ => new BingLan.Core.Taskbar.TaskbarEnvironment(26200, true, false, false, null)
            });

        const System.Reflection.BindingFlags instanceMembers =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = typeof(TaskbarAdapter);
        type.GetField("_xamlSession", instanceMembers)!.SetValue(adapter, session);
        type.GetField("_explorerProcessId", instanceMembers)!.SetValue(adapter, explorer);
        type.GetProperty("ActiveMode", instanceMembers)!.SetValue(adapter, TaskbarMode.Transparent);
        var taskbarCreated = (uint)type.GetField("_taskbarCreatedMessage", instanceMembers)!.GetValue(adapter)!;
        var watchTaskbar = type.GetMethod("WatchTaskbar", instanceMembers)!;
        var requestVersion = type.GetField("_requestVersion", instanceMembers)!;
        var version = requestVersion.GetValue(adapter);
        adapter.ExplorerRestarted += () => notifications++;
        for (var i = 0; i < 2; i++)
            watchTaskbar.Invoke(adapter, [nint.Zero, (int)taskbarCreated, nint.Zero, nint.Zero, false]);

        try
        {
            Assert(!probeEntered.IsSet && notifications == 0 && taskbarIdentityReads == 0,
                "任务栏创建回调返回前不得调用探测、查询任务栏或通知订阅者");
            PumpUntil(() => probeEntered.IsSet, "Shell 活性探测应在回调返回后启动");
            Assert(probeThread != dispatcherThread, "Shell 活性探测不得占用 WPF 线程");
            Assert(probeCount == 2 && notifications == 0 && taskbarIdentityReads == 0,
                "第一次探测失败时应继续后台等待，探测成功前不得触及 Shell 订阅者和状态");

            allowProbe.Set();
            PumpUntil(() => notifications == 1 && taskbarIdentityReads == 1,
                "同一批 Shell 广播应合并为一次恢复通知和一次身份读取");
            Assert(Equals(requestVersion.GetValue(adapter), version) && adapter.ActiveMode == TaskbarMode.Transparent,
                "同一 Explorer 重发 TaskbarCreated 时必须继续用当前会话");
        }
        finally
        {
            allowProbe.Set();
        }
    }

    private static void TestTaskbarRevealEdgeGuard()
    {
        var monitor = new TaskbarEdgeGuard.PixelRect
        {
            Left = 100,
            Top = -50,
            Right = 2660,
            Bottom = 1390
        };
        var moving = new TaskbarEdgeGuard.PixelRect
        {
            Left = 400,
            Top = 1090,
            Right = 710,
            Bottom = 1390
        };
        var originalWidth = moving.Width;
        var originalHeight = moving.Height;
        Assert(
            TaskbarEdgeGuard.ConstrainToAutoHideEdges(
                ref moving,
                monitor,
                TaskbarEdgeGuard.AutoHideEdges.Bottom),
            "覆盖自动隐藏底边时应修正组件位置");
        Assert(
            moving.Bottom == monitor.Bottom - TaskbarEdgeGuard.RevealInsetPixels,
            $"底部任务栏唤出带未保留：Bottom={moving.Bottom}");
        Assert(
            moving.Width == originalWidth && moving.Height == originalHeight,
            "任务栏边缘保护不应改变组件尺寸");

        var unguarded = new TaskbarEdgeGuard.PixelRect
        {
            Left = 400,
            Top = 1090,
            Right = 710,
            Bottom = 1390
        };
        Assert(
            !TaskbarEdgeGuard.ConstrainToAutoHideEdges(
                ref unguarded,
                monitor,
                TaskbarEdgeGuard.AutoHideEdges.None),
            "未启用自动隐藏时不应擅自移动组件");
        Assert(unguarded.Bottom == monitor.Bottom, "未启用的边缘不应被改写");

        var outsideMonitor = new TaskbarEdgeGuard.PixelRect
        {
            Left = 400,
            Top = 1410,
            Right = 710,
            Bottom = 1710
        };
        Assert(
            !TaskbarEdgeGuard.ConstrainToAutoHideEdges(
                ref outsideMonitor,
                monitor,
                TaskbarEdgeGuard.AutoHideEdges.Bottom),
            "完全位于显示器之外的窗口不应被吸附到任务栏边缘");

        var state = new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 150, Top = 120, Width = 310, Height = 300 }
        };
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            var taskbarStateBefore = GetTaskbarState();
            _ = TaskbarEdgeGuard.EnsureWindowBounds(handle);
            Assert(
                GetTaskbarState() == taskbarStateBefore,
                "组件边缘保护不应修改 Windows 自动隐藏状态");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestApplyPlacementDuringCapture()
    {
        var state = new TodoWidgetState();
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.WidgetChanged += changed => ((TodoWidgetWindow)changed).CaptureState();
            state.Placement = new WindowPlacement
            {
                Left = 144,
                Top = 108,
                Width = 420,
                Height = 390
            };

            window.ApplyPlacement(state.Placement, false);
            Pump();

            Assert(Near(window.Width, 420) && Near(window.Height, 390),
                "同步位置捕获不应覆盖尚未应用的预设宽高");
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestSingleInstanceGate()
    {
        var name = $"Local\\BingLan.UiSmokeTests.{Guid.NewGuid():N}";
        Assert(
            SingleInstanceGate.TryAcquire(name, out var first) && first is not null,
            "首次启动未取得单实例门禁");
        using (var firstGate = first ?? throw new InvalidOperationException("单实例门禁为空"))
        {
            Assert(
                !SingleInstanceGate.TryAcquire(name, out var duplicate) && duplicate is null,
                "重复启动仍取得同名单实例门禁");
        }

        Assert(
            SingleInstanceGate.TryAcquire(name, out var restarted) && restarted is not null,
            "原实例退出后无法重新取得单实例门禁");
        (restarted ?? throw new InvalidOperationException("重启门禁为空")).Dispose();

        Assert(
            SingleInstanceGate.TryAcquire(name + ".Production", out var production) &&
            production is not null,
            "正式模式未取得独立门禁");
        using (var productionGate = production ??
               throw new InvalidOperationException("正式模式门禁为空"))
        {
            Assert(
                SingleInstanceGate.TryAcquire(name + ".InteractiveQa", out var interactiveQa) &&
                interactiveQa is not null,
                "交互测试模式未取得独立门禁");
            (interactiveQa ?? throw new InvalidOperationException("交互测试门禁为空")).Dispose();
        }
    }

    private static void TestStartupLoadFailureReleasesHotkeyWindow()
    {
        var existing = PresentationSource.CurrentSources.OfType<HwndSource>().ToHashSet();
        var file = Path.GetTempFileName();
        try
        {
            using var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: file);
            throw new InvalidOperationException("普通文件不能用作数据目录");
        }
        catch (IOException)
        {
            Assert(!PresentationSource.CurrentSources.OfType<HwndSource>()
                .Any(source => !source.IsDisposed && !existing.Contains(source)), "配置加载失败后仍有新建的消息窗口");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static void TestPreviewStartupMode()
    {
        var executableDirectory = Directory.CreateTempSubdirectory("BingLan-preview-mode-");
        var marker = Path.Combine(executableDirectory.FullName, App.PreviewMarkerFileName);
        try
        {
            Assert(!App.UsesInteractiveQa(executableDirectory.FullName, ["--replace"]),
                "正式构建应能替换正式实例");
            Assert(App.UsesInteractiveQa(executableDirectory.FullName, ["--interactive-qa"]),
                "未暂存的构建也应接受交互测试参数");

            File.WriteAllText(marker, string.Empty);
            Assert(App.UsesInteractiveQa(executableDirectory.FullName, []),
                "直接打开暂存的预览构建应使用交互测试模式");
            Assert(App.UsesInteractiveQa(executableDirectory.FullName, ["--replace"]),
                "暂存的预览构建应只替换交互测试实例");
        }
        finally
        {
            File.Delete(marker);
            executableDirectory.Delete();
        }
    }

    // 图标与列表是同一份映射的两种显示：切换只换模板，不增删映射、不触碰原文件。
    private static void TestFileBoxViewModeSwitch()
    {
        static void AssertItemToolTips(IReadOnlyList<Button> items, string viewName)
        {
            foreach (var item in items)
            {
                if (item.DataContext is not FileBoxWindow.FileTile tile)
                {
                    throw new InvalidOperationException($"{viewName}条目缺少文件数据上下文");
                }
                // 图标视图的提示还带图片放大预览，文字放在 StackPanel 里；列表视图仍是单个 TextBlock。
                var tip = item.ToolTip as TextBlock
                    ?? (item.ToolTip as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault();
                if (tip is null)
                {
                    throw new InvalidOperationException($"{viewName}条目按钮应设置悬停提示");
                }
                var binding = BindingOperations.GetMultiBinding(tip, TextBlock.TextProperty);
                Assert(
                    binding is not null
                        && binding.Bindings.Count == 2
                        && binding.Bindings[0] is Binding { Path.Path: "Name" }
                        && binding.Bindings[1] is Binding { Path.Path: "Path" }
                        && binding.StringFormat is string format && format.Contains('\n'),
                    $"{viewName}条目悬停提示应绑定名称换行路径");
                var textBlocks = FindVisualChildren<TextBlock>(item).ToList();
                Assert(
                    textBlocks.Any(textBlock => Equals(textBlock.Text, tile.Name)),
                    $"{viewName}条目应包含名称文本");
                Assert(
                    textBlocks.All(textBlock => textBlock.ToolTip is null),
                    $"{viewName}条目名称文本不应设置独立悬停提示");
            }
        }

        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-view-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var fileA = Path.Combine(temp, "文档甲.txt");
        var fileB = Path.Combine(temp, "文档乙.txt");
        File.WriteAllText(fileA, "a");
        File.WriteAllText(fileB, "b");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [fileA, fileB]);
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        Assert(
            Equals(list.ItemTemplate, window.TryFindResource("FileTileTemplate")),
            "新分组盒默认使用图标视图");
        ShowAndPump(window);
        try
        {
            window.SetViewMode(FileBoxViewMode.List);
            Pump();
            Assert(
                Equals(list.ItemTemplate, window.TryFindResource("FileRowTemplate")),
                "切换后使用列表模板");
            Assert(list.Items.Count == 2, "列表视图仍显示全部映射");
            var rows = FindVisualChildren<Button>(window)
                .Where(button => button.DataContext is FileBoxWindow.FileTile)
                .ToList();
            Assert(rows.Count == 2, "列表视图为每个映射渲染一行");
            AssertItemToolTips(rows, "列表视图");
            Assert(
                rows.All(row => row.ActualHeight is > 0d and <= 40d),
                "列表行是紧凑的单行高度");
            Assert(
                rows.All(row => Equals(System.Windows.Automation.AutomationProperties.GetName(row), "文档甲.txt")
                    || Equals(System.Windows.Automation.AutomationProperties.GetName(row), "文档乙.txt")),
                "列表行保留无障碍名称");
            Assert(state.ViewMode == FileBoxViewMode.List, "视图模式写入分组盒状态");
            Assert(File.Exists(fileA) && File.Exists(fileB), "切换视图不触碰原文件");

            window.SetViewMode(FileBoxViewMode.Tiles);
            Pump();
            Assert(
                Equals(list.ItemTemplate, window.TryFindResource("FileTileTemplate")),
                "可以切回图标视图");
            Assert(list.Items.Count == 2, "切回图标后映射不丢失");
            var tiles = FindVisualChildren<Button>(window)
                .Where(button => button.DataContext is FileBoxWindow.FileTile)
                .ToList();
            Assert(tiles.Count == 2, "图标视图为每个映射渲染一个图标项");
            AssertItemToolTips(tiles, "图标视图");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            Directory.Delete(temp, recursive: true);
        }
    }

    private static void TestIconProviderReturnsHighResolutionFrames()
    {
        BitmapSource FrameOf(ImageSource? icon, string what)
        {
            Assert(icon is BitmapSource, $"{what}没有取到位图图标");
            return (BitmapSource)icon!;
        }

        var executablePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe");
        var fileIcon = FrameOf(ShellIconProvider.GetIcon(executablePath), "explorer.exe");
        Assert(
            Math.Max(fileIcon.PixelWidth, fileIcon.PixelHeight) >= 48,
            $"文件图标帧只有 {fileIcon.PixelWidth}×{fileIcon.PixelHeight}，卡片高 DPI 下会被拉糊");

        var shellIcon = FrameOf(ShellIconProvider.GetIcon("shell:MyComputerFolder"), "系统位置");
        Assert(
            Math.Max(shellIcon.PixelWidth, shellIcon.PixelHeight) >= 48,
            $"系统位置图标帧只有 {shellIcon.PixelWidth}×{shellIcon.PixelHeight}，卡片高 DPI 下会被拉糊");

        // 256 px 的 Jumbo 帧减半到 128 px 保存（显示最大约 96 px），内存只占四分之一。
        Assert(Math.Max(fileIcon.PixelWidth, fileIcon.PixelHeight) <= 128
                && Math.Max(shellIcon.PixelWidth, shellIcon.PixelHeight) <= 128,
            $"图标帧应不超过 128 px，实际 {fileIcon.PixelWidth} 与 {shellIcon.PixelWidth}");

        // Steam 游戏 .url 快捷方式：在后台 MTA 线程读取时应直接解析 IconFile 指向的 .ico。
        var steamDir = Path.Combine(Path.GetTempPath(), $"BingLanSteamUrl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(steamDir);
        try
        {
            var icoPath = Path.Combine(steamDir, "game.ico");
            using (var pngStream = new MemoryStream())
            {
                var wb = new WriteableBitmap(48, 48, 96, 96, PixelFormats.Bgra32, null);
                var raw = new byte[48 * 48 * 4];
                for (var i = 0; i < raw.Length; i += 4)
                {
                    raw[i] = 40; raw[i + 1] = 180; raw[i + 2] = 240; raw[i + 3] = 255;
                }
                wb.WritePixels(new Int32Rect(0, 0, 48, 48), raw, 48 * 4, 0);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(wb));
                encoder.Save(pngStream);
                var pngBytes = pngStream.ToArray();
                using var icoStream = File.Create(icoPath);
                using var writer = new BinaryWriter(icoStream);
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((byte)48);
                writer.Write((byte)48);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write((uint)pngBytes.Length);
                writer.Write((uint)22);
                writer.Write(pngBytes);
            }
            var urlPath = Path.Combine(steamDir, "TestSteamGame.url");
            File.WriteAllText(urlPath, $"[InternetShortcut]\r\nURL=steam://rungameid/730\r\nIconFile={icoPath}\r\nIconIndex=0\r\n");

            var urlIcon = Task.Run(() => ShellIconProvider.GetIcon(urlPath)).GetAwaiter().GetResult() as BitmapSource;
            Assert(urlIcon is not null && urlIcon.PixelWidth == 48 && urlIcon.PixelHeight == 48,
                $"后台线程提取 Steam .url 图标应命中 48×48 .ico，实际 {urlIcon?.PixelWidth}×{urlIcon?.PixelHeight}");
            var probe = new FormatConvertedBitmap(urlIcon!, PixelFormats.Bgra32, null, 0);
            var sample = new byte[4];
            probe.CopyPixels(new Int32Rect(24, 24, 1, 1), sample, 4, 0);
            Assert(sample[3] == 255 && sample[2] >= 220 && sample[1] >= 160,
                $"Steam .url 图标应返回原 .ico 像素而非系统占位图标，实际 BGRA=({sample[0]},{sample[1]},{sample[2]},{sample[3]})");
        }
        finally
        {
            Directory.Delete(steamDir, recursive: true);
        }
        var pattern = new byte[256 * 256 * 4];
        for (var y = 0; y < 256; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                var value = (byte)((x + y) % 2 == 0 ? 200 : 100);
                var offset = (y * 256 + x) * 4;
                pattern[offset] = value;
                pattern[offset + 1] = value;
                pattern[offset + 2] = value;
                pattern[offset + 3] = 255;
            }
        }
        var halved = ShellIconProvider.HalveJumbo(
            BitmapSource.Create(256, 256, 96, 96, PixelFormats.Pbgra32, null, pattern, 256 * 4));
        var pixel = new byte[4];
        halved.CopyPixels(new Int32Rect(37, 81, 1, 1), pixel, 4, 0);
        Assert(halved.PixelWidth == 128 && halved.PixelHeight == 128
                && pixel[0] == 150 && pixel[1] == 150 && pixel[2] == 150 && pixel[3] == 255,
            $"减半应为 2×2 平均：{halved.PixelWidth}×{halved.PixelHeight}，像素 {string.Join(",", pixel)}");
    }

    private static void TestSmallShellIconFrames()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-icons-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            foreach (var size in new[] { 16, 32, 48, 64, 128, 256 })
            {
                var pixels = new byte[size * size * 4];
                for (var y = size / 8; y < size * 7 / 8; y++)
                {
                    for (var x = size / 8; x < size * 7 / 8; x++)
                    {
                        var offset = (y * size + x) * 4;
                        pixels[offset] = 220;
                        pixels[offset + 1] = 100;
                        pixels[offset + 3] = 255;
                    }
                }
                var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
                Assert(!ShellIconProvider.IsJumboPlaceholder(bitmap), "居中图案的原有透明留白不应触发降级");
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var png = new MemoryStream();
                encoder.Save(png);
                var path = Path.Combine(temp, $"single-{size}.ico");
                using (var writer = new BinaryWriter(File.Create(path)))
                {
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)1);
                    writer.Write((byte)(size == 256 ? 0 : size));
                    writer.Write((byte)(size == 256 ? 0 : size));
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)32);
                    writer.Write((uint)png.Length);
                    writer.Write((uint)22);
                    writer.Write(png.ToArray());
                }

                var source = ShellIconProvider.GetIcon(path) as BitmapSource;
                Assert(source is not null && source.IsFrozen, $"{size}px 图标未返回可跨线程位图");
                var rgba = new FormatConvertedBitmap(source!, PixelFormats.Bgra32, null, 0);
                var stride = rgba.PixelWidth * 4;
                var output = new byte[stride * rgba.PixelHeight];
                rgba.CopyPixels(output, stride, 0);
                var left = rgba.PixelWidth;
                var top = rgba.PixelHeight;
                var right = -1;
                var bottom = -1;
                for (var y = 0; y < rgba.PixelHeight; y++)
                {
                    for (var x = 0; x < rgba.PixelWidth; x++)
                    {
                        if (output[y * stride + x * 4 + 3] < 16) continue;
                        left = Math.Min(left, x);
                        top = Math.Min(top, y);
                        right = Math.Max(right, x);
                        bottom = Math.Max(bottom, y);
                    }
                }
                Assert(right - left + 1 >= rgba.PixelWidth / 2 && bottom - top + 1 >= rgba.PixelHeight / 2,
                    $"{size}px 图标可见区域 {right - left + 1}×{bottom - top + 1} 被装进 {rgba.PixelWidth}×{rgba.PixelHeight} 画布");
                // Shell 对新文件可能先返回较小帧；原始高清图是否应保留由上面的位图检查直接验证。
                Assert(rgba.PixelWidth >= 48, "Shell 回退帧应仍满足卡片图标的基本尺寸");
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static void TestFileBoxWindow()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-file-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var file = Path.Combine(temp, "映射示例.txt");
        var shortcut = Path.Combine(temp, "快捷方式.lnk");
        var folder = Path.Combine(temp, "资料");
        File.WriteAllText(file, "冰蓝桌面");
        File.WriteAllText(shortcut, "快捷方式占位内容");
        Directory.CreateDirectory(folder);
        var state = new FileBoxState { CornerRadius = 3 };
        FileMappingService.AddExisting(state, [file, shortcut, folder]);
        var backgroundTile = Task.Run(
                () => new FileBoxWindow.FileTile(state.Items.Single(item => item.Path == file)))
            .GetAwaiter()
            .GetResult();
        Assert(
            backgroundTile.Icon is null || backgroundTile.Icon.IsFrozen,
            "后台提取的桌面项目图标未冻结，不能安全返回 UI 线程");
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        Assert(
            list.Items.Cast<FileBoxWindow.FileTile>().All(tile => tile.Icon is null),
            "文件盒构造阶段仍在 UI 线程同步提取持久化图标");
        ShowAndPump(window);
        try
        {
            PumpUntil(
                () => list.Items.Cast<FileBoxWindow.FileTile>().Any(tile => tile.Icon is not null),
                "窗口 Loaded 后没有完成后台图标回填");
            Assert(
                list.Items.Cast<FileBoxWindow.FileTile>()
                    .All(tile => tile.Icon is null || tile.Icon.IsFrozen),
                "回填到 UI 的图标没有冻结");
            Assert(list.Items.Count == 3, "文件映射未显示为网格项");
            Assert(File.Exists(file), "创建 UI 映射不应移动原文件");
            Assert(
                window.ContextMenu.Items.OfType<MenuItem>()
                    .Where(item => item.Visibility == Visibility.Visible)
                    .Select(item => item.Header?.ToString())
                    .SequenceEqual(["在冰蓝桌面中设置…", "重命名", "锁定位置和大小", "新建", "悬停标题栏自动展开", "平时隐藏（移入显示）", "贴边隐藏", "删除此组件", "退出冰蓝桌面"]),
                "组件右键菜单应包含重命名并保持精简入口");
            var renameItem = window.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "重命名"));
            renameItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(window.IsTitleEditing, "右键点击重命名应进入卡片标题就地编辑");
            window.EndTitleEdit(commit: false);
            Pump();
            var buttons = FindVisualChildren<Button>(window).ToList();
            var importButton = buttons.Single(button => button.Name == "AddButton");
            Assert(importButton.ToolTip is string hint && hint.Contains("新建收纳盒", StringComparison.Ordinal)
                && hint.Contains("添加文件", StringComparison.Ordinal), "加号提示应包含添加文件和新建收纳盒");
            Assert(Equals(importButton.Content, "+"), "桌面分组盒缺少可见导入入口");
            importButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var addItems = importButton.ContextMenu?.Items.OfType<MenuItem>()
                .Where(item => item.Visibility == Visibility.Visible).ToList() ?? [];
            Assert(
                addItems.Select(item => item.Header?.ToString()).SequenceEqual(
                    ["选择文件…", "选择文件夹…", "导入桌面项目（用户与公共桌面）", "添加系统入口", "新建文件收纳盒", "框选新建文件收纳盒…", "新建文件夹收纳盒…"]),
                "桌面分组盒加号没有打开文件、文件夹、桌面导入、系统入口与新建收纳盒菜单");
            NewWidgetKind? requestedKind = null;
            window.NewWidgetRequested += kind => requestedKind = kind;
            addItems.Single(item => Equals(item.Header, "新建文件收纳盒")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(requestedKind == NewWidgetKind.FileBox, "加号菜单的“新建文件收纳盒”应请求新建文件收纳盒");
            importButton.ContextMenu!.IsOpen = false;
            var organizeRequested = false;
            window.OrganizeDesktopRequested += () => organizeRequested = true;
            var autoOrganizeButton = buttons.Single(
                button => Equals(button.Content, "自动整理"));
            autoOrganizeButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(organizeRequested, "可见自动整理按钮没有发出桌面归类请求");
            var sortButton = buttons.Single(button => Equals(button.ToolTip, "排序映射"));
            var sortItems = sortButton.ContextMenu?.Items.OfType<MenuItem>()
                .Where(item => item.Visibility == Visibility.Visible).ToList() ?? [];
            Assert(
                sortItems.Select(item => item.Header?.ToString())
                    .SequenceEqual(["手动调整（保留当前顺序）", "按名称", "按类型", "按修改时间（新的在前）"]),
                "桌面分组盒缺少手动、名称、类型或修改时间排序入口");
            sortItems.Single(item => Equals(item.Header, "按名称"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(
                state.Items.OrderBy(item => item.Order).Select(item => Path.GetFileName(item.Path))
                    .SequenceEqual(["快捷方式.lnk", "映射示例.txt", "资料"]),
                "名称排序入口未更新映射顺序");
            Assert(
                Require<TextBlock>(window, "CountText").Text == "3 项",
                "桌面分组盒没有明确提示仅保存映射");
            var presenter = list.ItemContainerGenerator.ContainerFromIndex(0) as ContentPresenter ??
                throw new InvalidOperationException("文件项容器没有生成");
            var tile = FindVisualChildren<Border>(presenter)
                .Single(x => Equals(x.Tag, "Interactive"));
            Assert(tile.ActualWidth >= 60d && Near(tile.Height, IconSizeRules.FileBoxTileHeight(IconSizeLevel.Standard)),
                "文件网格没有采用紧凑单元尺寸");
            Assert(tile.Background == Brushes.Transparent,
                "文件项仍叠加常驻白色卡片");
            Assert(
                tile.CornerRadius == window.ItemCornerRadius &&
                Near(tile.CornerRadius.TopLeft, 3d * 8d / 12d),
                "文件卡片没有随外圆角同步变化");
            var icon = FindVisualChildren<Image>(presenter).Single();
            Assert(Near(icon.Width, 43d) && Near(icon.Height, 43d),
                "文件图标没有采用 Pogget 43 DIP 尺寸");
            Assert(window.WidgetCornerRadius == 3, "文件盒没有应用自己的圆角状态");
            Assert(
                Require<Border>(window, "Surface").CornerRadius == new CornerRadius(3),
                "文件盒描边没有复用宿主圆角");
            Assert(
                Near(
                    Require<Border>(window, "TitleBarSurface").CornerRadius.TopLeft,
                    3d * 8d / 12d),
                "文件盒标题栏没有随外圆角同步变化");
            AssertAppearanceBrush(
                window.WidgetBackgroundBrush,
                Color.FromArgb(168, 255, 255, 255),
                SystemColors.WindowColor,
                "文件盒默认主体材质");
            AssertAppearanceBrush(
                window.WidgetHeaderBrush,
                Color.FromArgb(247, 91, 155, 213),
                SystemColors.ControlColor,
                "文件盒默认标题材质");
            var title = Require<TextBox>(window, "TitleEditor");
            Assert(
                title.FontFamily.Source == WidgetAppearanceRules.DefaultTitleFontFamily &&
                title.FontWeight == FontWeights.Bold &&
                title.FontStyle == FontStyles.Normal,
                "文件盒没有复用可自定义标题字体");
            var liveCapturePath = Environment.GetEnvironmentVariable("BINGLAN_UI_FILEBOX_CAPTURE");
            if (!string.IsNullOrWhiteSpace(liveCapturePath))
            {
                SaveLivePreview(window, liveCapturePath);
            }
            SavePreview(window, Path.Combine(Path.GetTempPath(), "BingLan-FileBoxPreview.png"));
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxInvalidStateAndSystemEntries()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-file-invalid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var validFile = Path.Combine(temp, "有效文件.txt");
        var missingFile = Path.Combine(temp, "已删除文件.txt");
        File.WriteAllText(validFile, "冰蓝桌面");
        File.WriteAllText(missingFile, "占位");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [missingFile, validFile]);
        File.Delete(missingFile);

        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        ShowAndPump(window);
        try
        {
            PumpUntil(
                () => window.InitialProbeCompleted &&
                    list.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter &&
                    list.ItemContainerGenerator.ContainerFromIndex(1) is ContentPresenter,
                "文件盒列表容器或初始校验未完成");

            var missingPresenter = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(0)!;
            var missingLabel = FindVisualChildren<TextBlock>(missingPresenter)
                .Single(tb => Equals(tb.Text, "已失效"));
            var missingIcon = FindVisualChildren<Image>(missingPresenter).Single();
            Assert(missingLabel.Visibility == Visibility.Visible, "已失效标签在缺失映射上没有显示");
            Assert(missingIcon.Opacity < 1d, "缺失映射的图标没有变暗");
            Assert(
                ((FileBoxWindow.FileTile)list.Items[0]!).IsMissing,
                "已删除路径没有在加载时标记为失效");

            var validPresenter = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(1)!;
            var validLabel = FindVisualChildren<TextBlock>(validPresenter)
                .Single(tb => Equals(tb.Text, "已失效"));
            var validIcon = FindVisualChildren<Image>(validPresenter).Single();
            Assert(validLabel.Visibility == Visibility.Collapsed, "存在的映射不应显示已失效标签");
            Assert(validIcon.Opacity == 1d, "存在的映射不应变暗图标");
            Assert(
                !((FileBoxWindow.FileTile)list.Items[1]!).IsMissing,
                "存在的路径被错误标记为失效");

            var missingButton = FindVisualChildren<Button>(missingPresenter)
                .Single(button => button.DataContext is FileBoxWindow.FileTile);
            var missingMenu = missingButton.ContextMenu ?? throw new InvalidOperationException("找不到文件项右键菜单");
            missingMenu.DataContext = missingButton.DataContext;
            InvokeContextMenuOpened(window, missingMenu);
            var missingMenuHeaders = missingMenu.Items.OfType<MenuItem>()
                .Select(item => item.Header?.ToString()).ToList();
            Assert(
                missingMenuHeaders.SequenceEqual(
                    ["打开", "在盒内打开", "打开方式…", "打开所在位置", "复制", "刷新图标", "上移", "下移", "重命名…", "修改显示名称…", "移到其他收纳盒", "重新定位…", "从收纳盒移除（不删文件）", "删除到回收站…"]),
                "文件项右键菜单缺少打开所在位置、刷新图标、显示名称、转移或重新定位入口");
            Assert(missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "在盒内打开"))
                .Visibility == Visibility.Collapsed, "普通映射不显示盒内浏览入口");
            Assert(
                missingMenu.Items.OfType<FrameworkElement>()
                    .Where(element => Equals(element.Tag, "DeleteOriginal"))
                    .All(element => element.Visibility == Visibility.Collapsed),
                "未开启删除原文件时不应显示删除入口");
            Assert(
                missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "移到其他收纳盒"))
                    .Visibility == Visibility.Collapsed,
                "只有一个分组盒时不应显示转移入口");
            Assert(
                missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "打开所在位置"))
                    .Visibility == Visibility.Visible,
                "普通映射不应隐藏打开所在位置");
            Assert(
                missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "重新定位…"))
                    .Visibility == Visibility.Visible,
                "失效映射应提供重新定位入口");
            Assert(
                missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "打开方式…"))
                    .Visibility == Visibility.Collapsed,
                "失效映射不应提供打开方式");
            Assert(
                missingMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "重命名…"))
                    .Visibility == Visibility.Collapsed,
                "失效映射不应提供重命名原文件入口");

            var buttons = FindVisualChildren<Button>(window).ToList();
            var addButton = buttons.Single(button => button.Name == "AddButton");
            addButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var systemEntryMenu = addButton.ContextMenu!.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "添加系统入口"));
            Assert(
                systemEntryMenu.Items.OfType<MenuItem>().Select(item => item.Header?.ToString())
                    .SequenceEqual(["此电脑", "回收站", "下载", "桌面"]),
                "系统入口子菜单没有提供此电脑、回收站、下载和桌面");
            var recycleBinItem = systemEntryMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "回收站"));
            recycleBinItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            addButton.ContextMenu!.IsOpen = false;
            PumpUntil(
                () => list.Items.Cast<FileBoxWindow.FileTile>().Any(tile => tile.Name == "回收站"),
                "系统入口没有加入分组盒");

            var recycleTile = list.Items.Cast<FileBoxWindow.FileTile>().Single(tile => tile.Name == "回收站");
            Assert(recycleTile.IsShellEntry, "回收站条目没有识别为系统入口");
            Assert(!recycleTile.IsMissing, "系统入口不应被标记为已失效");

            var recycleIndex = list.Items.IndexOf(recycleTile);
            PumpUntil(
                () => list.ItemContainerGenerator.ContainerFromIndex(recycleIndex) is ContentPresenter,
                "系统入口的容器没有生成");
            var recyclePresenter = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(recycleIndex)!;
            var recycleLabel = FindVisualChildren<TextBlock>(recyclePresenter)
                .Single(tb => Equals(tb.Text, "已失效"));
            Assert(recycleLabel.Visibility == Visibility.Collapsed, "系统入口不应显示已失效标签");

            var recycleButton = FindVisualChildren<Button>(recyclePresenter)
                .Single(button => button.DataContext is FileBoxWindow.FileTile);
            var recycleMenu = recycleButton.ContextMenu ?? throw new InvalidOperationException("系统入口没有右键菜单");
            recycleMenu.DataContext = recycleButton.DataContext;
            InvokeContextMenuOpened(window, recycleMenu);
            Assert(
                recycleMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "打开所在位置"))
                    .Visibility == Visibility.Collapsed,
                "系统入口不应提供打开所在位置");
            Assert(
                recycleMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "重新定位…"))
                    .Visibility == Visibility.Collapsed,
                "系统入口不应提供重新定位");
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileMappingWatchClearsDeletedMapping()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-watch-gone-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var file = Path.Combine(temp, "将被删除.txt");
        File.WriteAllText(file, "冰蓝桌面");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [file]);
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        ShowAndPump(window);
        var watcher = new FileMappingWatchService(
            () => Task.FromResult(window.RemoveGoneMappings(
                FileMappingService.CollectGonePaths(state.Items.Select(item => (item.Id, item.Path))))),
            _ => Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty));
        watcher.UpdateWatchedDirectories(
            FileMappingService.CollectExistingParentDirectories(state.Items.Select(item => item.Path)));
        var registered = watcher.WaitForWatchersAsync();
        PumpUntil(() => registered.IsCompleted, "目录身份和文件监听应完成注册");
        registered.GetAwaiter().GetResult();
        try
        {
            Assert(list.Items.Count == 1, "测试开始时分组盒应有一项映射");
            File.Delete(file);
            PumpUntil(() => list.Items.Count == 0, "原文件被删除后映射没有自动移除");
            Assert(state.Items.Count == 0, "自动清除后状态里不应残留失效映射");
            Assert(!File.Exists(file), "自动清除不应恢复或改动原文件");
        }
        finally
        {
            watcher.Dispose();
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxAutomationToggle()
    {
        var automation = false;
        var deleteOriginals = false;
        var headerTools = false;
        var applied = new List<bool>();
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                IsFileBoxAutomationEnabled = () => automation,
                SetFileBoxAutomation = value =>
                {
                    automation = value;
                    applied.Add(value);
                },
                IsFileBoxDeleteOriginalsEnabled = () => deleteOriginals,
                SetFileBoxDeleteOriginals = value => deleteOriginals = value,
                IsHeaderToolsOnHover = () => headerTools,
                SetHeaderToolsOnHover = value => headerTools = value
            });
        ShowAndPump(window);
        try
        {
            var toggle = Require<CheckBox>(window, "FileBoxAutomationCheckBox");
            Assert(toggle.IsChecked == false && applied.Count == 0, "分组盒自动刷新应默认关闭且加载时不写回");
            toggle.IsChecked = true;
            Pump();
            Assert(applied.SequenceEqual([true]) && automation, "勾选后应开启分组盒自动刷新");
            toggle.IsChecked = false;
            Pump();
            Assert(applied.SequenceEqual([true, false]) && !automation, "取消勾选后应关闭分组盒自动刷新");

            var deleteToggle = Require<CheckBox>(window, "FileBoxDeleteOriginalsCheckBox");
            Assert(deleteToggle.IsChecked == false && !deleteOriginals, "允许删除原文件应默认关闭");
            deleteToggle.IsChecked = true;
            Pump();
            Assert(deleteOriginals, "勾选后应开启删除原文件");
            deleteToggle.IsChecked = false;
            Pump();
            Assert(!deleteOriginals, "取消勾选后应关闭删除原文件");

            var headerToggle = Require<CheckBox>(window, "HeaderToolsOnHoverCheckBox");
            Assert(headerToggle.IsChecked == false && !headerTools, "标题栏按钮悬停显示应默认关闭");
            headerToggle.IsChecked = true;
            Pump();
            Assert(headerTools, "勾选后应开启标题栏按钮悬停显示");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestGridSnapToggle()
    {
        var style = new BingLan.Core.Models.DesktopStyleState();
        var applied = 0;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                Style = style,
                ApplyStyle = () => applied++
            });
        ShowAndPump(window);
        try
        {
            var toggle = Require<CheckBox>(window, "GridSnapCheckBox");
            Assert(toggle.IsChecked == false && applied == 0, "网格对齐应默认关闭且加载时不写回");
            toggle.IsChecked = true;
            Pump();
            Assert(style.GridSnap && applied == 1, "勾选后应开启网格对齐并立即应用");
            toggle.IsChecked = false;
            Pump();
            Assert(!style.GridSnap && applied == 2, "取消勾选后应关闭网格对齐");

            var rim = Require<CheckBox>(window, "LitRimCheckBox");
            Assert(rim.IsChecked == false && !style.LitRim, "亮边应默认关闭");
            rim.IsChecked = true;
            Pump();
            Assert(style.LitRim && applied == 3, "勾选后应开启亮边并立即应用");
            rim.IsChecked = false;
            Pump();
            Assert(!style.LitRim && applied == 4, "取消勾选后应关闭亮边");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestTodoLinkedFilesAndDueSoon()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-links-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var report = Path.Combine(temp, "季度报告.docx");
        File.WriteAllText(report, "draft");
        try
        {
            var state = new TodoWidgetState();
            var item = TodoService.Add(state, "改报告第三节");
            var window = new TodoWidgetWindow(state);
            ShowAndPump(window);
            try
            {
                var row = FindVisualChildren<Border>(window)
                    .First(border => border.DataContext == item && border.Tag as string == "Interactive");

                // Dropping files links them to the row's entry; duplicates and malformed
                // paths drop out, and the entry's text stays untouched. (DragEventArgs
                // has no public constructor, so the test drives the same seam the
                // PreviewDrop handler delegates to.)
                var data = new DataObject(
                    System.Windows.DataFormats.FileDrop,
                    new[] { report, report.ToUpperInvariant(), "C:|bad", temp });
                window.LinkDroppedPaths(item, data);
                Pump();
                Assert(item.Text == "改报告第三节", "拖放不应把路径写进待办文本");
                Assert(item.LinkedPaths.Count == 2
                    && item.LinkedPaths.Contains(report) && item.LinkedPaths.Contains(temp),
                    "拖放应关联文件与文件夹并去掉重复、畸形路径");

                var openButtons = FindVisualChildren<Button>(row)
                    .Where(button => System.Windows.Automation.AutomationProperties.GetName(button) == "打开关联文件")
                    .ToList();
                Assert(openButtons.Count == 2
                    && openButtons.Any(button => button.Content as string == "季度报告.docx"),
                    "关联应以文件名显示为可点击标签");

                var reportButton = openButtons.First(button => button.Content as string == "季度报告.docx");
                var chip = ChipOf(reportButton, report);
                Assert(chip is not null, "关联标签应带完整路径提示");
                FindVisualChildren<Button>(chip!)
                    .First(button => System.Windows.Automation.AutomationProperties.GetName(button) == "移除关联文件")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Assert(!item.LinkedPaths.Contains(report) && item.LinkedPaths.Contains(temp),
                    "点 ✕ 应只移除对应关联");

                // A deadline inside the due-soon window tints the row through the theme brush.
                var dueBrush = new SolidColorBrush(Colors.Orange);
                dueBrush.Freeze();
                window.Resources["TodoDueSoonBrush"] = dueBrush;
                item.DeadlineDate = DateTime.Today;
                item.DeadlineTime = new TimeOnly(23, 59);
                item.RefreshCountdownLabel();
                Pump();
                Assert(ReferenceEquals(row.Background, dueBrush), "临期待办行应换成临期底色");
                item.DeadlineDate = DateTime.Today.AddDays(3);
                item.DeadlineTime = null;
                item.RefreshCountdownLabel();
                Pump();
                Assert(!ReferenceEquals(row.Background, dueBrush), "远离截止后应恢复普通底色");
            }
            finally
            {
                window.CanClose = true;
                window.Close();
            }
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static Border? ChipOf(Button chipButton, string path)
    {
        var current = (DependencyObject?)chipButton;
        while (current is not null)
        {
            if (current is Border { ToolTip: string tip } border && tip == path)
            {
                return border;
            }
            current = current is System.Windows.Media.Visual
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void TestFileMappingWatchImportTrigger()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-watch-import-{Guid.NewGuid():N}");
        var importDir = Path.Combine(temp, "桌面");
        var otherDir = Path.Combine(temp, "其他目录");
        Directory.CreateDirectory(importDir);
        Directory.CreateDirectory(otherDir);
        var oldFile = Path.Combine(importDir, "已在桌面的旧文件.txt");
        File.WriteAllText(oldFile, "x");
        File.SetAttributes(oldFile, FileAttributes.Hidden);
        var collector = new FileBoxState { CollectExtensions = [".txt", ".part"] };
        FileBoxState[] boxes = [collector];
        var imported = new List<string>();
        var watcher = new FileMappingWatchService(
            () => Task.CompletedTask,
            paths =>
            {
                imported.AddRange(paths);
                var prepared = FileMappingService.PrepareAutomaticDesktopEntries(paths);
                var distribution = FileMappingService.DistributePreparedAutomatically(prepared, boxes, boxes);
                if (distribution.ByBox.TryGetValue(collector.Id, out var candidates))
                {
                    FileMappingService.AddPrepared(collector, candidates, explicitImport: false);
                }
                return Task.FromResult(prepared.TemporarilyHiddenPaths);
            });
        watcher.UpdateWatchedDirectories([otherDir]);
        watcher.UpdateImportDirectories([importDir]);
        var registered = watcher.WaitForWatchersAsync();
        PumpUntil(() => registered.IsCompleted, "桌面与其他目录的监听应完成注册");
        registered.GetAwaiter().GetResult();
        try
        {
            var partialFile = Path.Combine(importDir, "下载中.part");
            var watchHandles = typeof(FileMappingWatchService).GetField("_watchers",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var desktopWatcher = ((Dictionary<string, FileSystemWatcher>)watchHandles!.GetValue(watcher)!)[importDir];
            var snapshotField = typeof(FileMappingWatchService).GetField("_importDirectories",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var desktopSnapshot = ((System.Collections.IDictionary)snapshotField!.GetValue(watcher)!)[importDir]!;
            var knownEntries = desktopSnapshot.GetType().GetProperty("Entries")!;
            PumpUntil(() => knownEntries.GetValue(desktopSnapshot) is HashSet<string> entries && entries.Contains(oldFile),
                "桌面已有路径应先作为溢出恢复的基线");
            void CreateWithQueuedNotification(string path)
            {
                var created = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                FileSystemEventHandler onCreated = (_, e) =>
                {
                    if (e.FullPath == path)
                    {
                        created.TrySetResult();
                    }
                };
                desktopWatcher.Created += onCreated;
                try
                {
                    File.WriteAllText(path, "x");
                    Assert(created.Task.Wait(TimeSpan.FromSeconds(5)), "桌面监视器应将新增路径排到 Dispatcher");
                }
                finally
                {
                    desktopWatcher.Created -= onCreated;
                }
            }

            CreateWithQueuedNotification(partialFile);
            watcher.UpdateImportDirectories([importDir.ToUpperInvariant(), importDir]);
            File.WriteAllText(Path.Combine(otherDir, "普通.txt"), "x");
            PumpUntil(() => imported.Count > 0, "相同目录重新设置应保留已排队的通知");
            Assert(imported.SequenceEqual([partialFile]) && collector.Items.Count == 0,
                "忽略非桌面目录的事件，并且不要收纳桌面的部分下载或历史文件");

            var finalFile = Path.Combine(importDir, "下载完成.txt");
            var newFile = Path.Combine(importDir, "新桌面文件.txt");
            File.Move(partialFile, finalFile);
            File.WriteAllText(newFile, "x");
            PumpUntil(() => collector.Items.Count == 2, "桌面新建和改名完成的项目都应自动收纳");
            Assert(collector.Items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals([finalFile, newFile]),
                "新增事件只收纳实际新增和改名的桌面文件，保留原有分类");

            var missedFile = Path.Combine(importDir, "溢出期间新增.txt");
            desktopWatcher.EnableRaisingEvents = false;
            File.WriteAllText(missedFile, "x");
            desktopWatcher.EnableRaisingEvents = true;
            var reportError = typeof(FileSystemWatcher).GetMethod("OnError",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            reportError.Invoke(desktopWatcher, [new ErrorEventArgs(new InternalBufferOverflowException())]);
            PumpUntil(() => collector.Items.Any(item => item.Path == missedFile), "应补收溢出期间遗漏的新增路径");
            Assert(!imported.Contains(oldFile) && imported.Count(path => path == missedFile) == 1
                && collector.Items.Count == 3,
                "溢出恢复只导入基线之后缺失的通知，已有桌面文件继续留在盒外");

            var retryFile = Path.Combine(importDir, "复扫找回.txt");
            desktopWatcher.EnableRaisingEvents = false;
            File.WriteAllText(retryFile, "x");
            desktopWatcher.EnableRaisingEvents = true;
            var completeScan = typeof(FileMappingWatchService).GetMethod("CompleteDesktopScan",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            desktopSnapshot.GetType().GetProperty("ScanAgain")!.SetValue(desktopSnapshot, true);
            completeScan.Invoke(watcher, [importDir, desktopSnapshot, new Dictionary<string, bool>(), null]);
            PumpUntil(() => collector.Items.Any(item => item.Path == retryFile), "一次读取失败后，已请求的复扫仍应补回新增路径");
            Assert(!imported.Contains(oldFile), "复扫应继续使用最近一次成功的基线");

            watcher.UpdateWatchedDirectories([otherDir, importDir]);
            var oldEvent = Path.Combine(importDir, "关闭开关前排队.txt");
            CreateWithQueuedNotification(oldEvent);
            watcher.UpdateImportDirectories([]);
            watcher.UpdateImportDirectories([importDir]);
            var currentEvent = Path.Combine(importDir, "重新开启后新增.txt");
            File.WriteAllText(currentEvent, "x");
            PumpUntil(() => collector.Items.Any(item => item.Path == currentEvent), "重新开启后应继续收纳新增项目");
            Assert(!imported.Contains(oldEvent), "关闭后重新开启时，旧一轮排队事件应失效");

            var hiddenFile = Path.Combine(importDir, "新建时隐藏.txt");
            File.WriteAllText(hiddenFile, "x");
            File.SetAttributes(hiddenFile, FileAttributes.Hidden);
            PumpUntil(() => imported.Contains(hiddenFile), "新建的隐藏项应经过一次检查");
            Assert(collector.Items.All(item => item.Path != hiddenFile), "隐藏项应留在盒外，直到变为可见");

            var manual = collector.Items.Single(item => item.Path == currentEvent);
            FileMappingService.Remove(collector, manual.Id);
            var currentEventChecks = imported.Count(path => path == currentEvent);
            File.SetAttributes(currentEvent, FileAttributes.Hidden);
            File.SetAttributes(currentEvent, FileAttributes.Normal);
            File.SetAttributes(oldFile, FileAttributes.Normal);
            File.SetAttributes(hiddenFile, FileAttributes.Normal);
            PumpUntil(() => collector.Items.Any(item => item.Path == hiddenFile), "本轮新建的隐藏项变为可见时应自动收纳");
            Assert(!imported.Contains(oldFile) && imported.Count(path => path == currentEvent) == currentEventChecks
                && collector.Items.All(item => item.Path != currentEvent),
                "历史隐藏项和已手动移除的映射不能因属性变化重新收纳");
        }
        finally
        {
            watcher.Dispose();
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxRenameAndTransfer()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-file-transfer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var file = Path.Combine(temp, "季度报告.txt");
        File.WriteAllText(file, "冰蓝桌面");
        var sourceState = new FileBoxState();
        FileMappingService.AddExisting(sourceState, [file]);
        var source = new FileBoxWindow(sourceState);
        var target = new FileBoxWindow(new FileBoxState
        {
            Title = "工作",
            Placement = new WindowPlacement { Left = 860, Top = 92, Width = 366, Height = 306 }
        });
        source.OtherBoxes = () => [target];
        var sourceList = Require<ItemsControl>(source, "FileList");
        var targetList = Require<ItemsControl>(target, "FileList");
        ShowAndPump(source);
        ShowAndPump(target);
        try
        {
            source.RenameMapping((FileBoxWindow.FileTile)sourceList.Items[0]!, "  Q3 报告  ");
            PumpUntil(
                () => sourceList.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter,
                "改名后的文件项容器未生成");
            var tile = (FileBoxWindow.FileTile)sourceList.Items[0]!;
            Assert(
                tile.Name == "Q3 报告" && sourceState.Items[0].Title == "Q3 报告" && tile.Path == file,
                "显示名称没有写入映射或改变了路径");
            Assert(File.Exists(file), "修改显示名称不得重命名原文件");

            var presenter = (ContentPresenter)sourceList.ItemContainerGenerator.ContainerFromIndex(0)!;
            var button = FindVisualChildren<Button>(presenter)
                .Single(candidate => candidate.DataContext is FileBoxWindow.FileTile);
            var menu = button.ContextMenu ?? throw new InvalidOperationException("找不到文件项右键菜单");
            menu.DataContext = tile;
            InvokeContextMenuOpened(source, menu);
            var transfer = menu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "移到其他收纳盒"));
            var destination = transfer.Items.OfType<MenuItem>().Single();
            Assert(
                transfer.Visibility == Visibility.Visible && Equals(destination.Header, "工作"),
                "转移菜单没有列出另一个分组盒");
            destination.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();

            Assert(
                sourceList.Items.Count == 0 && source.State.Items.Count == 0,
                "转移后原分组盒仍保留映射");
            Assert(
                targetList.Items.Count == 1 &&
                ((FileBoxWindow.FileTile)targetList.Items[0]!).Name == "Q3 报告" &&
                target.State.Items.Single().Path == file,
                "转移后目标分组盒没有得到带显示名称的映射");
            Assert(File.Exists(file), "转移映射不得移动原文件");
        }
        finally
        {
            Close(source);
            Close(target);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxDeleteOriginal()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-delete-original-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var kept = Path.Combine(temp, "保留.txt");
        var recycled = Path.Combine(temp, $"冰蓝测试删除-{Guid.NewGuid():N}.txt");
        File.WriteAllText(kept, "冰蓝桌面");
        File.WriteAllText(recycled, "冰蓝桌面");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [kept, recycled]);
        var enabled = false;
        var confirmations = 0;
        var confirm = false;
        var window = new FileBoxWindow(state)
        {
            IsDeleteOriginalsEnabled = () => enabled,
            ConfirmDeleteOriginal = _ =>
            {
                confirmations++;
                return confirm;
            }
        };
        var list = Require<ItemsControl>(window, "FileList");
        ShowAndPump(window);
        try
        {
            PumpUntil(
                () => list.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter,
                "文件项容器未生成");
            var keptTile = list.Items.OfType<FileBoxWindow.FileTile>().Single(tile => tile.Path == kept);
            var presenter = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(keptTile);
            var button = FindVisualChildren<Button>(presenter)
                .Single(candidate => candidate.DataContext is FileBoxWindow.FileTile);
            var menu = button.ContextMenu ?? throw new InvalidOperationException("找不到文件项右键菜单");
            menu.DataContext = keptTile;
            var deleteItem = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "DeleteOriginal"));

            InvokeContextMenuOpened(window, menu);
            Assert(deleteItem.Visibility == Visibility.Collapsed, "未开启时右键菜单不应出现“删除到回收站”");
            Assert(!Wait(window.DeleteOriginalAsync(keptTile)) && confirmations == 0 && File.Exists(kept),
                "未开启时不得删除原文件，也不应弹出确认");

            button.Focus();
            Pump();
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Delete)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            Pump();
            Assert(state.Items.Count == 2 && File.Exists(kept), "未开启时 Delete 键不得移除映射或删除原文件");

            // 接上开启入口后，未开启时菜单也给出删除项；点它先征求开启，拒绝则什么都不动。
            var enableAsks = 0;
            var allowEnable = false;
            window.EnableDeleteOriginals = () => enabled = true;
            window.ConfirmEnableDeleteOriginals = _ =>
            {
                enableAsks++;
                return allowEnable;
            };
            InvokeContextMenuOpened(window, menu);
            Assert(deleteItem.Visibility == Visibility.Visible && string.IsNullOrEmpty(deleteItem.InputGestureText),
                "未开启时只给出菜单入口，不提示不可用的快捷键");
            Assert(!Wait(window.DeleteOriginalAsync(keptTile)) && enableAsks == 1 && confirmations == 0
                && !enabled && File.Exists(kept),
                "拒绝开启时不得开启设置、不得弹删除确认，也不得删除原文件");
            allowEnable = true;
            Assert(!Wait(window.DeleteOriginalAsync(keptTile)) && enableAsks == 2 && enabled && confirmations == 1
                && File.Exists(kept),
                "同意开启后应打开设置，再按原流程确认删除；确认时选“否”仍保留原文件");

            InvokeContextMenuOpened(window, menu);
            Assert(deleteItem.Visibility == Visibility.Visible && deleteItem.InputGestureText == "Delete",
                "开启后右键菜单应显示删除快捷键");

            Assert(!Wait(window.DeleteOriginalAsync(keptTile)) && confirmations == 2 && enableAsks == 2,
                "开启后删除前应先确认，不再征求开启");
            Assert(File.Exists(kept) && state.Items.Count == 2, "确认时选“否”应保留原文件和映射");

            confirm = true;
            var recycledTile = list.Items.OfType<FileBoxWindow.FileTile>().Single(tile => tile.Path == recycled);
            Assert(Wait(window.DeleteOriginalAsync(recycledTile)), "确认后应删除成功");
            Assert(!File.Exists(recycled), "确认后原文件应被移走");
            Assert(state.Items.Count == 1 && state.Items.Single().Path == kept, "删除后只应移除对应映射");
            Assert(IsInRecycleBin(Path.GetFileNameWithoutExtension(recycled)), "原文件应进入回收站而不是被永久删除");
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxMultiSelect()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-multi-select-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var paths = Enumerable.Range(1, 4)
            .Select(index => Path.Combine(temp, $"文件{index}.txt"))
            .ToArray();
        foreach (var path in paths)
        {
            File.WriteAllText(path, "冰蓝桌面");
        }

        var state = new FileBoxState();
        FileMappingService.AddExisting(state, paths);
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        ShowAndPump(window);
        try
        {
            PumpUntil(
                () => list.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter,
                "文件项容器未生成");
            FileBoxWindow.FileTile Tile(string path) =>
                list.Items.OfType<FileBoxWindow.FileTile>().Single(tile => tile.Path == path);

            // 选择语义：无修饰单击只选一项，Ctrl 切换加选，Shift 从锚点取范围。
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            Assert(Tile(paths[0]).IsSelected && !Tile(paths[1]).IsSelected, "无修饰点击应只选中点击项");
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            Assert(Tile(paths[0]).IsSelected && Tile(paths[1]).IsSelected, "Ctrl 点击应加选");
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            Assert(Tile(paths[0]).IsSelected && !Tile(paths[1]).IsSelected, "再次 Ctrl 点击应取消该项");
            window.HandleTilePointerSelect(Tile(paths[3]), ModifierKeys.Shift);
            Assert(
                !Tile(paths[0]).IsSelected && Tile(paths[1]).IsSelected
                && Tile(paths[2]).IsSelected && Tile(paths[3]).IsSelected,
                "Shift 应选中锚点到目标的连续范围（Ctrl 后锚点已随点击移动）");

            // 选中高亮要真实落在瓦片上，而不是只改了数据。
            Pump();
            var selectedButton = TileButton(list, Tile(paths[1]));
            var highlight = FindVisualChildren<Border>(selectedButton)
                .Single(border => border.Name == "SelectionHighlight");
            Assert(
                highlight.Visibility == Visibility.Visible,
                "选中瓦片应显示选中高亮层");

            // 无锚点时 Shift 只选点击项。
            window.ClearSelection();
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.Shift);
            Assert(
                !Tile(paths[0]).IsSelected && Tile(paths[2]).IsSelected && !Tile(paths[3]).IsSelected,
                "无锚点 Shift 应只选中点击项");

            // Esc 与空白处单击清空选中。
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            window.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            Pump();
            Assert(window.SelectedTiles().Count == 0, "Esc 应清空选中");
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            });
            Pump();
            Assert(window.SelectedTiles().Count == 0, "点击空白处应清空选中");

            // 按在可拖动的空白处（如标题栏）时，基类先开始拖动并把事件标为已处理，选中仍应清空。
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.None);
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Handled = true
            });
            Assert(window.SelectedTiles().Count == 0, "点击可拖动的空白处应清空选中");

            // 右键多选项换批量菜单，右键未选中项保持单项菜单。
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.Control);
            selectedButton = TileButton(list, Tile(paths[0]));
            selectedButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent
            });
            Assert(
                Equals(selectedButton.ContextMenu, window.TryFindResource("FileTileBatchContextMenu")),
                "右键多选中的瓦片应使用批量菜单");
            var unselectedButton = TileButton(list, Tile(paths[1]));
            unselectedButton.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
            {
                RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent
            });
            Assert(
                Equals(unselectedButton.ContextMenu, window.TryFindResource("FileTileContextMenu")),
                "右键未选中的瓦片应保持单项菜单");

            // 列表重建（失效清扫）与视图切换都不得丢失选中。
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            File.Delete(paths[3]);
            var goneId = state.Items.Single(item => item.Path == paths[3]).Id;
            window.RemoveGoneMappings(new Dictionary<Guid, string> { [goneId] = paths[3] });
            Pump();
            Assert(
                Tile(paths[0]).IsSelected && Tile(paths[1]).IsSelected && list.Items.Count == 3,
                "失效清扫重建列表后选中应保留");
            window.SetViewMode(FileBoxViewMode.List);
            Pump();
            Assert(
                Tile(paths[0]).IsSelected && Tile(paths[1]).IsSelected,
                "切换视图后选中应保留");
        }
        finally
        {
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxBatchOperations()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-batch-ops-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var paths = Enumerable.Range(1, 3)
            .Select(index => Path.Combine(temp, $"批量{index}.txt"))
            .ToArray();
        foreach (var path in paths)
        {
            File.WriteAllText(path, "冰蓝桌面");
        }

        var state = new FileBoxState();
        FileMappingService.AddExisting(state, paths);
        FileMappingService.AddSystemEntry(state, "shell:MyComputerFolder", "此电脑");
        var enabled = false;
        var confirmations = 0;
        var recycled = new List<string>();
        var window = new FileBoxWindow(state)
        {
            IsDeleteOriginalsEnabled = () => enabled,
            ConfirmDeleteOriginals = tiles =>
            {
                confirmations++;
                return tiles.Count > 0;
            },
            RecycleOriginal = (path, _) =>
            {
                recycled.Add(path);
                return Task.FromResult(RecycleResult.Recycled);
            }
        };
        var target = new FileBoxWindow(new FileBoxState
        {
            Title = "归档",
            Placement = new WindowPlacement { Left = 860, Top = 92, Width = 366, Height = 306 }
        });
        window.OtherBoxes = () => [target];
        var list = Require<ItemsControl>(window, "FileList");
        var targetList = Require<ItemsControl>(target, "FileList");
        ShowAndPump(window);
        ShowAndPump(target);
        try
        {
            PumpUntil(
                () => list.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter,
                "文件项容器未生成");
            FileBoxWindow.FileTile Tile(string path) =>
                list.Items.OfType<FileBoxWindow.FileTile>().Single(tile => tile.Path == path);

            var batchMenu = (ContextMenu)window.FindResource("FileTileBatchContextMenu");

            // 批量菜单标出数量；Shell 入口计入移除但绝不计入回收。
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            window.HandleTilePointerSelect(Tile("shell:MyComputerFolder"), ModifierKeys.Control);
            InvokeBatchContextMenuOpened(window, batchMenu);
            var removeItem = batchMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "BatchRemove"));
            var transferItem = batchMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "BatchTransfer"));
            var deleteItem = batchMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "DeleteOriginal"));
            Assert(Equals(removeItem.Header, "从收纳盒移除 3 项（不删文件）"), "批量移除应按全部选中计数");
            Assert(deleteItem.Visibility == Visibility.Collapsed, "未开启删除原文件时不应出现批量删除项");
            enabled = true;
            InvokeBatchContextMenuOpened(window, batchMenu);
            Assert(
                deleteItem.Visibility == Visibility.Visible && deleteItem.InputGestureText == "Delete"
                && Equals(deleteItem.Header, "删除 2 项到回收站…"),
                "开启后批量删除项应排除 Shell 入口并带数量显示");
            Assert(
                Equals(transferItem.Items.OfType<MenuItem>().Single().Header, "归档"),
                "批量转移应列出其他分组盒");

            // 批量移除只删映射，不动原文件。
            window.HandleTilePointerSelect(Tile("shell:MyComputerFolder"), ModifierKeys.Control);
            removeItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(
                state.Items.Count == 2 && list.Items.Count == 2 && window.SelectedTiles().Count == 0,
                "批量移除应删除选中映射并清空选中");
            Assert(
                File.Exists(paths[0]) && File.Exists(paths[1]),
                "批量移除映射不得删除原文件");

            // 批量转移：全部移到目标盒；目标已有的项被跳过并说明。
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile("shell:MyComputerFolder"), ModifierKeys.Control);
            InvokeBatchContextMenuOpened(window, batchMenu);
            transferItem.Items.OfType<MenuItem>().Single()
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(
                list.Items.Count == 0 && state.Items.Count == 0 && targetList.Items.Count == 2,
                "批量转移应把选中映射移到目标盒");
            Assert(
                File.Exists(paths[2]),
                "批量转移不得移动原文件");

            Wait(window.AddMappingsAsync([paths[0], paths[2]]));
            Pump();
            window.HandleTilePointerSelect(Tile(paths[0]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.Control);
            InvokeBatchContextMenuOpened(window, batchMenu);
            transferItem.Items.OfType<MenuItem>().Single()
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert(
                list.Items.Count == 1 && list.Items.OfType<FileBoxWindow.FileTile>().Single().Path == paths[2],
                "目标盒已有的项应留在源盒");
            var status = Require<TextBlock>(window, "StatusText");
            Assert(
                status.Text.Contains("已存在于", StringComparison.Ordinal),
                "跳过的转移应说明目标盒已有该项目");

            // Delete 键在多选时走批量删除：一次确认，逐项回收。
            Wait(window.AddMappingsAsync([paths[1]]));
            Pump();
            void Press(Key key) => Keyboard.FocusedElement!.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            FileBoxWindow.FileTile? asked = null;
            window.ConfirmDeleteOriginal = tile => { asked = tile; return false; };
            window.Activate();
            Pump();
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.None);
            var focusedButton = TileButton(list, Tile(paths[2]));
            focusedButton.Focus();
            PumpUntil(() => focusedButton.IsKeyboardFocused, "测试文件项未获得键盘焦点");
            Press(Key.Escape);
            Assert(focusedButton.IsKeyboardFocused, "Esc 取消选择后仍能接收下一次快捷键");
            Press(Key.Delete);
            Assert(asked is null && window.SelectedTiles().Count == 0, "Esc 清空选中后不能删除焦点文件");
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.Control);
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.Control);
            TileButton(list, Tile(paths[2])).Focus();
            Press(Key.Delete);
            Assert(asked == Tile(paths[1]), "Ctrl 取消一项后只能请求删除仍选中的文件");
            asked = null;
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            Press(Key.Delete);
            Assert(asked is null && recycled.Count == 0, "取消全部选中后即使仍有焦点也不弹删除确认");
            window.HandleTilePointerSelect(Tile(paths[2]), ModifierKeys.None);
            window.HandleTilePointerSelect(Tile(paths[1]), ModifierKeys.Control);
            TileButton(list, Tile(paths[2])).Focus();
            Pump();
            Press(Key.Delete);
            PumpUntil(() => recycled.Count == 2, "Delete 键批量删除没有完成");
            Assert(confirmations == 1, "批量删除应只确认一次");
            Assert(
                recycled.All(path => paths.Contains(path)),
                "批量删除只应回收真实文件");
            Assert(
                state.Items.Count == 0 && list.Items.Count == 0 && File.Exists(paths[0]) && File.Exists(paths[1]),
                "stub 回收后映射应移除且磁盘原文件保持原状");
        }
        finally
        {
            Close(window);
            Close(target);
            Directory.Delete(temp, true);
        }
    }

    private static Button TileButton(ItemsControl list, FileBoxWindow.FileTile tile)
    {
        var presenter = (ContentPresenter?)list.ItemContainerGenerator.ContainerFromItem(tile)
            ?? throw new InvalidOperationException("找不到文件项容器");
        return FindVisualChildren<Button>(presenter)
            .Single(candidate => candidate.DataContext is FileBoxWindow.FileTile);
    }

    private static void InvokeBatchContextMenuOpened(FileBoxWindow window, ContextMenu menu)
    {
        var method = typeof(FileBoxWindow).GetMethod(
            "FileTileBatchContextMenu_Opened",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到批量菜单打开处理方法");
        method.Invoke(window, [menu, new RoutedEventArgs()]);
    }

    private static void TestHeaderToolsOnHover()
    {
        var window = new FileBoxWindow(new FileBoxState
        {
            Placement = new WindowPlacement { Left = 40, Top = 40, Width = 300, Height = 260 }
        });
        ShowAndPump(window);
        try
        {
            if (window.IsMouseOver)
            {
                return; // 指针恰好停在卡片上时无法观察“未悬停”状态，跳过。
            }

            var buttons = new[] { "AddButton", "SortButton", "CollapseButton" }
                .Select(name => Require<Button>(window, name)).ToArray();
            Assert(buttons.All(button => button.Opacity == 1 && button.IsHitTestVisible), "默认应一直显示标题栏按钮");

            window.HeaderToolsOnHover = true;
            Pump();
            Assert(buttons.All(button => button.Opacity == 0 && !button.IsHitTestVisible),
                "开启后未悬停、未选中时标题栏按钮应隐藏且不拦截点击");
            Assert(buttons.All(button => button.Visibility == Visibility.Visible), "隐藏时按钮应保留位置，标题不跳动");

            window.ApplySelection(true);
            Pump();
            Assert(buttons.All(button => button.Opacity == 1 && button.IsHitTestVisible), "选中卡片时标题栏按钮应出现");

            window.ApplySelection(false);
            window.HeaderToolsOnHover = false;
            Pump();
            Assert(buttons.All(button => button.Opacity == 1 && button.IsHitTestVisible), "关闭后标题栏按钮应恢复一直显示");
        }
        finally
        {
            Close(window);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        PumpUntil(() => task.IsCompleted, "删除操作未完成");
        return task.Result;
    }

    private static bool IsInRecycleBin(string nameFragment)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application")
            ?? throw new InvalidOperationException("找不到 Shell.Application");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic bin = shell.NameSpace(10);
        foreach (dynamic item in bin.Items())
        {
            if (((string)item.Name).Contains(nameFragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static void InvokeContextMenuOpened(FileBoxWindow window, ContextMenu menu)
    {
        var method = typeof(FileBoxWindow).GetMethod(
            "FileTileContextMenu_Opened",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到右键菜单打开处理方法");
        method.Invoke(window, [menu, new RoutedEventArgs()]);
    }

    private static void TestTrayActivation()
    {
        const int trayCallback = 0x0400 + 2048;
        const int leftButtonUp = 0x0202;
        const int leftButtonDoubleClick = 0x0203;
        const int keyboardSelect = 0x0401;
        const int iconId = 1;
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-tray-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        try
        {
            var trayIcon = typeof(WidgetCoordinator)
                .GetField("_trayIcon", flags)?.GetValue(coordinator) as BingLan.App.Services.TrayIconHost ??
                throw new InvalidOperationException("托盘图标没有创建");
            var handle = (nint)typeof(BingLan.App.Services.TrayIconHost).GetField("_window", flags)!.GetValue(trayIcon)!;
            Assert(handle != 0, "托盘图标未注册回调窗口");

            SendMessage(handle, trayCallback, iconId + 1, leftButtonUp);
            Pump();
            Assert(!Application.Current.Windows.OfType<SettingsWindow>().Any(window => window.IsVisible),
                "其他图标 ID 的通知不应打开冰蓝桌面设置");

            SendMessage(handle, trayCallback, iconId, leftButtonUp);
            Pump();
            var settings = Application.Current.Windows
                .OfType<SettingsWindow>()
                .SingleOrDefault(window => window.IsVisible) ??
                throw new InvalidOperationException("托盘单击没有打开冰蓝桌面设置");

            foreach (var activation in new[] { leftButtonDoubleClick, keyboardSelect })
            {
                settings.WindowState = WindowState.Minimized;
                Pump();
                SendMessage(handle, trayCallback, iconId, activation);
                Pump();
                Assert(settings.IsVisible && settings.WindowState == WindowState.Normal,
                    "托盘双击或键盘激活没有恢复已最小化的设置窗口");
            }

            SendMessage(handle, trayCallback, iconId, leftButtonUp);
            SendMessage(handle, trayCallback, iconId, leftButtonDoubleClick);
            SendMessage(handle, trayCallback, iconId, leftButtonUp);
            Pump();
            Assert(Application.Current.Windows.OfType<SettingsWindow>().Single(window => window.IsVisible) == settings,
                "连续的托盘激活通知应复用同一个设置窗口");

            Assert(Require<FrameworkElement>(settings, "SchemePage").IsVisible, "打开设置默认显示桌面方案页");
            settings.ShowSettingsPage("Launcher");
            Pump();
            Assert(
                Require<FrameworkElement>(settings, "LauncherPage").IsVisible,
                "冰蓝总览卡页没有显示");
            settings.ShowSettingsPage("Dock");
            Pump();
            Assert(
                Require<FrameworkElement>(settings, "DockPage").IsVisible,
                "冰蓝 Dock 页没有显示");
            Assert(
                Require<CheckBox>(settings, "DockEnabledCheckBox").IsChecked == false,
                "冰蓝 Dock 默认应保持关闭");
            settings.ShowSettingsPage("TopBar");
            Pump();
            Assert(
                Require<FrameworkElement>(settings, "TopBarPage").IsVisible &&
                Require<CheckBox>(settings, "TopBarEnabledCheckBox").IsChecked == false,
                "顶部信息条页没有显示或默认没有保持关闭");
            settings.ShowSettingsPage("Taskbar");
            Pump();
            Assert(
                Require<FrameworkElement>(settings, "TaskbarPage").IsVisible &&
                Require<RadioButton>(settings, "TaskbarDefaultRadio").IsChecked == true,
                "Windows 任务栏页没有显示或默认没有保持系统默认");

            settings.ShowSettingsPage("General");
            Pump();
            Require<RadioButton>(settings, "GeneralBackupTabRadio").IsChecked = true;
            Pump();
            Assert(
                Require<FrameworkElement>(settings, "GeneralPage").IsVisible &&
                Require<ListBox>(settings, "BackupList").IsVisible &&
                !Require<CheckBox>(settings, "StartupCheckBox").IsEnabled,
                "通用页没有显示备份，或测试模式下仍允许修改开机启动");

            var settingsCapturePath =
                Environment.GetEnvironmentVariable("BINGLAN_UI_SETTINGS_CAPTURE");
            if (!string.IsNullOrWhiteSpace(settingsCapturePath))
            {
                if (Environment.GetEnvironmentVariable("BINGLAN_UI_SETTINGS_DARK") == "1")
                {
                    AccessibilityThemeManager.SetDarkModeForTesting(true);
                }
                settings.ShowSettingsPage(
                    Environment.GetEnvironmentVariable("BINGLAN_UI_SETTINGS_PAGE") ?? "Scheme");
                Pump();
                PrepareSettingsCapture(settings);
                SaveLivePreview(settings, settingsCapturePath);

                var settingsRenderCapturePath =
                    Environment.GetEnvironmentVariable("BINGLAN_UI_SETTINGS_RENDER_CAPTURE");
                if (!string.IsNullOrWhiteSpace(settingsRenderCapturePath))
                {
                    var settingsContent = settings.Content as FrameworkElement ??
                        throw new InvalidOperationException("设置窗口内容不可用于渲染截图");
                    SaveElementPreview(
                        settingsContent,
                        settings.Background,
                        settingsRenderCapturePath);
                }
            }
        }
        finally
        {
            AccessibilityThemeManager.SetDarkModeForTesting(null);
            coordinator.Dispose();
            Directory.Delete(temp, true);
            Pump();
        }
    }

    private static void TestUnavailableTitleFontFallback()
    {
        var state = new TodoWidgetState();
        state.Appearance.TitleFontFamily = "file:///C:/missing-font.ttf#Missing Font";
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var installed = Fonts.SystemFontFamilies
                .Select(font => font.Source)
                .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            Assert(installed.Contains(state.Appearance.TitleFontFamily),
                "不存在或 URI 标题字体没有在首次渲染前回退到本机字体");
            Assert(window.WidgetTitleFontFamily.Source == state.Appearance.TitleFontFamily,
                "宿主标题字体与回退后的状态不一致");
            Assert(
                Require<TextBox>(window, "TitleEditor").FontFamily.Source ==
                state.Appearance.TitleFontFamily,
                "可见标题没有应用本机回退字体");
        }
        finally
        {
            Close(window);
        }
    }

    private static void ShowAndPump(Window window)
    {
        window.Show();
        Pump();
        Assert(window.IsVisible && new WindowInteropHelper(window).Handle != 0, "窗口未真实创建");
    }

    private static void PrepareSettingsCapture(Window window)
    {
        window.WindowState = WindowState.Normal;
        window.Width = 1180;
        window.Height = 820;
        window.UpdateLayout();
        window.Left = SystemParameters.WorkArea.Left +
            Math.Max(0, (SystemParameters.WorkArea.Width - window.ActualWidth) / 2d);
        window.Top = SystemParameters.WorkArea.Top +
            Math.Max(0, (SystemParameters.WorkArea.Height - window.ActualHeight) / 2d);
        window.Activate();
        Pump();
    }

    private static void Close(WidgetWindowBase window)
    {
        window.CanClose = true;
        window.Close();
        Pump();
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(value =>
            {
                ((DispatcherFrame)value!).Continue = false;
                return null;
            }),
            frame);
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Func<bool> condition, string failureMessage)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            Pump();
            Thread.Sleep(10);
        }
        Assert(condition(), failureMessage);
    }

    private static void TestTodoFontScale()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "今天的任务", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        DayEditWindow? editor = null;
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            var plus = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            double ListText() => FindVisualChildren<TextBox>(list).First(x => x.DataContext is TodoItemState).FontSize;
            Assert(ListText() == 14 && plus.FontSize == 19, "100% 时列表待办应为原来的 14 号");

            window.SetContentFontScale(1.5);
            Pump();
            Assert(ListText() == 21, "字号缩放 150% 时列表待办应为 14×1.5");
            Assert(plus.FontSize == 19, "按钮图标不随字号缩放（固定尺寸的框）");

            // 周历：格内任务、日期数字和星期表头一起按同一比例缩放，列表与周历的比例保持不变。
            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var weekHost = Require<Grid>(window, "WeekHost");
            var cellText = FindVisualChildren<TextBlock>(weekHost)
                .First(x => x.DataContext is TodoItemState && x.IsVisible);
            Assert(cellText.FontSize == 18, "周历格内待办应为 12×1.5");
            Assert(FindVisualChildren<TextBlock>(weekHost).Any(x => Equals(x.Text, "周一") && x.FontSize == 11.5 * 1.5),
                "星期表头应随字号缩放");

            // 当日浮层与当日编辑窗也跟随同一比例。
            plus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var peekRow = FindVisualChildren<TextBox>(Require<ItemsControl>(window, "WeekPeekList")).First();
            Assert(peekRow.FontSize == 18 && Require<TextBox>(window, "WeekPeekInput").FontSize == 18
                    && Require<TextBlock>(window, "WeekPeekTitle").FontSize == 13 * 1.5,
                "当日浮层的标题、任务行与输入框应随字号缩放");

            const System.Reflection.BindingFlags Private =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var cells = (System.Collections.IDictionary)typeof(TodoWidgetWindow).GetField("_cellsByDate", Private)!
                .GetValue(window)!;
            // 当日编辑窗是模态对话框，要在它打开期间由计时器回调读取。
            WithDayEditor(window, dayEditor => Assert(
                Require<TextBox>(dayEditor, "Editor").FontSize == 13 * 1.5
                    && Require<TextBlock>(dayEditor, "DateTitle").FontSize == 15 * 1.5,
                "当日编辑窗的正文与日期标题应随字号缩放"));

            // 越界值按设置项本身的范围钳制。
            window.SetContentFontScale(5);
            Assert(window.ContentFontScale == DesktopExperienceRules.MaximumFontScale, "字号缩放应钳在设置项的上限");
        }
        finally
        {
            editor?.Close();
            Close(window);
        }

        if (Environment.GetEnvironmentVariable("BINGLAN_FONT_SCALE_PREVIEW_DIR") is { Length: > 0 } previewDir)
        {
            SaveFontScalePreviews(previewDir);
        }
    }

    private static void TestTodoCellOverflow()
    {
        var state = new TodoWidgetState { WeeklyView = true };
        TodoService.Add(state, "做软件", DateTime.Today);
        TodoService.Add(state, "作美化", DateTime.Today);
        TodoService.Add(state, "第三件事", DateTime.Today);
        var window = new TodoWidgetWindow(state) { Width = 520, Height = 460 };
        window.SetContentFontScale(0.7);
        ShowAndPump(window);
        try
        {
            const System.Reflection.BindingFlags Private =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var cells = (System.Collections.IDictionary)typeof(TodoWidgetWindow).GetField("_cellsByDate", Private)!
                .GetValue(window)!;
            var cell = (WeekCellView)cells[DateTime.Today]!;
            var weekHost = Require<Grid>(window, "WeekHost");
            Assert(!FindVisualChildren<Button>(weekHost).Any(button =>
                    System.Windows.Automation.AutomationProperties.GetName(button) == "删除待办"),
                "周历小格内不放删除按钮，删除走右键菜单或当日浮层");

            int FullyVisible()
            {
                var viewer = FindVisualChildren<ScrollViewer>(weekHost).Single(x => ReferenceEquals(x.DataContext, cell));
                return FindVisualChildren<ContentPresenter>(viewer)
                    .Where(row => row.DataContext is TodoItemState && row.ActualHeight > 0)
                    .Count(row =>
                    {
                        var top = row.TranslatePoint(new Point(0, 0), viewer).Y;
                        return top >= -0.5 && top + row.ActualHeight <= viewer.ViewportHeight + 0.5;
                    });
            }

            PumpUntil(() => cell.HasOverflow, "小卡片放不下三条待办时应显示 +N");
            var visible = FullyVisible();
            var probe = FindVisualChildren<ScrollViewer>(weekHost).Single(x => ReferenceEquals(x.DataContext, cell));
            var rowHeights = string.Join(",", FindVisualChildren<ContentPresenter>(probe).Where(r => r.DataContext is TodoItemState).Select(r => r.ActualHeight.ToString("0.0")));
            Assert(visible >= 1, $"小格至少应完整显示一条待办（视口 {probe.ViewportHeight:0.0}，行高 {rowHeights}，格高 {((FrameworkElement)VisualTreeHelper.GetParent(probe)).ActualHeight:0.0}）");
            Assert(cell.OverflowCount == 3 - visible, $"+N 应等于放不下的条目数：可见 {visible}，+{cell.OverflowCount}");

            window.SetContentFontScale(1.0);
            Pump();
            var probe1 = FindVisualChildren<ScrollViewer>(weekHost).Single(x => ReferenceEquals(x.DataContext, cell));
            var rows1 = string.Join(",", FindVisualChildren<ContentPresenter>(probe1).Where(r => r.DataContext is TodoItemState).Select(r => r.ActualHeight.ToString("0.0")));
            Assert(FullyVisible() >= 1, $"默认字号下小格也应完整显示至少一条待办（视口 {probe1.ViewportHeight:0.0}，行高 {rows1}，格高 {((FrameworkElement)VisualTreeHelper.GetParent(probe1)).ActualHeight:0.0}，卡片 {window.ActualWidth:0}x{window.ActualHeight:0}）");
            Assert(cell.OverflowCount == 3 - FullyVisible(), "默认字号下 +N 也应只计放不下的条目");

            window.Width = 1100;
            window.Height = 1000;
            PumpUntil(() => !cell.HasOverflow, "卡片放大到能放下全部待办后 +N 应消失");
            Assert(FullyVisible() == 3, "放大后三条待办都应完整显示");
        }
        finally
        {
            window.Close();
            Pump();
        }
    }

    private static void TestTodoFontFamily()
    {
        var state = new TodoWidgetState { WeeklyView = true };
        TodoService.Add(state, "今天的任务", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        DayEditWindow? editor = null;
        try
        {
            var uiFont = (FontFamily)window.FindResource("UiFont");
            var chosen = InstalledFontCatalog.BundledNames.First();
            var expected = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(chosen)).Source;
            Assert(expected != uiFont.Source, "测试字体应与界面字体不同");
            var weekHost = Require<Grid>(window, "WeekHost");
            var plus = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            string CellFont() => FindVisualChildren<TextBlock>(weekHost)
                .First(x => x.DataContext is TodoItemState && x.IsVisible).FontFamily.Source;
            Assert(CellFont() == uiFont.Source, "默认应使用界面字体");

            window.SetContentFontFamily(chosen);
            Pump();
            Assert(CellFont() == expected, "周历格内待办应改用所选字体");
            Assert(plus.FontFamily.Source == uiFont.Source, "按钮保持界面字体");

            // 当日浮层的任务行与输入框是 TextBox：全局 TextBox 样式固定了界面字体，需显式跟随。
            plus.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(FindVisualChildren<TextBox>(Require<ItemsControl>(window, "WeekPeekList")).First().FontFamily.Source == expected
                    && Require<TextBox>(window, "WeekPeekInput").FontFamily.Source == expected,
                "当日浮层的任务行与输入框应改用所选字体");

            const System.Reflection.BindingFlags Private =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var cells = (System.Collections.IDictionary)typeof(TodoWidgetWindow).GetField("_cellsByDate", Private)!
                .GetValue(window)!;
            WithDayEditor(window, dayEditor => Assert(
                Require<TextBox>(dayEditor, "Editor").FontFamily.Source == expected
                    && Require<TextBlock>(dayEditor, "DateTitle").FontFamily.Source == expected,
                "当日编辑窗的正文与日期标题应改用所选字体"));

            // 列表视图的待办编辑框同样跟随；改回默认后恢复界面字体。
            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var listEditor = FindVisualChildren<TextBox>(Require<ItemsControl>(window, "TodoList"))
                .First(x => x.DataContext is TodoItemState);
            Assert(listEditor.FontFamily.Source == expected, "列表待办应改用所选字体");
            window.SetContentFontFamily(null);
            Pump();
            Assert(listEditor.FontFamily.Source == uiFont.Source, "选回默认后应恢复界面字体");
        }
        finally
        {
            editor?.Close();
            Close(window);
        }
    }

    // 设置页“桌面组件 → 今日待办 → 字号缩放”保存在 Todo 组件上；卡片启动时和设置改动后都要跟随。
    private static void TestTodoFontScaleFollowsSetting()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-scale-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        SettingsWindow? settings = null;
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            var appState = (AppState)typeof(WidgetCoordinator).GetField("_state", Private)!.GetValue(coordinator)!;
            foreach (var kind in new[]
                     {
                         DesktopComponentKind.TimeDate,
                         DesktopComponentKind.Greeting,
                         DesktopComponentKind.Weather,
                         DesktopComponentKind.Performance
                     })
            {
                appState.DesktopExperience.GetComponent(kind).IsVisible = false;
            }
            var todoComponent = appState.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
            todoComponent.IsVisible = true;
            todoComponent.FontScale = 1.3;
            var chosen = InstalledFontCatalog.BundledNames.First();
            var expected = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve(chosen)).Source;
            todoComponent.FontFamily = chosen;
            var existingTitle = appState.TodoWidgets[0].Title;
            var extraTodo = new TodoWidgetState { Title = existingTitle, FontScale = 1.1 };
            appState.TodoWidgets.Add(extraTodo);

            coordinator.Start();
            PumpUntil(() => Application.Current.Windows.OfType<TodoWidgetWindow>().Count(x => x.IsLoaded) == 2,
                "两张待办卡片应随启动打开");
            var todos = Application.Current.Windows.OfType<TodoWidgetWindow>().ToList();
            var todo = todos.Single(window => window.State.Id != extraTodo.Id);
            var extraWindow = todos.Single(window => window.State.Id == extraTodo.Id);
            Assert(Math.Abs(todo.ContentFontScale - 1.3) < 1e-9, "启动时卡片应读取已保存的字号缩放");
            Assert(todo.ContentFontFamily.Source == expected, "启动时卡片应读取已保存的字体");

            typeof(WidgetCoordinator).GetMethod("OpenSettings", Private, [typeof(WidgetWindowBase)])!
                .Invoke(coordinator, [todo]);
            settings = Application.Current.Windows.OfType<SettingsWindow>().Single();
            Pump();
            var title = Require<TextBox>(settings, "SelectedComponentTitleEditor");
            title.SetCurrentValue(TextBox.TextProperty, " ");
            title.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(title)!, 0, Key.Escape)
                { RoutedEvent = UIElement.KeyDownEvent });
            Assert(todo.State.Title == existingTitle && extraWindow.State.Title == existingTitle
                && title.Text == existingTitle, "取消空白编辑应保留旧数据中已有的同名卡片");
            title.SetCurrentValue(TextBox.TextProperty, "本周清单");
            Assert(todo.State.Title == "本周清单", "修改名称后应直接写入待办状态");

            Require<RadioButton>(settings, "ComponentLookTabRadio").IsChecked = true;
            var slider = Require<Slider>(settings, "SelectedComponentFontScaleSlider");
            Require<ComboBox>(settings, "SelectedComponentFontPicker").SelectedIndex = 0;
            slider.Value = 0.8;
            PumpUntil(() => Math.Abs(todo.ContentFontScale - 0.8) < 1e-9,
                "滑块改动后，跟随全局配色的待办应应用新字号");
            Assert(Math.Abs(Require<TextBox>(todo, "TitleEditor").FontSize - 19 * 0.8) < 1e-9
                    && Math.Abs(Require<TextBlock>(todo, "TodoEmptyTitleText").FontSize - 15 * 0.8) < 1e-9
                    && Math.Abs(Require<TextBlock>(todo, "TodoEmptyGuideText").FontSize - 12 * 0.8) < 1e-9,
                "空列表的卡片标题和提示应响应字号滑块");
            Assert(todo.ContentFontFamily.Source == ((FontFamily)todo.FindResource("UiFont")).Source,
                "设置页把字体改回默认后卡片应恢复界面字体");

            settings.ShowWidgetSettings(extraWindow);
            title.SetCurrentValue(TextBox.TextProperty, "本周清单");
            Assert(extraWindow.State.Title == "本周清单 2" && title.Text == "本周清单",
                "重名应保留唯一的卡片标题，待办名称输入框仍可继续编辑");
            todo.ApplyWidgetTitle("临时改名");
            settings.CommitPendingChanges();
            Assert(extraWindow.State.Title == "本周清单 2" && title.Text == "本周清单 2",
                "结束编辑应显示已经去重的名称，即使原来的重名已腾出");
            todo.ApplyWidgetTitle("本周清单");
            Require<RadioButton>(settings, "ComponentLookTabRadio").IsChecked = true;
            Require<TextBox>(settings, "SelectedComponentTextColorEditor").Text = "#6080A0";
            slider.Value = 1.5;
            PumpUntil(() => Math.Abs(extraWindow.ContentFontScale - 1.5) < 1e-9,
                "独立配色的第二张待办应应用自己的字号");
            Assert(Math.Abs(Require<TextBlock>(extraWindow, "CollapsedSummaryText").FontSize - 18) < 1e-9
                    && Math.Abs(todo.ContentFontScale - 0.8) < 1e-9,
                "折叠摘要应随各自卡片字号变化，第二张卡片设置不改变第一张");

            settings.Close();
            Pump();
            typeof(WidgetCoordinator).GetMethod("SaveNow", Private)!.Invoke(coordinator, null);
            var saved = new LocalStateStore(temp).Load();
            Assert(saved.TodoWidgets.Single(item => item.Id == todo.State.Id).Title == "本周清单"
                    && saved.TodoWidgets.Single(item => item.Id == extraTodo.Id).Title == "本周清单 2"
                    && Math.Abs(saved.DesktopExperience.GetComponent(DesktopComponentKind.Todo).FontScale - 0.8) < 1e-9
                    && Math.Abs(saved.TodoWidgets.Single(item => item.Id == extraTodo.Id).FontScale - 1.5) < 1e-9,
                "重新读取本地状态后应保留名称和每张卡片的字号");
        }
        finally
        {
            if (settings?.IsVisible == true)
            {
                settings.Close();
            }
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            Pump();
            Directory.Delete(temp, true);
        }
    }

    // 周历格、周范围和底部统计跟随“文字颜色”；当日浮层自带浅色底板，配色保持固定。
    private static void TestTodoTextColorFollowsAppearance()
    {
        var state = new TodoWidgetState { WeeklyView = true };
        TodoService.Add(state, "今天的任务", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            window.SetWidgetTextColor("#FFFFFF");
            Pump();
            static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;
            var ink = ColorOf(window.WidgetTextBrush);
            var secondary = ColorOf(window.WidgetSecondaryTextBrush);
            Assert(ink == Colors.White, "文字颜色应为白色");
            var weekHost = Require<Grid>(window, "WeekHost");
            var cellText = FindVisualChildren<TextBlock>(weekHost).First(x => x.Text == "今天的任务");
            Assert(ColorOf(cellText.Foreground) == ink, "周历格内待办文字应跟随文字颜色");
            Assert(ColorOf(Require<TextBlock>(window, "WeekRange").Foreground) == ink, "周范围应跟随文字颜色");
            Assert(ColorOf(Require<TextBlock>(window, "SummaryText").Foreground) == secondary,
                "底部统计应跟随文字颜色（次要色），与官方 v0.2.33 一致");
            var chip = FindVisualChildren<Border>(weekHost)
                .First(x => x.DataContext is TodoItemState && Equals(x.Tag, "Interactive"));
            Assert(ReferenceEquals(chip.Background, window.FindResource("WidgetItemSurfaceBrush")),
                "周历条目底色应使用卡片的条目底色");
            Assert(ColorOf(Require<TextBlock>(window, "WeekPeekTitle").Foreground)
                    == (Color)ColorConverter.ConvertFromString("#FF243146"),
                "当日浮层自带浅色底板，标题保持固定深色");
        }
        finally
        {
            Close(window);
        }
        if (Environment.GetEnvironmentVariable("BINGLAN_TEXT_COLOR_PREVIEW_DIR") is { Length: > 0 } previewDir)
        {
            SaveTextColorPreviews(previewDir);
        }
    }

    // 三种外观下的周历隔离预览，铺在接近用户壁纸的蓝灰底色上，用于人工对照可读性。
    // “当前”与上一轮 字号缩放-周历-100.png 使用相同样例和尺寸，可直接前后对照。
    private static void SaveTextColorPreviews(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var (background, opacity, text, itemSurface, label) in new (string, double, string, string, string)[]
                 {
                     ("#FFFFFF", 0.66, "#1E2B3C", "#52FFFFFF", "当前外观"),
                     ("#16202C", 0.66, "#FFFFFF", "#14FFFFFF", "深色玻璃白字"),
                     ("#FFFFFF", 0.01, "#FFFFFF", "#00FFFFFF", "无底板白字")
                 })
        {
            var state = new TodoWidgetState { Title = "今日待办", WeeklyView = true };
            TodoService.Add(state, "隔离样例：问一下辅导员助学金的事", DateTime.Today);
            TodoService.Add(state, "隔离样例：买礼品卡", DateTime.Today);
            TodoService.Add(state, "隔离样例：看论文", DateTime.Today.AddDays(1));
            var window = new TodoWidgetWindow(state) { Width = 1150, Height = 1080 };
            window.SetWidgetBackgroundColor(background);
            window.SetWidgetBackgroundOpacity(opacity);
            window.SetWidgetTextColor(text);
            window.Resources["WidgetItemSurfaceBrush"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(itemSurface));
            ShowAndPump(window);
            try
            {
                window.UpdateLayout();
                Pump();
                var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
                var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
                var card = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                card.Render(window);
                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    context.DrawRectangle(
                        new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF7E9AAF")),
                        null,
                        new Rect(0, 0, width, height));
                    context.DrawImage(card, new Rect(0, 0, width, height));
                }
                var composed = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                composed.Render(visual);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(composed));
                using var stream = File.Create(Path.Combine(directory, $"文字颜色-周历-{label}.png"));
                encoder.Save(stream);
            }
            finally
            {
                Close(window);
            }
        }
    }

    // 隔离样例：同一份数据分别按 100%、150% 和“100% + 第一款内置字体”截取列表、周历与当日编辑窗，供与用户截图对照。
    private static void SaveFontScalePreviews(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var (scale, font, label) in new (double, string?, string)[]
                 {
                     (1d, null, "100"),
                     (1.5d, null, "150"),
                     (1d, InstalledFontCatalog.BundledNames.First(), "字体")
                 })
        {
            var state = new TodoWidgetState { Title = "今日待办" };
            TodoService.Add(state, "隔离样例：问一下辅导员助学金的事", DateTime.Today);
            TodoService.Add(state, "隔离样例：买礼品卡", DateTime.Today);
            TodoService.Add(state, "隔离样例：看论文", DateTime.Today.AddDays(1));
            var window = new TodoWidgetWindow(state) { Width = 1150, Height = 1080 };
            window.SetContentFontScale(scale);
            window.SetContentFontFamily(font);
            ShowAndPump(window);
            DayEditWindow? editor = null;
            try
            {
                var percent = label;
                SavePreview(window, Path.Combine(directory, $"字号缩放-列表-{percent}.png"));
                Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                window.UpdateLayout();
                Pump();
                SavePreview(window, Path.Combine(directory, $"字号缩放-周历-{percent}.png"));
                const System.Reflection.BindingFlags Private =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var cells = (System.Collections.IDictionary)typeof(TodoWidgetWindow).GetField("_cellsByDate", Private)!
                    .GetValue(window)!;
                WithDayEditor(window, dayEditor =>
                {
                    dayEditor.UpdateLayout();
                    Pump();
                    SavePreview(dayEditor, Path.Combine(directory, $"字号缩放-编辑窗-{percent}.png"));
                });
            }
            finally
            {
                editor?.Close();
                Close(window);
            }
        }
    }

    // 新建与启动时，待办卡立即使用“桌面组件 → 今日待办”的外观，不等下一次改设置。
    private static void TestTodoTakesComponentLookOnCreate()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-todo-look-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            var appState = (AppState)typeof(WidgetCoordinator).GetField("_state", Private)!.GetValue(coordinator)!;
            foreach (var kind in new[]
                     {
                         DesktopComponentKind.TimeDate,
                         DesktopComponentKind.Greeting,
                         DesktopComponentKind.Weather,
                         DesktopComponentKind.Performance
                     })
            {
                appState.DesktopExperience.GetComponent(kind).IsVisible = false;
            }
            // The colour is read from the backing brush, which the frosted backing replaces with a picture.
            appState.Style.CardBacking = CardBacking.Translucent;
            var todoComponent = appState.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
            todoComponent.IsVisible = true;
            todoComponent.Appearance.TextColor = "#FFFFFF";
            todoComponent.Appearance.BackgroundColor = "#18222F";
            todoComponent.CornerRadius = 6;

            static void AssertLook(TodoWidgetWindow todo, string what)
            {
                Assert(((SolidColorBrush)todo.WidgetTextBrush).Color == Colors.White, $"{what}应使用组件文字颜色");
                var body = ((SolidColorBrush)todo.WidgetBackgroundBrush).Color;
                Assert(body.R == 0x18 && body.G == 0x22 && body.B == 0x2F, $"{what}应使用组件玻璃颜色");
                Assert(Math.Abs(todo.WidgetCornerRadius - 6) < 1e-9, $"{what}应使用组件圆角");
            }

            coordinator.Start();
            PumpUntil(() => Application.Current.Windows.OfType<TodoWidgetWindow>().Any(x => x.IsLoaded),
                "今日待办卡片应随启动打开");
            AssertLook(Application.Current.Windows.OfType<TodoWidgetWindow>().Single(), "启动时的待办卡");

            typeof(WidgetCoordinator).GetMethod("AddTodo", Private)!.Invoke(coordinator, []);
            PumpUntil(() => Application.Current.Windows.OfType<TodoWidgetWindow>().Count(x => x.IsLoaded) == 2,
                "新建待办卡应打开");
            AssertLook(Application.Current.Windows.OfType<TodoWidgetWindow>().Last(), "新建的待办卡");
        }
        finally
        {
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            Pump();
            Directory.Delete(temp, true);
        }
    }

    // 托盘“框选新建分组盒…”：拖出的矩形就是新盒的位置与尺寸；Esc、右键和小于阈值的
    // 误触都不建盒，且遮罩在完成或取消后立即关闭。
    private static void TestBoxMarqueeCreateFileBox()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-marquee-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var previousGridSnap = WidgetWindowBase.GridSnapEnabled;
        WidgetWindowBase.GridSnapEnabled = false;
        try
        {
            coordinator.Start();
            PumpUntil(
                () => Application.Current.Windows.OfType<WidgetWindowBase>().Any(window => window.IsLoaded),
                "启动后应至少打开一张卡片");
            var appState = (AppState)typeof(WidgetCoordinator).GetField("_state", Private)!.GetValue(coordinator)!;
            // 首次引导可能已自动创建过一个分组盒，所以这里数增量而不是假设从零开始。
            var boxesBefore = appState.FileBoxes.Count;
            var boxWindowsBefore = Application.Current.Windows.OfType<FileBoxWindow>().Count();

            typeof(WidgetCoordinator).GetMethod("StartMarqueeFileBox", Private)!.Invoke(coordinator, []);
            BoxMarqueeOverlay? overlay = null;
            PumpUntil(
                () => (overlay = Application.Current.Windows.OfType<BoxMarqueeOverlay>().SingleOrDefault()) != null,
                "框选遮罩应随托盘入口打开");
            var overlayLeft = overlay!.Left;
            var overlayTop = overlay!.Top;
            // 副屏向上错位（负 Y）时，虚拟屏包围盒左上角落在主屏上方空白区，并非任何显示器的可达区域；
            // 将框选起点锚定在主屏工作区内偏移 (60, 48)（单屏或顶部齐平多屏下等价于本地 (60, 48)）。
            var startX = Math.Max(60d, SystemParameters.WorkArea.Left - overlayLeft + 60d);
            var startY = Math.Max(48d, SystemParameters.WorkArea.Top - overlayTop + 48d);

            overlay.BeginMarquee(new Point(startX, startY));
            overlay.UpdateMarquee(new Point(startX + 400d, startY + 340d));
            overlay.CompleteMarquee();
            Pump();

            Assert(appState.FileBoxes.Count == boxesBefore + 1, "框选完成后应新建一个分组盒");
            var box = appState.FileBoxes[^1];
            Assert(Math.Abs(box!.Placement.Left - (overlayLeft + startX)) < 0.01, "新分组盒左边缘应取框选位置");
            Assert(Math.Abs(box.Placement.Top - (overlayTop + startY)) < 0.01, "新分组盒上边缘应取框选位置");
            Assert(Math.Abs(box.Placement.Width - 400) < 0.01, "新分组盒宽度应取框选宽度");
            Assert(Math.Abs(box.Placement.Height - 340) < 0.01, "新分组盒高度应取框选高度");
            Assert(!Application.Current.Windows.OfType<BoxMarqueeOverlay>().Any(), "完成后框选遮罩应关闭");
            Assert(
                Application.Current.Windows.OfType<FileBoxWindow>().Count() == boxWindowsBefore + 1,
                "新建的分组盒窗口应打开");

            // 小于阈值的框选是误触：不建盒，遮罩关闭。
            typeof(WidgetCoordinator).GetMethod("StartMarqueeFileBox", Private)!.Invoke(coordinator, []);
            PumpUntil(
                () => Application.Current.Windows.OfType<BoxMarqueeOverlay>().Any(),
                "框选遮罩应再次打开");
            var tiny = Application.Current.Windows.OfType<BoxMarqueeOverlay>().Single();
            tiny.BeginMarquee(new Point(10, 10));
            tiny.UpdateMarquee(new Point(30, 28));
            tiny.CompleteMarquee();
            Pump();
            Assert(appState.FileBoxes.Count == boxesBefore + 1, "误触大小的框选不应新建分组盒");
            Assert(!Application.Current.Windows.OfType<BoxMarqueeOverlay>().Any(), "误触后框选遮罩应关闭");

            // Esc 取消：不建盒，遮罩关闭。
            typeof(WidgetCoordinator).GetMethod("StartMarqueeFileBox", Private)!.Invoke(coordinator, []);
            PumpUntil(
                () => Application.Current.Windows.OfType<BoxMarqueeOverlay>().Any(),
                "框选遮罩应第三次打开");
            Application.Current.Windows.OfType<BoxMarqueeOverlay>().Single().Cancel();
            Pump();
            Assert(appState.FileBoxes.Count == boxesBefore + 1, "Esc 取消不应新建分组盒");
            Assert(!Application.Current.Windows.OfType<BoxMarqueeOverlay>().Any(), "取消后遮罩应关闭");
        }
        finally
        {
            WidgetWindowBase.GridSnapEnabled = previousGridSnap;
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            Pump();
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxImportPreparesOnlyNewPaths()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-import-prepare-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var existing = Path.Combine(temp, "已有.txt");
        var added = Path.Combine(temp, "新增.txt");
        var overlapping = Path.Combine(temp, "重叠.txt");
        File.WriteAllText(existing, "原内容");
        File.WriteAllText(added, "新内容");
        File.WriteAllText(overlapping, "重叠内容");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [existing]);
        var original = state.Items.Single();
        original.Title = "原名称";
        var window = new FileBoxWindow(state);
        var preparedPaths = new System.Collections.Concurrent.ConcurrentBag<string>();
        ImageSource? LoadIcon(string path)
        {
            Assert(!window.Dispatcher.CheckAccess(), "导入图标应在后台提取");
            preparedPaths.Add(path);
            return null;
        }
        try
        {
            var repeated = window.AddMappingsAsync([existing.ToUpperInvariant(), existing], LoadIcon);
            PumpUntil(() => repeated.IsCompleted, "重复导入未完成");
            Assert(repeated.GetAwaiter().GetResult() == 0 && preparedPaths.IsEmpty,
                "重复导入不应读取已有路径的图标");

            var mixedPaths = new[]
            {
                existing, Path.Combine(temp, ".", "新增.txt"), added, Path.Combine(temp, "不存在.txt")
            }.Select(path =>
            {
                Assert(window.Dispatcher.CheckAccess(), "惰性导入来源应先在调用线程读取");
                return path;
            });
            var mixed = window.AddMappingsAsync(mixedPaths, LoadIcon);
            PumpUntil(() => mixed.IsCompleted, "混合导入未完成");
            Assert(mixed.GetAwaiter().GetResult() == 1 && preparedPaths.ToArray().SequenceEqual([added]),
                "混合导入应只准备一次真实存在的新路径");

            var first = window.AddMappingsAsync([overlapping], LoadIcon);
            var second = window.AddMappingsAsync([overlapping], LoadIcon);
            PumpUntil(() => first.IsCompleted && second.IsCompleted, "重叠导入未完成");
            Assert(first.GetAwaiter().GetResult() + second.GetAwaiter().GetResult() == 1
                && state.Items.Count == 3, "重叠导入最终只能保留一份映射");
            Assert(ReferenceEquals(state.Items[0], original) && original.Title == "原名称",
                "导入应保留已有映射及其自定名称");
            Assert(Require<ItemsControl>(window, "FileList").Items.Count == 3,
                "窗口列表应与提交后的映射一致");
            Assert(File.ReadAllText(existing) == "原内容" && File.ReadAllText(added) == "新内容",
                "导入不得修改原文件");

            var manual = Path.Combine(temp, "手动新增.txt");
            var missing = Path.Combine(temp, "不存在.txt");
            File.WriteAllText(manual, "手动内容");
            File.Delete(existing);
            var iconCount = preparedPaths.Count;
            var withStatus = window.AddMappingsWithStatusAsync(
                [existing, added, manual, manual, "\0", missing, missing], LoadIcon);
            PumpUntil(() => withStatus.IsCompleted, "手动混合导入未完成");
            withStatus.GetAwaiter().GetResult();
            var status = Require<TextBlock>(window, "StatusText");
            Assert(status.Text == "已新增 1 项；4 项路径无效，已跳过",
                "手动导入应按原始输入数量报告无效路径，包含已映射但丢失的路径");
            Assert(preparedPaths.Count == iconCount + 1 && preparedPaths.Count(path => path == manual) == 1,
                "手动导入应只为新增且存在的路径提取一次图标");

            var allInvalid = window.AddMappingsWithStatusAsync([existing, existing], LoadIcon);
            PumpUntil(() => allInvalid.IsCompleted, "无效映射重复导入未完成");
            allInvalid.GetAwaiter().GetResult();
            Assert(status.Text == "2 项路径无效，已跳过", "全部无效时不应显示已在分组盒中");
            var allKnown = window.AddMappingsWithStatusAsync([added, added], LoadIcon);
            PumpUntil(() => allKnown.IsCompleted, "已有映射重复导入未完成");
            allKnown.GetAwaiter().GetResult();
            Assert(status.Text == "这些项目已经在文件收纳盒中" && preparedPaths.Count == iconCount + 1,
                "已存在的重复映射应保留状态说明且不重复提取图标");
            Assert(!File.Exists(existing) && File.ReadAllText(added) == "新内容"
                && File.ReadAllText(manual) == "手动内容", "状态统计与导入不得改动原文件");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            Pump();
            Directory.Delete(temp, true);
        }
    }

    private static void TestFileBoxMetadataSortRespectsLatestRequest()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-sort-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var older = Path.Combine(temp, "a-older.txt");
        var newer = Path.Combine(temp, "z-newer.txt");
        File.WriteAllText(older, "older");
        File.WriteAllText(newer, "newer");
        File.SetLastWriteTimeUtc(older, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newer, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [older, newer]);
        var window = new FileBoxWindow(state);
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic;
        var applySort = typeof(FileBoxWindow).GetMethod("ApplySort", Private | System.Reflection.BindingFlags.Instance)!;
        var limiter = (SemaphoreSlim)typeof(FileBoxWindow)
            .GetField("ProbeLimiter", Private | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var heldSlots = 0;
        try
        {
            PumpUntil(() => limiter.CurrentCount == 2, "等待上一项分组盒后台工作完成");
            while (heldSlots < 2 && limiter.Wait(0))
            {
                heldSlots++;
            }
            Assert(heldSlots == 2, "应能占用后台读取队列以控制执行时序");

            var pending = (Task)applySort.Invoke(window, [FileMappingSortMode.Modified])!;
            Assert(!pending.IsCompleted, "修改时间排序应异步等待磁盘读取");
            var byName = (Task)applySort.Invoke(window, [FileMappingSortMode.Name])!;
            Assert(byName.IsCompletedSuccessfully, "名称排序应当即生效");
            limiter.Release(heldSlots);
            heldSlots = 0;
            PumpUntil(() => pending.IsCompleted, "被替代的后台排序未退出");
            pending.GetAwaiter().GetResult();
            Assert(state.Items.OrderBy(item => item.Order).First().Path == older,
                "旧的后台排序不得覆盖较新的名称排序");

            var byModified = (Task)applySort.Invoke(window, [FileMappingSortMode.Modified])!;
            PumpUntil(() => byModified.IsCompleted, "等待修改时间排序生效");
            byModified.GetAwaiter().GetResult();
            Assert(state.Items.OrderBy(item => item.Order).First().Path == newer,
                "后台修改时间排序应把更新的文件排在前面");
        }
        finally
        {
            if (heldSlots > 0)
            {
                limiter.Release(heldSlots);
            }
            Close(window);
            Directory.Delete(temp, true);
        }
    }

    // 初始后台图标加载尚未完成的窗口上触发排序（重建整个列表），图标仍应保持后台
    // 提取：重建后立刻断言图标为空，之后由后台任务回填。
    private static void TestFileBoxReloadIconsOffUiThread()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-reload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var file = Path.Combine(temp, "后台图标.txt");
        File.WriteAllText(file, "冰蓝桌面");
        var state = new FileBoxState();
        FileMappingService.AddExisting(state, [file]);
        var window = new FileBoxWindow(state);
        var list = Require<ItemsControl>(window, "FileList");
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            typeof(FileBoxWindow).GetMethod("ApplySort", Private)!.Invoke(
                window, [FileMappingSortMode.Name]);
            Assert(
                list.Items.Cast<FileBoxWindow.FileTile>().All(tile => tile.Icon is null),
                "排序重建列表时不应在 UI 线程同步提取图标");

            ShowAndPump(window);
            PumpUntil(
                () => list.Items.Cast<FileBoxWindow.FileTile>().All(tile => tile.Icon is not null),
                "排序重建后图标应由后台任务回填");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            Pump();
            Directory.Delete(temp, true);
        }
    }

    // “信息密度”只对天气、性能生效；快捷入口和音频频谱不绘制文字，常驻总览卡的名称字号在总览卡设置里调；其余组件不显示这些选项。
    private static void TestComponentEditorHidesUnusedOptions()
    {
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { });
        ShowAndPump(window);
        try
        {
            window.ShowSettingsPage("Components");
            Pump();
            var components = Require<ListBox>(window, "DesktopComponentList");
            var fontRow = Require<FrameworkElement>(window, "SelectedComponentFontRow");
            var densityRow = Require<FrameworkElement>(window, "SelectedComponentDensityRow");
            var seen = new HashSet<DesktopComponentKind>();
            foreach (var entry in components.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>().ToList())
            {
                if (entry.Kind is not { } kind)
                {
                    continue;
                }
                components.SelectedItem = entry;
                Pump();
                seen.Add(kind);
                var usesDensity = kind is DesktopComponentKind.Weather or DesktopComponentKind.Performance;
                Assert(densityRow.Visibility == (usesDensity ? Visibility.Visible : Visibility.Collapsed),
                    $"{kind} 的信息密度选项可见性不对");
                // The resident card sets its label size under the overview card settings.
                var hasText = kind is not (DesktopComponentKind.QuickLaunch or DesktopComponentKind.AudioVisualizer
                    or DesktopComponentKind.ResidentLauncher);
                Assert(fontRow.Visibility == (hasText ? Visibility.Visible : Visibility.Collapsed),
                    $"{kind} 的字体选项可见性不对");
            }
            Assert(seen.Contains(DesktopComponentKind.Performance) && seen.Contains(DesktopComponentKind.QuickLaunch)
                    && seen.Contains(DesktopComponentKind.AudioVisualizer) && seen.Contains(DesktopComponentKind.Todo)
                    && seen.Contains(DesktopComponentKind.ResidentLauncher),
                "应覆盖性能、快捷入口、音频频谱、今日待办与常驻总览卡");
        }
        finally
        {
            window.Close();
            Pump();
        }
    }

    private static void TestTodoRowsStayAccessible()
    {
        var state = TodoService.CreateDefaultWidget();
        TodoService.Add(state, "第一条");
        TodoService.Add(state, "第二条");
        // 第三行稍后清空并保持光标，模拟正在输入的空白行：统计不应把它算进完成度。
        TodoService.Add(state, "第三条");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            var peer = UIElementAutomationPeer.CreatePeerForElement(list);
            int AccessibleRows() => (peer.GetChildren() ?? [])
                .Count(row => (row.GetChildren() ?? []).Any(child =>
                    child.GetAutomationControlType() == AutomationControlType.Edit && !child.IsOffscreen()));
            Assert(AccessibleRows() == 3, "初始应有三行可访问的待办");

            FindVisualChildren<CheckBox>(list).First().IsChecked = true;
            Pump();
            Assert(AccessibleRows() == 3, "勾选一行后其他行仍应暴露复选框和编辑框");

            var toggle = Require<Button>(window, "CompletedVisibilityButton");
            Assert(Equals(toggle.Content, "隐藏已完成"), "未隐藏时按钮应为“隐藏已完成”");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Equals(toggle.Content, "显示已完成") && AccessibleRows() == 2,
                "隐藏后按钮应改为“显示已完成”，其余两行仍可访问");
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(Equals(toggle.Content, "隐藏已完成") && AccessibleRows() == 3, "再次点击应恢复显示");

            var typing = FindVisualChildren<TextBox>(list)
                .Single(x => x.DataContext is TodoItemState { Text: "第三条" });
            window.Activate();
            Assert(typing.Focus(), "待办文字框无法聚焦");
            typing.Text = "";
            Pump();
            Assert(state.Items.Count == 3, "仍有输入光标的空白行不应被删除");
            Keyboard.ClearFocus();
            Pump();
            Assert(state.Items.Count == 2 && AccessibleRows() == 2, "光标离开后空白行应删除，其余行仍可访问");
            Assert(Require<TextBlock>(window, "SummaryText").Text == "1/2 已完成", "统计应只计算写了内容的待办");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
        }
    }

    private static void TestTodoEnterCommitsText()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "初始文字");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            var editor = FindVisualChildren<TextBox>(list).First();
            window.Activate();
            Assert(editor.Focus(), "待办文字框无法聚焦");
            Pump();
            editor.Text = "按 Enter 提交的待办";
            editor.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor),
                0,
                Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Pump();
            window.CaptureState();
            Assert(
                state.Items[0].Text == "按 Enter 提交的待办",
                $"Enter 后待办文字没有写入状态，实际为“{state.Items[0].Text}”");

            Assert(editor.Focus(), "待办文字框无法再次聚焦");
            Pump();
            editor.Text = "不应保留的修改";
            editor.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor),
                0,
                Key.Escape)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Pump();
            window.CaptureState();
            Assert(
                state.Items[0].Text == "按 Enter 提交的待办" && editor.Text == "按 Enter 提交的待办",
                "Esc 应取消本次编辑并恢复原文字");

            var clear = Require<Button>(window, "ClearCompletedButton");
            Assert(!clear.IsEnabled, "没有已完成待办时清理按钮应不可用");
            var check = FindVisualChildren<CheckBox>(list).First();
            check.IsChecked = true;
            Pump();
            Assert(clear.IsEnabled, "有已完成待办时清理按钮应可用");
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            window.CaptureState();
            Assert(state.Items.Count == 0, "清理已完成后应删除已完成的待办");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
        }
    }

    private static void TestTrayToggleDesktop()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-toggle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp);
        try
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var state = (AppState)typeof(WidgetCoordinator).GetField("_state", flags)!.GetValue(coordinator)!;
            state.TopBar.IsEnabled = false;
            state.Dock.IsEnabled = false;
            var performance = state.DesktopExperience.GetComponent(DesktopComponentKind.Performance);
            performance.IsVisible = true;
            coordinator.Start();
            Pump();
            var widgets = Application.Current.Windows.OfType<WidgetWindowBase>().Where(window => window.IsVisible).ToList();
            Assert(SamplerOf(coordinator).IsRunning, "单独开启的性能卡应启动采样");
            Assert(widgets.Count > 0, "启动后应显示桌面组件");
            var trayIcon = typeof(WidgetCoordinator)
                .GetField("_trayIcon", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(coordinator) as BingLan.App.Services.TrayIconHost ??
                throw new InvalidOperationException("托盘图标没有创建");
            var toggle = trayIcon.Items
                .Single(item => item.Text == "隐藏桌面组件");

            toggle.PerformClick();
            Pump();
            Assert(widgets.All(window => !window.IsVisible), "隐藏后桌面组件仍可见");
            Assert(toggle.Text == "显示桌面组件", "隐藏后菜单应改为显示桌面组件");
            Assert(!SamplerOf(coordinator).IsRunning, "用户主动隐藏唯一的性能卡后采样应停止");

            toggle.PerformClick();
            Pump();
            Assert(widgets.All(window => window.IsVisible), "再次点击应恢复隐藏前可见的组件");
            Assert(toggle.Text == "隐藏桌面组件", "显示后菜单应恢复为隐藏桌面组件");
            Assert(SamplerOf(coordinator).IsRunning, "重新显示性能卡应恢复采样");

            performance.IsVisible = false;
            typeof(WidgetCoordinator).GetMethod("ApplyDesktopExperience", flags)!
                .Invoke(coordinator, [state.DesktopExperience]);
            Pump();
            Assert(!SamplerOf(coordinator).IsRunning, "设置已关闭的性能卡不能因窗口仍被复用而留住采样器");
        }
        finally
        {
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            Pump();
            Directory.Delete(temp, true);
        }
    }

    private static void TestTopBarOnlyKeepsSamplerAlive()
    {
        PerformanceSamplingServiceTests.DeadlinesAreStable();
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-sampler-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var desktop = Directory.CreateDirectory(Path.Combine(temp, "Desktop")).FullName;
        var sample = Path.Combine(desktop, "Unclaimed.txt");
        var store = new LocalStateStore(temp);
        var savedState = new AppState { CleanDesktopEnabled = true };
        var savedTodo = TodoService.CreateDefaultWidget();
        savedState.TodoWidgets.Add(savedTodo);
        foreach (var component in savedState.DesktopExperience.Components)
        {
            component.IsVisible = false;
        }
        savedState.TopBar.IsEnabled = true;
        store.Save(savedState);
        // An unknown original state exercises clean-desktop startup without changing Explorer icons.
        File.WriteAllText(WidgetCoordinator.CleanDesktopCheckpointPath(temp) + ".invalid", string.Empty);
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp) { DesktopRoots = [desktop] };
        try
        {
            File.WriteAllText(sample, "未归类回归测试");
            var state = typeof(WidgetCoordinator)
                .GetField("_state", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(coordinator) as AppState ??
                throw new InvalidOperationException("应用状态没有创建");
            coordinator.Start();
            Assert(state.FileBoxes.Where(box => box.IsUnclaimedDesktop).ToList() is [{ Items.Count: 0 }]
                && !Application.Current.Windows.OfType<FileBoxWindow>().Any(box => box.IsUnclaimedDesktop),
                "首次扫描前，空的未归类收纳盒只保留状态");
            // The shell steps ride the dispatcher queue; within the logon window they
            // also wait for the desktop to settle, so the wait outlasts that delay.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            FileBoxWindow? unclaimed = null;
            while (DateTime.UtcNow < deadline)
            {
                Pump();
                unclaimed = Application.Current.Windows.OfType<FileBoxWindow>()
                    .FirstOrDefault(box => box is { IsUnclaimedDesktop: true, IsVisible: true }
                        && box.State.Items.Any(item => item.Path == sample));
                if (unclaimed is not null && SamplerOf(coordinator).IsRunning)
                {
                    break;
                }
                Thread.Sleep(50);
            }
            Assert(
                SamplerOf(coordinator).IsRunning,
                "只开含性能模块的顶栏时共享采样保持运行，时间和天气另有环境刷新");
            Assert(
                Application.Current.Windows.OfType<TopBarWindow>().Any(window => window.IsLoaded),
                "顶栏窗口应随启动打开");
            Assert(
                !state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible
                && state.TodoWidgets.Count == 1 && state.TodoWidgets[0].Id == savedTodo.Id,
                "只开顶栏时应保留已隐藏的待办及其标识");
            Assert(
                !state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible,
                "清爽桌面启动应保留已隐藏的快捷入口");
            Assert(unclaimed is not null && UnclaimedDesktopRules.ShouldShowWindow(state, unclaimed.State),
                "扫描到未归类的桌面文件时必须创建可见的未归类窗口");
            Assert(Application.Current.Windows.OfType<WidgetWindowBase>()
                .Where(window => window.IsVisible).SequenceEqual([unclaimed!]),
                "已隐藏的组件保持隐藏");

            var topBars = Application.Current.Windows.OfType<TopBarWindow>().Where(window => window.IsVisible).ToArray();
            foreach (var bar in topBars) bar.Hide();
            Assert(SamplerOf(coordinator).IsRunning && SamplerOf(coordinator).Mode == PerformanceSamplingMode.Reduced,
                "顶栏全部隐藏时保留低频采样基线，不能持续全速采集或反复初始化");
            foreach (var bar in topBars) bar.Show();
            Assert(SamplerOf(coordinator).IsRunning, "顶栏重新可见时继续共享采样");

            state.TopBar.IsEnabled = false;
            InvokeApplyTopBar(coordinator);
            Pump();
            Assert(
                !SamplerOf(coordinator).IsRunning,
                "没有信息卡片且顶栏关闭后，采样服务应停止");

            state.TopBar.IsEnabled = true;
            InvokeApplyTopBar(coordinator);
            Pump();
            Assert(
                SamplerOf(coordinator).IsRunning,
                "重新启用顶栏后采样服务应随之恢复，不依赖信息卡片窗口");

            var addFileBox = typeof(WidgetCoordinator).GetMethod("AddFileBox",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("找不到新建文件收纳盒入口");
            addFileBox.Invoke(coordinator, null);
            Pump();
            var regular = Application.Current.Windows.OfType<FileBoxWindow>()
                .Single(box => !box.IsUnclaimedDesktop && box.IsVisible);
            CheckUnclaimedMenu(unclaimed!, expectedVisible: true);
            CheckUnclaimedMenu(regular, expectedVisible: false);
        }
        finally
        {
            File.Delete(sample);
            coordinator.Dispose();
            foreach (var window in Application.Current.Windows.OfType<WidgetWindowBase>().ToList())
            {
                window.CanClose = true;
                window.Close();
            }
            Pump();
            Directory.Delete(temp, true);
        }
    }

    private static void CheckUnclaimedMenu(FileBoxWindow window, bool expectedVisible)
    {
        var menu = window.ContextMenu ?? throw new InvalidOperationException("收纳盒未创建右键菜单");
        menu.PlacementTarget = window;
        menu.IsOpen = true;
        try
        {
            Pump();
            Assert(menu.IsOpen, "收纳盒右键菜单应能打开");
            foreach (var header in new[] { "暂时隐藏", "不再显示…" })
            {
                var entry = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, header));
                Assert((entry.Visibility == Visibility.Visible) == expectedVisible, $"右键菜单应正确显示「{header}」");
            }
        }
        finally
        {
            menu.IsOpen = false;
            Pump();
        }
    }

    private static IPerformanceSamplingService SamplerOf(WidgetCoordinator coordinator) =>
        typeof(WidgetCoordinator)
            .GetField("_performanceSampler", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(coordinator) as IPerformanceSamplingService ??
        throw new InvalidOperationException("共享采样服务没有创建");

    private static void InvokeApplyTopBar(WidgetCoordinator coordinator) =>
        (typeof(WidgetCoordinator)
            .GetMethod("ApplyTopBar", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("找不到顶栏应用方法"))
        .Invoke(coordinator, null);

    // "显示桌面" and "最小化所有窗口" reach a card either as ShowWindow(SW_HIDE) or as
    // ShowWindow(SW_MINIMIZE); on Windows builds that do not skip tool windows the card
    // puts itself back, while hides the app asked for stay in effect.
    private static void TestShellHideAndMinimizeRecovery()
    {
        var state = TodoService.CreateDefaultWidget();
        var window = new TodoWidgetWindow(state)
        {
            Left = 240,
            Top = 240,
            Width = 320,
            Height = 260
        };
        ShowAndPump(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            GetWindowRect(handle, out var before);

            // The shell hides the window behind WPF's back, so the wait must watch the
            // native visibility, not the WPF property.
            ShowWindow(handle, SwHide);
            PumpUntil(() => IsWindowVisible(handle), "Shell 隐藏后组件应自动恢复显示");
            Assert(window.IsVisible, "恢复后 WPF 可见状态应一致");

            ShowWindow(handle, SwMinimize);
            PumpUntil(() => !IsIconic(handle) && IsWindowVisible(handle),
                "Shell 最小化后组件应自动还原");
            Assert(window.WindowState == WindowState.Normal, "还原后 WPF 窗口状态应为 Normal");
            GetWindowRect(handle, out var after);
            Assert(before.Left == after.Left && before.Top == after.Top &&
                before.Right == after.Right && before.Bottom == after.Bottom,
                "还原后组件应回到原位置和尺寸");

            window.HideFromApp();
            Pump();
            Thread.Sleep(150);
            Pump();
            Assert(!window.IsVisible, "应用主动隐藏（托盘开关、组件可见性）不应被恢复");
            window.Show();
            Pump();
            Assert(window.IsVisible, "再次显示应用隐藏的组件应正常");
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            Pump();
        }
    }

    private static void TestDesktopDiagnosticCounts()
    {
        Assert(DesktopSurfaceWatcher.FormatDesktopCounts(false, 0, 0, 8) == "blockers=unknown protectedAbove=unknown/8",
            "前台应用跳过枚举时不能把未测量的层级写成零");
        Assert(DesktopSurfaceWatcher.FormatDesktopCounts(false, 3, 1, 8) == "blockers=unknown protectedAbove=unknown/8",
            "遇到多个普通窗口提前结束时不能把局部计数当作完整统计");
        Assert(DesktopSurfaceWatcher.FormatDesktopCounts(true, 1, 0, 8) == "blockers=1 protectedAbove=0/8",
            "完整枚举后应能区分实际为零的情况");
    }

    // 一次窗口事件只触发一次“显示桌面”判定：合并用的计时器触发后必须自行停止，
    // 否则每次切换窗口都会留下一个每 150ms 枚举全部窗口的计时器（官方 v0.2.33 的 CPU 泄漏）。
    private static void TestDesktopSurfaceWatcherChecksOncePerBurst()
    {
        var checks = 0;
        var watcher = new DesktopSurfaceWatcher((_, _) => checks++);
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var onWinEvent = typeof(DesktopSurfaceWatcher).GetMethod("OnWinEvent", Private)!;
        void WaitPumping(TimeSpan duration)
        {
            var until = DateTime.Now + duration;
            while (DateTime.Now < until)
            {
                Pump();
                Thread.Sleep(20);
            }
        }
        try
        {
            for (var burst = 0; burst < 3; burst++)
            {
                onWinEvent.Invoke(watcher, [nint.Zero, 0x0003u, nint.Zero, 0, 0, 0u, 0u]);
                onWinEvent.Invoke(watcher, [nint.Zero, 0x0008u, nint.Zero, 0, 0, 0u, 0u]);
                WaitPumping(TimeSpan.FromMilliseconds(400));
            }
            var afterBursts = checks;
            Assert(afterBursts == 3, $"三次事件突发应各判定一次，实际 {afterBursts} 次");
            WaitPumping(TimeSpan.FromSeconds(1));
            Assert(checks == afterBursts, $"没有新事件时不应继续判定，1 秒内又判定了 {checks - afterBursts} 次");
        }
        finally
        {
            watcher.Dispose();
        }
    }

    private static void TestDesktopCardOrderRecovery()
    {
        var card = new WidgetWindowBase { Width = 180, Height = 100, Left = 80, Top = 80, CanClose = true };
        var peek = new WidgetWindowBase { Width = 100, Height = 80, Left = 420, Top = 80, CanClose = true };
        var app = new Window
        {
            Title = "静默恢复测试窗口", Width = 280, Height = 180,
            Left = 80, Top = 80, ShowActivated = false
        };
        ShowAndPump(card);
        ShowAndPump(app);
        ShowAndPump(peek);
        peek.RaiseAboveDesktop(DockNativeMethods.HwndTopmost);
        var handle = card.WindowHandle;
        var appHandle = new WindowInteropHelper(app).Handle;
        var checks = 0;
        var repairs = 0;
        WidgetWindowBase[] cards = [card, peek];
        using var watcher = new DesktopSurfaceWatcher((resting, all) =>
        {
            checks++;
            foreach (var window in cards)
            {
                if (window.IsRestingOnDesktop) resting.Add(window.WindowHandle);
                all?.Add(window.WindowHandle);
            }
        });
        try
        {
            watcher.CardOrderInvalidated += () =>
            {
                repairs++;
                WidgetWindowBase.RestoreRestingOrder(cards);
            };
            Assert(IsAbove(appHandle, handle), "新建窗口应在组件上方");
            watcher.ScheduleCheck();
            PumpUntil(() => checks == 1, "初次层级检查未执行");
            Assert(repairs == 0 && !watcher.IsDesktopShown, "正常层级和主动浮起的组件不应触发回落");
            var reorder = new WinEventMessage(
                DockNativeMethods.EventObjectReorder, DockNativeMethods.GetDesktopWindow(), -4, 0, 0, 0);
            Assert(!watcher.ShouldForwardReorder(reorder), "组件以下层级未变时应在后台过滤排序事件");
            app.WindowState = WindowState.Minimized;
            PumpUntil(() => IsIconic(appHandle), "测试窗口未最小化");
            ShowWindow(appHandle, NativeMethods.SwShowNoActivate);
            PumpUntil(() => !IsIconic(appHandle) && IsWindowVisible(appHandle), "测试窗口未恢复");
            // Windows can retain the minimized window's bottom slot on a silent restore.
            // Recreate that order explicitly on shells which moved it to the front.
            const uint flags = NativeMethods.SwpNoActivate | NativeMethods.SwpNoMove | NativeMethods.SwpNoSize;
            if (!IsAbove(handle, appHandle))
                Assert(NativeMethods.SetWindowPos(appHandle, handle, 0, 0, 0, 0, flags), "未能复现后台窗口顺序");
            Assert(IsAbove(handle, appHandle), "恢复时应能观察到组件遮挡");
            Assert(watcher.ShouldForwardReorder(reorder), "窗口插入组件下方时不能漏掉排序事件");
            watcher.ScheduleCheck();
            PumpUntil(() => IsAbove(appHandle, handle), "未离开普通窗口状态时，组件仍然盖住已恢复的程序");
            Assert(!watcher.IsDesktopShown && IsWindowVisible(handle) && !NativeMethods.IsTopmostWindow(handle)
                && DockNativeMethods.GetForegroundWindow() != handle, "修正层级应保持组件可见且不抢焦点");
            Assert(NativeMethods.IsTopmostWindow(peek.WindowHandle) && !peek.IsRestingOnDesktop,
                "修正层级不能打断主动临时浮起");
            watcher.ScheduleCheck();
            PumpUntil(() => checks == 3, "回落后复核未执行");
            Assert(repairs == 1, "顺序稳定后不得重复移动组件或将不可见的 WPF 所有者当成应用");

            // The real WinEvent hook skips our process. Ask a separate ordinary
            // window to change its own order without a foreground or restore event.
            using var probe = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, "BingLan.UiSmokeTests.exe"), "--fullscreen-hotkey-probe")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            try
            {
                PumpUntil(() => { probe.Refresh(); return probe.MainWindowHandle != 0; }, "跨进程测试窗口未启动");
                var external = probe.MainWindowHandle;
                watcher.Start();
                PumpUntil(() => checks >= 4, "未完成跨进程窗口的初次检查");
                Assert(IsAbove(external, handle) && repairs == 1, "正常显示的外部窗口无需调整");
                Assert(NativeMethods.SetWindowPos(external, handle, 0, 0, 0, 0,
                    flags | NativeMethods.SwpAsyncWindowPos), "未能请求外部窗口静默重排");
                PumpUntil(() => repairs == 2 && IsAbove(external, handle), "外部窗口静默重排后未自动恢复层级");
                Assert(NativeMethods.IsTopmostWindow(peek.WindowHandle) && !watcher.IsDesktopShown,
                    "跨进程回落不能打断临时浮起或误判为显示桌面");
            }
            finally
            {
                if (!probe.HasExited && (!probe.CloseMainWindow() || !probe.WaitForExit(2000)))
                    probe.Kill();
            }
        }
        finally
        {
            watcher.Dispose();
            peek.Close();
            app.Close();
            card.Close();
            Pump();
        }
    }

    // While the shell shows the desktop the cards are lifted into the topmost band
    // under the taskbar; when ordinary windows return they go back below them. The
    // z-order move keeps position and visibility and never activates the card.
    private static void TestDesktopSurfaceRaiseAndLower()
    {
        var state = TodoService.CreateDefaultWidget();
        var window = new TodoWidgetWindow(state)
        {
            Left = 300,
            Top = 260,
            Width = 320,
            Height = 260
        };
        ShowAndPump(window);
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            Assert(handle != 0, "窗口应已创建");
            Assert(window.WindowHandle == handle, "WindowHandle 应返回原生句柄");
            window.SendToBack();
            Pump();
            GetWindowRect(handle, out var before);
            Assert((GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) == 0, "常态下组件不应置顶");

            window.RaiseAboveDesktop(BingLan.App.Interop.DockNativeMethods.HwndTopmost);
            PumpUntil(() => (GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) != 0,
                "提升后组件应进入置顶带");
            Assert(IsWindowVisible(handle), "提升后组件应保持可见");
            GetWindowRect(handle, out var raised);
            Assert(before.Left == raised.Left && before.Top == raised.Top &&
                   before.Right == raised.Right && before.Bottom == raised.Bottom,
                "提升只改 Z 序，不应移动或缩放组件");

            // Regression: interacting with the card (dragging it, clicking a box's
            // collapse toggle) activates it, and the later Deactivated sends it back —
            // during the raised state that must not drop it behind the desktop surface,
            // where it would stay hidden until the next "show desktop" toggle.
            window.SendToBack();
            Pump();
            Assert((GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) != 0,
                "显示桌面期间组件失活回落不应把它压回桌面表面之下");
            Assert(IsWindowVisible(handle), "显示桌面期间组件应保持可见");

            window.ReturnBelowOrdinaryWindows();
            PumpUntil(() => (GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) == 0,
                "回落后组件应离开置顶带");
            Assert(IsWindowVisible(handle), "回落后组件应保持可见");

            // Regression: when the slot passed to RaiseAboveDesktop is the bottom-most
            // topmost window, a single SetWindowPos(card, slot) in Win32 leaves the card
            // non-topmost. Raising must still promote the card into WS_EX_TOPMOST.
            var anchor = new TodoWidgetWindow(TodoService.CreateDefaultWidget())
            {
                Width = 40,
                Height = 40,
                Left = 120,
                Top = 120,
                ShowActivated = false
            };
            ShowAndPump(anchor);
            try
            {
                var anchorHandle = new WindowInteropHelper(anchor).Handle;
                anchor.RaiseAboveDesktop(BingLan.App.Interop.DockNativeMethods.HwndTopmost);
                window.RaiseAboveDesktop(anchorHandle);
                PumpUntil(() => (GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) != 0,
                    "排在置顶带末尾窗口之后提升时，组件仍须获得 WS_EX_TOPMOST");

                WidgetWindowBase.ReturnBelowOrdinaryWindows([window, anchor]);
                Assert((GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) == 0
                    && (GetWindowLongPtr(anchorHandle, GwlExStyle) & WsExTopmost) == 0,
                    "批量回落后两个组件都应立即离开置顶层");
                Assert(IsWindowVisible(handle) && IsWindowVisible(anchorHandle), "批量回落应保持组件可见");

                var topmostApp = new Window
                {
                    Title = "模拟保持置顶的软件",
                    Left = window.Left,
                    Top = window.Top,
                    Width = 220,
                    Height = 160,
                    ShowActivated = false,
                    Topmost = true
                };
                anchor.RaiseAboveDesktop(DockNativeMethods.HwndTopmost);
                ShowAndPump(topmostApp);
                try
                {
                    var appHandle = new WindowInteropHelper(topmostApp).Handle;
                    window.RaiseAboveDesktop(NativeMethods.GetWindowAboveInBand(anchorHandle, topmost: true),
                        topmost: true, keepDesktopOrder: true);
                    Assert(IsAbove(appHandle, handle) && IsAbove(handle, anchorHandle),
                        "显示桌面时卡片应排在壁纸上方、置顶软件下方");

                    NativeMethods.SetWindowPos(handle, DockNativeMethods.HwndTopmost, 0, 0, 0, 0,
                        NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
                    Assert(IsAbove(appHandle, handle) && IsAbove(handle, anchorHandle),
                        "已提升的桌面卡片在收到自身置顶请求时应保持桌面层级");
                    window.ReturnBelowOrdinaryWindows();
                }
                finally
                {
                    topmostApp.Close();
                    Pump();
                }
            }
            finally
            {
                anchor.Close();
                Pump();
            }
            window.RaiseAboveDesktop(BingLan.App.Interop.DockNativeMethods.HwndTop, topmost: false);
            Assert((GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) == 0,
                "普通层桌面背景应只在普通层提升组件");

            // Regression: hiding and re-showing a card in normal desktop state must keep
            // it below ordinary non-fullscreen windows rather than showing above them.
            var ordinaryApp = new Window
            {
                Width = 220,
                Height = 160,
                Left = 280,
                Top = 240,
                Title = "模拟非全屏软件",
                ShowInTaskbar = false,
                ShowActivated = false
            };
            ShowAndPump(ordinaryApp);
            try
            {
                var appHandle = new WindowInteropHelper(ordinaryApp).Handle;
                Assert(IsAbove(appHandle, handle), "新普通窗口应自然盖住在普通层提升的组件");
                window.ReturnBelowOrdinaryWindows();
                window.HideFromApp();
                Pump();
                window.Show();
                Pump();
                Assert((GetWindowLongPtr(handle, GwlExStyle) & WsExTopmost) == 0,
                    "重新显示后组件不应进入置顶带");
                var sawApp = false;
                var cardBelowApp = false;
                BingLan.App.Interop.NativeMethods.EnumWindows((candidate, _) =>
                {
                    if (candidate == appHandle)
                    {
                        sawApp = true;
                    }
                    else if (candidate == handle)
                    {
                        cardBelowApp = sawApp;
                        return false;
                    }
                    return true;
                }, 0);
                Assert(cardBelowApp, "非全屏软件窗口应排在桌面组件上方");
            }
            finally
            {
                ordinaryApp.Close();
                Pump();
            }
        }
        finally
        {
            window.CanClose = true;
            window.Close();
            Pump();
        }
    }

    private static void TestStartupAccessFailure()
    {
        // Use a read-only, unrelated subtree. No access to the user's real Run key.
        using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion")
            ?? throw new InvalidOperationException("缺少测试所需的只读注册表项");
        var startup = new StartupRegistration(root, Environment.ProcessPath!, canModify: true);
        Assert(startup.ReadStatus() == (false, false) && startup.TrySetEnabled(false),
            "关闭不存在的启动项无需写入权限");
        foreach (var initial in new bool?[] { true, false, null })
        {
            bool? applied = null;
            var completed = 0;
            var guide = new OnboardingWindow(new OnboardingActions
            {
                CanChangeStartup = true,
                InitialStartupEnabled = initial,
                SetStartupEnabled = value => applied = startup.TrySetEnabled(value),
                Complete = () => completed++
            });
            ShowAndPump(guide);
            try
            {
                var toggle = Require<CheckBox>(guide, "StartupCheckBox");
                Assert(toggle.IsEnabled == initial.HasValue && toggle.IsChecked == initial,
                    "读取失败时应禁用启动开关并保留未知状态");
                var next = Require<Button>(guide, "NextButton");
                for (var step = 0; step < OnboardingFlowRules.TotalSteps; step++)
                {
                    next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump();
                }
                Assert(completed == 1 && !guide.IsVisible && (initial.HasValue ? applied == !initial.Value : applied is null),
                    "启动项写入被拒或无法读取时均应完成引导，未知状态不写入");
            }
            finally
            {
                if (guide.IsVisible)
                {
                    Require<Button>(guide, "ConfirmExitAppButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
            }
        }

        bool? startupEnabled = false;
        var writes = 0;
        var settings = new SettingsWindow(
            new CityLookupService(), new InformationWidgetState(), DesktopExperienceRules.CreateDefault(),
            (_, _) => { }, _ => { }, _ => { }, maintenance: new SettingsMaintenance
            {
                CanChangeStartup = true,
                IsStartupEnabled = () => startupEnabled,
                TrySetStartupEnabled = enabled =>
                {
                    writes++;
                    return startup.TrySetEnabled(enabled);
                }
            });
        ShowAndPump(settings);
        try
        {
            var toggle = Require<CheckBox>(settings, "StartupCheckBox");
            toggle.IsChecked = true;
            Pump();
            Assert(toggle.IsChecked == false && toggle.IsEnabled &&
                Require<SettingsRow>(settings, "StartupRow").Description.Contains("未能更改"),
                "写入被拒后应回读真实状态，说明失败并允许重试");
            Assert(writes == 1, "回读启动项时不应再次尝试写入");
            startupEnabled = null;
            settings.LoadPrivacySettings();
            Pump();
            Assert(toggle.IsChecked is null && !toggle.IsEnabled && writes == 1
                    && Require<SettingsRow>(settings, "StartupRow").Description.Contains("无法读取"),
                "读取失败时不应误报已关闭或再次写入");
            startupEnabled = false;
            settings.LoadPrivacySettings();
            toggle.IsChecked = true;
            Pump();
            Assert(writes == 2 && toggle.IsChecked == false && toggle.IsEnabled,
                "读取权限恢复后应能重试，写入仍被拒时应显示真实状态");
        }
        finally
        {
            settings.Close();
        }
    }

    private static void TestOnboardingWizard()
    {
        DesktopLayoutPreset? preset = null;
        GlassMode? glass = null;
        string? greeting = null;
        IReadOnlyList<DockPinnedApp>? pinned = null;
        string? downloads = null;
        var monitorApplied = 0;
        DesktopMode? mode = null;
        var completed = 0;
        var settingsOpened = 0;
        var app = new DockPinnedApp { DisplayName = "测试浏览器", ExecutablePath = @"C:\Apps\Browser.exe" };
        var window = new OnboardingWindow(new OnboardingActions
        {
            Monitors =
            [
                new OnboardingMonitor(null, "跟随 Windows 主显示器", true),
                new OnboardingMonitor("DISPLAY#TESTMON#2", "显示器 2 · 1920×1080 · 100%", false)
            ],
            ApplyMonitor = _ => monitorApplied++,
            DownloadsFolder = Path.GetTempPath(),
            GreetingName = "原称呼",
            ApplyPreset = value => preset = value,
            ApplyGlassMode = value => glass = value,
            ApplyGreetingName = value => greeting = value,
            DetectEntries = () => Task.FromResult<IReadOnlyList<OnboardingEntry>>(
                [new OnboardingEntry("browser", app), new OnboardingEntry("music", null)]),
            ApplyEntries = (apps, downloadsFolder) =>
            {
                pinned = apps;
                downloads = downloadsFolder;
            },
            ApplyDesktopMode = value => mode = value,
            Complete = () => completed++,
            OpenSettings = () => settingsOpened++
        });
        ShowAndPump(window);
        try
        {
            Assert(Require<TextBlock>(window, "StepText").Text == "第 1 / 4 步", "引导应从第一步开始");
            Assert(Require<Button>(window, "ImportThemeButton").Visibility != Visibility.Visible,
                "首次引导不应提供会立即生效的主题导入");
            Assert(Require<RadioButton>(window, "AppleModeRadio").IsChecked == true, "首次引导默认选中苹果式");
            var monitorSelector = Require<ComboBox>(window, "MonitorSelector");
            Assert(monitorSelector.Items.Count == 2 && monitorSelector.SelectedIndex == 0, "应列出显示器并默认选中主显示器");

            var next = Require<Button>(window, "NextButton");
            Require<TextBox>(window, "GreetingNameEditor").Text = " 新称呼 ";
            for (var step = 0; step < 3; step++)
            {
                next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
            }
            Assert(preset is null && greeting is null && mode is null && pinned is null,
                "完成前各步只记录选择，不应提前应用");

            var rows = FindVisualChildren<CheckBox>(Require<FrameworkElement>(window, "EntryRows")).ToList();
            Assert(rows.Count == 2 && rows[0].IsChecked == true && rows[1].IsEnabled == false,
                "首次引导找到的应用应默认勾选，未找到的应不可勾选");
            Assert(Equals(next.Content, "开始使用冰蓝桌面"), "最后一步按钮应为开始使用冰蓝桌面");
            Require<CheckBox>(window, "OpenSettingsCheckBox").IsChecked = true;
            next.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(preset == DesktopLayoutPreset.Snow && glass == GlassMode.Light && mode == DesktopMode.AppleStyle,
                "完成首次引导应应用默认方案、对应布局与材质");
            Assert(greeting == "新称呼", "完成时应保存去除空白后的称呼");
            Assert(pinned is { Count: 1 } && pinned[0] == app && downloads == Path.GetTempPath(),
                "完成时应固定勾选的应用并添加下载文件夹");
            Assert(monitorApplied == 0, "保持默认跟随主显示器时不应改写 Dock 显示器");
            Assert(completed == 1 && !window.IsVisible, "完成引导应标记完成一次并关闭");
            Assert(settingsOpened == 1, "勾选后完成引导应打开设置中心");
        }
        finally
        {
            if (window.IsVisible)
            {
                Require<Button>(window, "ConfirmExitAppButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
            }
        }

        var exited = 0;
        var exitCompleted = 0;
        var exitWindow = new OnboardingWindow(new OnboardingActions
        {
            ExitApp = () => exited++,
            Complete = () => exitCompleted++
        });
        ShowAndPump(exitWindow);
        exitWindow.Close();
        Pump();
        Assert(exitWindow.IsVisible && Require<FrameworkElement>(exitWindow, "ExitConfirmOverlay").Visibility == Visibility.Visible,
            "首次引导未完成时关闭应拦截并询问继续或退出");
        Require<Button>(exitWindow, "ConfirmExitAppButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
        Assert(exited == 1 && exitCompleted == 0 && !exitWindow.IsVisible, "确认退出应退出应用且不标记引导完成");

        DesktopLayoutPreset? replayPreset = null;
        GlassMode? replayGlass = null;
        DesktopMode? replayMode = null;
        IReadOnlyList<DockPinnedApp>? replayPinned = null;
        string? replayDownloads = "未调用";
        var replayMonitor = 0;
        var replayCompleted = 0;
        var replayWindow = new OnboardingWindow(new OnboardingActions
        {
            IsMandatory = false,
            InitialDesktopMode = DesktopMode.IceBlueHybrid,
            InitialGlassMode = GlassMode.Dark,
            Monitors =
            [
                new OnboardingMonitor(null, "跟随 Windows 主显示器", true),
                new OnboardingMonitor("DISPLAY#TESTMON#2", "显示器 2 · 1920×1080 · 100%", false)
            ],
            ApplyMonitor = _ => replayMonitor++,
            DownloadsFolder = Path.GetTempPath(),
            ApplyPreset = value => replayPreset = value,
            ApplyGlassMode = value => replayGlass = value,
            ApplyDesktopMode = value => replayMode = value,
            DetectEntries = () => Task.FromResult<IReadOnlyList<OnboardingEntry>>([new OnboardingEntry("browser", app)]),
            ApplyEntries = (apps, downloadsFolder) =>
            {
                replayPinned = apps;
                replayDownloads = downloadsFolder;
            },
            Complete = () => replayCompleted++
        });
        ShowAndPump(replayWindow);
        try
        {
            Assert(Require<Button>(replayWindow, "ImportThemeButton").Visibility == Visibility.Visible,
                "重新运行引导时可以导入主题");
            var replayNext = Require<Button>(replayWindow, "NextButton");
            for (var step = 0; step < 4; step++)
            {
                replayNext.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
            }
            Assert(replayCompleted == 1 && !replayWindow.IsVisible, "重新运行引导走完应关闭");
            Assert(replayPreset is null && replayGlass is null && replayMode is null && replayMonitor == 0,
                "重新运行引导保持默认时不应改动方案、布局、材质与显示器");
            Assert(replayPinned is { Count: 0 } && replayDownloads is null,
                "重新运行引导时应用与下载入口默认不勾，不应重复添加");
        }
        finally
        {
            if (replayWindow.IsVisible)
            {
                replayWindow.Close();
            }
        }
    }

    private static void TestSpectrumDockPlacement()
    {
        using var sampler = new WindowsPerformanceSamplingService();
        var experience = DesktopExperienceRules.CreateDefault();
        var card = experience.GetComponent(DesktopComponentKind.AudioVisualizer);
        card.IsVisible = true;
        int? offset = 96;
        var spectrum = new InformationWidgetWindow(new InformationWidgetState(), sampler, new WeatherService(),
            experience, DesktopComponentKind.AudioVisualizer)
        {
            ResolveBottomAnchor = monitor => monitor.WorkingArea.Bottom - offset
        };
        spectrum.SetAudioSpectrumSuspended(true);
        spectrum.ApplyPlacement(new WindowPlacement { Left = 130, Top = 120, Width = 350, Height = 96 }, true);
        ShowAndPump(spectrum);
        try
        {
            WindowScreenRecovery.SettleLayout();
            var handle = new WindowInteropHelper(spectrum).Handle;
            GetWindowRect(handle, out var original);
            var monitor = MonitorCatalog.GetAll().First(m => m.Bounds.ContainsPoint(
                (original.Left + original.Right) / 2, (original.Top + original.Bottom) / 2));
            var safe = TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds);
            card.SpectrumFollowsDock = true;
            spectrum.ReapplyDesktopExperience();
            Pump();
            GetWindowRect(handle, out var first);
            Assert(first.Bottom == Math.Min(safe.Bottom, monitor.WorkingArea.Bottom - 96)
                && first.Left == original.Left && first.Right == original.Right
                && first.Bottom - first.Top == original.Bottom - original.Top, "跟随 Dock 应只改变纵向位置");

            offset = 0;
            spectrum.OnDockPlacementChanged();
            Pump();
            GetWindowRect(handle, out var hidden);
            Assert(hidden.Bottom == safe.Bottom, "Dock 隐藏后频谱应落在安全工作区底部");
            var saved = new WindowPlacement();
            spectrum.CopyPlacementTo(saved);
            Assert(saved.DisplayLayouts.Any(p => p.Layout == WindowScreenRecovery.CurrentLayout()
                && p.Top == original.Top && p.Left == original.Left), "Dock 显隐不得覆盖手动位置");

            offset = null;
            spectrum.OnDockPlacementChanged();
            Pump();
            GetWindowRect(handle, out var absent);
            Assert(absent.Top == original.Top, "当前屏没有底部 Dock 时应恢复手动位置");
            offset = 112;
            spectrum.OnDockPlacementChanged();
            Pump();
            GetWindowRect(handle, out var visible);
            Assert(visible.Bottom == Math.Min(safe.Bottom, monitor.WorkingArea.Bottom - 112), "Dock 恢复时使用最新上沿");
            card.SpectrumFollowsDock = false;
            spectrum.ReapplyDesktopExperience();
            Pump();
            GetWindowRect(handle, out var restored);
            Assert(restored.Top == original.Top && restored.Left == original.Left, "关闭跟随后应回到手动位置");

            spectrum.HideFromApp();
            card.SpectrumFollowsDock = true;
            spectrum.ReapplyDesktopExperience();
            ShowAndPump(spectrum);
            GetWindowRect(handle, out var shownAgain);
            Assert(shownAgain.Bottom == visible.Bottom, "隐藏期间开启跟随后，重显时应重新对齐");
            card.KeepHorizontallyCentered = true;
            spectrum.ReapplyDesktopExperience();
            Pump();
            card.SpectrumFollowsDock = false;
            spectrum.ReapplyDesktopExperience();
            Pump();
            GetWindowRect(handle, out var centered);
            Assert(centered.Top == original.Top &&
                Math.Abs(centered.Left + centered.Right - monitor.WorkingArea.Left - monitor.WorkingArea.Right) <= 1,
                "跟随期间开启水平居中不得覆盖原来的手动高度");
        }
        finally
        {
            Close(spectrum);
        }
    }

    private static void TestReservedEdgeDisplacementReturns()
    {
        var note = new NoteWidgetWindow(new NoteWidgetState());
        ShowAndPump(note);
        try
        {
            var handle = new WindowInteropHelper(note).Handle;
            GetWindowRect(handle, out var original);
            var saved = new WindowPlacement();
            note.CopyPlacementTo(saved);
            var changes = 0;
            note.WidgetChanged += _ => changes++;

            // Another program reserves 100 px under the card: it moves up, but the saved
            // spot stays where the user put it.
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 100, Bottom = rect.Bottom - 100 });
            Pump();
            GetWindowRect(handle, out var pushed);
            Assert(pushed.Top == original.Top - 100, "被占用边缘覆盖的卡片应让开");
            Assert(changes == 0, "让开边缘不应当作用户移动而保存");
            var duringDisplacement = new WindowPlacement { Left = -1, Top = -1 };
            WindowScreenRecovery.SettleLayout();
            note.CopyPlacementTo(duringDisplacement);
            Assert(duringDisplacement.Left == -1 && duringDisplacement.Top == -1, "被推开期间不应写入推开后的位置");
            var remembered = duringDisplacement.DisplayLayouts.SingleOrDefault(entry => entry.Layout == WindowScreenRecovery.CurrentLayout());
            Assert(remembered is not null && remembered.Top == original.Top && remembered.Left == original.Left,
                "被推开期间仍应按当前显示器排列记住用户放的位置（多屏切换后才能回到原处）");

            // A further change while the edge is still reserved is measured from the user's spot.
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 100, Bottom = rect.Bottom - 100 });
            Pump();
            GetWindowRect(handle, out var again);
            Assert(again.Top == original.Top - 100, "工作区再次变化时应按原位计算，不应越推越远");

            // The edge is free again: the card goes back to where the user put it.
            note.ApplyReservedEdges(rect => rect);
            Pump();
            GetWindowRect(handle, out var restored);
            Assert(restored.Top == original.Top && restored.Left == original.Left, "边缘空出后卡片应回到原位");
            var afterReturn = new WindowPlacement();
            note.CopyPlacementTo(afterReturn);
            Assert(Math.Abs(afterReturn.Top - saved.Top) < 0.5, "回到原位后保存位置应与原位一致");

            var layout = WindowScreenRecovery.CurrentLayout();
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 60, Bottom = rect.Bottom - 60 });
            Pump();
            var corner = note.DisplacedFrom(layout) ?? throw new InvalidOperationException("应保留避让前的矩形");
            Assert(note.DisplacedFrom("另一种显示器排列") is null, "改尺寸不能借用旧排列的角点");
            var resized = corner with { Right = corner.Right + 40 };
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 60, Bottom = rect.Bottom - 60 }, layout, resized);
            Pump();
            note.ApplyReservedEdges(rect => rect);
            Pump();
            GetWindowRect(handle, out var afterResize);
            Assert(afterResize.Top == original.Top && afterResize.Left == original.Left
                && afterResize.Right == resized.Right, "只改尺寸后解除避让应回到原角点并保持新宽度");

            // Another arrangement of monitors: the old pixel spot is dropped instead of
            // pulling the card back to coordinates of the previous arrangement.
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 100, Bottom = rect.Bottom - 100 });
            Pump();
            note.ApplyReservedEdges(rect => rect, layout: "另一种显示器排列");
            Pump();
            GetWindowRect(handle, out var otherLayout);
            Assert(otherLayout.Top == original.Top - 100, "显示器排列变化后不应按旧排列的坐标移动卡片");
            note.Top += 100 * 96d / VisualTreeHelper.GetDpi(note).PixelsPerInchY;
            Pump();
            GetWindowRect(handle, out var reset);
            Assert(reset.Top == original.Top, "测试复位：卡片应回到原位");

            // Moving the card while it is pushed aside makes the new spot its own.
            note.ApplyReservedEdges(rect => rect with { Top = rect.Top - 100, Bottom = rect.Bottom - 100 });
            Pump();
            note.Left += 10;
            Pump();
            Assert(changes > 0, "被推开期间用户移动应正常保存");
            note.ApplyReservedEdges(rect => rect);
            Pump();
            GetWindowRect(handle, out var userMoved);
            Assert(userMoved.Top == pushed.Top, "用户移动后应以新位置为准，不再回到旧位置");
        }
        finally
        {
            note.Close();
            Pump();
        }

        var dockedBox = new FileBoxWindow(new FileBoxState
        {
            EdgeDockSide = FileBoxEdgeDockSide.Left
        })
        {
            Left = 0,
            Top = 260,
            Width = 22,
            Height = 112
        };
        dockedBox.Show();
        Pump();
        try
        {
            var boxHandle = new WindowInteropHelper(dockedBox).Handle;
            GetWindowRect(boxHandle, out var before);
            dockedBox.ApplyReservedEdges(rect => rect with { Left = rect.Left + 168, Right = rect.Right + 168 });
            Pump();
            GetWindowRect(boxHandle, out var after);
            Assert(after.Left == before.Left && after.Top == before.Top,
                "贴边隐藏的文件收纳盒不应被预留边规则从屏幕外侧边推离，否则会与贴边触发区脱节");
        }
        finally
        {
            dockedBox.Close();
            Pump();
        }
    }

    private static void TestResetComponentPlacement()
    {
        (WidgetWindowBase? Window, DesktopComponentKind? Kind)? requested = null;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                ResetWidgetPlacement = (target, kind) =>
                {
                    requested = (target, kind);
                    return true;
                }
            });
        ShowAndPump(window);
        try
        {
            window.ShowSettingsPage("Components");
            Pump();
            var reset = Require<Button>(window, "ResetComponentPlacementButton");
            Assert(reset.IsVisible, "恢复位置按钮应在所选内置组件的顶部操作栏可见");
            reset.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(requested is { Kind: not null }, "恢复默认位置应针对所选内置组件");
            Assert(
                Require<TextBlock>(window, "ComponentSettingsStatusText").Text == "已恢复默认位置",
                "恢复默认位置后应显示结果");
        }
        finally
        {
            window.Close();
        }
    }

    // 回归：周历周数设置面板只对待办卡片显示（此前挂在 widget 分支、待办卡片
    // 走内置组件分支导致入口不可见），切换周数要立即写入卡片状态。
    private static void TestTodoWeekCountSettingPanel()
    {
        var initialState = new TodoWidgetState();
        var yesterdayItem = TodoService.Add(initialState, "昨日已完成", DateTime.Today.AddDays(-1));
        yesterdayItem.IsCompleted = true;
        TodoService.StampCompletion(yesterdayItem);
        var todo = new TodoWidgetWindow(initialState);
        var note = new NoteWidgetWindow(new NoteWidgetState());
        ShowAndPump(todo);
        ShowAndPump(note);
        try
        {
            var window = new SettingsWindow(
                new CityLookupService(),
                new InformationWidgetState(),
                DesktopExperienceRules.CreateDefault(),
                (_, _) => { },
                _ => { },
                _ => { },
                widgetProvider: () => new WidgetWindowBase[] { todo, note });
            ShowAndPump(window);
            try
            {
                window.ShowSettingsPage("Components");
                Pump();
                var list = Require<ListBox>(window, "DesktopComponentList");
                var panel = Require<StackPanel>(window, "TodoSettingsPanel");

                list.SelectedItem = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                    .First(entry => entry.Window is TodoWidgetWindow);
                Pump();
                Assert(panel.IsVisible, "选中待办卡片应显示周历设置面板");

                var picker = Require<ComboBox>(window, "TodoWeekCountPicker");
                Assert(picker.SelectedIndex == 3, "周数回填应与卡片状态一致（默认 4 周）");

                // 列表模式下修改周历周数不应把列表小卡片撑高到周历尺寸。
                var listHeightBefore = todo.ActualHeight;
                picker.SelectedIndex = 4;
                Pump();
                Assert(todo.State.WeeklyWeekCount == 5, "列表模式下切换周数应立即写入卡片状态");
                Assert(Near(todo.ActualHeight, listHeightBefore), "列表模式下切换周历周数不应改变当前列表卡片高度");

                // 其他日期有已完成项但今日无已完成项时，列表视图“清理已完成”应保持禁用。
                var toggleViewBtn = Require<Button>(todo, "ViewModeButton");
                Assert(!Require<Button>(todo, "ClearCompletedButton").IsEnabled,
                    "仅其他日期存在已完成项时，今日列表的清理已完成按钮应保持禁用");

                // 切到周历视图検証 1 周窗口、+ 按钮打开 DayPeek、行内编辑与跨日撤销。
                toggleViewBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                picker.SelectedIndex = 0;
                Pump();
                Assert(todo.State.WeeklyWeekCount == 1, "切换周数应立即写入卡片状态");
                var monday = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7));
                var sunday = monday.AddDays(6);
                Assert(
                    Require<TextBlock>(todo, "WeekRange").Text ==
                        $"{monday:M月d日} – {sunday:M月d日}",
                    "1 周窗口应恰好覆盖本周（含今天）");
                Assert(Equals(Require<Button>(todo, "WeekCountButton").Content, "1周 ▾")
                    && Equals(Require<Button>(todo, "WeekStartButton").Content, "周一始")
                    && Require<TextBlock>(todo, "WeekdayHeader0").Text == "周一",
                    "周历工具栏应同步反映当前周数与周一开头表头");

                // 切换为周日开头（卡片按钮与设置页双向一致）并恢复周一开头继续后续验证。
                var weekStartPicker = Require<ComboBox>(window, "TodoWeekStartPicker");
                Assert(weekStartPicker.SelectedIndex == 0, "每周起始日默认应回填为周一");
                var weekStartBtn = Require<Button>(todo, "WeekStartButton");
                weekStartBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                var sundayStart = WeeklyCalendarRules.WeekStartOf(DateTime.Today, weekStartsOnSunday: true);
                var saturdayEnd = sundayStart.AddDays(6);
                Assert(todo.State.WeekStartsOnSunday
                    && Equals(weekStartBtn.Content, "周日始")
                    && Require<TextBlock>(todo, "WeekdayHeader0").Text == "周日"
                    && Require<TextBlock>(todo, "WeekRange").Text == $"{sundayStart:M月d日} – {saturdayEnd:M月d日}",
                    "点击卡片周起始日按钮应立即切换为周日开头并重排表头与日期范围");
                weekStartPicker.SelectedIndex = 1;
                Pump();
                weekStartPicker.SelectedIndex = 0;
                Pump();
                Assert(!todo.State.WeekStartsOnSunday
                    && Equals(weekStartBtn.Content, "周一始")
                    && Require<TextBlock>(todo, "WeekdayHeader0").Text == "周一",
                    "设置页切换回周一开头应立即同步待办卡片周历");

                // 周历模式下点击 + 应打开今天（或当前选中格）的 DayPeek 并聚焦输入框，不产生空白孤儿项。
                // 设置窗口与卡片同时打开，前台可能在两者间来回；卡片失活时浮层按“点别处即关闭”规则关闭。
                // 先激活卡片，之后每个依赖浮层的步骤前若浮层已因失活关闭，就重新激活并重开今天的浮层。
                todo.Activate();
                Pump();
                var countBeforePlus = todo.State.Items.Count;
                var addBtn = FindVisualChildren<Button>(todo).Single(x => Equals(x.Content, "+"));
                addBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                var peekOverlay = Require<Canvas>(todo, "WeekPeekOverlay");
                var peekInput = Require<TextBox>(todo, "WeekPeekInput");
                void KeepPeekOpen()
                {
                    if (peekOverlay.Visibility != Visibility.Visible)
                    {
                        Assert(!todo.IsActive, "卡片仍处于激活状态时浮层不应自行关闭");
                        todo.Activate();
                        addBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Pump();
                    }
                }
                Assert(peekOverlay.Visibility == Visibility.Visible, "周历模式下点击 + 应打开 DayPeek 浮层");
                Assert(todo.State.Items.Count == countBeforePlus, "周历模式下点击 + 不应直接插入空白待办");

                var peekInputSource = PresentationSource.FromVisual(peekInput)!;
                KeepPeekOpen();
                peekInput.Text = "周历首条任务";
                peekInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, peekInputSource, 0, Key.Enter)
                {
                    RoutedEvent = Keyboard.KeyDownEvent
                });
                Pump();
                KeepPeekOpen();
                peekInput.Text = "周历第二条任务";
                peekInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, peekInputSource, 0, Key.Enter)
                {
                    RoutedEvent = Keyboard.KeyDownEvent
                });
                Pump();
                var todayItems = TodoService.ItemsForDate(todo.State, DateTime.Today).ToList();
                Assert(todayItems.Count == 2 && todayItems[0].Text == "周历首条任务" && todayItems[1].Text == "周历第二条任务",
                    "DayPeek 输入框回车应向当前日期添加待办");

                // DayPeek 行内编辑：双击解锁，Esc 还原原文，Enter 提交修改并写回状态。
                KeepPeekOpen();
                var peekList = Require<ItemsControl>(todo, "WeekPeekList");
                var firstRowEditor = FindVisualChildren<TextBox>(peekList).First();
                static MouseButtonEventArgs DoubleClick()
                {
                    var evt = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
                    };
                    typeof(MouseButtonEventArgs)
                        .GetProperty("ClickCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
                        .SetValue(evt, 2);
                    return evt;
                }
                firstRowEditor.RaiseEvent(DoubleClick());
                Pump();
                Assert(!firstRowEditor.IsReadOnly, "双击 DayPeek 文本应解锁行内编辑");
                firstRowEditor.Text = "放弃的修改";
                PressKey(firstRowEditor, Key.Escape);
                Pump();
                Assert(firstRowEditor.IsReadOnly && todayItems[0].Text == "周历首条任务",
                    "DayPeek 行内编辑按 Esc 应还原原文本并退出编辑");

                firstRowEditor.RaiseEvent(DoubleClick());
                Pump();
                firstRowEditor.Text = "已确认的周历任务";
                PressKey(firstRowEditor, Key.Enter);
                Pump();
                Assert(firstRowEditor.IsReadOnly && todo.State.Items.Single(x => x.Id == todayItems[0].Id).Text == "已确认的周历任务",
                    "DayPeek 行内编辑按 Enter 应提交修改并同步到 State");

                // 跨行切换编辑：第一行编辑中直接双击第二行，第一行修改应自动提交且第二行保持编辑态（Esc 可还原第二行）。
                KeepPeekOpen();
                var rowEditors = FindVisualChildren<TextBox>(peekList).ToList();
                rowEditors[0].RaiseEvent(DoubleClick());
                Pump();
                rowEditors[0].Text = "切行自动保存任务";
                rowEditors[1].RaiseEvent(DoubleClick());
                Pump();
                Assert(rowEditors[0].IsReadOnly && !rowEditors[1].IsReadOnly && todayItems[0].Text == "切行自动保存任务",
                    "从第一行直接双击第二行时，第一行应提交并切入第二行编辑态");
                rowEditors[1].Text = "第二行临时改动";
                PressKey(rowEditors[1], Key.Escape);
                Pump();
                Assert(rowEditors[1].IsReadOnly && todayItems[1].Text == "周历第二条任务",
                    "切入第二行后按 Esc 应正确还原第二行原文");

                // 跨日移动与单步撤销（含多日穿插全局 Order）：插入第三条后移动今日第 1 条与第 2 条验证日内下标精确还原。
                KeepPeekOpen();
                peekInput.Text = "周历第三条任务";
                peekInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, peekInputSource, 0, Key.Enter)
                {
                    RoutedEvent = Keyboard.KeyDownEvent
                });
                Pump();
                todayItems = TodoService.ItemsForDate(todo.State, DateTime.Today).ToList();
                var moveTargetDate = DateTime.Today == sunday ? DateTime.Today.AddDays(-1) : DateTime.Today.AddDays(1);
                var moveMethod = typeof(TodoWidgetWindow).GetMethod(
                    "MoveItemToDate",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                moveMethod.Invoke(todo, new object?[] { todayItems[1], moveTargetDate, false, null });
                Pump();
                var moveToast = Require<Border>(todo, "MoveToast");
                Assert(moveToast.Visibility == Visibility.Visible && todayItems[1].Date == moveTargetDate,
                    "跨日移动后应显示撤销 Toast 并更新日期");
                var undoBtn = FindVisualChildren<Button>(moveToast).Single(x => Equals(x.Content, "撤销"));
                undoBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                var restoredTodayItems = TodoService.ItemsForDate(todo.State, DateTime.Today).ToList();
                Assert(
                    moveToast.Visibility == Visibility.Collapsed
                        && todo.State.Items.Any(x => x.Id == yesterdayItem.Id)
                        && restoredTodayItems.Count == 3
                        && restoredTodayItems[0].Id == todayItems[0].Id
                        && restoredTodayItems[1].Id == todayItems[1].Id
                        && restoredTodayItems[2].Id == todayItems[2].Id
                        && todo.State.Items.OrderBy(x => x.Order).Select(x => x.Order)
                            .SequenceEqual(Enumerable.Range(0, todo.State.Items.Count)),
                    "点击撤销应保留其他日期条目、恢复原日期与原日内第 2 行的位置顺序、保持全局 Order 连续唯一，且不再重复弹出 Toast");

                // 浮层保持打开时切换周数（4 周 → 1 周）：浮层应保持打开且坐标与高度被钳制在 WeekHost 内。
                picker.SelectedIndex = 3;
                Pump();
                picker.SelectedIndex = 0;
                Pump();
                KeepPeekOpen();
                var weekHost = Require<Grid>(todo, "WeekHost");
                var peekPanel = Require<Border>(todo, "WeekPeekPanel");
                Assert(
                    peekOverlay.Visibility == Visibility.Visible
                        && Canvas.GetTop(peekPanel) + peekPanel.ActualHeight <= weekHost.ActualHeight + 1.0,
                    "DayPeek 保持打开期间缩小周数后，浮层应重新锚定且不超出周历宿主底部边界");

                // 周历 DayPeek 完成自动下滑：勾选浮层首条待办后应沉底到当日列表末尾，取消勾选后恢复到未完成待办末尾。
                KeepPeekOpen();
                var peekListControl = Require<ItemsControl>(todo, "WeekPeekList");
                var firstPeekItem = TodoService.ItemsForDate(todo.State, DateTime.Today)[0];
                var firstPeekCheck = FindVisualChildren<CheckBox>(peekListControl)
                    .First(cb => cb.DataContext is TodoItemState item && item.Id == firstPeekItem.Id);
                firstPeekCheck.IsChecked = true;
                Pump();
                var peekIdsAfterSink = peekListControl.Items.OfType<TodoItemState>().Select(x => x.Id).ToList();
                Assert(
                    peekIdsAfterSink[^1] == firstPeekItem.Id,
                    "周历 DayPeek 勾选完成待办后，该待办应自动下滑到当日列表末尾");
                firstPeekCheck.IsChecked = false;
                Pump();

                // 周历菜单调序（MoveDown_Click）→ 切回列表视图：今日列表容器顺序应立即按新顺序更新。
                var firstTodayBeforeMove = TodoService.ItemsForDate(todo.State, DateTime.Today)[0];
                var secondTodayBeforeMove = TodoService.ItemsForDate(todo.State, DateTime.Today)[1];
                var moveDownItem = new MenuItem { DataContext = firstTodayBeforeMove };
                typeof(TodoWidgetWindow)
                    .GetMethod("MoveDown_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, [moveDownItem, new RoutedEventArgs()]);
                Pump();
                var viewModeBtn = Require<Button>(todo, "ViewModeButton");
                viewModeBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                var todoListControl = Require<ItemsControl>(todo, "TodoList");
                var visibleTodayIds = todoListControl.Items.OfType<TodoItemState>()
                    .Where(x => TodoService.BelongsToTodayList(x, DateTime.Today))
                    .Select(x => x.Id)
                    .ToList();
                Assert(
                    !todo.State.WeeklyView
                        && visibleTodayIds.Count >= 2
                        && visibleTodayIds[0] == secondTodayBeforeMove.Id
                        && visibleTodayIds[1] == firstTodayBeforeMove.Id,
                    "周历菜单下移今日条目后切回列表视图，列表绑定集合应立即显示更新后的顺序");

                // 列表视图完成自动下滑：勾选首条可见今日待办后，该条应自动沉底到未完成条目之后。
                var firstTodayCheck = FindVisualChildren<CheckBox>(todoListControl)
                    .First(cb => cb.DataContext is TodoItemState item && item.Id == secondTodayBeforeMove.Id);
                firstTodayCheck.IsChecked = true;
                Pump();
                var todayIdsAfterSink = todoListControl.Items.OfType<TodoItemState>()
                    .Where(x => TodoService.BelongsToTodayList(x, DateTime.Today))
                    .Select(x => x.Id)
                    .ToList();
                Assert(
                    todayIdsAfterSink[^1] == secondTodayBeforeMove.Id,
                    "列表视图勾选完成待办后，该待办应自动下滑到今日列表末尾");
                firstTodayCheck.IsChecked = false;
                Pump();

                // 列表视图 300ms 停顿上浮与上下拖拽移动：首条可见今日待办上浮后向下拖动越过邻行，松开后顺序交换且主题底色绑定保持完整。
                var currentTodayItems = todoListControl.Items.OfType<TodoItemState>()
                    .Where(x => TodoService.BelongsToTodayList(x, DateTime.Today))
                    .ToList();
                var dragFirstItem = currentTodayItems[0];
                var dragSecondItem = currentTodayItems[1];
                var firstContainer = (ContentPresenter)todoListControl.ItemContainerGenerator.ContainerFromItem(dragFirstItem);
                var secondContainer = (ContentPresenter)todoListControl.ItemContainerGenerator.ContainerFromItem(dragSecondItem);
                var firstCenterInList = firstContainer.TranslatePoint(new Point(10, firstContainer.ActualHeight / 2), todoListControl);
                var secondCenterInList = secondContainer.TranslatePoint(new Point(10, secondContainer.ActualHeight / 2), todoListControl);
                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellAnchor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, firstCenterInList);
                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, firstContainer);
                typeof(TodoWidgetWindow)
                    .GetMethod("PeekDwellTimer_Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, [null, EventArgs.Empty]);
                Pump();
                Assert(
                    Panel.GetZIndex(firstContainer) == 100
                        && firstContainer.RenderTransform is TranslateTransform { Y: < 0 },
                    "列表视图停顿满 300ms 后待办行应进入上浮态（ZIndex=100 且向上微抬）");
                typeof(TodoWidgetWindow)
                    .GetMethod("DoPeekDragMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, [secondCenterInList]);
                typeof(TodoWidgetWindow)
                    .GetMethod("SettlePeekDrag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, []);
                Pump();
                var todayIdsAfterDrag = todoListControl.Items.OfType<TodoItemState>()
                    .Where(x => TodoService.BelongsToTodayList(x, DateTime.Today))
                    .Select(x => x.Id)
                    .ToList();
                Assert(
                    todayIdsAfterDrag[0] == dragSecondItem.Id && todayIdsAfterDrag[1] == dragFirstItem.Id,
                    "列表视图拖拽落位后应交换待办顺序并写回状态");

                // 列表视图上浮后取消（CancelPeekDrag）与上浮后不拖动直接松开（进入文本编辑聚焦）：
                var postDragFirstContainer = (ContentPresenter)todoListControl.ItemContainerGenerator.ContainerFromItem(dragSecondItem);
                var postDragCenter = postDragFirstContainer.TranslatePoint(new Point(10, postDragFirstContainer.ActualHeight / 2), todoListControl);
                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellAnchor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, postDragCenter);
                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, postDragFirstContainer);
                typeof(TodoWidgetWindow)
                    .GetMethod("PeekDwellTimer_Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, [null, EventArgs.Empty]);
                Pump();
                typeof(TodoWidgetWindow)
                    .GetMethod("CancelPeekDrag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, []);
                Pump();
                Assert(
                    Panel.GetZIndex(postDragFirstContainer) == 0
                        && postDragFirstContainer.RenderTransform == Transform.Identity,
                    "取消列表上浮后容器应恢复 ZIndex=0 与 Identity 变换");

                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellAnchor", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, postDragCenter);
                typeof(TodoWidgetWindow)
                    .GetField("_peekDwellSource", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, postDragFirstContainer);
                typeof(TodoWidgetWindow)
                    .GetMethod("PeekDwellTimer_Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, [null, EventArgs.Empty]);
                typeof(TodoWidgetWindow)
                    .GetField("_peekContainerClickPoint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(todo, new Point(40, postDragFirstContainer.ActualHeight / 2));
                typeof(TodoWidgetWindow)
                    .GetMethod("SettlePeekDrag", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(todo, []);
                Pump();
                var rowEditor = FindVisualChildren<TextBox>(postDragFirstContainer).First();
                Assert(
                    rowEditor.IsFocused || ReferenceEquals(FocusManager.GetFocusedElement(todo), rowEditor),
                    "列表视图上浮后未拖动直接松开，应将焦点交还给该行文本输入框");

                list.SelectedItem = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                    .First(entry => entry.Window is NoteWidgetWindow);
                Pump();
                Assert(!panel.IsVisible, "选中非待办卡片应隐藏周历设置面板");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Close(todo);
            Close(note);
        }
    }

    private static WeekCellView TodoDayCell(TodoWidgetWindow todo, DateTime? date = null) =>
        Require<ItemsControl>(todo, "WeekRows").Items.OfType<WeekRowView>()
            .SelectMany(row => row.Days)
            .Single(cell => cell.Date == (date ?? DateTime.Today));

    private static void WithDayEditor(TodoWidgetWindow todo, Action<DayEditWindow> action)
    {
        Exception? failure = null;
        var completed = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                action(todo.OwnedWindows.OfType<DayEditWindow>().Single());
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                todo.OwnedWindows.OfType<DayEditWindow>().FirstOrDefault()?.Close();
                completed = true;
            }
        };
        timer.Start();
        typeof(TodoWidgetWindow).GetMethod("OpenDayEditor",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(todo, [TodoDayCell(todo)]);
        PumpUntil(() => completed, "日期编辑对话框未完成交互");
        if (failure is not null)
        {
            throw failure;
        }
    }

    private static void TestTodoBlankRowsPruned()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "保留的待办");
        TodoService.Add(state, "");
        TodoService.Add(state, "  ", DateTime.Today.AddDays(-1));
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            Assert(state.Items.Count == 1 && state.Items[0].Text == "保留的待办",
                "加载时应删除今日与历史日期中遗留的空白待办");
            var list = Require<ItemsControl>(window, "TodoList");
            window.Activate();

            // + 新建的空白行在获得光标期间保留，光标离开后自动删除。
            var add = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(state.Items.Count == 2, "+ 新建的空白行在输入期间不应被删除");
            var blankEditor = FindVisualChildren<TextBox>(list)
                .Single(x => x.DataContext is TodoItemState { Text: "" });
            Assert(blankEditor.Focus(), "新建行的文字框无法聚焦");
            Pump();
            Assert(state.Items.Count == 2, "仍有输入光标的空白行不应被删除");
            Keyboard.ClearFocus();
            Pump();
            Assert(state.Items.Count == 1 && FindVisualChildren<TextBox>(list).Count() == 1,
                "光标离开后空白行应从状态和列表中同时删除");

            // 已有文字被删空时：仍在输入则保留，按 Enter 结束后删除。
            var editor = FindVisualChildren<TextBox>(list).Single();
            Assert(editor.Focus(), "待办文字框无法聚焦");
            editor.Text = "";
            Pump();
            Assert(state.Items.Count == 1, "删空文字但仍在输入时不应删除");
            editor.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(editor),
                0,
                Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Pump();
            Assert(state.Items.Count == 0, "Enter 结束输入后删空的待办应自动删除");
            Assert(Require<TextBlock>(window, "SummaryText").Text == "写下第一条待办", "删空后统计应回到空状态");

            // 周历 DayPeek：双击编辑删空并按 Enter 后，格内与今日列表同时消失。
            var toggleView = Require<Button>(window, "ViewModeButton");
            toggleView.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var peekInput = Require<TextBox>(window, "WeekPeekInput");
            peekInput.Text = "周历里删空的任务";
            peekInput.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(peekInput)!, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Pump();
            Assert(state.Items.Count == 1, "DayPeek 输入框应新增一条待办");
            var peekList = Require<ItemsControl>(window, "WeekPeekList");
            var peekEditor = FindVisualChildren<TextBox>(peekList).Single();
            var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            };
            typeof(MouseButtonEventArgs)
                .GetProperty("ClickCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(doubleClick, 2);
            peekEditor.RaiseEvent(doubleClick);
            Pump();
            Assert(!peekEditor.IsReadOnly, "双击 DayPeek 文本应进入编辑");
            peekEditor.Text = "";
            Pump();
            Assert(state.Items.Count == 1, "DayPeek 删空但仍在输入时不应删除");
            PressKey(peekEditor, Key.Enter);
            Pump();
            Assert(
                state.Items.Count == 0
                    && !FindVisualChildren<TextBox>(peekList).Any()
                    && !TodoService.ItemsForDate(state, DateTime.Today).Any(),
                "DayPeek 删空并结束编辑后，待办应从周历格与状态中删除");
        }
        finally
        {
            Close(window);
        }

        if (Environment.GetEnvironmentVariable("BINGLAN_BLANK_PRUNE_PREVIEW_DIR") is { Length: > 0 } previewDir)
        {
            SaveBlankPrunePreviews(previewDir);
        }
    }

    private static void TestTodoDayPeekClosesOnOutsideClick()
    {
        var state = new TodoWidgetState { WeeklyView = true };
        TodoService.Add(state, "浮层里的任务", DateTime.Today);
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        try
        {
            var overlay = Require<Canvas>(window, "WeekPeekOverlay");
            var add = FindVisualChildren<Button>(window).Single(x => Equals(x.Content, "+"));
            void OpenPeek()
            {
                add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump();
                Assert(overlay.Visibility == Visibility.Visible, "周历中点 + 应打开当日浮层");
            }
            // 左键按下的 Preview/普通事件都是 Direct 路由，由 Mouse.PreviewMouseDown（隧道）
            // 与 Mouse.MouseDown（冒泡）沿途逐元素拆出；直接触发左键事件到不了窗口。
            static void Press(UIElement target, RoutedEvent routedEvent) =>
                target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = routedEvent
                });

            // 浮层内部的点击（输入框）不关闭浮层。
            OpenPeek();
            Press(Require<TextBox>(window, "WeekPeekInput"), Mouse.PreviewMouseDownEvent);
            Pump();
            Assert(overlay.Visibility == Visibility.Visible, "点浮层内部不应关闭浮层");

            // 点别的日期格：先关闭浮层，点击照常落到格子上（选中该格）。
            var otherDate = DateTime.Today.DayOfWeek == DayOfWeek.Sunday
                ? DateTime.Today.AddDays(-1)
                : DateTime.Today.AddDays(1);
            var otherCell = FindVisualChildren<Border>(Require<Grid>(window, "WeekHost"))
                .First(x => x.DataContext is WeekCellView cell && cell.Date == otherDate
                    && Equals(x.Tag, "Interactive"));
            Press(otherCell, Mouse.PreviewMouseDownEvent);
            Press(otherCell, Mouse.MouseDownEvent);
            Pump();
            Assert(overlay.Visibility == Visibility.Collapsed, "点浮层外的日期格应关闭浮层");
            Assert(((WeekCellView)otherCell.DataContext).IsSelected, "关闭浮层的那次点击应照常选中被点的日期格");

            // 撤销提示条在浮层外，点它不应关闭浮层。
            OpenPeek();
            var toast = Require<Border>(window, "MoveToast");
            toast.Visibility = Visibility.Visible;
            Pump();
            Press(toast, Mouse.PreviewMouseDownEvent);
            Pump();
            Assert(overlay.Visibility == Visibility.Visible, "点撤销提示条不应关闭浮层");
            toast.Visibility = Visibility.Collapsed;

            // 点卡片外（卡片失去激活）也关闭浮层；正在编辑且已删空的那一行随之删除。
            // 先点回今天的格子，让 + 打开有任务的今天浮层。
            var todayCell = FindVisualChildren<Border>(Require<Grid>(window, "WeekHost"))
                .First(x => x.DataContext is WeekCellView cell && cell.Date == DateTime.Today
                    && Equals(x.Tag, "Interactive"));
            Press(todayCell, Mouse.PreviewMouseDownEvent);
            Press(todayCell, Mouse.MouseDownEvent);
            Pump();
            Assert(overlay.Visibility == Visibility.Collapsed, "点浮层外的今天格应关闭浮层");
            OpenPeek();
            var peekEditor = FindVisualChildren<TextBox>(Require<ItemsControl>(window, "WeekPeekList")).Single();
            var doubleClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            };
            typeof(MouseButtonEventArgs)
                .GetProperty("ClickCount", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(doubleClick, 2);
            peekEditor.RaiseEvent(doubleClick);
            Pump();
            Assert(!peekEditor.IsReadOnly, "双击浮层文本应进入编辑");
            peekEditor.Text = "";
            typeof(Window).GetMethod("OnDeactivated",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, [EventArgs.Empty]);
            Pump();
            Assert(overlay.Visibility == Visibility.Collapsed, "卡片失去激活时应关闭浮层");
            Assert(state.Items.Count == 0, "失去激活时，浮层里正在编辑且已删空的待办应删除");
        }
        finally
        {
            Close(window);
        }
    }

    // 列表行正在编辑时按住拖动是选中文字：该行不上浮；别的行已上浮时 Esc 交给编辑框。
    private static void TestTodoEditingTextKeepsSelection()
    {
        var state = new TodoWidgetState();
        TodoService.Add(state, "第一条");
        TodoService.Add(state, "第二条");
        var window = new TodoWidgetWindow(state);
        ShowAndPump(window);
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            var list = Require<ItemsControl>(window, "TodoList");
            var items = list.Items.OfType<TodoItemState>().ToList();
            var first = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(items[0]);
            var second = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(items[1]);
            var editor = FindVisualChildren<TextBox>(first).First(x => x.DataContext is TodoItemState);
            void Dwell(ContentPresenter container, DependencyObject source)
            {
                typeof(TodoWidgetWindow).GetField("_peekDwellAnchor", Private)!
                    .SetValue(window, container.TranslatePoint(new Point(10, container.ActualHeight / 2), list));
                typeof(TodoWidgetWindow).GetField("_peekDwellSource", Private)!.SetValue(window, source);
                typeof(TodoWidgetWindow).GetMethod("PeekDwellTimer_Tick", Private)!
                    .Invoke(window, [null, EventArgs.Empty]);
                Pump();
            }

            window.Activate();
            Keyboard.Focus(editor);
            Pump();
            Assert(editor.IsKeyboardFocusWithin, "测试前提：第一行编辑框持有键盘焦点");
            Dwell(first, editor);
            Assert(Panel.GetZIndex(first) == 0, "在正在编辑的文字上停顿不应上浮该行");

            Dwell(second, second);
            Assert(Panel.GetZIndex(second) == 100, "未在编辑的行停顿后照常上浮");
            var esc = new System.Windows.Input.KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, Environment.TickCount, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            editor.RaiseEvent(esc);
            Pump();
            Assert(Panel.GetZIndex(second) == 0, "Esc 应取消上浮");
            Assert(!esc.Handled, "有行上浮时 Esc 不应被吞掉，要交给正在编辑的文本框还原");
        }
        finally
        {
            Close(window);
        }
    }

    // 隔离样例：今日与昨日各混入空白条目，加载后截取列表与周历，供与用户截图对照。
    private static void SaveBlankPrunePreviews(string directory)
    {
        var state = new TodoWidgetState { Title = "今日待办" };
        var yesterday = DateTime.Today.AddDays(-1);
        TodoService.Add(state, "隔离样例：第一项");
        TodoService.Add(state, "");
        TodoService.Add(state, "隔离样例：第二项");
        TodoService.Add(state, "   ");
        var done = TodoService.Add(state, "隔离样例：已完成");
        done.IsCompleted = true;
        TodoService.StampCompletion(done);
        TodoService.Add(state, "", yesterday);
        TodoService.Add(state, "", yesterday);
        TodoService.Add(state, "隔离样例：昨日任务", yesterday);
        // 与用户截图同尺寸，便于并排对照。
        var window = new TodoWidgetWindow(state) { Width = 1150, Height = 1080 };
        ShowAndPump(window);
        try
        {
            Assert(state.Items.Count == 4, "预览样例加载后应只剩四条有内容的待办");
            Directory.CreateDirectory(directory);
            SavePreview(window, Path.Combine(directory, "空白待办删除-列表-修复后隔离.png"));
            Require<Button>(window, "ViewModeButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            window.UpdateLayout();
            Pump();
            SavePreview(window, Path.Combine(directory, "空白待办删除-周历-修复后隔离.png"));
        }
        finally
        {
            Close(window);
        }
    }

    private static void TestTodoDayEditorPersistence()
    {
        foreach (var captureBeforeClose in new[] { false, true })
        {
            var state = new TodoWidgetState { WeeklyView = true };
            var item = TodoService.Add(state, "原任务", DateTime.Today);
            var todo = new TodoWidgetWindow(state);
            ShowAndPump(todo);
            try
            {
                WithDayEditor(todo, editor =>
                {
                    Require<TextBox>(editor, "Editor").Text = "1. 保存的任务";
                    if (captureBeforeClose)
                    {
                        todo.CaptureState();
                        Assert(state.Items.Single().Text == "保存的任务",
                            "状态保存前应提交仍打开的日期编辑窗内容");
                        // Further edits after an intermediate save must also commit on close.
                        Require<TextBox>(editor, "Editor").Text = "1. 关闭时的任务";
                    }
                    todo.CanClose = true;
                    todo.Close();
                });
                Assert(state.Items.Single().Id == item.Id
                    && state.Items.Single().Text == (captureBeforeClose ? "关闭时的任务" : "保存的任务"),
                    "父卡片关闭应提交日期编辑窗内容并保留条目标识");
            }
            finally
            {
                if (todo.IsVisible) Close(todo);
            }
        }
    }

    private static void TestTodoDayEditorExclusive()
    {
        var state = new TodoWidgetState { WeeklyView = true };
        var original = TodoService.Add(state, "原任务", DateTime.Today);
        var todo = new TodoWidgetWindow(state);
        ShowAndPump(todo);
        try
        {
            var handle = new WindowInteropHelper(todo).Handle;
            WithDayEditor(todo, editor =>
            {
                Assert(!IsWindowEnabled(handle), "日期编辑期间应禁用父卡片，防止并行新增被旧文本覆盖");
                Require<TextBox>(editor, "Editor").Text = "1. 修改的任务";
            });
            Assert(IsWindowEnabled(handle), "关闭日期编辑对话框后应恢复父卡片交互");
            Assert(state.Items.Single().Id == original.Id && state.Items.Single().Text == "修改的任务",
                "对话框应提交文本并保留原条目");
            var add = FindVisualChildren<Button>(todo).Single(button => Equals(button.Content, "+"));
            add.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            var input = Require<TextBox>(todo, "WeekPeekInput");
            input.Text = "随后新增的任务";
            input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input)!, 0, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Pump();
            Assert(state.Items.Count == 2 && state.Items.Any(item => item.Text == "随后新增的任务"),
                "关闭编辑对话框后应可新增待办且保留已有内容");
        }
        finally
        {
            Close(todo);
        }
    }

    private static void TestTodoPeekBounds()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState { WeeklyView = true });
        ShowAndPump(todo);
        try
        {
            var cells = Require<ItemsControl>(todo, "WeekRows").Items.OfType<WeekRowView>()
                .SelectMany(row => row.Days).ToList();
            typeof(TodoWidgetWindow).GetMethod("OpenDayPeek",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(todo, [cells.MaxBy(cell => cell.Date)!, null]);
            Pump();
            var input = Require<TextBox>(todo, "WeekPeekInput");
            for (var i = 0; i < 10; i++)
            {
                input.Text = $"任务 {i + 1}";
                input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input)!, 0, Key.Enter)
                {
                    RoutedEvent = Keyboard.KeyDownEvent
                });
                Pump();
            }
            AssertPeekInsideHost();
            todo.Width += 80;
            todo.Height += 60;
            Pump();
            todo.Width = todo.MinWidth;
            todo.Height = todo.MinHeight;
            Pump();
            AssertPeekInsideHost();

            void AssertPeekInsideHost()
            {
                var host = Require<Grid>(todo, "WeekHost");
                var panel = Require<Border>(todo, "WeekPeekPanel");
                var top = Canvas.GetTop(panel);
                var left = Canvas.GetLeft(panel);
                Assert(top >= 0 && top + panel.ActualHeight <= host.ActualHeight + 1
                    && left >= 0 && left + panel.ActualWidth <= host.ActualWidth + 1,
                    "新增条目或调整卡片尺寸后，详情浮层应完整保留在周历内");
                var inputBounds = input.TransformToAncestor(host)
                    .TransformBounds(new Rect(0, 0, input.ActualWidth, input.ActualHeight));
                Assert(inputBounds.Bottom <= host.ActualHeight + 1, "详情浮层的新增输入框应保持可见");
            }
        }
        finally
        {
            Close(todo);
        }
    }

    private static void TestSettingsRowDividersAlignWithTitles()
    {
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { });
        ShowAndPump(window);
        try
        {
            var navigation = Require<ListBox>(window, "SettingsNavigationList");
            foreach (var navItem in navigation.Items.OfType<ListBoxItem>()
                .Where(item => item.IsEnabled && item.Visibility == Visibility.Visible && item.Tag is string))
            {
                navigation.SelectedItem = navItem;
                Pump();
                foreach (var fold in FindVisualChildren<Expander>(window).Where(fold => fold.IsVisible).ToList())
                {
                    fold.IsExpanded = true;
                }
                Pump();
                foreach (var row in FindVisualChildren<SettingsRow>(window).Where(row => row.IsVisible))
                {
                    var divider = (FrameworkElement)row.Template.FindName("Divider", row);
                    var title = (FrameworkElement)row.Template.FindName("TitlePanel", row);
                    var dividerLeft = divider.TranslatePoint(new Point(), row).X;
                    var titleLeft = title.TranslatePoint(new Point(), row).X;
                    Assert(
                        Math.Abs(dividerLeft - titleLeft) < 0.5,
                        $"设置行“{row.Header}”的分隔线应与标题左对齐（{dividerLeft} ≠ {titleLeft}）");
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestCleanDesktopToggle()
    {
        var enabled = false;
        var requests = new List<bool>();
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                IsCleanDesktopEnabled = () => enabled,
                SetCleanDesktop = request =>
                {
                    requests.Add(request);
                    enabled = false;
                    return Task.FromResult("当前桌面不支持清爽模式");
                }
            });
        ShowAndPump(window);
        try
        {
            var checkBox = Require<CheckBox>(window, "CleanDesktopCheckBox");
            Assert(checkBox.IsChecked == false, "清爽桌面默认应关闭");
            checkBox.IsChecked = true;
            Pump();
            Assert(requests.SequenceEqual([true]), "勾选应只请求开启一次");
            Assert(checkBox.IsChecked == false && checkBox.IsEnabled, "开启失败后开关应回到实际状态");
            Assert(
                Require<TextBlock>(window, "CleanDesktopStatusText").Text == "当前桌面不支持清爽模式",
                "开启失败时应显示原因");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestCleanDesktopOrphanRestore()
    {
        var orphaned = true;
        var restores = 0;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                IsCleanDesktopEnabled = () => false,
                CleanDesktopIconsOrphaned = () => Task.FromResult(orphaned),
                RestoreCleanDesktopIcons = () =>
                {
                    restores++;
                    orphaned = false;
                    return Task.FromResult("桌面图标已恢复");
                }
            });
        ShowAndPump(window);
        try
        {
            var retry = Require<Button>(window, "CleanDesktopRetryButton");
            PumpUntil(
                () => retry.Visibility == Visibility.Visible && (string)retry.Content == "恢复显示"
                    && Require<TextBlock>(window, "CleanDesktopStatusText").Text == "桌面图标当前处于隐藏状态。",
                "孤儿隐藏态应显示状态并提供恢复显示");
            retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(
                () => restores == 1 && retry.Visibility == Visibility.Collapsed
                    && Require<TextBlock>(window, "CleanDesktopStatusText").Text == "桌面图标已恢复",
                "恢复显示成功后应隐藏按钮并显示结果");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestDoubleClickDesktopSettingAndWatcherLifecycle()
    {
        var doubleClickEnabled = false;
        var available = false;
        var notice = "上次隐藏的桌面图标未能自动恢复。";
        var requests = new List<bool>();
        var failNextEnable = false;

        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                IsCleanDesktopEnabled = () => false,
                IsCleanDesktopAvailable = () => available,
                CleanDesktopNotice = () => notice,
                RestoreCleanDesktopIcons = () =>
                {
                    available = true;
                    notice = string.Empty;
                    return Task.FromResult("桌面图标已恢复");
                },
                IsDoubleClickDesktopToToggleIconsEnabled = () => doubleClickEnabled,
                SetDoubleClickDesktopToToggleIcons = requested =>
                {
                    requests.Add(requested);
                    if (requested && failNextEnable)
                    {
                        failNextEnable = false;
                        return "无法启用桌面空白处双击监听，请稍后再试";
                    }
                    doubleClickEnabled = requested;
                    return string.Empty;
                }
            });
        ShowAndPump(window);
        try
        {
            var row = Require<SettingsRow>(window, "DoubleClickDesktopRow");
            var checkBox = Require<CheckBox>(window, "DoubleClickDesktopCheckBox");
            var status = Require<TextBlock>(window, "DoubleClickDesktopStatusText");

            Assert(row.Header == "双击桌面空白切换图标", "开关标题文案不符");
            Assert(checkBox.IsChecked == false, "双击桌面空白处开关默认应关闭");
            Assert(!checkBox.IsEnabled && status.Text.Contains("不可用", StringComparison.Ordinal),
                "清爽桌面前置条件未满足时，双击开关应置灰并给出说明");

            // Restoring clean desktop unlocks the double-click switch.
            var retry = Require<Button>(window, "CleanDesktopRetryButton");
            retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            PumpUntil(() => checkBox.IsEnabled && status.Text.Length == 0,
                "恢复桌面图标状态后，双击开关应解除置灰并清空提示");

            // Registration failure reverts the toggle and shows status text.
            failNextEnable = true;
            checkBox.IsChecked = true;
            Pump();
            Assert(checkBox.IsChecked == false && status.Text.Contains("无法启用", StringComparison.Ordinal),
                "开启失败时应回退开关并显示原因");

            // Successful toggle persists on and off.
            checkBox.IsChecked = true;
            Pump();
            Assert(doubleClickEnabled && checkBox.IsChecked == true && status.Text.Length == 0,
                "正常开启后开关状态应保持开启");
            checkBox.IsChecked = false;
            Pump();
            Assert(!doubleClickEnabled && checkBox.IsChecked == false,
                "关闭后开关状态应回到关闭");
            Assert(requests.SequenceEqual([true, true, false]), "切换请求序列不符");

            // Search synonyms discover DoubleClickDesktopRow.
            var searchBox = Require<TextBox>(window, "SettingsSearchBox");
            var results = Require<ListBox>(window, "SettingsSearchResults");
            foreach (var keyword in new[] { "双击", "桌面空白", "隐藏图标" })
            {
                searchBox.Text = keyword;
                Pump();
                var hit = results.Items.OfType<SettingsSearchEntry>()
                    .Any(entry => ReferenceEquals(entry.Target, row));
                Assert(hit, $"设置搜索关键词“{keyword}”应命中双击桌面空白处设置行");
            }
        }
        finally
        {
            window.Close();
        }

        // Raw Input background thread watcher registers cleanly and tears down idempotently.
        using (var watcher = new DesktopDoubleClickWatcher(Dispatcher.CurrentDispatcher))
        {
            var registered = watcher.Start();
            Assert(registered && watcher.IsRegistered, "Raw Input 监听线程应成功注册鼠标设备");
            watcher.Dispose();
            Assert(!watcher.IsRegistered, "注销释放后不应仍处于已注册状态");
            watcher.Dispose();
        }
    }

    private static void TestAppearancePanelSizeAppliesOnItsOwn()
    {
        var note = new NoteWidgetWindow(new NoteWidgetState
        {
            Placement = new WindowPlacement { Left = 300, Top = 300, Width = 306, Height = 266 }
        });
        ShowAndPump(note);
        var panel = new WidgetAppearancePanel();
        var host = new Window { Content = panel, Width = 420, Height = 700, ShowActivated = false };
        try
        {
            panel.Attach(note);
            ShowAndPump(host);
            Assert(!FindVisualChildren<Button>(panel).Any(button => Equals(button.Content, "应用尺寸")),
                "尺寸不应再需要单独的应用按钮");

            var width = Require<TextBox>(panel, "WidthEditor");
            width.Text = "420";
            width.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Pump();
            Assert(Math.Abs(note.Width - 420) < 0.5, $"离开宽度输入框后应立即应用，实际 {note.Width}");

            width.Text = "380";
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (Math.Abs(note.Width - 380) >= 0.5 && DateTime.UtcNow < deadline)
            {
                Pump();
                Thread.Sleep(50);
            }
            Assert(Math.Abs(note.Width - 380) < 0.5, $"输入停顿后应自动应用，实际 {note.Width}");
        }
        finally
        {
            host.Close();
            note.CanClose = true;
            note.Close();
            Pump();
        }
    }

    private static void TestStyleSettingsAndRestoreNotice()
    {
        var style = new DesktopStyleState();
        var applied = 0;
        var retried = 0;
        var notice = "上次隐藏的桌面图标未能自动恢复。";
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            maintenance: new SettingsMaintenance
            {
                Style = style,
                ApplyStyle = () => applied++,
                CleanDesktopNotice = () => notice,
                RestoreCleanDesktopIcons = () =>
                {
                    retried++;
                    notice = string.Empty;
                    return Task.FromResult("桌面图标已恢复");
                }
            });
        ShowAndPump(window);
        try
        {
            var shadow = Require<ComboBox>(window, "CardShadowSelector");
            Assert(shadow.SelectedItem is ComboBoxItem { Tag: "None" } && applied == 0, "应显示当前阴影且加载时不写回");
            shadow.SelectedIndex = 2;
            Require<ComboBox>(window, "CardSpacingSelector").SelectedIndex = 0;
            Pump();
            Assert(style.CardShadow == CardShadow.Strong && style.CardSpacing == 8 && applied == 2,
                "更改整体风格应写回并立即应用");

            var retry = Require<Button>(window, "CleanDesktopRetryButton");
            Assert(retry.Visibility == Visibility.Visible
                && Require<TextBlock>(window, "CleanDesktopStatusText").Text == "上次隐藏的桌面图标未能自动恢复。",
                "恢复失败应常驻显示并提供重新恢复");
            retry.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(retried == 1 && retry.Visibility == Visibility.Collapsed
                && Require<TextBlock>(window, "CleanDesktopStatusText").Text == "桌面图标已恢复",
                "重新恢复成功后应隐藏按钮并显示结果");
        }
        finally
        {
            window.Close();
        }

        var card = new TodoWidgetWindow(new TodoWidgetState());
        ShowAndPump(card);
        try
        {
            card.ApplyStyle(new DesktopStyleState { CardShadow = CardShadow.Soft });
            Assert(((UIElement)card.Content).Effect is System.Windows.Media.Effects.DropShadowEffect, "柔和阴影应加到卡片内容");
            card.ApplyStyle(new DesktopStyleState());
            Assert(((UIElement)card.Content).Effect is null, "无阴影时不应有效果");

            card.ApplySelection(false);
            card.Activate();
            Require<TextBox>(card, "TitleEditor").Focus();
            Pump();
            var settingsButton = FindVisualChildren<Button>(card)
                .First(button => System.Windows.Automation.AutomationProperties.GetName(button) == "设置"
                    || Equals(button.ToolTip, "设置"));
            Assert(card.IsWidgetSelected && settingsButton.Visibility == Visibility.Visible,
                "键盘焦点进入卡片后应显示设置入口");
        }
        finally
        {
            card.CanClose = true;
            card.Close();
        }
    }

    private static void TestThemeImportDialogShowsNameAndPreview()
    {
        var package = new ThemePackage();
        package.Manifest.Name = "预览测试主题";
        var preview = ThemePreviewRenderer.Render(package);

        var dialog = new ThemeImportDialog(package, preview);
        try
        {
            ShowAndPump(dialog);

            var nameText = Require<TextBlock>(dialog, "ThemeNameText");
            Assert(
                nameText.Text.Contains("预览测试主题", StringComparison.Ordinal),
                "导入对话框应显示主题名称");

            var previewImage = Require<Image>(dialog, "PreviewImage");
            Assert(previewImage.Visibility == Visibility.Visible, "导入对话框应显示预览图");
            Assert(previewImage.Source is not null, "导入对话框预览图应有图像源");

            var noPreviewText = Require<TextBlock>(dialog, "NoPreviewText");
            Assert(noPreviewText.Visibility == Visibility.Collapsed, "有预览图时不应显示占位文字");
        }
        finally
        {
            dialog.Close();
            Pump();
        }
    }

    private static void TestDesktopModeSelection()
    {
        var dock = new DockState();
        var taskbar = new TaskbarState();
        var dockApplied = 0;
        var taskbarApplied = 0;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            dockState: dock,
            applyDock: () => dockApplied++,
            taskbarState: taskbar,
            applyTaskbar: () => taskbarApplied++,
            taskbarStatus: () => (taskbar.Mode, string.Empty));
        ShowAndPump(window);
        try
        {
            Assert(
                Require<RadioButton>(window, "WindowsNativeModeRadio").IsChecked == true,
                "默认状态应显示为 Windows 原生模式");

            Require<RadioButton>(window, "AppleStyleModeRadio").IsChecked = true;
            Pump();
            Assert(
                dock.IsEnabled && taskbar.Mode == TaskbarMode.SmartHide,
                "苹果式应开启 Dock 并让任务栏自动隐藏");
            Assert(dockApplied == 1 && taskbarApplied == 1, "切换模式应分别应用 Dock 与任务栏各一次");
            Assert(
                Require<CheckBox>(window, "DockEnabledCheckBox").IsChecked == true &&
                Require<RadioButton>(window, "TaskbarSmartHideRadio").IsChecked == true,
                "Dock 页与任务栏页应同步显示新设置");
            Assert(Require<FrameworkElement>(window, "DockOptionsPanel").IsEnabled, "Dock 开启后其余 Dock 设置应可用");

            Require<RadioButton>(window, "TaskbarTransparentRadio").IsChecked = true;
            Pump();
            Assert(
                Require<RadioButton>(window, "IceBlueHybridModeRadio").IsChecked == true,
                "单独改任务栏为透明后应识别为冰蓝混合");

            Require<CheckBox>(window, "DockEnabledCheckBox").IsChecked = false;
            Pump();
            Assert(
                Require<RadioButton>(window, "WindowsNativeModeRadio").IsChecked == true &&
                Require<RadioButton>(window, "IceBlueHybridModeRadio").IsChecked != true &&
                Require<RadioButton>(window, "AppleStyleModeRadio").IsChecked != true &&
                Require<TextBlock>(window, "DesktopModeStatusText").Text.Contains("自定义", StringComparison.Ordinal),
                "在基础方案上自定义时应保留最接近的基础方案卡高亮并显示自定义说明");
            Assert(!Require<FrameworkElement>(window, "DockOptionsPanel").IsEnabled, "Dock 关闭后其余 Dock 设置应变灰");

            window.ShowSettingsPage("About");
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible, "旧的“关于”入口应打开通用页");
            window.ShowSettingsPage("Layout");
            Pump();
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible, "旧的“布局”入口应打开外观页");
            foreach (var swatch in Require<WrapPanel>(window, "GlassPaletteSwatches").Children.OfType<Button>())
            {
                Assert(Near(swatch.ActualWidth, swatch.ActualHeight), $"配色色块应为正圆，实际 {swatch.ActualWidth}×{swatch.ActualHeight}");
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestLauncherEnabledCoordinator()
    {
        var temp = Directory.CreateTempSubdirectory("BingLan-launcher-gate-");
        var store = new LocalStateStore(temp.FullName);
        store.Save(new AppState { LauncherEnabled = false });
        var coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp.FullName);
        const System.Reflection.BindingFlags Private =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            var ownerType = typeof(WidgetCoordinator);
            var appState = (AppState)ownerType.GetField("_state", Private)!.GetValue(coordinator)!;
            var tray = (TrayIconHost)ownerType.GetField("_trayIcon", Private)!.GetValue(coordinator)!;
            var trayEntry = tray.Items.Single(item => item.Text == "打开冰蓝总览卡");
            Assert(!trayEntry.Visible, "禁用状态启动时托盘入口应隐藏");
            coordinator.ToggleLauncherPanel();
            Pump();
            Assert(ownerType.GetField("_launcherPanel", Private)!.GetValue(coordinator) is null
                && ownerType.GetField("_launcherApps", Private)!.GetValue(coordinator) is null
                && ownerType.GetMethod("QueueLauncherCatalogWarmup", Private) is null,
                "禁用状态应阻止打开面板，且启动阶段不再存在目录预热任务");

            var cached = Task.FromResult(Array.Empty<(DockPinnedApp Pin, string? Folder, string? Shortcut)>());
            ownerType.GetField("_launcherApps", Private)!.SetValue(coordinator, cached);
            ownerType.GetField("_launcherAppsAt", Private)!.SetValue(coordinator, DateTimeOffset.Now);
            var setEnabled = ownerType.GetMethod("SetLauncherEnabled", Private)!;
            setEnabled.Invoke(coordinator, [true]);
            Pump();
            Assert(appState.LauncherEnabled && trayEntry.Visible && appState.Dock.ShowLauncherButton
                && ReferenceEquals(ownerType.GetField("_launcherApps", Private)!.GetValue(coordinator), cached),
                "重新启用应恢复托盘与原 Dock 偏好，并复用目录任务");

            var monitor = MonitorCatalog.GetAll().First();
            var panel = new LauncherPanelWindow(
                () => Task.FromResult(new LauncherPanelSnapshot([], [], false)), (_, _, _) => { },
                () => [], (_, _) => Task.FromResult(string.Empty), nint.Zero, monitor);
            var closed = false;
            panel.Closed += (_, _) => closed = true;
            ownerType.GetField("_launcherPanel", Private)!.SetValue(coordinator, panel);
            setEnabled.Invoke(coordinator, [false]);
            Pump();
            Assert(closed && !trayEntry.Visible && appState.Dock.ShowLauncherButton,
                "禁用应关闭已有面板、隐藏托盘且保留 Dock 偏好");

            var dock = new IceBlueDockWindow(appState.Dock) { LauncherEnabled = false };
            dock.LauncherRequested += () => { };
            try
            {
                var applyItems = typeof(IceBlueDockWindow).GetMethod("ApplyItems", Private)!;
                var itemPanel = Require<Panel>(dock, "ItemPanel");
                bool ShowsLauncher()
                {
                    applyItems.Invoke(dock, [Array.Empty<DockItem>()]);
                    return itemPanel.Children.OfType<Button>().Any(button =>
                        System.Windows.Automation.AutomationProperties.GetName(button) == "打开冰蓝总览卡");
                }
                Assert(!ShowsLauncher(),
                    "总开关关闭时 Dock 入口应隐藏");
                dock.LauncherEnabled = true;
                Assert(ShowsLauncher(),
                    "重新启用时 Dock 入口应恢复");
                appState.Dock.ShowLauncherButton = false;
                Assert(!ShowsLauncher(),
                    "重新启用后仍应尊重独立的 Dock 入口偏好");
            }
            finally
            {
                dock.Close();
            }
        }
        finally
        {
            coordinator.Dispose();
            Pump();
            temp.Delete(recursive: true);
        }
    }

    private static void TestLauncherEnabledSettings()
    {
        var dock = new DockState { IsEnabled = false, ShowLauncherButton = false };
        var enabled = false;
        var changes = 0;
        var window = new SettingsWindow(
            new CityLookupService(), new InformationWidgetState(), DesktopExperienceRules.CreateDefault(),
            (_, _) => { }, _ => { }, _ => { }, dockState: dock,
            maintenance: new SettingsMaintenance
            {
                IsLauncherEnabled = () => enabled,
                SetLauncherEnabled = value => { enabled = value; changes++; },
                IsLauncherUseEverything = () => false,
                SetLauncherUseEverything = _ => { }
            });
        ShowAndPump(window);
        try
        {
            Assert(changes == 0 && !enabled, "设置装载不应写入总开关");
            var result = window.SearchSettings("启用冰蓝总览").Single(entry => entry.Name == "启用冰蓝总览");
            window.OpenSearchResult(result);
            Pump();
            var toggle = Require<CheckBox>(window, "LauncherEnabledCheckBox");
            Assert(toggle.IsVisible && toggle.IsEnabled && toggle.IsChecked == false
                && Require<FrameworkElement>(window, "LauncherPage").IsVisible
                && !Require<CheckBox>(window, "LauncherEverythingCheckBox").IsEnabled,
                "Dock 关闭时仍应可在冰蓝总览卡页找到独立总开关，关闭时禁用扩展索引选项");
            toggle.IsChecked = true;
            Pump();
            Assert(enabled && changes == 1 && !dock.IsEnabled && !dock.ShowLauncherButton
                && Require<CheckBox>(window, "LauncherEverythingCheckBox").IsEnabled,
                "开启启动面板不应改写 Dock 开关或入口偏好，并应启用扩展索引选项");
            toggle.IsChecked = false;
            Pump();
            Assert(!enabled && changes == 2 && !dock.ShowLauncherButton
                && !Require<CheckBox>(window, "DockLauncherButtonCheckBox").IsEnabled
                && !Require<CheckBox>(window, "LauncherEverythingCheckBox").IsEnabled,
                "关闭启动面板应立即写入并禁用独立入口与扩展索引设置");
        }
        finally
        {
            window.Close();
        }
    }

    private static void TestDockPlacementSettings()
    {
        var dock = new DockState { IsEnabled = true };
        var dockApplied = 0;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            dockState: dock,
            applyDock: () => dockApplied++,
            taskbarState: new TaskbarState(),
            applyTaskbar: () => { },
            taskbarStatus: () => (TaskbarMode.SystemDefault, string.Empty));
        ShowAndPump(window);
        try
        {
            window.ShowSettingsPage("Dock");
            Pump();
            Assert(
                Near(Require<Slider>(window, "DockBottomGapSlider").Value, DockState.DefaultBottomGapDip),
                "距底高度默认应为原固定间距");
            Assert(
                Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked != true,
                "最大化让出底部空间默认应关闭");

            Require<Slider>(window, "DockBottomGapSlider").Value = 44;
            Pump();
            Assert(Near(dock.BottomGapDip, 44d), "调整滑块应写入 Dock 状态");
            Assert(
                Require<TextBlock>(window, "DockBottomGapText").Text.Contains("44", StringComparison.Ordinal),
                "距底高度文本应回显新值");
            Assert(dockApplied == 1, "调整距底高度应触发一次应用");

            Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked = true;
            Pump();
            Assert(dock.ReleaseWhenMaximized, "勾选后应开启最大化让出");
            Assert(dockApplied == 2, "切换最大化让出应再触发一次应用");
            var startEntry = Require<CheckBox>(window, "DockStartMenuButtonCheckBox");
            Assert(startEntry.IsChecked == true, "开始菜单入口默认应开启");
            startEntry.IsChecked = false;
            Pump();
            Assert(!dock.ShowStartMenuButton && dockApplied == 3, "关闭开始菜单入口应保存并立即应用");
            startEntry.IsChecked = true;
            Pump();
            Assert(dock.ShowStartMenuButton && dockApplied == 4, "重新开启入口应立即应用");
            var revealMode = Require<ComboBox>(window, "DockRevealModeComboBox");
            Assert(
                (revealMode.SelectedItem as ComboBoxItem)?.Tag as string == nameof(DockRevealMode.EdgeAndHandle),
                "唤出方式默认应为屏幕底边和把手");
            revealMode.SelectedItem = revealMode.Items.OfType<ComboBoxItem>()
                .Single(item => (string)item.Tag == nameof(DockRevealMode.EdgeOnly));
            Pump();
            Assert(dock.RevealMode == DockRevealMode.EdgeOnly && dockApplied == 5, "切换唤出方式应保存并立即应用");

            var taskView = Require<CheckBox>(window, "DockTaskViewButtonCheckBox");
            Assert(taskView.IsChecked == false, "任务视图按钮应默认关闭");
            taskView.IsChecked = true;
            Pump();
            Assert(dock.ShowTaskViewButton && dockApplied == 6 && dock.ShowDesktopButton,
                "开启任务视图应立即应用，显示桌面按钮保持开启");
            taskView.IsChecked = false;
            Pump();
            Assert(!dock.ShowTaskViewButton && dockApplied == 7, "关闭任务视图按钮应立即应用");

            var separateRunningPins = Require<CheckBox>(window, "DockShowRunningPinsSeparatelyCheckBox");
            Assert(separateRunningPins.IsChecked == false, "固定应用单独显示在运行区应默认关闭");
            separateRunningPins.IsChecked = true;
            Pump();
            Assert(dock.ShowRunningPinsSeparately && dockApplied == 8, "开启运行区分组应保存并立即应用");
            separateRunningPins.IsChecked = false;
            Pump();
            Assert(!dock.ShowRunningPinsSeparately && dockApplied == 9, "关闭运行区分组应保存并立即应用");

            // The maximize options live on the advanced tab; its controls only pick up their
            // enabled state once the tab is shown, as it is for the user.
            Require<RadioButton>(window, "DockAdvancedTabRadio").IsChecked = true;
            Pump();
            var padding = Require<Slider>(window, "DockInnerPaddingSlider");
            Assert(Near(padding.Value, 5) && Near(padding.Minimum, 0) && Near(padding.Maximum, DockState.MaximumInnerPaddingDip),
                "Dock 内边距默认 5 DIP，范围与设置一致");
            var beforePadding = dockApplied;
            var iconSize = dock.IconSize;
            padding.Value = 0;
            Pump();
            Assert(Near(dock.InnerPaddingDip, 0) && dockApplied == beforePadding + 1
                && Near(dock.IconSize, iconSize) && Near(dock.BottomGapDip, 44)
                && Require<TextBlock>(window, "DockInnerPaddingText").Text == "0 DIP",
                "内边距应即时应用，保留图标大小和屏幕边距");
            var flush = Require<CheckBox>(window, "DockFlushWithMaximizedWindowsCheckBox");
            Assert(flush.IsChecked == false, "默认保留最大化窗口与 Dock 的间距");
            var beforeFlush = dockApplied;
            flush.IsChecked = true;
            Pump();
            Assert(dock.FlushWithMaximizedWindows && dockApplied == beforeFlush + 1
                && Near(dock.BottomGapDip, 44) && Near(dock.InnerPaddingDip, 0),
                "贴合窗口应立即应用，保留底部留白和内边距");
            Require<RadioButton>(window, "DockSmartHideRadio").IsChecked = true;
            Pump();
            Assert(!Require<FrameworkElement>(window, "DockMaximizeReleaseRow").IsEnabled,
                "选智能隐藏时最大化让出开关应禁用");
            Require<RadioButton>(window, "DockReserveRadio").IsChecked = true;
            Pump();
            Assert(Require<FrameworkElement>(window, "DockMaximizeReleaseRow").IsEnabled
                    && !dock.ReleaseWhenMaximized
                    && Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked != true,
                "从智能隐藏切回始终显示时应恢复启用并清除残留的最大化让出开关");
            Assert(dock.FlushWithMaximizedWindows && flush.IsChecked == true, "切换显示方式后保留贴合偏好");
            flush.IsChecked = false;
            Pump();
            Assert(!dock.FlushWithMaximizedWindows && Near(dock.BottomGapDip, 44), "关闭贴合后恢复原有留白分配");

            var backgroundMaximize = Require<CheckBox>(window, "DockBackgroundMaximizeCheckBox");
            Assert(!backgroundMaximize.IsEnabled && backgroundMaximize.IsChecked == true,
                "后台最大化选项默认开启，先开启最大化让出才可调整");
            Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked = true;
            Pump();
            Assert(backgroundMaximize.IsEnabled, "最大化让出开启后可以选择是否包含后台窗口");
            var beforeBackgroundChange = dockApplied;
            backgroundMaximize.IsChecked = false;
            Pump();
            Assert(!dock.ReleaseForBackgroundMaximizedWindow && dockApplied == beforeBackgroundChange + 1,
                "关闭后台最大化选项应保存并立即应用");

            var quickSettings = Require<CheckBox>(window, "DockQuickSettingsButtonCheckBox");
            var recent = Require<CheckBox>(window, "DockRecentWindowsButtonCheckBox");
            Assert(recent.IsChecked == false, "最近窗口按钮应默认关闭");
            var beforeRecent = dockApplied;
            recent.IsChecked = true;
            Pump();
            Assert(dock.ShowRecentWindowsButton && !dock.ShowTaskViewButton && dockApplied == beforeRecent + 1,
                "最近窗口按钮应单独开启并立即应用");
            recent.IsChecked = false;
            Pump();
            Assert(!dock.ShowRecentWindowsButton && dockApplied == beforeRecent + 2, "最近窗口按钮应立即关闭");
            Assert(quickSettings.IsChecked == false, "快速设置按钮应默认关闭");
            var beforeQuickSettingsChange = dockApplied;
            quickSettings.IsChecked = true;
            Pump();
            Assert(dock.ShowQuickSettingsButton && dockApplied == beforeQuickSettingsChange + 1,
                "快速设置按钮应保存并立即显示");
            quickSettings.IsChecked = false;
            Pump();
            Assert(!dock.ShowQuickSettingsButton && dockApplied == beforeQuickSettingsChange + 2,
                "关闭快速设置按钮应立即应用");
            var controlCenter = Require<CheckBox>(window, "DockControlCenterButtonCheckBox");
            var position = Require<ComboBox>(window, "DockControlCenterPositionComboBox");
            Assert(position.SelectedIndex == 0 && !Require<FrameworkElement>(window, "DockControlCenterPositionRow").IsEnabled,
                "控制中心默认在右端，关闭时位置设置禁用");
            controlCenter.IsChecked = true;
            Pump();
            var beforePositionChange = dockApplied;
            position.SelectedIndex = 1;
            Pump();
            Assert(dock.ControlCenterOnLeft && dockApplied == beforePositionChange + 1,
                "控制中心左侧位置应保存并立即应用");
            var clockDisplay = Require<ComboBox>(window, "DockClockDisplayComboBox");
            dock.ShowDateWidget = dock.ShowTrayClockWidget = true;
            window.RefreshDockSettings();
            Assert(clockDisplay.SelectedItem is ComboBoxItem { Tag: "TimeAndDate" } && clockDisplay.Items.Count == 3,
                "旧配置双开时日期与时间应显示时间和日期，且只有三档");
            var clockSeconds = Require<CheckBox>(window, "DockClockSecondsCheckBox");
            Assert(clockSeconds.IsEnabled && clockSeconds.IsChecked == false, "Dock 时间默认不显示秒");
            clockSeconds.IsChecked = true;
            Pump();
            Assert(dock.ShowClockSeconds, "Dock 显示秒开关应立即写入设置");
            foreach (var mode in Enum.GetValues<DockClockDisplayMode>())
            {
                var beforeClockChange = dockApplied;
                clockDisplay.SelectedItem = clockDisplay.Items.OfType<ComboBoxItem>()
                    .Single(item => Equals(item.Tag, mode.ToString()));
                Pump();
                Assert(DockWidgetRules.ClockDisplayMode(dock) == mode && dockApplied == beforeClockChange + 1
                    && dock.ShowControlCenterButton && dock.ControlCenterOnLeft,
                    "日期与时间每档应单独应用并保留控制中心开关与位置");
                Assert(clockSeconds.IsEnabled == (mode == DockClockDisplayMode.TimeAndDate)
                    && dock.ShowClockSeconds, "仅显示时间时可切换秒数，其他模式保留偏好");
            }
            var edge = Require<ComboBox>(window, "DockEdgeComboBox");
            edge.SelectedItem = edge.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "Left"));
            Pump();
            Assert(Equals(Require<ComboBoxItem>(window, "DockControlCenterLeadingItem").Content, "上端")
                    && dock.ControlCenterOnLeft,
                "切换为竖向 Dock 后保留位置偏好并使用上端下端说明");
        }
        finally
        {
            window.Close();
        }
    }

    private static SettingsWindow CreateLinkedSettings(
        DockState dock,
        TaskbarState taskbar,
        TopBarState? topBar,
        Func<IReadOnlyList<WidgetWindowBase>>? widgets = null) => new(
        new CityLookupService(),
        new InformationWidgetState(),
        DesktopExperienceRules.CreateDefault(),
        (_, _) => { },
        _ => { },
        _ => { },
        widgetProvider: widgets,
        dockState: dock,
        applyDock: () => { },
        taskbarState: taskbar,
        applyTaskbar: () => { },
        taskbarStatus: () => (taskbar.Mode, string.Empty),
        topBarState: topBar,
        applyTopBar: () => { });

    private static void ClickButton(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
    }

    // 旧版页面名（托盘、Dock 右键、顶栏模块、引导页传入）都要落到新页面与对应分区。
    private static void TestSettingsDeepLinks()
    {
        foreach (var (link, page, section) in new (string, string, string?)[]
                 {
                     ("Bars", "Modules", "Dock"),
                     ("Dock", "Modules", "Dock"), ("TopBar", "Modules", "TopBar"), ("Taskbar", "Modules", "Taskbar"),
                     ("Layout", "Appearance", "Layout"), ("Theme", "Appearance", "Layout"),
                     ("Appearance", "Appearance", null), ("Cards", "Appearance", null),
                     ("Overall", "Scheme", null), ("CleanDesktop", "Scheme", "CleanDesktop"),
                     ("About", "General", null), ("Privacy", "General", "Privacy"), ("Backup", "General", "Backup"),
                     ("Diagnostics", "General", "Diagnostics"),
                     ("Components", "Modules", "Components"), ("Launcher", "Modules", "Launcher"),
                     ("UnknownLegacyPage", "Scheme", null)
                 })
        {
            Assert(SettingsWindow.ResolveSettingsLink(link) == (page, section), $"旧入口 {link} 应打开 {page}/{section}");
        }

        var window = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState());
        ShowAndPump(window);
        try
        {
            foreach (var (link, pageName, sectionName) in new[]
                     {
                         ("Bars", "DockPage", "DockSection"),
                         ("Dock", "DockPage", "DockSection"),
                         ("TopBar", "TopBarPage", "TopBarSection"),
                         ("Taskbar", "TaskbarPage", "TaskbarSection")
                     })
            {
                window.ShowSettingsPage("Scheme");
                Pump();
                window.ShowSettingsPage(link);
                Pump();
                Assert(Require<FrameworkElement>(window, pageName).IsVisible && Require<FrameworkElement>(window, sectionName).IsVisible,
                    $"入口 {link} 应打开独立页面 {pageName}");
            }
            window.ShowSettingsPage("Launcher");
            Pump();
            Assert(Require<FrameworkElement>(window, "LauncherPage").IsVisible, "总览卡入口应打开冰蓝总览卡页");
            window.ShowSettingsPage("Layout");
            Pump();
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible
                    && Require<RadioButton>(window, "AppearanceLayoutTabRadio").IsChecked == true,
                "旧“布局”入口应打开外观主题页并切到布局与主题包标签");
            window.ShowSettingsPage("About");
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible, "旧“关于”入口应打开通用设置");
            window.ShowSettingsPage("Backup");
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible
                    && Require<RadioButton>(window, "GeneralBackupTabRadio").IsChecked == true,
                "旧“备份”入口应打开通用设置并切到备份与诊断标签");
            Require<RadioButton>(window, "GeneralCommonTabRadio").IsChecked = true;
            window.ShowSettingsPage("Privacy");
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible
                    && Require<RadioButton>(window, "GeneralBackupTabRadio").IsChecked == true,
                "旧“隐私”入口应打开通用设置并切到备份与诊断标签");
            window.ShowSettingsPage("Components");
            Pump();
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible, "组件入口应打开桌面卡片子页");
            ClickButton(Require<Button>(window, "GoToCleanDesktopButton"));
            Assert(Require<FrameworkElement>(window, "SchemePage").IsVisible, "收纳盒里的“前往桌面方案”应回到桌面方案页");
        }
        finally
        {
            window.Close();
            Pump();
        }
    }

    // 首页“当前状态”按实际状态显示三条栏，偏离方案的那一条标“已自定义”，恢复默认后清除。
    private static void TestSchemeSummaryAndRestore()
    {
        var dock = new DockState();
        var taskbar = new TaskbarState();
        var topBar = new TopBarState();
        var window = CreateLinkedSettings(dock, taskbar, topBar);
        ShowAndPump(window);
        try
        {
            string[] tags = ["SchemeDockCustomTag", "SchemeTopBarCustomTag", "SchemeTaskbarCustomTag"];
            Assert(Require<FrameworkElement>(window, "DesktopModeDriftPanel").Visibility == Visibility.Collapsed
                    && tags.All(tag => Require<FrameworkElement>(window, tag).Visibility == Visibility.Collapsed)
                    && Require<TextBlock>(window, "SchemeDockStateText").Text == "已关闭",
                "Windows 原生方案下摘要应显示 Dock 关闭且没有自定义标记");

            Require<RadioButton>(window, "AppleStyleModeRadio").IsChecked = true;
            Pump();
            Assert(dock.IsEnabled && topBar.IsEnabled && taskbar.Mode == TaskbarMode.SmartHide, "苹果式应同时设好三条栏");
            Assert(Require<TextBlock>(window, "SchemeTopBarStateText").Text.Contains("个模块", StringComparison.Ordinal)
                    && Require<TextBlock>(window, "SchemeTaskbarStateText").Text == "完全隐藏" && taskbar.FullHide,
                "摘要应写出信息条模块数和任务栏实际样式");

            Require<RadioButton>(window, "TaskbarTransparentRadio").IsChecked = true;
            Pump();
            Assert(Require<RadioButton>(window, "AppleStyleModeRadio").IsChecked == true
                    && Require<FrameworkElement>(window, "DesktopModeDriftPanel").Visibility == Visibility.Visible
                    && Require<TextBlock>(window, "DesktopModeStatusText").Text == "在苹果式基础上自定义：任务栏改为透明",
                "偏离方案时首页应保留基础方案卡高亮并说明在哪个方案基础上改了什么");
            Assert(Require<FrameworkElement>(window, "SchemeTaskbarCustomTag").Visibility == Visibility.Visible
                    && Require<FrameworkElement>(window, "SchemeDockCustomTag").Visibility == Visibility.Collapsed
                    && Require<FrameworkElement>(window, "SchemeTopBarCustomTag").Visibility == Visibility.Collapsed,
                "只有任务栏一行应标为已自定义");
            var restore = Require<Button>(window, "RestoreDesktopModeButton");
            Assert(Equals(restore.Content, "恢复苹果式默认") && restore.IsVisible
                    && Require<Button>(window, "DockRestoreModeButton").Visibility == Visibility.Visible
                    && Require<Button>(window, "TopBarRestoreModeButton").Visibility == Visibility.Visible
                    && Require<Button>(window, "TaskbarRestoreModeButton").Visibility == Visibility.Visible,
                "首页与三个栏设置页均应提供恢复方案默认按钮");
            ClickButton(restore);
            Assert(taskbar.Mode == TaskbarMode.SmartHide
                    && Require<RadioButton>(window, "AppleStyleModeRadio").IsChecked == true
                    && Require<FrameworkElement>(window, "DesktopModeDriftPanel").Visibility == Visibility.Collapsed
                    && tags.All(tag => Require<FrameworkElement>(window, tag).Visibility == Visibility.Collapsed),
                "恢复默认后应回到苹果式且清除自定义标记");

            Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked = true;
            Pump();
            Assert(dock.ReleaseWhenMaximized
                    && Require<TextBlock>(window, "SchemeDockStateText").Text == "始终显示（最大化时让出底部空间）"
                    && Require<FrameworkElement>(window, "SchemeDockCustomTag").Visibility == Visibility.Visible
                    && Require<TextBlock>(window, "DesktopModeStatusText").Text.Contains("Dock 开启了最大化让出底部空间", StringComparison.Ordinal),
                "开启最大化让出时首页摘要与偏离提示应明确标出");
            ClickButton(restore);
            Assert(!dock.ReleaseWhenMaximized
                    && Require<CheckBox>(window, "DockMaximizeReleaseCheckBox").IsChecked != true
                    && Require<TextBlock>(window, "SchemeDockStateText").Text == "始终显示，保留底部空间"
                    && Require<FrameworkElement>(window, "SchemeDockCustomTag").Visibility == Visibility.Collapsed,
                "恢复方案默认后应关闭最大化让出并恢复始终显示摘要");

            ClickButton(Require<Button>(window, "SchemeTaskbarRow"));
            Assert(Require<FrameworkElement>(window, "TaskbarPage").IsVisible && Require<FrameworkElement>(window, "TaskbarSection").IsVisible,
                "任务栏状态胶囊应跳到 Windows 任务栏子页");
            Require<RadioButton>(window, "TaskbarHideTabRadio").IsChecked = true;
            Pump();
            var taskbarPopup = Require<FrameworkElement>(window, "TaskbarPopupPanel");
            Assert(taskbar.FullHide && !taskbarPopup.IsVisible, "完全隐藏开启时不显示弹出方式");
            taskbar.FullHide = false;
            Require<RadioButton>(window, "TaskbarTransparentRadio").IsChecked = true;
            Pump();
            Require<RadioButton>(window, "TaskbarSmartHideRadio").IsChecked = true;
            Pump();
            Assert(taskbarPopup.IsVisible,
                "任务栏自动隐藏时应显示两项弹出方式");
            Require<RadioButton>(window, "TaskbarDefaultRadio").IsChecked = true;
            Pump();
            Assert(Require<FrameworkElement>(window, "TaskbarPopupPanel").Visibility == Visibility.Collapsed,
                "任务栏不自动隐藏时不显示弹出方式");

            window.ShowSettingsPage("Scheme");
            Pump();
            ClickButton(Require<Button>(window, "SchemeDockRow"));
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible && Require<FrameworkElement>(window, "DockSection").IsVisible,
                "Dock 状态胶囊应跳到冰蓝 Dock 子页");
        }
        finally
        {
            window.Close();
            Pump();
        }
    }

    // 搜索索引取自各页设置行；跳转会切页、选中组件、展开折叠区并让目标可见。
    private static void TestSettingsModuleNavigation()
    {
        var window = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState());
        var list = Require<ListBox>(window, "DesktopComponentList");
        var source = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListBox));
        var refreshes = 0;
        void Refreshed(object? sender, EventArgs e) => refreshes++;
        source.AddValueChanged(list, Refreshed);
        try
        {
            foreach (var page in new[] { "Modules", "Dock" })
            {
                window.ShowSettingsPage("General");
                refreshes = 0;
                window.ShowSettingsPage(page);
                var target = page == "Modules" ? "ModulesHubPage" : "DockPage";
                Assert(refreshes == 1 && Require<FrameworkElement>(window, target).Visibility == Visibility.Visible,
                    $"跳转到 {page} 应只刷新一次组件列表，实际 {refreshes} 次");
            }
        }
        finally
        {
            source.RemoveValueChanged(list, Refreshed);
            window.Close();
        }
    }

    private static void TestSettingsSearchJump()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState());
        var fileBox = new FileBoxWindow(new FileBoxState());
        ShowAndPump(todo);
        ShowAndPump(fileBox);
        var taskbar = new TaskbarState();
        var window = CreateLinkedSettings(new DockState(), taskbar, new TopBarState(), () => [todo, fileBox]);
        ShowAndPump(window);
        try
        {
            var index = window.SearchIndex;
            Assert(index.Count > 60 && index.Any(entry => entry.Name == "隐藏 Windows 桌面图标") && index.Any(entry => entry.Name == "呼出快捷键"),
                $"索引应覆盖各页设置行，实际 {index.Count} 项");
            Assert(index.All(entry => entry.Display.StartsWith(entry.Path, StringComparison.Ordinal) && entry.Display.EndsWith(entry.Name, StringComparison.Ordinal)),
                "结果文字应为“页面 › 设置名”");
            Assert(window.SearchSettings("未归类").Any(entry => entry.Name == "显示未归类文件")
                && window.SearchSettings("未收纳").Any(entry => entry.Name == "显示未归类文件"),
                "未归类与未收纳关键词应能找到显示开关");
            Assert(window.SearchSettings("开机").Any(entry => entry.Name == "登录 Windows 时自动启动"), "同义词应能找到设置");
            Assert(window.SearchSettings("清爽桌面").Any(entry => entry.Name == "隐藏 Windows 桌面图标"), "旧术语“清爽桌面”应仍能搜到隐藏桌面图标");
            Assert(window.SearchSettings("分组盒").Any(entry => entry.Name == "新文件自动入盒"), "旧术语“分组盒”应仍能搜到文件收纳盒设置");
            Assert(window.SearchSettings("桌面分组盒").Any(entry => entry.Name == "允许删除原文件到回收站"), "旧术语“桌面分组盒”应仍能搜到文件收纳盒设置");
            Assert(window.SearchSettings("速览").Any(entry => entry.Name == "临时浮起文件收纳盒"), "旧术语“速览”应仍能搜到临时浮起文件收纳盒");
            Assert(window.SearchSettings("顶端信息条").Any(entry => entry.Name == "显示顶部信息条"), "旧术语“顶端信息条”应仍能搜到顶部信息条");
            Assert(window.SearchSettings("无底板").Any(entry => entry.Name == "材质"), "旧术语“无底板”应仍能搜到材质设置");
            Assert(window.SearchSettings("吸附间距").Any(entry => entry.Name == "卡片间自动留白"), "旧术语“吸附间距”应仍能搜到卡片间自动留白");
            Assert(window.SearchSettings("实时透视").Any(entry => entry.Name == "背景方式"), "旧术语“实时透视”应仍能搜到总览背景方式");
            Assert(window.SearchSettings("静态壁纸底衬").Any(entry => entry.Name == "背景方式"), "旧术语“静态壁纸底衬”应仍能搜到总览背景方式");
            Assert(window.SearchSettings("启动台").Any(entry => entry.Name == "启用冰蓝总览"), "同义词“启动台”应能搜到冰蓝总览");
            Assert(window.SearchSettings("桌面组件").Any(entry => entry.Path.Contains("桌面卡片", StringComparison.Ordinal)), "旧导航名“桌面组件”应仍能搜到桌面卡片设置");
            Assert(window.SearchSettings("顶栏与底栏").Any(entry => entry.Path.Contains("冰蓝 Dock", StringComparison.Ordinal)), "旧导航名“顶栏与底栏”应仍能搜到冰蓝 Dock 设置");

            Assert(!window.SearchSettings("两角").Any(), "任务栏不自动隐藏时不应搜到隐藏的弹出方式");
            taskbar.Mode = TaskbarMode.SmartHide;
            window.RefreshTaskbarSettings();
            Pump();
            Assert(window.SearchSettings("两角").Any(entry => entry.Name == "鼠标触边唤出"), "显示后应能搜到弹出方式");

            var corner = window.SearchSettings("圆角").First(entry => entry.Scope == "Builtin");
            window.OpenSearchResult(corner);
            Pump();
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible
                    && Require<RadioButton>(window, "ComponentLookTabRadio").IsChecked == true
                    && corner.Target.IsVisible,
                "跳到组件圆角应切到桌面卡片子页并激活外观与尺寸标签");

            window.OpenSearchResult(window.SearchSettings("删除原文件").First());
            Pump();
            Assert(Require<ListBox>(window, "DesktopComponentList").SelectedItem is SettingsWindow.DesktopComponentSettingsEntry { Window: FileBoxWindow }
                    && Require<RadioButton>(window, "WidgetAutoTabRadio").IsChecked == true
                    && Require<CheckBox>(window, "FileBoxDeleteOriginalsCheckBox").IsVisible,
                "收纳盒整理与行为设置应选中收纳盒并激活对应标签");

            var resetEntry = window.SearchSettings("恢复默认位置").First();
            window.OpenSearchResult(resetEntry);
            Pump();
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible
                    && resetEntry.Target.IsVisible,
                "搜索“恢复默认位置”应直接定位到卡片顶部操作栏");

            window.OpenSearchResult(window.SearchSettings("热键").First());
            Pump();
            Assert(Require<FrameworkElement>(window, "LauncherPage").IsVisible
                    && Require<Button>(window, "TopBarSearchHotkeyButton").IsVisible,
                "跳到搜索热键应切到冰蓝总览子页并显示热键录制按钮");

            var topBarSearchHit = window.SearchSettings("信息条位置").First();
            window.OpenSearchResult(topBarSearchHit);
            Pump();
            Assert(Require<FrameworkElement>(window, "TopBarPage").IsVisible
                    && Require<FrameworkElement>(window, "TopBarSection").IsVisible,
                "搜索顶栏位置应切到顶部信息条子页");

            var dockSizeHit = window.SearchSettings("图标大小").First();
            window.OpenSearchResult(dockSizeHit);
            Pump();
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible
                    && Require<Slider>(window, "DockIconSizeSlider").IsVisible,
                "搜索 Dock 图标大小应切到冰蓝 Dock 子页并直接可见");

            window.OpenSearchResult(window.SearchSettings("距底部高度").First());
            Pump();
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible
                    && Require<RadioButton>(window, "DockAdvancedTabRadio").IsChecked == true,
                "搜索 Dock 高级设置应自动切到外观与高级标签");

            window.OpenSearchResult(window.SearchSettings("网格对齐").First());
            Pump();
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible
                    && Require<CheckBox>(window, "GridSnapCheckBox").IsVisible,
                "搜索网格对齐应切到外观主题页并可见");

            var dockLookHit = window.SearchSettings("Dock 外观").First();
            window.OpenSearchResult(dockLookHit);
            Pump();
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible
                    && Require<RadioButton>(window, "DockFollowLookRadio").IsVisible,
                "搜“Dock 外观”应直达 Dock 子页的外观标签");

            var topBarColorHit = window.SearchSettings("顶栏颜色").First();
            window.OpenSearchResult(topBarColorHit);
            Pump();
            Assert(Require<FrameworkElement>(window, "TopBarPage").IsVisible
                    && Require<RadioButton>(window, "TopBarFollowLookRadio").IsVisible,
                "搜“顶栏颜色”应直达顶部信息条子页的外观标签");

            var launcherOpacityHit = window.SearchSettings("总览卡透明").First();
            window.OpenSearchResult(launcherOpacityHit);
            Pump();
            Assert(Require<FrameworkElement>(window, "LauncherPage").IsVisible
                    && Require<RadioButton>(window, "LauncherFollowLookRadio").IsVisible,
                "搜“总览卡透明”应直达冰蓝总览子页的外观分组");

            window.OpenSearchResult(window.SearchSettings("顶栏字色").First());
            Pump();
            Assert(Require<RadioButton>(window, "TopBarAdvancedTabRadio").IsChecked == true
                    && Require<RadioButton>(window, "TopBarAutoInkRadio").IsVisible
                    && Require<RadioButton>(window, "TopBarWhiteInkRadio").IsVisible
                    && Require<RadioButton>(window, "TopBarDarkInkRadio").IsVisible,
                "搜“顶栏字色”应直达外观与高度，并显示自动和两种固定字色");

            window.OpenSearchResult(window.SearchSettings("备份").First());
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible
                    && Require<RadioButton>(window, "GeneralBackupTabRadio").IsChecked == true
                    && Require<ListBox>(window, "BackupList").IsVisible,
                "搜索备份应切到通用设置的备份与诊断标签");

            var searchBox = Require<TextBox>(window, "SettingsSearchBox");
            searchBox.Text = "布局预设";
            Pump();
            var results = Require<ListBox>(window, "SettingsSearchResults");
            Assert(results.Items.Count > 0 && results.SelectedIndex == 0, "输入后应列出结果并预选第一项");
            PressKey(searchBox, Key.Down);
            Pump();
            Assert(results.SelectedIndex == (results.Items.Count > 1 ? 1 : 0), "↓ 应移到下一项");
            PressKey(searchBox, Key.Up);
            Pump();
            Assert(results.SelectedIndex == 0, "↑ 应回到上一项");
            PressKey(searchBox, Key.Enter);
            Pump();
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible
                    && Require<RadioButton>(window, "AppearanceLayoutTabRadio").IsChecked == true,
                "Enter 应打开布局与主题包标签");
        }
        finally
        {
            window.Close();
            Close(todo);
            Close(fileBox);
        }
    }

    private static void TestSettingsHomeQuickActions()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState());
        var fileBox = new FileBoxWindow(new FileBoxState());
        ShowAndPump(todo);
        ShowAndPump(fileBox);
        var window = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState(), () => [todo, fileBox]);
        ShowAndPump(window);
        try
        {
            Assert(window.ExecuteQuickAction(SettingsQuickActions.ChangeAppearanceKey), "换个外观风格应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible
                    && Require<FrameworkElement>(window, "AppearanceGlassRow").IsVisible,
                "换个外观风格应切到外观主题页并露出材质行");

            Assert(window.ExecuteQuickAction(SettingsQuickActions.ToggleBarsKey), "开关 Dock 或顶栏应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible
                    && Require<FrameworkElement>(window, "DockSection").IsVisible
                    && Require<FrameworkElement>(window, "DockEnabledRow").IsVisible,
                "开关 Dock 或顶栏应切到 Dock 子页并露出开关行");

            Assert(window.ExecuteQuickAction(SettingsQuickActions.SetWeatherCityKey), "设置天气城市应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible
                    && Require<ListBox>(window, "DesktopComponentList").SelectedItem is SettingsWindow.DesktopComponentSettingsEntry { Kind: DesktopComponentKind.Weather }
                    && Require<FrameworkElement>(window, "WeatherCityPanel").IsVisible,
                "设置天气城市应切到天气卡片子页并显示城市搜索面板");

            Assert(window.ExecuteQuickAction(SettingsQuickActions.EditHotkeysKey), "修改快捷键应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "GeneralPage").IsVisible
                    && Require<FrameworkElement>(window, "HotkeysSettingsGroup").IsVisible,
                "修改快捷键应切到通用设置快捷键标签");

            Assert(window.ExecuteQuickAction(SettingsQuickActions.HideDesktopIconsKey), "隐藏桌面图标应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "SchemePage").IsVisible
                    && Require<FrameworkElement>(window, "CleanDesktopRow").IsVisible,
                "隐藏桌面图标应回到桌面方案页并定位到隐藏桌面图标行");

            Assert(window.ExecuteQuickAction(SettingsQuickActions.OrganizeDesktopFilesKey), "整理桌面文件应跳转成功");
            Pump();
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible
                    && Require<ListBox>(window, "DesktopComponentList").SelectedItem is SettingsWindow.DesktopComponentSettingsEntry { Window: FileBoxWindow }
                    && Require<FrameworkElement>(window, "FileBoxViewModeRow").IsVisible,
                "整理桌面文件在已有收纳盒时应选中收纳盒并露出显示方式行");

            // 验证桌面模块网格和单层返回面包屑正常工作。
            window.ShowSettingsPage("Modules");
            Pump();
            Assert(Require<FrameworkElement>(window, "ModulesHubPage").IsVisible
                    && Require<FrameworkElement>(window, "ModuleBreadcrumbBar").Visibility == Visibility.Collapsed,
                "进入桌面模块网格时应显示模块卡片网格并隐藏子页面包屑");
            window.ShowSettingsPage("Dock");
            Pump();
            Assert(Require<FrameworkElement>(window, "ModuleBreadcrumbBar").IsVisible,
                "下钻至 Dock 子页后顶部应显示返回面包屑");
            ClickButton(Require<Button>(window, "ModuleBackButton"));
            Assert(Require<FrameworkElement>(window, "ModulesHubPage").IsVisible,
                "点击顶部返回桌面模块按钮应回到模块卡片网格");
        }
        finally
        {
            window.Close();
            Close(todo);
            Close(fileBox);
        }
    }

    private static void TestDesktopComponentsPageUsabilityD1()
    {
        var experience = DesktopExperienceRules.CreateDefault();
        var todo = new TodoWidgetWindow(new TodoWidgetState());
        var otherTodo = new TodoWidgetWindow(new TodoWidgetState { Title = "第二张待办" });
        var note = new NoteWidgetWindow(new NoteWidgetState());
        var boxes = new List<FileBoxWindow>();
        var legacyBox = new FileBoxWindow(new FileBoxState { Title = WidgetTitleRules.LegacyDefaultFileBoxTitle });
        boxes.Add(legacyBox);
        var generatedTitles = new List<string> { legacyBox.State.Title };
        for (var index = 0; index < 9; index++)
        {
            var nextTitle = WidgetTitleRules.NextTitle(EditableWidgetTitleKind.FileBox, generatedTitles);
            generatedTitles.Add(nextTitle);
            boxes.Add(new FileBoxWindow(new FileBoxState { Title = nextTitle }));
        }
        var allWidgets = new List<WidgetWindowBase> { todo, otherTodo, note };
        allWidgets.AddRange(boxes);

        ShowAndPump(todo);
        ShowAndPump(otherTodo);
        ShowAndPump(note);
        foreach (var box in boxes)
        {
            ShowAndPump(box);
        }

        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            experience,
            (_, _) => { },
            _ => { },
            _ => { },
            widgetProvider: () => allWidgets);
        ShowAndPump(window);
        try
        {
            window.ShowSettingsPage("Components");
            Pump();
            var list = Require<ListBox>(window, "DesktopComponentList");

            // 1. 内置信息卡（时间日期）：无名称输入框，顶部操作栏“从桌面移除”，有「更多选项」（时钟细线）。
            var timeEntry = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                .First(entry => entry.Kind == DesktopComponentKind.TimeDate);
            list.SelectedItem = timeEntry;
            Pump();
            Assert(Require<FrameworkElement>(window, "BuiltInComponentHeaderBar").IsVisible
                    && Require<FrameworkElement>(window, "BuiltInComponentTitleRow").Visibility == Visibility.Collapsed
                    && Equals(Require<Button>(window, "DeleteComponentButton").Content, "从桌面移除")
                    && Require<Button>(window, "ResetComponentPlacementButton").IsVisible
                    && Require<FrameworkElement>(window, "ComponentContentTabPanel").IsVisible,
                "时间日期卡应显示顶部操作栏、“从桌面移除”与内容标签，且不提供名称输入框");
            Assert(!SettingsWindow.CanRenameEntry(timeEntry), "内置信息卡不应允许重命名");

            // 2. 待办卡：显示名称输入框与“删除此卡片”，支持设置改名同步到卡片。
            var todoEntry = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                .First(entry => ReferenceEquals(entry.Window, todo));
            list.SelectedItem = todoEntry;
            Pump();
            Assert(Require<FrameworkElement>(window, "BuiltInComponentTitleRow").IsVisible
                    && Equals(Require<Button>(window, "DeleteComponentButton").Content, "删除此卡片"),
                "待办卡应显示名称输入框与“删除此卡片”");
            var todoTitleBox = Require<TextBox>(window, "SelectedComponentTitleEditor");
            void CancelTodoTitleEdit() => todoTitleBox.RaiseEvent(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(todoTitleBox)!, 0, Key.Escape)
            {
                RoutedEvent = UIElement.KeyDownEvent
            });

            var originalTodoTitle = todo.State.Title;
            Assert(window.FocusSelectedTitleEditor(), "选中待办时应可聚焦名称输入框");
            Pump();
            todoTitleBox.SetCurrentValue(TextBox.TextProperty, "本周重点");
            Assert(todo.State.Title == "本周重点", $"输入应立即更新待办状态，实际名称为“{todo.State.Title}”");
            var desktopTitle = Require<TextBox>(todo, "TitleEditor").Text;
            Assert(desktopTitle == "本周重点", $"输入应立即更新桌面标题，实际标题为“{desktopTitle}”");
            var settingsHeading = Require<TextBlock>(window, "SelectedComponentHeadingText").Text;
            Assert(settingsHeading == "本周重点", $"输入应立即更新设置标题，实际标题为“{settingsHeading}”");
            Assert(todoEntry.Name == "本周重点", $"输入应立即更新设置列表项，实际名称为“{todoEntry.Name}”");
            Assert(todoTitleBox.IsKeyboardFocusWithin, $"输入后应保持名称框焦点，实际焦点为 {Keyboard.FocusedElement}");
            Pump();
            CancelTodoTitleEdit();
            Assert(todo.State.Title == originalTodoTitle && todoTitleBox.Text == originalTodoTitle,
                "按 Esc 应恢复本次编辑开始前的名称");
            todoTitleBox.SetCurrentValue(TextBox.TextProperty, "   ");
            Assert(todoTitleBox.Text == "   " && todo.State.Title == originalTodoTitle,
                "编辑时允许清空输入框");
            todo.ApplyWidgetTitle("桌面新名称");
            todoTitleBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert(todo.State.Title == "桌面新名称" && todoTitleBox.Text == "桌面新名称" && todoEntry.Name == "桌面新名称",
                "桌面改名应同步清除过期的空白草稿，离开名称输入框后保留桌面名称");

            todoTitleBox.SetCurrentValue(TextBox.TextProperty, "设置里的草稿");
            todo.ApplyWidgetTitle("桌面最近名称");
            CancelTodoTitleEdit();
            Assert(todo.State.Title == "桌面最近名称" && todoTitleBox.Text == "桌面最近名称",
                "桌面改名后按 Esc 应保留已经同步的新名称");

            todoTitleBox.SetCurrentValue(TextBox.TextProperty, "   ");
            list.SelectedItem = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                .Single(entry => ReferenceEquals(entry.Window, otherTodo));
            Pump();
            Assert(todo.State.Title == WidgetTitleRules.TodoEmptyTitleFallback
                    && otherTodo.State.Title == "第二张待办" && todoTitleBox.Text == "第二张待办",
                "留空切卡时只有前一张卡采用默认名称");

            todoTitleBox.SetCurrentValue(TextBox.TextProperty, "第二张草稿");
            CancelTodoTitleEdit();
            Assert(otherTodo.State.Title == "第二张待办" && todoTitleBox.Text == "第二张待办",
                "切换后按 Esc 应恢复当前待办卡的编辑前名称");
            todoTitleBox.SetCurrentValue(TextBox.TextProperty, string.Empty);
            todoTitleBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Assert(otherTodo.State.Title == $"{WidgetTitleRules.TodoEmptyTitleFallback} 2"
                    && todoTitleBox.Text == otherTodo.State.Title,
                "失焦提交空白名称应按现有规则去重，并把结果写回输入框");

            // 3. 普通便签：有名称框、显示开关、隐藏空的「更多选项」。
            var noteEntry = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                .First(entry => ReferenceEquals(entry.Window, note));
            list.SelectedItem = noteEntry;
            Pump();
            Assert(Require<FrameworkElement>(window, "SelectedWidgetHeaderBar").IsVisible
                    && Require<FrameworkElement>(window, "WidgetTabBar").Visibility == Visibility.Collapsed
                    && Require<CheckBox>(window, "SelectedWidgetVisibleCheckBox").IsChecked == true,
                "便签应显示顶部固定操作栏且不显示只属于收纳盒的标签");
            var noteVisibleToggle = Require<CheckBox>(window, "SelectedWidgetVisibleCheckBox");
            noteVisibleToggle.IsChecked = false;
            noteVisibleToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(note.State.IsHidden && !note.IsVisible, "关闭便签显示开关应隐藏卡片");
            noteVisibleToggle.IsChecked = true;
            noteVisibleToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump();
            Assert(!note.State.IsHidden && note.IsVisible, "重新打开便签显示开关应恢复显示");

            // 4. 文件收纳盒：旧“桌面分组”保留，新盒默认“文件收纳盒”递增；双向改名与空白回落；有「更多选项」。
            Assert(boxes[0].State.Title == "桌面分组"
                    && boxes[1].State.Title == "文件收纳盒"
                    && boxes[2].State.Title == "文件收纳盒 2",
                "旧数据“桌面分组”应保留，新文件收纳盒应按“文件收纳盒”“文件收纳盒 2”递增");
            var boxEntry = list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                .First(entry => ReferenceEquals(entry.Window, boxes[1]));
            list.SelectedItem = boxEntry;
            Pump();
            Assert(Require<FrameworkElement>(window, "WidgetTabBar").Visibility == Visibility.Visible
                    && Require<FrameworkElement>(window, "WidgetAutoTabRadio").Visibility == Visibility.Visible
                    && Require<Button>(window, "ResetWidgetPlacementButton").IsVisible
                    && Require<Button>(window, "DeleteWidgetButton").IsVisible,
                "文件收纳盒应在顶部露出恢复默认位置/删除并提供“整理与行为”标签");

            var widgetTitleBox = Require<TextBox>(window, "SelectedWidgetTitleEditor");
            widgetTitleBox.Text = "设计素材";
            widgetTitleBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Pump();
            Assert(boxes[1].State.Title == "设计素材"
                    && Require<TextBox>(boxes[1], "TitleEditor").Text == "设计素材"
                    && list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                        .Any(entry => ReferenceEquals(entry.Window, boxes[1]) && entry.Name == "设计素材"),
                "设置里修改文件收纳盒名称应立即同步到桌面卡片与左侧列表");

            // 反向同步：桌面卡片就地改名立即同步到设置列表与详情。
            boxes[1].BeginTitleEdit();
            Require<TextBox>(boxes[1], "TitleEditor").Text = "归档资料";
            boxes[1].EndTitleEdit(commit: true);
            Pump();
            Assert(boxes[1].State.Title == "归档资料"
                    && Require<TextBlock>(window, "SelectedWidgetHeadingText").Text == "归档资料"
                    && widgetTitleBox.Text == "归档资料"
                    && list.Items.OfType<SettingsWindow.DesktopComponentSettingsEntry>()
                        .Any(entry => ReferenceEquals(entry.Window, boxes[1]) && entry.Name == "归档资料"),
                "桌面卡片上就地改名应立即同步到设置列表与详情");

            // 空白回落到“文件收纳盒”。
            widgetTitleBox.Text = "   ";
            widgetTitleBox.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Pump();
            Assert(boxes[1].State.Title == WidgetTitleRules.DefaultFileBoxTitle
                    && widgetTitleBox.Text == WidgetTitleRules.DefaultFileBoxTitle,
                "文件收纳盒空白名称应回落到“文件收纳盒”");

            // 5. 右键「重命名」聚焦名称框。
            Assert(window.FocusSelectedTitleEditor() && widgetTitleBox.IsKeyboardFocusWithin,
                "重命名操作应将焦点移入名称输入框");
        }
        finally
        {
            window.Close();
            Close(todo);
            Close(otherTodo);
            Close(note);
            foreach (var box in boxes)
            {
                Close(box);
            }
        }
    }

    private static void TestFileBoxSectionLayoutSettingsToggle()
    {
        var groupId = Guid.NewGuid();
        var first = new FileBoxState { Title = "甲", GroupId = groupId, IsActiveTab = true, GroupLayout = FileBoxGroupLayout.Sections };
        var second = new FileBoxState { Title = "乙", GroupId = groupId, TabOrder = 1, GroupLayout = FileBoxGroupLayout.Sections };
        var box = new FileBoxWindow([first, second]);
        ShowAndPump(box);
        var settings = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState(), () => [box]);
        ShowAndPump(settings);
        try
        {
            settings.ShowWidgetSettings(box);
            Pump();
            var toggle = Require<CheckBox>(settings, "FileBoxSectionLayoutCheckBox");
            var hoverRow = Require<FrameworkElement>(settings, "FileBoxHoverSwitchTabsRow");
            Assert(Require<FrameworkElement>(settings, "FileBoxSectionLayoutRow").Visibility == Visibility.Visible
                && toggle.IsChecked == true && hoverRow.Visibility == Visibility.Collapsed,
                "分区显示的分组应在设置里显示已打开的分区开关，并隐藏悬停标签自动切换");

            toggle.IsChecked = false;
            Pump();
            Assert(first.GroupLayout == FileBoxGroupLayout.Tabs && second.GroupLayout == FileBoxGroupLayout.Tabs
                && hoverRow.Visibility == Visibility.Visible
                && Require<FrameworkElement>(box, "TabStripHost").Visibility == Visibility.Visible,
                "关闭分区显示后整组改为标签页，并重新显示悬停标签自动切换");

            toggle.IsChecked = true;
            Pump();
            Assert(first.GroupLayout == FileBoxGroupLayout.Sections && hoverRow.Visibility == Visibility.Collapsed,
                "重新打开后整组恢复分区显示");
        }
        finally
        {
            settings.Close();
            Close(box);
        }
    }

    private static void TestFileBoxTabSwitchCommitsSettingsTitle()
    {
        var groupId = Guid.NewGuid();
        var originalTab = new FileBoxState { Title = "原标签", GroupId = groupId, IsActiveTab = true, HoverSwitchTabs = true };
        var nextTab = new FileBoxState { Title = "另一标签", GroupId = groupId, TabOrder = 1 };
        var box = new FileBoxWindow([originalTab, nextTab]);
        ShowAndPump(box);
        var settings = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState(), () => [box]);
        ShowAndPump(settings);
        try
        {
            settings.ShowWidgetSettings(box);
            Pump();
            var title = Require<TextBox>(settings, "SelectedWidgetTitleEditor");
            var tabs = Require<ItemsControl>(box, "TabStripList");
            var nextTabButton = FindVisualChildren<Button>(tabs).Single(button =>
                System.Windows.Automation.AutomationProperties.GetName(button) == nextTab.Title);
            Assert(settings.FocusSelectedTitleEditor(), "新名称应在设置名称框保持编辑状态");
            title.Text = "原标签的新名称";
            Assert(originalTab.Title == "原标签" && title.IsKeyboardFocusWithin,
                "悬停切换前应仍处于设置名称的编辑状态");

            nextTabButton.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.MouseEnterEvent
            });
            PumpUntil(() => ReferenceEquals(box.State, nextTab), "收纳盒悬停计时器应切换到另一标签");

            Assert(originalTab.Title == "原标签的新名称", $"原标签应保留编辑名称，实际为“{originalTab.Title}”");
            Assert(nextTab.Title == "另一标签" && title.Text == nextTab.Title,
                $"新标签应保留原名并显示在设置里，实际为“{nextTab.Title}”和“{title.Text}”");
        }
        finally
        {
            settings.Close();
            Close(box);
        }
    }

    private static void TestDockHoverMagnificationRuntimeToggle()
    {
        var previousMotion = IceBlueDockWindow.Motion;
        IceBlueDockWindow.Motion = MotionLevel.Standard;
        var state = new DockState
        {
            IsEnabled = true,
            HoverMagnification = false,
            HoverMagnificationScale = 1.5d
        };
        var dock = new IceBlueDockWindow(state);
        try
        {
            const System.Reflection.BindingFlags privateInstance =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            const System.Reflection.BindingFlags privateStatic =
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var addHoverZoom = typeof(IceBlueDockWindow).GetMethod("AddHoverZoom", privateInstance)!;
            var zoomMethod = typeof(IceBlueDockWindow).GetMethod("Zoom", privateStatic)!;
            var stopMag = typeof(IceBlueDockWindow).GetMethod("StopMagnification", privateInstance)!;
            var magSlotsField = typeof(IceBlueDockWindow).GetField("_magSlots", privateInstance)!;
            var buildCommand = typeof(IceBlueDockWindow).GetMethod("BuildDockCommandButton", privateInstance)!;

            var commandIcon = new Border { Width = 48, Height = 48 };
            var command = (Button)buildCommand.Invoke(dock, [commandIcon, "控制中心", "控制中心"])!;
            command.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.MouseEnterEvent
            });
            Assert(commandIcon.RenderTransform == Transform.Identity
                    && ((System.Collections.ICollection)magSlotsField.GetValue(dock)!).Count == 0,
                "功能按钮悬停应保持静止，且不加入应用图标的放大范围");

            var button = new Button();
            var icon = new Border { Width = 48, Height = 48 };
            var scale = (ScaleTransform)addHoverZoom.Invoke(dock, [button, icon])!;

            // 模拟关闭放大期间普通悬停触发 Zoom 放大再还原，不应遗留 HoldEnd 动画时钟阻挡后续赋值。
            zoomMethod.Invoke(null, [scale, 1.08d]);
            zoomMethod.Invoke(null, [scale, 1d]);

            // 运行中切换为开启悬停放大并重置槽位后，局部写入 ScaleX/ScaleY 必须立即生效。
            state.HoverMagnification = true;
            stopMag.Invoke(dock, [false]);
            scale.ScaleX = 1.45d;
            scale.ScaleY = 1.45d;
            Assert(Math.Abs(scale.ScaleX - 1.45d) < 0.001d && Math.Abs(scale.ScaleY - 1.45d) < 0.001d,
                "运行中从关切换到开后，ScaleTransform 不应被残余动画时钟锁死在 1.0");
            Assert(((System.Collections.ICollection)magSlotsField.GetValue(dock)!).Count == 1,
                "AddHoverZoom 应注册对应的放大槽位");
        }
        finally
        {
            IceBlueDockWindow.Motion = previousMotion;
            dock.Close();
        }
    }

    // “独立外观”只在卡片有自己的颜色时展开；“未跟随全局的部分”列出 Dock 与这些卡片，并可恢复跟随。
    private static void TestComponentOwnLookAndOverrides()
    {
        var experience = DesktopExperienceRules.CreateDefault();
        experience.GetComponent(DesktopComponentKind.Weather).Appearance.BackgroundColor = "#A0B4E1";
        var dock = new DockState { FollowCardLook = false };
        var applied = 0;
        var window = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            experience,
            (_, _) => { },
            _ => { },
            _ => applied++,
            dockState: dock,
            applyDock: () => { },
            taskbarState: new TaskbarState(),
            applyTaskbar: () => { },
            taskbarStatus: () => (TaskbarMode.SystemDefault, string.Empty));
        ShowAndPump(window);
        try
        {
            var cardsPartRow = Require<SettingsRow>(window, "AppearanceCardsPartRow");
            var cardsRestoreButton = Require<Button>(window, "AppearanceCardsRestoreButton");

            Assert(cardsPartRow.Description == "1 张卡片使用独立外观" && cardsRestoreButton.IsEnabled,
                "各部分外观中桌面卡片行应显示 1 张卡片使用独立外观并启用恢复跟随");
            Assert(Require<RadioButton>(window, "DockCustomLookRadio").IsChecked == true,
                "各部分外观中冰蓝 Dock 行应选中自定义");
            Assert(Require<RadioButton>(window, "LauncherFollowLookRadio").IsChecked == true,
                "各部分外观中冰蓝总览卡行应选中跟随全局");

            window.ShowSettingsPage("Appearance");
            Pump();
            ClickButton(Require<Button>(window, "AppearanceViewCustomCardsButton"));
            Assert(Require<FrameworkElement>(window, "ComponentsPage").IsVisible
                    && Require<RadioButton>(window, "ComponentLookTabRadio").IsChecked == true,
                "点击查看使用独立外观的卡片应跳到桌面卡片子页的外观与尺寸标签");

            Assert(Require<FrameworkElement>(window, "ComponentFollowSharedLookRow").IsVisible
                    && Require<TextBlock>(window, "ComponentOwnLookSummaryText").Text.Contains("已独立设置", StringComparison.Ordinal),
                "有自己颜色的卡片应显示已独立设置并提供恢复跟随");
            ClickButton(Require<Button>(window, "ComponentFollowSharedLookButton"));
            Assert(applied > 0
                    && DesktopStyleRules.FollowsSharedLook(experience.GetComponent(DesktopComponentKind.Weather), new DesktopStyleState(), QuickPlacesWindow.ClearBarOpacity)
                    && cardsPartRow.Description == "全部跟随全局"
                    && !cardsRestoreButton.IsEnabled,
                "恢复跟随后卡片颜色回到全局外观，外观页桌面卡片行同步显示全部跟随全局并禁用恢复跟随");

            window.ShowComponentSettings(DesktopComponentKind.TimeDate);
            Pump();
            Require<RadioButton>(window, "ComponentLookTabRadio").IsChecked = true;
            Pump();
            ClickButton(Require<Button>(window, "GoToUnifiedAppearanceButton"));
            Assert(Require<FrameworkElement>(window, "AppearancePage").IsVisible,
                "点击全局外观入口应跳回外观主题页");

            var dockSummaryRow = Require<SettingsRow>(window, "DockLookSummaryRow");
            Assert(dockSummaryRow.Header == "冰蓝 Dock：已自定义", "外观页应显示冰蓝 Dock 已自定义摘要");
            ClickButton(Require<Button>(window, "DockLookJumpButton"));
            Assert(Require<FrameworkElement>(window, "DockPage").IsVisible
                    && Require<RadioButton>(window, "DockFollowLookRadio").IsVisible,
                "点击去调整应跳到 Dock 子页外观分组");

            Require<RadioButton>(window, "DockFollowLookRadio").IsChecked = true;
            Pump();
            Assert(dock.FollowCardLook
                    && !Require<FrameworkElement>(window, "DockCustomLookPanel").IsVisible
                    && dockSummaryRow.Header == "冰蓝 Dock：跟随全局",
                "Dock 选择跟随全局后应收起颜色设置并同步外观页摘要");
        }
        finally
        {
            window.Close();
            Pump();
        }

        // 分组盒与便签在独立改色后列入未跟随列表，且可在详情与引导中一键恢复跟随全局外观。
        var box = new FileBoxWindow(new FileBoxState
        {
            Title = "自定义外观测试盒",
            Placement = new WindowPlacement { Left = 80, Top = 80, Width = 320, Height = 260 }
        });
        var note = new NoteWidgetWindow(new NoteWidgetState
        {
            Title = "自定义外观便签",
            Placement = new WindowPlacement { Left = 420, Top = 80, Width = 300, Height = 240 }
        });
        box.SetWidgetBackgroundColor("#224466");
        var widgetWindow = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            widgetProvider: () => [box, note]);
        ShowAndPump(box);
        ShowAndPump(note);
        ShowAndPump(widgetWindow);
        try
        {
            var widgetCardsPartRow = Require<SettingsRow>(widgetWindow, "AppearanceCardsPartRow");
            var widgetCardsRestoreButton = Require<Button>(widgetWindow, "AppearanceCardsRestoreButton");
            Assert(widgetCardsPartRow.Description == "1 张卡片使用独立外观" && widgetCardsRestoreButton.IsEnabled,
                "独立改色文件收纳盒后外观页桌面卡片行应显示 1 张卡片使用独立外观");

            widgetWindow.ShowWidgetSettings(box);
            Pump();
            Require<RadioButton>(widgetWindow, "WidgetLookTabRadio").IsChecked = true;
            Pump();
            Assert(Require<FrameworkElement>(widgetWindow, "SelectedWidgetFollowSharedLookRow").IsVisible
                    && Require<Button>(widgetWindow, "SelectedWidgetQuickFollowGlobalButton").IsVisible,
                "独立改色的收纳盒在外观标签应显示恢复跟随入口");

            ClickButton(Require<Button>(widgetWindow, "SelectedWidgetFollowSharedLookButton"));
            Assert(DesktopStyleRules.FollowsSharedCardLook(box.WidgetAppearance, new DesktopStyleState())
                    && widgetCardsPartRow.Description == "全部跟随全局"
                    && !widgetCardsRestoreButton.IsEnabled,
                "收纳盒点击恢复跟随后应改回全局配色并同步更新桌面卡片行状态");

            widgetWindow.ShowWidgetSettings(note);
            Pump();
            ClickButton(Require<Button>(widgetWindow, "GoToWidgetUnifiedAppearanceButton"));
            Assert(Require<FrameworkElement>(widgetWindow, "AppearancePage").IsVisible,
                "便签外观标签的全局外观入口应跳到外观主题页");
        }
        finally
        {
            widgetWindow.Close();
            Close(box);
            Close(note);
            Pump();
        }
    }

    // 设置中心跟随 Windows 深色模式；只改设置窗口自己的资源，卡片与其他对话框保持原色。
    private static void TestWindowPaletteUpdatesTogether()
    {
        var root = new Grid();
        var child = new Border();
        root.Children.Add(child);
        SettingsPalette.ApplyToWindow(root.Resources, highContrast: false, dark: false, translucent: false);
        child.SetResourceReference(Border.BackgroundProperty, "IcePageBrush");
        var light = child.Background;
        var descriptor = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Border.BackgroundProperty, typeof(Border));
        object? inkAtChange = null;
        void CaptureInk(object? sender, EventArgs e) => inkAtChange = root.Resources["IceInkBrush"];
        descriptor.AddValueChanged(child, CaptureInk);
        try
        {
            SettingsPalette.ApplyToWindow(root.Resources, highContrast: false, dark: true, translucent: true);
            Assert(!ReferenceEquals(light, child.Background) && ReferenceEquals(child.Background, root.Resources["IcePageBrush"])
                && ReferenceEquals(inkAtChange, root.Resources["IceInkBrush"]), "背景切换时应能读到同一套配色的前景色");
        }
        finally
        {
            descriptor.RemoveValueChanged(child, CaptureInk);
        }
    }

    private static void TestSettingsDarkPalette()
    {
        var window = CreateLinkedSettings(new DockState(), new TaskbarState(), null);
        ShowAndPump(window);
        var appInk = ((SolidColorBrush)Application.Current.Resources["IceInkBrush"]).Color;
        try
        {
            AccessibilityThemeManager.SetDarkModeForTesting(true);
            Pump();
            var ink = ((SolidColorBrush)window.Resources["IceInkBrush"]).Color;
            var page = ((SolidColorBrush)window.Resources["IcePageBrush"]).Color;
            Assert(window.IsDarkTheme && ink == Color.FromRgb(0xED, 0xF2, 0xF8), "深色模式应换用浅色文字");
            Assert(page.B > page.R && page.R < 0x30, $"深色背景应是深夜蓝而非纯黑，实际 {page}");
            Assert(((SolidColorBrush)Application.Current.Resources["IceInkBrush"]).Color == appInk, "卡片与其他窗口的颜色不受影响");
            if (!window.IsBackdropActive)
            {
                Assert(((SolidColorBrush)window.Resources["SettingsSurfaceBrush"]).Color.A == byte.MaxValue,
                    "没有系统背景材质时表面应为不透明纯色");
            }

            AccessibilityThemeManager.SetDarkModeForTesting(false);
            Pump();
            Assert(!window.IsDarkTheme && ((SolidColorBrush)window.Resources["IceInkBrush"]).Color == Color.FromRgb(0x0F, 0x1B, 0x2D),
                "回到浅色模式后恢复深海军蓝文字");
        }
        finally
        {
            AccessibilityThemeManager.SetDarkModeForTesting(null);
            window.Close();
            Pump();
        }
    }

    private static void TestSettingsWindowSmallWorkAreaScrollsAllPages()
    {
        var todo = new TodoWidgetWindow(new TodoWidgetState());
        var fileBox = new FileBoxWindow(new FileBoxState());
        ShowAndPump(todo);
        ShowAndPump(fileBox);
        var window = CreateLinkedSettings(new DockState(), new TaskbarState(), new TopBarState(), () => [todo, fileBox]);
        ShowAndPump(window);

        try
        {
            foreach (var workArea in new[] { new Rect(0d, 0d, 1138d, 711d), new Rect(0d, 0d, 920d, 620d) })
            {
                window.ApplyWorkAreaConstraint(workArea, recenter: true);
                window.UpdateLayout();
                Pump();

                Assert(window.Width <= workArea.Width + 0.5d
                    && window.Height <= workArea.Height + 0.5d
                    && window.ActualWidth <= workArea.Width + 0.5d
                    && window.ActualHeight <= workArea.Height + 0.5d
                    && window.MinWidth <= workArea.Width + 0.5d
                    && window.MinHeight <= workArea.Height + 0.5d,
                    $"工作区 {workArea.Width}×{workArea.Height} 下设置窗口实际 {window.ActualWidth:0.##}×{window.ActualHeight:0.##}、最小 {window.MinWidth:0.##}×{window.MinHeight:0.##} 不应超出工作区");
                Assert(window.Left >= workArea.Left - 0.5d
                    && window.Top >= workArea.Top - 0.5d
                    && window.Left + window.ActualWidth <= workArea.Right + 0.5d
                    && window.Top + window.ActualHeight <= workArea.Bottom + 0.5d,
                    $"工作区 {workArea.Width}×{workArea.Height} 下设置窗口位置 {window.Left:0.##},{window.Top:0.##} 不应越界");

                void AssertControlScrollsIntoView(ScrollViewer viewer, FrameworkElement target, string label)
                {
                    Assert(target.IsVisible, $"{label} 未处于可见状态");
                    viewer.ScrollToBottom();
                    target.BringIntoView();
                    window.UpdateLayout();
                    Pump();

                    var bounds = target.TransformToAncestor(viewer)
                        .TransformBounds(new Rect(0d, 0d, target.ActualWidth, target.ActualHeight));
                    Assert(bounds.Top >= -1d
                        && bounds.Bottom <= viewer.ViewportHeight + 1d
                        && bounds.Left >= -1d
                        && bounds.Right <= viewer.ViewportWidth + 1d,
                        $"{label} 应能滚入可视区 ({viewer.ViewportWidth:0.##}×{viewer.ViewportHeight:0.##})，实际 {bounds.Left:0.##},{bounds.Top:0.##}..{bounds.Right:0.##},{bounds.Bottom:0.##}");
                }

                window.ShowSettingsPage("Scheme");
                Pump();
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "SchemePage"),
                    Require<CheckBox>(window, "CleanDesktopCheckBox"),
                    "桌面方案页末尾控件");

                window.ShowSettingsPage("Appearance");
                Pump();
                Require<RadioButton>(window, "AppearanceLayoutTabRadio").IsChecked = true;
                Pump();
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "AppearancePage"),
                    Require<Button>(window, "ApplyLayoutButton"),
                    "外观主题布局页按钮");

                window.ShowComponentSettings(DesktopComponentKind.Weather);
                Pump();
                var detailsViewer = Require<ScrollViewer>(window, "ComponentsPage");
                Require<RadioButton>(window, "ComponentLookTabRadio").IsChecked = true;
                Pump();
                AssertControlScrollsIntoView(
                    detailsViewer,
                    Require<TextBox>(window, "SelectedComponentHeightEditor"),
                    "桌面卡片末尾尺寸控件");
                AssertControlScrollsIntoView(
                    detailsViewer,
                    Require<TextBlock>(window, "ComponentSettingsStatusText"),
                    "桌面卡片子页末尾状态文案");

                window.ShowSettingsPage("Dock");
                Pump();
                Require<RadioButton>(window, "DockAppsTabRadio").IsChecked = true;
                Pump();
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "DockPage"),
                    Require<FrameworkElement>(window, "DockHiddenList"),
                    "冰蓝 Dock 固定与隐藏页末尾控件");

                window.ShowSettingsPage("TopBar");
                Pump();
                Require<RadioButton>(window, "TopBarAdvancedTabRadio").IsChecked = true;
                Pump();
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "TopBarPage"),
                    Require<FrameworkElement>(window, "TopBarHeightSlider"),
                    "顶部信息条外观与高度页控件");

                window.ShowSettingsPage("Taskbar");
                Pump();
                Require<RadioButton>(window, "TaskbarSmartHideRadio").IsChecked = true;
                Pump();
                Require<RadioButton>(window, "TaskbarHideTabRadio").IsChecked = true;
                Pump();
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "TaskbarPage"),
                    Require<CheckBox>(window, "QuietTaskbarFlashCheckBox"),
                    "Windows 任务栏隐藏行为页末尾开关");

                window.ShowSettingsPage("General");
                Pump();
                var uninstall = Require<Button>(window, "UninstallButton");
                var exit = Require<Button>(window, "ExitAppButton");
                AssertControlScrollsIntoView(
                    Require<ScrollViewer>(window, "GeneralPage"),
                    uninstall.IsVisible ? uninstall : exit,
                    "通用设置页末尾按钮");
            }
        }
        finally
        {
            Close(fileBox);
            Close(todo);
            window.Close();
            Pump();
        }
    }

    private static T Require<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"找不到控件 {name}");

    // The header button of a settings fold, the keyboard stop that opens and closes it.
    private static ToggleButton FoldHeader(Expander fold)
    {
        fold.ApplyTemplate();
        return fold.Template.FindName("HeaderSite", fold) as ToggleButton ??
            throw new InvalidOperationException($"折叠区 {fold.Name} 没有标题按钮");
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result)
            {
                yield return result;
            }
            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    // Same walk, but only over what is actually rendered. XAML-declared
    // controls stay in the visual tree while Visibility=Collapsed, so plain
    // tree walks double-count hidden panels (the day peek overlay ships its
    // own input box and toast). Screen readers skip hidden content; these
    // queries must too.
    private static IEnumerable<T> FindVisibleChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsVisible: false })
            {
                continue;
            }
            if (child is T result)
            {
                yield return result;
            }
            foreach (var descendant in FindVisibleChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static nint Pack(Point point)
    {
        var x = (int)Math.Round(point.X);
        var y = (int)Math.Round(point.Y);
        return (nint)((y << 16) | (x & 0xFFFF));
    }

    private static double RoundedCornerOffset(double radius) =>
        radius - (radius - 1d) / Math.Sqrt(2d);

    private static void AssertHit(
        Window window,
        Point clientPoint,
        int expected,
        string name)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var screenPoint = window.PointToScreen(clientPoint);
        var actual = SendMessage(handle, WmNcHitTest, 0, Pack(screenPoint)).ToInt32();
        Assert(actual == expected, $"{name} 应为 {expected}，实际为 {actual}");
    }

    private static void PressKey(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target) ??
            throw new InvalidOperationException("按键目标没有可用的输入源");
        target.RaiseEvent(
            new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
    }

    private static int GetDwmAttribute(nint handle, int attribute)
    {
        var result = DwmGetWindowAttribute(
            handle,
            attribute,
            out var value,
            Marshal.SizeOf<int>());
        if (result < 0)
        {
            throw new InvalidOperationException(
                $"DwmGetWindowAttribute({attribute}) 失败：0x{result:X8}");
        }
        return value;
    }

    private static long GetTaskbarState()
    {
        var data = new AppBarData
        {
            Size = Marshal.SizeOf<AppBarData>()
        };
        return SHAppBarMessage(4, ref data).ToInt64();
    }

    private static void AssertLayeredClip(Window window, double radius, string name)
    {
        var geometry = window.Clip as RectangleGeometry ??
            throw new InvalidOperationException($"{name}没有逐像素 RectangleGeometry");
        Assert(Near(geometry.RadiusX, radius) && Near(geometry.RadiusY, radius),
            $"{name} Clip 半径错误");
        Assert(
            Near(geometry.Rect.Width, window.ActualWidth) &&
            Near(geometry.Rect.Height, window.ActualHeight),
            $"{name} Clip 没有覆盖完整窗口");
    }

    private static void AssertClipPoint(
        Window window,
        Point point,
        bool expectedInside,
        string name)
    {
        var actual = window.Clip?.FillContains(point) ?? true;
        Assert(actual == expectedInside, $"{name} Clip 判定与预期不符");
    }

    private static void AssertAntialiasedCorner(WidgetWindowBase window)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        var expectedSurfaceAlpha = window.WidgetBackgroundBrush is SolidColorBrush surfaceBrush
            ? surfaceBrush.Color.A
            : byte.MaxValue;
        var surfaceThreshold = Math.Max(1, expectedSurfaceAlpha - 12);
        var partialCeiling = Math.Max(2, expectedSurfaceAlpha - 12);
        var sampleSize = Math.Min(
            Math.Min(width, height),
            (int)Math.Ceiling(window.WidgetCornerRadius) + 3);
        var hasTransparent = false;
        var hasPartialCoverage = false;
        var hasSurface = false;
        for (var y = 0; y < sampleSize; y++)
        {
            for (var x = 0; x < sampleSize; x++)
            {
                var alpha = pixels[y * stride + x * 4 + 3];
                hasTransparent |= alpha == 0;
                hasPartialCoverage |= alpha > 0 && alpha < partialCeiling;
                hasSurface |= alpha >= surfaceThreshold;
            }
        }

        Assert(hasTransparent, "圆角外没有逐像素透明区域");
        Assert(hasPartialCoverage, "圆角边缘没有抗锯齿半透明覆盖像素");
        Assert(hasSurface, "圆角采样未覆盖组件主体");
    }

    private static void TestMaterialCornerEdgesNoWhiteHalo()
    {
        var materials = new (string Name, string Bg, double Opacity, string Text)[]
        {
            ("浅色玻璃", "#FFFFFF", 0.66d, "#1E2B3C"),
            ("深色玻璃", "#16202C", 0.66d, "#FFFFFF"),
            ("无底板", "#FFFFFF", 0.01d, "#FFFFFF")
        };

        foreach (var (name, bg, opacity, text) in materials)
        foreach (var radius in new[] { 0d, 12d, 32d })
        {
            var isClear = opacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d;
            var isDark = string.Equals(bg, "#16202C", StringComparison.OrdinalIgnoreCase);
            var window = new TodoWidgetWindow(new TodoWidgetState
            {
                CornerRadius = radius,
                Appearance = new WidgetAppearanceState
                {
                    BackgroundColor = bg,
                    BackgroundOpacity = opacity,
                    TextColor = text
                }
            });
            ShowAndPump(window);
            try
            {
                var surface = Require<Border>(window, "Surface");
                Assert(
                    surface.BorderThickness == (isClear ? new Thickness(0) : new Thickness(1)),
                    $"{name} 圆角 {radius} 描边厚度不符");
                var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
                var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var stride = width * 4;
                var pixels = new byte[stride * height];
                bitmap.CopyPixels(pixels, stride, 0);

                if (radius <= 0d)
                {
                    Assert(window.Clip is null && surface.CornerRadius == new CornerRadius(0),
                        $"{name} 直角应无圆角裁剪");
                    Assert(pixels[3] > 0, $"{name} 直角顶点应覆盖窗口表面");
                }
                else
                {
                    Assert(pixels[3] == 0, $"{name} 圆角 {radius} 左上角外像素必须全透明");
                    if (!isClear)
                    {
                        var interiorMax = (int)Math.Round(opacity * 255d);
                        var box = Math.Min(Math.Min(width, height), (int)Math.Ceiling(radius) + 3);
                        var hasAntialiased = false;
                        for (var y = 0; y < box && !hasAntialiased; y++)
                        for (var x = 0; x < box && !hasAntialiased; x++)
                        {
                            var alpha = pixels[y * stride + x * 4 + 3];
                            if (alpha > 0 && alpha < Math.Max(2, interiorMax - 8))
                            {
                                hasAntialiased = true;
                            }
                        }

                        Assert(hasAntialiased, $"{name} 圆角 {radius} 缺少平滑抗锯齿过渡像素");
                    }
                    else
                    {
                        byte maxClearAlpha = 0;
                        for (var y = 0; y < 10; y++)
                        for (var x = 0; x < 10; x++)
                        {
                            maxClearAlpha = Math.Max(maxClearAlpha, pixels[y * stride + x * 4 + 3]);
                        }

                        Assert(maxClearAlpha <= 6,
                            $"{name} 圆角 {radius} 角落出现不应有的不透明白边或边框（alpha={maxClearAlpha}）");
                    }

                    if (isDark)
                    {
                        double maxCompositedChannel = 0d;
                        for (var y = 0; y < 10; y++)
                        for (var x = 0; x < 14; x++)
                        {
                            var offset = y * stride + x * 4;
                            var alpha = pixels[offset + 3] / 255d;
                            var b = 40d * (1d - alpha) + pixels[offset + 0];
                            var g = 28d * (1d - alpha) + pixels[offset + 1];
                            var r = 20d * (1d - alpha) + pixels[offset + 2];
                            maxCompositedChannel = Math.Max(maxCompositedChannel, Math.Max(r, Math.Max(g, b)));
                        }

                        Assert(maxCompositedChannel <= 120d,
                            $"{name} 圆角 {radius} 边缘存在亮白光晕（叠加后通道峰值 {maxCompositedChannel:F1}）");
                    }
                }
            }
            finally
            {
                Close(window);
            }
        }
    }

    private static void AssertWindowRegionCleared(nint handle)
    {
        var region = CreateRectRgn(0, 0, 1, 1);
        if (region == 0)
        {
            throw new InvalidOperationException("直角模式测试区域创建失败");
        }

        try
        {
            Assert(GetWindowRgn(handle, region) == 0, "直角模式没有移除 HWND 圆角区域");
        }
        finally
        {
            _ = DeleteObject(region);
        }
    }

    private static void AssertAppearanceBrush(
        Brush value,
        Color standardExpected,
        Color highContrastExpected,
        string name)
    {
        var brush = value as SolidColorBrush ??
            throw new InvalidOperationException($"{name}不是纯色 Brush");
        var expected = AccessibilityThemeManager.IsHighContrastEnabled
            ? highContrastExpected
            : standardExpected;
        Assert(brush.Color == expected,
            $"{name}颜色错误：实际 {brush.Color}，预期 {expected}");
    }

    private static void SavePreview(Window window, string path)
    {
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void SaveElementPreview(
        FrameworkElement element,
        Brush background,
        string path)
    {
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var panel = element as Panel;
        var originalBackground = panel?.Background;
        try
        {
            if (panel is not null)
            {
                panel.Background = background;
            }
            bitmap.Render(element);
        }
        finally
        {
            if (panel is not null)
            {
                panel.Background = originalBackground;
            }
        }
        var flattened = new RenderTargetBitmap(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            context.DrawImage(bitmap, new Rect(0, 0, width, height));
        }
        flattened.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(flattened));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void SaveLivePreview(Window window, string path)
    {
        var captureBackdrop = new Window
        {
            Left = window.Left - 24,
            Top = window.Top - 24,
            Width = window.Width + 48,
            Height = window.Height + 48,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Background = new SolidColorBrush(GetLivePreviewBackdropColor())
        };
        captureBackdrop.Show();
        try
        {
            window.Topmost = true;
            Pump();
            Thread.Sleep(500);
            LiveWindowCapture.Save(window, path, 12);
        }
        finally
        {
            window.Topmost = false;
            captureBackdrop.Close();
        }
    }

    private static Color GetLivePreviewBackdropColor()
    {
        var value = Environment.GetEnvironmentVariable("BINGLAN_UI_BACKDROP_COLOR");
        if (!string.IsNullOrWhiteSpace(value) &&
            ColorConverter.ConvertFromString(value) is Color color)
        {
            return color;
        }
        return Color.FromRgb(88, 105, 122);
    }

    private static void AssertAccessibleControls(FrameworkElement root, string surfaceName)
    {
        var controls = FindVisualChildren<Control>(root)
            .Where(control =>
                control.IsVisible &&
                control.IsEnabled &&
                control.Focusable &&
                control.IsTabStop)
            .Distinct()
            .ToList();
        Assert(controls.Count > 0, $"{surfaceName}没有可测试的键盘控件");

        foreach (var control in controls)
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(control) ??
                throw new InvalidOperationException(
                    $"{surfaceName}控件 {Describe(control)} 没有 UI Automation Peer");
            var accessibleName = peer.GetName()?.Trim() ?? string.Empty;
            Assert(
                !string.IsNullOrWhiteSpace(accessibleName),
                $"{surfaceName}控件 {Describe(control)} 没有屏幕阅读器名称");
            Assert(
                accessibleName is not "+" and not "×" and not "✥" and not "↕" and not "•••",
                $"{surfaceName}控件 {Describe(control)} 只有符号名称“{accessibleName}”");
            Assert(
                peer.GetAutomationControlType() != AutomationControlType.Custom,
                $"{surfaceName}控件 {Describe(control)} 没有可识别的 UI Automation 角色");
        }
    }

    private static void AssertTabOrderContains(
        Window window,
        IReadOnlyList<Control> expectedOrder,
        string surfaceName)
    {
        Assert(expectedOrder.Count > 0, $"{surfaceName}没有定义 Tab 顺序");
        window.Activate();
        expectedOrder[0].BringIntoView();
        Assert(expectedOrder[0].Focus(), $"{surfaceName}首个控件无法聚焦");
        Pump();
        AssertFocusedControlsVisible(window, expectedOrder, surfaceName);
        expectedOrder[0].BringIntoView();
        Assert(expectedOrder[0].Focus(), $"{surfaceName}首个控件无法重新聚焦");
        Pump();
        AssertTraversalContains(expectedOrder, FocusNavigationDirection.Next, surfaceName, "Tab");

        expectedOrder[^1].BringIntoView();
        Assert(expectedOrder[^1].Focus(), $"{surfaceName}末个控件无法聚焦");
        Pump();
        AssertTraversalContains(
            expectedOrder.Reverse().ToArray(),
            FocusNavigationDirection.Previous,
            surfaceName,
            "Shift+Tab");
    }

    private static void AssertTraversalContains(
        IReadOnlyList<Control> expectedOrder,
        FocusNavigationDirection direction,
        string surfaceName,
        string keyName)
    {
        var expectedIndex = 0;
        for (var step = 0; step < 256 && expectedIndex < expectedOrder.Count; step++)
        {
            if (ReferenceEquals(Keyboard.FocusedElement, expectedOrder[expectedIndex]))
            {
                expectedIndex++;
                if (expectedIndex == expectedOrder.Count)
                {
                    break;
                }
            }

            var focused = Keyboard.FocusedElement as UIElement ??
                throw new InvalidOperationException($"{surfaceName}在 {keyName} 遍历时丢失焦点");
            Assert(
                focused.MoveFocus(new TraversalRequest(direction)),
                $"{surfaceName}无法继续执行 {keyName} 遍历");
            Pump();
        }

        if (expectedIndex != expectedOrder.Count)
        {
            throw new InvalidOperationException(
                $"{surfaceName}的 {keyName} 顺序没有到达 {Describe(expectedOrder[expectedIndex])}");
        }
    }

    private static void AssertFocusedControlsVisible(
        Window window,
        IEnumerable<Control> controls,
        string surfaceName)
    {
        var clientBounds = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
        foreach (var control in controls)
        {
            control.BringIntoView();
            Assert(control.Focus(), $"{surfaceName}控件 {Describe(control)} 无法聚焦");
            Pump();
            var origin = control.TranslatePoint(new Point(0, 0), window);
            var bounds = new Rect(origin, new Size(control.ActualWidth, control.ActualHeight));
            Assert(
                control.ActualWidth > 0 &&
                control.ActualHeight > 0 &&
                clientBounds.IntersectsWith(bounds),
                $"{surfaceName}控件 {Describe(control)} 聚焦后仍在窗口可视边界外");
        }
    }

    private static void ReportDpi(Visual visual, string surfaceName)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        Assert(
            dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0,
            $"{surfaceName}没有有效的 WPF DPI 信息");
        Console.WriteLine(
            $"信息：{surfaceName} 当前 DPI {dpi.PixelsPerInchX:0}/{dpi.PixelsPerInchY:0} " +
            $"({dpi.DpiScaleX * 100:0}%/{dpi.DpiScaleY * 100:0}%)");
        if (SystemParameters.HighContrast && visual is Window window)
        {
            AssertHighContrastAppearance(window, surfaceName);
        }

        var expectedValue = Environment.GetEnvironmentVariable("BINGLAN_EXPECTED_DPI_PERCENT");
        if (double.TryParse(expectedValue, out var expectedPercent))
        {
            Assert(
                Near(dpi.DpiScaleX * 100d, expectedPercent) &&
                Near(dpi.DpiScaleY * 100d, expectedPercent),
                $"{surfaceName}实际缩放为 {dpi.DpiScaleX * 100:0}%/" +
                $"{dpi.DpiScaleY * 100:0}%，预期 {expectedPercent:0}%");
        }
    }

    private static void ReportHighContrast()
    {
        Console.WriteLine(
            $"信息：系统高对比度当前{(SystemParameters.HighContrast ? "已开启" : "未开启")}");
        if (string.Equals(
                Environment.GetEnvironmentVariable("BINGLAN_REQUIRE_HIGH_CONTRAST"),
                "1",
                StringComparison.Ordinal))
        {
            Assert(SystemParameters.HighContrast, "本轮要求高对比度，但 Windows 高对比度未开启");
        }
    }

    private static void AssertHighContrastAppearance(Window window, string surfaceName)
    {
        if (window is WidgetWindowBase widget)
        {
            var background = widget.WidgetBackgroundBrush as SolidColorBrush ??
                throw new InvalidOperationException($"{surfaceName}高对比度背景不是纯色");
            var text = widget.WidgetTextBrush as SolidColorBrush ??
                throw new InvalidOperationException($"{surfaceName}高对比度文字不是纯色");
            var systemText = SystemColors.WindowTextBrush as SolidColorBrush ??
                throw new InvalidOperationException("Windows 高对比度文字色不是纯色");
            Assert(background.Color.A == byte.MaxValue, $"{surfaceName}高对比度背景仍有透明度");
            Assert(
                text.Color == systemText.Color,
                $"{surfaceName}高对比度文字没有使用 Windows 系统文字色");
            return;
        }

        var windowBackground = window.Background as SolidColorBrush ??
            throw new InvalidOperationException($"{surfaceName}高对比度窗口背景不是纯色");
        var systemBackground = SystemColors.WindowBrush as SolidColorBrush ??
            throw new InvalidOperationException("Windows 高对比度窗口色不是纯色");
        Assert(
            windowBackground.Color == systemBackground.Color,
            $"{surfaceName}高对比度背景没有使用 Windows 系统窗口色");
    }

    private static void AssertWidgetHighContrast(WidgetWindowBase window)
    {
        var name = window.GetType().Name;
        AssertBrushColor(window.WidgetBackgroundBrush, SystemColors.WindowColor, $"{name}主体背景");
        AssertBrushColor(window.WidgetHeaderBrush, SystemColors.ControlColor, $"{name}标题背景");
        AssertBrushColor(window.WidgetTextBrush, SystemColors.WindowTextColor, $"{name}主要文字");
        AssertBrushColor(
            window.WidgetSecondaryTextBrush,
            SystemColors.WindowTextColor,
            $"{name}次要文字");
        Assert(
            window.BackdropResult.Detail.Contains("不透明系统色回退", StringComparison.Ordinal),
            $"{name}没有报告高对比度不透明系统色回退");
    }

    private static void AssertSettingsHighContrast(SettingsWindow settings)
    {
        AssertBrushColor(settings.Background, SystemColors.WindowColor, "设置窗口背景");
        AssertBrushColor(settings.Foreground, SystemColors.WindowTextColor, "设置窗口文字");
        AssertResourceBrushColor("WidgetItemSurfaceBrush", SystemColors.ControlColor);
        AssertResourceBrushColor("WidgetControlBrush", SystemColors.ControlColor);
        AssertResourceBrushColor("WidgetControlBorderBrush", SystemColors.ControlTextColor);
        AssertResourceBrushColor("IceActionBrush", SystemColors.HighlightColor);
        AssertResourceBrushColor("IceActionTextBrush", SystemColors.HighlightTextColor);
    }

    private static void AssertVisibleBrushesOpaque(FrameworkElement root, string surfaceName)
    {
        foreach (var element in FindVisualChildren<FrameworkElement>(root).Where(x => x.IsVisible))
        {
            if (element.TemplatedParent is not null &&
                element.Name is not "Card" and not "ButtonBorder" and not "TileSurface")
            {
                continue;
            }
            if (element is Panel { Background: SolidColorBrush panelBrush })
            {
                AssertOpaqueOrTransparent(panelBrush, element, surfaceName, "背景");
            }
            if (element is Border
                {
                    Background: SolidColorBrush borderBackground,
                    BorderBrush: SolidColorBrush borderBrush
                })
            {
                AssertOpaqueOrTransparent(borderBackground, element, surfaceName, "背景");
                AssertOpaqueOrTransparent(borderBrush, element, surfaceName, "边框");
            }
            if (element is Control { Background: SolidColorBrush controlBackground })
            {
                AssertOpaqueOrTransparent(controlBackground, element, surfaceName, "背景");
            }
            if (element is Control { Foreground: SolidColorBrush controlForeground })
            {
                Assert(controlForeground.Color.A == byte.MaxValue,
                    $"{surfaceName}的 {element.GetType().Name} 文字仍有透明度");
            }
            if (element is TextBlock { Foreground: SolidColorBrush textForeground })
            {
                Assert(textForeground.Color.A == byte.MaxValue,
                    $"{surfaceName}的 TextBlock 文字仍有透明度");
            }
        }
    }

    private static void AssertOpaqueOrTransparent(
        SolidColorBrush brush,
        FrameworkElement element,
        string surfaceName,
        string propertyName)
    {
        Assert(
            brush.Color.A is 0 or byte.MaxValue,
            $"{surfaceName}的 {element.GetType().Name}#{element.Name} {propertyName}仍为半透明 " +
            $"({brush.Color}, Alpha={brush.Color.A}, " +
            $"TemplatedParent={element.TemplatedParent?.GetType().Name ?? "无"})");
    }

    private static void AssertResourceBrushColor(string key, Color expected)
    {
        var brush = Application.Current.Resources[key] as Brush ??
            throw new InvalidOperationException($"找不到主题资源 {key}");
        AssertBrushColor(brush, expected, $"主题资源 {key}");
    }

    private static void AssertThemeResourcesOpaque()
    {
        foreach (var key in Application.Current.Resources.Keys.Cast<object>())
        {
            if (Application.Current.Resources[key] is SolidColorBrush brush)
            {
                Assert(
                    brush.Color.A == byte.MaxValue,
                    $"高对比度主题资源 {key} 仍为半透明 ({brush.Color})");
            }
        }
    }

    private static void AssertBrushColor(Brush brush, Color expected, string name)
    {
        var solid = brush as SolidColorBrush ??
            throw new InvalidOperationException($"{name}不是纯色 Brush");
        Assert(solid.Color == expected,
            $"{name}颜色错误：实际 {solid.Color}，预期 {expected}");
    }

    private static string Describe(Control control) =>
        string.IsNullOrWhiteSpace(control.Name)
            ? control.GetType().Name
            : $"{control.GetType().Name}#{control.Name}";

    private static void TestHeaderButtonsStayStationaryWhenSettingsDotShows()
    {
        static double LeftX(FrameworkElement element, Window window) =>
            element.TranslatePoint(new Point(0, 0), window).X;

        static void AssertNoHorizontalDrift(
            WidgetWindowBase window,
            string label,
            params Button[] stationaryButtons)
        {
            window.ApplySelection(false);
            Pump();
            if (window.IsMouseOver)
            {
                return; // 指针停留在卡片上时无法独立观测未悬停状态。
            }

            var settingsButton = Require<Button>(window, "SettingsButton");
            Assert(settingsButton.Visibility == Visibility.Collapsed, $"{label} 未悬停或选中时设置按钮应折叠");
            var before = stationaryButtons.Select(btn => LeftX(btn, window)).ToArray();

            window.ApplySelection(true);
            Pump();
            Assert(settingsButton.Visibility == Visibility.Visible, $"{label} 选中后设置按钮应可见");
            var settingsX = LeftX(settingsButton, window);
            for (var i = 0; i < stationaryButtons.Length; i++)
            {
                var after = LeftX(stationaryButtons[i], window);
                Assert(
                    Math.Abs(after - before[i]) < 0.01,
                    $"{label} 弹出设置按钮后 {stationaryButtons[i].Name} 发生了水平漂移 ({before[i]:F2} -> {after:F2})");
                Assert(
                    settingsX < after,
                    $"{label} 设置按钮应位于 {stationaryButtons[i].Name} 左侧 ({settingsX:F2} vs {after:F2})");
            }
        }

        var box = new FileBoxWindow(new FileBoxState
        {
            Placement = new WindowPlacement { Left = 80, Top = 80, Width = 366, Height = 306 }
        });
        ShowAndPump(box);
        try
        {
            var boxAdd = Require<Button>(box, "AddButton");
            var boxSort = Require<Button>(box, "SortButton");
            var boxCollapse = Require<Button>(box, "CollapseButton");
            AssertNoHorizontalDrift(box, "分组盒（展开）", boxAdd, boxSort, boxCollapse);
            Assert(
                LeftX(boxAdd, box) < LeftX(boxSort, box) && LeftX(boxSort, box) < LeftX(boxCollapse, box),
                "分组盒折叠按钮应固定在最右侧");
            var boxCollapseX = LeftX(boxCollapse, box);

            box.SetCollapsed(true);
            Pump();
            Assert(
                Math.Abs(LeftX(boxCollapse, box) - boxCollapseX) < 0.01,
                $"分组盒收起后折叠按钮发生了水平漂移 ({boxCollapseX:F2} -> {LeftX(boxCollapse, box):F2})");
            AssertNoHorizontalDrift(box, "分组盒（折叠）", boxCollapse);

            box.SetCollapsed(false);
            Pump();
            Assert(
                Math.Abs(LeftX(boxCollapse, box) - boxCollapseX) < 0.01,
                $"分组盒展开后折叠按钮发生了水平漂移 ({boxCollapseX:F2} -> {LeftX(boxCollapse, box):F2})");
        }
        finally
        {
            Close(box);
        }

        var todo = new TodoWidgetWindow(new TodoWidgetState
        {
            Placement = new WindowPlacement { Left = 80, Top = 80, Width = 300, Height = 320 }
        });
        ShowAndPump(todo);
        try
        {
            var todoView = Require<Button>(todo, "ViewModeButton");
            var todoAdd = Require<Button>(todo, "AddTodoButton");
            var todoCollapse = Require<Button>(todo, "CollapseButton");
            AssertNoHorizontalDrift(todo, "待办（展开）", todoView, todoAdd, todoCollapse);
            Assert(
                LeftX(todoView, todo) < LeftX(todoAdd, todo) && LeftX(todoAdd, todo) < LeftX(todoCollapse, todo),
                "待办新增按钮应位于折叠按钮左侧，折叠按钮应固定在最右侧");
            var todoCollapseX = LeftX(todoCollapse, todo);

            todo.SetCollapsed(true);
            Pump();
            Assert(
                Math.Abs(LeftX(todoCollapse, todo) - todoCollapseX) < 0.01,
                $"待办收起后折叠按钮发生了水平漂移 ({todoCollapseX:F2} -> {LeftX(todoCollapse, todo):F2})");
            AssertNoHorizontalDrift(todo, "待办（折叠）", todoCollapse);

            todo.SetCollapsed(false);
            Pump();
            Assert(
                Math.Abs(LeftX(todoCollapse, todo) - todoCollapseX) < 0.01,
                $"待办点击下拉按钮展开后折叠按钮发生了水平漂移 ({todoCollapseX:F2} -> {LeftX(todoCollapse, todo):F2})");
        }
        finally
        {
            Close(todo);
        }

        var note = new NoteWidgetWindow(new NoteWidgetState
        {
            Placement = new WindowPlacement { Left = 80, Top = 80, Width = 306, Height = 266 }
        });
        ShowAndPump(note);
        try
        {
            note.ApplySelection(false);
            Pump();
            if (!note.IsMouseOver)
            {
                var settingsButton = Require<Button>(note, "SettingsButton");
                var formatToggle = Require<Button>(note, "FormatToggle");
                Assert(
                    settingsButton.Visibility == Visibility.Collapsed
                    && formatToggle.Visibility == Visibility.Collapsed,
                    "便签未悬停或选中时设置按钮与格式按钮应同时折叠");

                note.ApplySelection(true);
                Pump();
                Assert(
                    settingsButton.Visibility == Visibility.Visible
                    && formatToggle.Visibility == Visibility.Visible,
                    "便签选中后设置按钮与格式按钮应同时可见");
                Assert(
                    LeftX(settingsButton, note) < LeftX(formatToggle, note),
                    "便签设置按钮应位于 FormatToggle 左侧");
            }
        }
        finally
        {
            Close(note);
        }
    }

    private static void TestFileBoxAutoCollapseInteraction()
    {
        var box = new FileBoxWindow(new FileBoxState
        {
            Title = "抽屉测试盒",
            Placement = new WindowPlacement { Left = 80, Top = 80, Width = 366, Height = 306 }
        });
        var settings = new SettingsWindow(
            new CityLookupService(),
            new InformationWidgetState(),
            DesktopExperienceRules.CreateDefault(),
            (_, _) => { },
            _ => { },
            _ => { },
            widgetProvider: () => [box]);
        ShowAndPump(box);
        ShowAndPump(settings);
        try
        {
            settings.ShowWidgetSettings(box);
            Pump();
            var toggle = Require<CheckBox>(settings, "FileBoxAutoCollapseCheckBox");
            Assert(toggle.IsChecked == false && !box.State.AutoCollapse && !box.IsAutoCollapseTimerRunning,
                "分组盒自动收起应默认关闭且不启动计时器");

            toggle.IsChecked = true;
            Pump();
            Assert(box.State.AutoCollapse, "开启开关应写入分组盒 AutoCollapse 状态");
            var delayRow = Require<FrameworkElement>(settings, "FileBoxAutoCollapseDelayRow");
            var delayCombo = Require<ComboBox>(settings, "FileBoxAutoCollapseDelayComboBox");
            Assert(delayRow.Visibility == Visibility.Visible, "开启自动收起后应显示自动收起时间行");
            delayCombo.SelectedItem = delayCombo.Items.OfType<ComboBoxItem>().Single(item => (string)item.Tag == "0.5");
            Pump();
            Assert(box.State.AutoCollapseDelaySeconds == 0.5d, "选择移开即收（0.5 秒）应写入分组盒延迟状态");

            if (!box.IsMouseOver)
            {
                Assert(box.IsAutoCollapseTimerRunning, "鼠标在盒外且开启自动收起时应启动倒计时");

                box.ContextMenu!.IsOpen = true;
                Pump();
                Assert(!box.IsAutoCollapseTimerRunning, "右键菜单打开时应暂停自动收起倒计时");

                var closedEventRaised = false;
                box.ContextMenu.Closed += (_, _) => closedEventRaised = true;
                box.ContextMenu.IsOpen = false;
                PumpUntil(() => closedEventRaised, "菜单未完成关闭");
                Assert(box.IsAutoCollapseTimerRunning, "菜单关闭后应重新启动倒计时");

                CardMotionAnimator.AreSystemAnimationsEnabled = () => false;
                box.TriggerAutoCollapseTickForTesting();
                Pump();
                Assert(box.State.IsCollapsed && Near(box.ActualHeight, 48d),
                    "自动收起计时触发后应折叠到 48 DIP 标题条");

                // 拖动超过阈值时不按点击展开。
                Assert(box.TryBeginFoldedTitleBarClick(new Point(80, 20), 1, 100, 100),
                    "点击折叠后标题栏空白处应记录按压起点");
                Assert(!box.CompleteFoldedTitleBarClick(120, 100) && box.State.IsCollapsed,
                    "标题栏移动超过 4px 不应触发展开");

                // 单击未拖动则平滑展开。
                Assert(box.TryBeginFoldedTitleBarClick(new Point(80, 20), 1, 100, 100),
                    "再次点击折叠标题栏应记录按压起点");
                Assert(box.CompleteFoldedTitleBarClick(101, 101) && !box.State.IsCollapsed,
                    "自动收起状态下单击标题栏应恢复展开");
                Pump();
                Assert(Near(box.ActualHeight, 306d), "展开后分组盒应恢复原高度");
            }

            toggle.IsChecked = false;
            Pump();
            Assert(!box.State.AutoCollapse && !box.IsAutoCollapseTimerRunning,
                "关闭自动收起应立即停止倒计时");
        }
        finally
        {
            CardMotionAnimator.AreSystemAnimationsEnabled = () => SystemParameters.ClientAreaAnimation;
            settings.Close();
            Close(box);
        }
    }

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.5;

    private static void Run(string name, Action test, List<string> failures)
    {
        if (Environment.GetEnvironmentVariable("BINGLAN_UI_TEST_FILTER") is { Length: > 0 } filter
            && !name.Contains(filter, StringComparison.Ordinal)) return;
        try
        {
            test();
            Console.WriteLine($"通过：{name}");
        }
        catch (Exception ex)
        {
            failures.Add($"失败：{name} - {ex}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        internal int Size;
        internal nint Window;
        internal uint CallbackMessage;
        internal uint Edge;
        internal TaskbarEdgeGuard.PixelRect Rectangle;
        internal nint Parameter;
    }

}
