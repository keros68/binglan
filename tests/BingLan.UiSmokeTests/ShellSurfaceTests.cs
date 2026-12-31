using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;
using Button = System.Windows.Controls.Button;

internal static class ShellSurfaceTests
{
    internal static void DockSampling(Action<Window> show, Action pump)
    {
        using var sampler = new TopBarWindowTests.ScriptedSamplingService();
        var state = new DockState
        {
            IsEnabled = true, ShowCpuWidget = true, VisibilityMode = DockVisibilityMode.SmartHide
        };
        var dock = new IceBlueDockWindow(state)
        {
            ControlCenterServices = new FakeControlCenterServices(),
            PerformanceSampler = sampler
        };
        try
        {
            show(dock);
            if (!dock.IsVisible) dock.Show();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var cpu = typeof(IceBlueDockWindow).GetField("_cpuText", flags)!;
            string? VisibleCpu() => cpu.GetValue(dock) is TextBlock { IsVisible: true } text ? text.Text : null;
            var posted = 0;
            void CountUpdates(object? sender, System.Windows.Threading.DispatcherHookEventArgs args)
            {
                if (dock.Dispatcher.CheckAccess()) posted++;
            }
            void Burst(int start, int expected)
            {
                posted = 0;
                dock.Dispatcher.Hooks.OperationPosted += CountUpdates;
                try
                {
                    for (var i = 0; i < 10; i++)
                        sampler.Emit(new PerformanceSnapshot(start + i, 0, 0, 0, DateTimeOffset.Now));
                }
                finally { dock.Dispatcher.Hooks.OperationPosted -= CountUpdates; }
                Assert(posted == expected, $"Dock 连续收到十个读数时应排队 {expected} 次，实际 {posted} 次");
            }
            Burst(30, 1);
            pump();
            Assert(VisibleCpu() == "39%", "Dock 应呈现队列中的最新读数");
            // A window-list refresh can replace the CPU control between samples.
            state.ShowNetSpeedWidget = !state.ShowNetSpeedWidget;
            typeof(IceBlueDockWindow).GetMethod("ApplyItems", flags)!.Invoke(dock, [Array.Empty<DockItem>()]);
            Assert(VisibleCpu() == "39%", "重建图标行后应保留上次读数");
            dock.SetSessionLocked(true);
            Burst(50, 0);
            dock.SetSessionLocked(false);
            Assert(VisibleCpu() == "59%", "亮屏时立即显示最新读数");
            dock.Hide();
            Burst(70, 0);
            dock.Show();
            Assert(VisibleCpu() == "79%", "恢复显示时立即补画隐藏期间的最新读数");
        }
        finally { dock.Close(); }
    }

    internal static void ClockStopsWhenHidden(Action<Window> show)
    {
        var dock = new IceBlueDockWindow(new DockState
        {
            IsEnabled = true, ShowClockWidget = true, ShowClockSeconds = true,
            VisibilityMode = DockVisibilityMode.SmartHide
        }) { ControlCenterServices = new FakeControlCenterServices() };
        try
        {
            show(dock);
            if (!dock.IsVisible) dock.Show();
            var timer = (System.Windows.Threading.DispatcherTimer?)typeof(IceBlueDockWindow)
                .GetField("_clockTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dock);
            if (timer is not { IsEnabled: true }) throw new InvalidOperationException("可见 Dock 秒钟应启动");
            dock.SetSessionLocked(true);
            if (timer.IsEnabled) throw new InvalidOperationException("息屏后不应继续更新 Dock 时钟");
            dock.Hide();
            dock.SetSessionLocked(false);
            dock.Show();
            if (!timer.IsEnabled) throw new InvalidOperationException("恢复显示时应重启 Dock 时钟");
            dock.Hide();
            if (timer.IsEnabled) throw new InvalidOperationException("隐藏后应暂停 Dock 时钟");
        }
        finally { dock.Close(); }
    }

    internal static void PassiveTaskbarYield(Action<Window> show)
    {
        // Feed a test-owned, non-activating HWND to the real smart-hide foreground path.
        // Do not register an AppBar, reconfigure Explorer or move the mouse.
        var previousMotion = IceBlueDockWindow.Motion;
        var original = TaskbarEdgeGuard.FullHideOwnsTaskbars;
        var dock = new IceBlueDockWindow(new DockState
        {
            IsEnabled = true, VisibilityMode = DockVisibilityMode.SmartHide, RevealMode = DockRevealMode.EdgeOnly
        });
        var fixture = new Window
        {
            ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, Width = 200, Height = 40
        };
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var flags = typeof(IceBlueDockWindow).GetField("_suppressedBySystemMenu", instance)!;
        var check = typeof(IceBlueDockWindow).GetMethod("UpdateForForegroundWindow", instance)!;
        var cache = (Dictionary<PixelRect, (long ReadAt, TaskbarEdgeGuard.NativeTaskbarLayout? Layout)>)
            typeof(TaskbarEdgeGuard).GetField("NativeLayouts", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        try
        {
            IceBlueDockWindow.Motion = MotionLevel.Off;
            TaskbarEdgeGuard.FullHideOwnsTaskbars = false;
            show(dock);
            show(fixture);
            var bar = (DockAppBarController)typeof(IceBlueDockWindow).GetField("_appBar", instance)!.GetValue(dock)!;
            var screen = bar.Monitor!.Bounds;
            var handle = new WindowInteropHelper(fixture).Handle;
            var known = new TaskbarEdgeGuard.NativeTaskbarLayout(DockEdge.Bottom, default, true, handle);
            var existed = cache.TryGetValue(screen, out var previous);
            try
            {
                Assert(!bar.IsReserved && bar.Bounds.HasArea, "智能隐藏不能改变工作区");
                for (var i = 0; i < 20; i++)
                {
                    CheckAt(bar.Bounds.Top, true);
                    CheckAt(bar.Bounds.Top, true);
                    CheckAt(screen.Bottom - 2, false);
                }
            }
            finally
            {
                if (existed) cache[screen] = previous;
                else TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(screen);
            }

            void CheckAt(int top, bool yields)
            {
                Assert(NativeMethods.SetWindowPos(handle, 0, screen.Left, top, screen.Width, screen.Bottom - bar.Bounds.Top,
                    NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder), "无法移动遮挡窗口");
                cache[screen] = (Environment.TickCount64, known);
                check.Invoke(dock, [nint.Zero]);
                Assert((bool)flags.GetValue(dock)! == yields && dock.IsVisible != yields && !bar.IsReserved,
                    $"非前台任务栏顶边 {top} 时，Dock 让位状态或工作区错误");
            }
        }
        finally
        {
            fixture.Close();
            dock.Close();
            IceBlueDockWindow.Motion = previousMotion;
            TaskbarEdgeGuard.FullHideOwnsTaskbars = original;
        }
    }

    internal static void PassiveTaskbarOverlap(Action<Window> show)
    {
        // A test-owned HWND moves within the real monitor. The registered layout bounds stay stale.
        var actual = MonitorCatalog.GetAll().First(m => m.IsPrimary);
        var x = actual.Bounds.Left + 48;
        var y = actual.Bounds.Top + 240;
        var screen = actual with { Bounds = new PixelRect(x, y - 180, x + 480, y) };
        var dock = new PixelRect(x + 80, y - 55, x + 400, y);
        var fixture = new Window { ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Width = 200, Height = 40 };
        var cache = (Dictionary<PixelRect, (long ReadAt, TaskbarEdgeGuard.NativeTaskbarLayout? Layout)>)
            typeof(TaskbarEdgeGuard).GetField("NativeLayouts", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        var original = TaskbarEdgeGuard.FullHideOwnsTaskbars;
        var existed = cache.TryGetValue(screen.Bounds, out var previous);
        try
        {
            show(fixture);
            var fixtureHandle = new WindowInteropHelper(fixture).Handle;
            var registered = new TaskbarEdgeGuard.NativeTaskbarLayout(DockEdge.Bottom, default, true, fixtureHandle);
            cache[screen.Bounds] = (Environment.TickCount64, registered);
            TaskbarEdgeGuard.FullHideOwnsTaskbars = false;
            for (var cycle = 0; cycle < 20; cycle++)
            {
                SetVisiblePixels(2, false);
                SetVisiblePixels(9, true);
                SetVisiblePixels(45, true);
                SetVisiblePixels(8, false);
            }
            TaskbarEdgeGuard.FullHideOwnsTaskbars = true;
            SetVisiblePixels(45, false);
            TaskbarEdgeGuard.FullHideOwnsTaskbars = false;
            cache[screen.Bounds] = (Environment.TickCount64, registered with { AutoHidden = false });
            SetVisiblePixels(45, false);
            cache[screen.Bounds] = (Environment.TickCount64, registered);
            fixture.Hide();
            Assert(!TaskbarEdgeGuard.AutoHiddenTaskbarOverlaps(screen, dock), "隐藏窗口不能让 Dock 一直避让");
            fixture.Close();
            Assert(!TaskbarEdgeGuard.AutoHiddenTaskbarOverlaps(screen, dock) && !cache.ContainsKey(screen.Bounds),
                "任务栏窗口失效后立即使记录过期，下次重新查询");

            void SetVisiblePixels(int pixels, bool expected)
            {
                Assert(NativeMethods.SetWindowPos(fixtureHandle, 0, x, y - pixels, 480, 48,
                    NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder), "无法移动测试窗口");
                Assert(TaskbarEdgeGuard.AutoHiddenTaskbarOverlaps(screen, dock) == expected,
                    $"非前台任务栏露出 {pixels} 像素时，避让状态应为 {expected}");
            }
        }
        finally
        {
            TaskbarEdgeGuard.FullHideOwnsTaskbars = original;
            if (existed) cache[screen.Bounds] = previous;
            else TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(screen.Bounds);
            fixture.Close();
        }
    }

    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> pumpUntil)
    {
        var input = typeof(ShellSurfaceNativeMethods).GetNestedType("Input", BindingFlags.NonPublic)!;
        Assert(Marshal.SizeOf(input) == (Environment.Is64BitProcess ? 40 : 28),
            "原生快捷键 INPUT 必须保留完整联合体尺寸");
        Assert(ShellSurfaceService.IsQuickSettingsSurface("ControlCenterRegion", "NamedContainerAutomationPeer", "ShellHost"),
            "应识别新版 Shell 的实际快速设置区域");
        Assert(ShellSurfaceService.IsQuickSettingsSurface("", "ControlCenterWindow", "ShellExperienceHost"),
            "应识别快速设置宿主窗口");
        Assert(!ShellSurfaceService.IsQuickSettingsSurface("ControlCenterRegion", "", "Example"),
            "第三方窗口不能当作系统面板打开成功");
        Assert(!ShellSurfaceService.IsQuickSettingsSurface("", "Windows.UI.Core.CoreWindow", "ShellHost"),
            "其他系统面板不能当作快速设置");
        Assert(ShellSurfaceNativeMethods.IsSystemMenu("Shell_TrayWnd", "explorer"), "原生任务栏菜单应让 Dock 让开");
        Assert(ShellSurfaceNativeMethods.IsSystemMenu("Xaml_WindowedPopupClass", "explorer"), "原生快捷菜单应让 Dock 让开");
        Assert(ShellSurfaceNativeMethods.IsSystemMenu("TopLevelWindowForOverflowXamlIsland", "explorer"), "原生托盘浮层应让 Dock 让开");
        Assert(!ShellSurfaceNativeMethods.IsSystemMenu("TopLevelWindowForOverflowXamlIsland", "Example"), "其他程序不能冒充托盘面板");
        Assert(ShellSurfaceNativeMethods.IsSystemMenu("Windows.UI.Core.CoreWindow", "StartMenuExperienceHost"), "开始菜单应让 Dock 让开");
        Assert(ShellSurfaceNativeMethods.IsSystemMenu("Windows.UI.Core.CoreWindow", "SearchHost"), "25H2 由 SearchHost 宿主开始菜单，也应让 Dock 让开");
        Assert(ShellSurfaceNativeMethods.IsStartMenuSurface("Windows.UI.Core.CoreWindow", "SearchHost"), "开始菜单确认应接受 25H2 的 SearchHost 宿主");
        Assert(ShellSurfaceNativeMethods.IsStartMenuSurface("Windows.UI.Core.CoreWindow", "ShellExperienceHost"), "开始菜单确认应接受 ShellExperienceHost 宿主");
        Assert(ShellSurfaceNativeMethods.IsStartMenuSurface("DV2ControlHost", "explorer"), "开始菜单确认应接受 explorer 的经典/第三方开始菜单宿主");
        Assert(ShellSurfaceNativeMethods.IsStartMenuSurface("OpenShellMenu.CMenuContainer", "explorer"), "开始菜单确认应接受 Open-Shell 菜单宿主");
        Assert(!ShellSurfaceNativeMethods.IsStartMenuSurface("DV2ControlHost", "Example"), "第三方进程不能冒充经典开始菜单");
        Assert(!ShellSurfaceNativeMethods.IsStartMenuSurface("Xaml_WindowedPopupClass", "SearchHost"), "非 CoreWindow 不能当作开始菜单");
        Assert(ShellSurfaceService.IsStartButton("StartButton", "ToggleButton"), "UIA 开始按钮应匹配 StartButton 标识");
        Assert(ShellSurfaceService.IsStartButton(string.Empty, "Start"), "传统开始按钮应匹配 Start 类名");
        Assert(!ShellSurfaceService.IsStartButton("SystemTrayIcon", "SystemTray.NormalButton"), "托盘按钮不能当作开始按钮");
        Assert(!ShellSurfaceService.IsStartButton("InputIndicatorButton", "Button"), "输入法按钮不能当作开始按钮");
        Assert(!ShellSurfaceNativeMethods.IsSystemMenu("Windows.UI.Core.CoreWindow", "Example"), "普通应用不能当作系统菜单");
        Assert(!ShellSurfaceNativeMethods.IsSystemMenu("Progman", "explorer"), "桌面不能触发系统菜单避让");
        Assert(ShellSurfaceService.IsQuickSettingsButton("SystemTrayIcon", "SystemTray.OmniButton", "Volume: 50%"),
            "快速设置入口应不依赖中文名称");
        Assert(ShellSurfaceService.IsQuickSettingsButton("SystemTrayIcon", "SystemTray.OmniButtonCenter", "音量 50%"),
            "应支持已验证的分段托盘按钮");
        foreach (var wrongClass in new[] { "SystemTray.OmniButtonLeft", "SystemTray.OmniButtonRight", "SystemTray.NormalButton" })
        {
            Assert(!ShellSurfaceService.IsQuickSettingsButton("SystemTrayIcon", wrongClass, "音量"),
                "不能把日历、通知或普通托盘图标当成快速设置");
        }
        Assert(!ShellSurfaceService.IsQuickSettingsButton("NotifyItemIcon", "SystemTray.OmniButton", "音量工具"),
            "第三方应用名称不能触发系统入口识别");
        Assert(ShellSurfaceService.IsInputMethodButton("InputIndicatorButton", "Button", "IME"), "支持输入指示器标识");
        Assert(!ShellSurfaceService.IsInputMethodButton("SystemTrayIcon", "SystemTray.NormalButton", "任务栏输入指示 中文模式"),
            "中英文模式图标不能当成输入法选择器");
        Assert(!ShellSurfaceService.IsInputMethodButton("NotifyItemIcon", "SystemTray.NormalButton", "任务栏输入指示工具"),
            "输入法入口不能匹配应用托盘图标");
        TestOverflowChevron();
        Assert(TaskbarCornerReveal.IsTaskbarClass("Shell_TrayWnd") && TaskbarCornerReveal.IsTaskbarClass("Shell_SecondaryTrayWnd"),
            "主副屏任务栏移动时都应立即复位两角细条");
        Assert(!TaskbarCornerReveal.IsTaskbarClass("CabinetWClass"), "资源管理器窗口移动不能触发细条复位");

        var state = new DockState
        {
            IsEnabled = true,
            VisibilityMode = DockVisibilityMode.SmartHide,
            RevealMode = DockRevealMode.HandleOnly,
            ShowLauncherButton = false
        };
        nint trayMonitor = 0;
        var trayAvailable = true;
        var dock = new IceBlueDockWindow(state)
        {
            TryOpenTrayForApplication = monitor =>
            {
                trayMonitor = monitor;
                return trayAvailable;
            }
        };
        dock.LauncherRequested += () => { };
        show(dock);
        try
        {
            TestTaskbarLayoutRefresh(dock, state, pump, pumpUntil);
            TestDockInstanceMenu(dock);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var reportResult = typeof(IceBlueDockWindow).GetMethod("ReportCommandResult", flags)!;
            var trayResult = WindowCommandResult.TrayRevealFailed("微信");
            string? commandHint = null;
            dock.CommandFailed += message => commandHint = message;
            reportResult.Invoke(dock, [trayResult]);
            Assert(trayMonitor != 0 && commandHint is null, "Dock 应以自身屏幕打开冰蓝托盘并略过提示");
            trayAvailable = false;
            reportResult.Invoke(dock, [trayResult]);
            Assert(commandHint == trayResult.Message, "独立托盘不可用时应保留原提示");

            var yieldToMenu = typeof(IceBlueDockWindow).GetMethod("YieldToSystemMenu", flags)!;
            var showDock = typeof(IceBlueDockWindow).GetMethod("ShowDock", flags)!;
            var updateForeground = typeof(IceBlueDockWindow).GetMethod("UpdateForForegroundWindow", flags)!;
            var releaseYield = typeof(IceBlueDockWindow).GetMethod("ReleaseSystemMenuYield", flags)!;
            var autoHideState = typeof(IceBlueDockWindow).GetField("_autoHide", flags)!;
            autoHideState.SetValue(dock, new DockAutoHideState());
            showDock.Invoke(dock, null);
            // With animations on the dock fades out first; with them off it steps aside at once.
            var motion = IceBlueDockWindow.Motion;
            IceBlueDockWindow.Motion = BingLan.Core.Models.MotionLevel.Off;
            try
            {
                Assert((bool)yieldToMenu.Invoke(dock, new object[] { true })! && !dock.IsVisible,
                    "关闭动画时系统菜单打开 Dock 应立即收起");
            }
            finally
            {
                IceBlueDockWindow.Motion = motion;
            }
            showDock.Invoke(dock, null);
            Assert(!dock.IsVisible, "系统菜单打开时其他显示请求不能覆盖菜单");
            Assert(!(bool)yieldToMenu.Invoke(dock, new object[] { false })! && !dock.IsVisible,
                "系统菜单关闭后应先判断当前窗口的遮挡，再决定是否显示 Dock");
            releaseYield.Invoke(dock, [true]);
            Assert(!dock.IsVisible, "系统菜单关闭后，遮挡预留区的前台应用应继续阻止 Dock 恢复");
            releaseYield.Invoke(dock, [false]);
            Assert(dock.IsVisible, "当前显示规则允许时，应恢复 Dock");

            state.AutoHideAlways = true;
            try
            {
                var autoHide = new DockAutoHideState();
                autoHide.Update(new DockAutoHideInput { WindowOverlapsDock = true },
                    DateTimeOffset.UtcNow - DockAutoHideState.HideDelay);
                autoHideState.SetValue(dock, autoHide);
                yieldToMenu.Invoke(dock, new object[] { true });
                var flashed = false;
                DependencyPropertyChangedEventHandler watchVisibility = (_, _) => flashed |= dock.IsVisible;
                dock.IsVisibleChanged += watchVisibility;
                try
                {
                    updateForeground.Invoke(dock, [new WindowInteropHelper(dock).Handle]);
                    Assert(!autoHide.IsShown && !flashed && !dock.IsVisible,
                        "系统菜单关闭后仍应智能隐藏时，Dock 不能先按旧状态显示一帧");
                }
                finally
                {
                    dock.IsVisibleChanged -= watchVisibility;
                }
            }
            finally
            {
                state.AutoHideAlways = false;
            }
            var apply = typeof(IceBlueDockWindow).GetMethod("ApplyItems", flags)!;
            var length = typeof(IceBlueDockWindow).GetMethod("ContentLengthDip", flags)!;
            var panel = (StackPanel)dock.FindName("ItemPanel");
            void Apply(params DockItem[] items) => apply.Invoke(dock, new object[] { items });

            state.ShowDesktopButton = false;
            Apply();
            var button = panel.Children.OfType<Button>().Single();
            Assert(AutomationProperties.GetName(button) == "打开 Windows 开始菜单", "空 Dock 应提供独立开始菜单入口");
            Assert(button.Tag is null, "入口不能成为可拖动应用项");
            Assert(new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is not null, "入口应支持辅助功能调用");
            Assert((double)length.Invoke(dock, null)! == DockLayoutMetrics.ContentLengthForItems(1, state.IconSize),
                "空 Dock 宽度应计入开始入口");

            state.ShowStartMenuButton = false;
            Apply();
            Assert(panel.Children.Count == 0, "关闭开关后同一应用快照也应移除入口");
            state.ShowStartMenuButton = true;

            state.ShowDesktopButton = true;
            Apply();
            var entries = panel.Children.OfType<Button>().ToList();
            Assert(entries.Count == 2
                    && AutomationProperties.GetName(entries[^1]) == "显示桌面"
                    && entries[^1].Tag is null,
                "显示桌面应跟在开始菜单之后，且不参与应用拖动");
            Assert((double)length.Invoke(dock, null)!
                    == DockLayoutMetrics.ContentLengthForItems(2, state.IconSize),
                "功能入口之间不分隔");
            state.ShowDesktopButton = false;
            Apply();
            Apply();
            Assert(panel.Children.Count == 1, "再次开启后应立即恢复入口");
            var apps = DockItemComposer.Compose(new[] { new DockPinnedApp { DisplayName = "应用", ExecutablePath = @"C:\Apps\Example.exe" } }, []);
            apply.Invoke(dock, new object[] { apps });
            Assert(panel.Children[0] is Button first && AutomationProperties.GetName(first) == "打开 Windows 开始菜单",
                "开始入口应固定在应用前面");
            Assert((double)length.Invoke(dock, null)! == DockLayoutMetrics.ContentLengthForItems(2, state.IconSize) + DockLayoutMetrics.DividerDip,
                "Dock 宽度应计入入口、应用和分隔线");

            state.ShowLauncherButton = true;
            state.ShowDesktopButton = true;
            apply.Invoke(dock, [apps]);
            Assert(panel.Children.OfType<Button>().Take(3).Select(AutomationProperties.GetName)
                .SequenceEqual(["打开 Windows 开始菜单", "打开冰蓝总览卡", "显示桌面"]),
                "三个入口应依次显示在应用左侧");
            Assert(panel.Children.OfType<Border>().Count() == 1
                && (double)length.Invoke(dock, null)! == DockLayoutMetrics.ContentLengthForItems(4, state.IconSize) + DockLayoutMetrics.DividerDip,
                "功能组与应用之间只分隔一次");
            state.ShowStartMenuButton = false;
            state.ShowLauncherButton = false;
            state.ShowDesktopButton = false;
            apply.Invoke(dock, [apps]);
            Assert(panel.Children.Count == 1 && panel.Children[0] is IceBlueDockWindow.DockItemButton { Item: not null },
                "隐藏三个入口后只显示应用，不留分隔线");

            state.ShowQuickSettingsButton = true;
            apply.Invoke(dock, [apps]);
            Assert(panel.Children[0] is Button quickSettings
                && AutomationProperties.GetName(quickSettings) == "打开 Windows 快速设置"
                && quickSettings.Tag is null
                && new ButtonAutomationPeer(quickSettings).GetPattern(PatternInterface.Invoke) is not null,
                "快速设置应是可访问的独立功能按钮，固定在应用之前");
            Assert((double)length.Invoke(dock, null)!
                    == DockLayoutMetrics.ContentLengthForItems(2, state.IconSize) + DockLayoutMetrics.DividerDip,
                "快速设置按钮应计入 Dock 宽度与分隔线");
            state.ShowQuickSettingsButton = false;
            apply.Invoke(dock, [apps]);
            Assert(panel.Children.Count == 1 && panel.Children[0] is IceBlueDockWindow.DockItemButton,
                "关闭快速设置后同一应用快照应移除按钮和分隔线");

            showDock.Invoke(dock, null);
            pump();
            TestControlCenter(dock, state, apps, panel, apply, length, pump, pumpUntil);
            TestDockWidgets(dock, state, apps, panel, apply, length, pump);
        }
        finally
        {
            dock.Close();
            pump();
        }

        TestDockTrayAvailability(pump);
        var appState = LocalStateStore.CreateDefault();
        appState.Dock.ShowStartMenuButton = false;
        var theme = ThemeRules.Export(appState, "系统入口验证", new ThemeArea(0, 0, 1920, 1080), new Version(0, 2, 25));
        Assert(!JsonSerializer.Serialize(theme).Contains("ShowStartMenuButton", StringComparison.Ordinal),
            "本机开始菜单开关不能进入主题包");
        Assert(!JsonSerializer.Serialize(theme).Contains("ShowLauncherButton", StringComparison.Ordinal),
            "本机启动面板入口开关不能进入主题包");
        Assert(!JsonSerializer.Serialize(theme).Contains("ShowDesktopButton", StringComparison.Ordinal),
            "本机“显示桌面”按钮开关不能进入主题包");
    }

    private static void TestDockWidgets(
        IceBlueDockWindow dock,
        DockState state,
        IReadOnlyList<DockItem> apps,
        Panel panel,
        MethodInfo apply,
        MethodInfo length,
        Action pump)
    {
        var services = new FakeControlCenterServices();
        var environment = (TopBarWindowTests.FakeEnvironment)services.Environment;
        dock.ControlCenterServices = services;
        state.ShowClockWidget = true;
        try
        {
            apply.Invoke(dock, [apps]);
            pump();
            FrameworkElement? Named(string name) =>
                Descendants(panel).FirstOrDefault(element => AutomationProperties.GetName(element) == name);
            Assert(Named("时间和日期") is not null, "开启后 Dock 应显示时间和日期小组件");
            Assert((double)length.Invoke(dock, null)!
                    == DockLayoutMetrics.ContentLengthForItems(apps.Count + 2, state.IconSize) + DockLayoutMetrics.DividerDip,
                "时间和日期占 2 格，计入 Dock 宽度");
            var clock = Descendants(panel).OfType<TextBlock>()
                .Any(text => text.Text == BingLan.Core.Dock.DockWidgetRules.ClockDate(DateTime.Now));
            Assert(clock, "时间和日期小组件应显示今天的日期");
            var dateText = Descendants(panel).OfType<TextBlock>()
                .First(text => text.Text == BingLan.Core.Dock.DockWidgetRules.ClockDate(DateTime.Now));
            var shownHeight = dateText.TransformToAncestor(panel)
                .TransformBounds(new Rect(0, 0, dateText.ActualWidth, dateText.ActualHeight)).Height;
            Assert(shownHeight >= dateText.ActualHeight * 0.9, "横向 Dock 的时间和日期应按原字号显示，不缩进图标格");

            environment.Weather = new WeatherSnapshot(WeatherStatus.Fresh, "杭州", 12.4, 16, 5, 62, "晴", false, DateTimeOffset.Now, null);
            state.ShowWeatherWidget = true;
            state.ShowDateWidget = true;
            state.ShowCpuWidget = true;
            state.ShowNetSpeedWidget = true;
            apply.Invoke(dock, [apps]);
            pump();
            Assert((double)length.Invoke(dock, null)!
                    == DockLayoutMetrics.ContentLengthForItems(apps.Count + 5, state.IconSize) + DockLayoutMetrics.DividerDip,
                "显示时间时不重复显示日期格，天气、CPU、网速各占 1 格");
            Assert(Named("天气：杭州 晴 12°") is not null, "天气小组件应显示城市缓存的天气");
            Assert(Named($"日期：{BingLan.Core.Dock.DockWidgetRules.ClockDate(DateTime.Now)}") is null, "同时开启时只显示时间和日期，不重复日历");
            typeof(IceBlueDockWindow).GetMethod("UpdatePerformanceWidgets", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dock, [new PerformanceSnapshot(91, 40, 190 * 1024, 2.1 * 1024 * 1024, DateTimeOffset.Now)]);
            Assert(Named("CPU：91%") is not null, "CPU 小组件应跟随共享采样");
            Assert(Descendants(panel).OfType<TextBlock>().Any(text => text.Text == "↓2.1M"), "网速小组件应显示下载速度");

            var previousEdge = state.Edge;
            var previousCenter = state.ShowControlCenterButton;
            var previousCenterOnLeft = state.ControlCenterOnLeft;
            var previousClockMode = DockWidgetRules.ClockDisplayMode(state);
            try
            {
                state.ShowControlCenterButton = true;
                foreach (var edge in new[] { DockEdge.Bottom, DockEdge.Left, DockEdge.Right })
                {
                    state.Edge = edge;
                    foreach (var leading in new[] { false, true })
                    {
                        state.ControlCenterOnLeft = leading;
                        foreach (var mode in new[] { DockClockDisplayMode.DateOnly, DockClockDisplayMode.Off,
                            DockClockDisplayMode.TimeAndDate, DockClockDisplayMode.Off })
                        {
                            DockWidgetRules.SetClockDisplayMode(state, mode);
                            dock.ApplyState();
                            Assert((Named($"日期：{DockWidgetRules.ClockDate(DateTime.Now)}") is not null) == (mode == DockClockDisplayMode.DateOnly),
                                "设置应用时应同步更新日期按钮，无须等待窗口快照或唤出隐藏的 Dock");
                            Assert((Named("时间和日期") is not null) == (mode == DockClockDisplayMode.TimeAndDate),
                                "只有时间和日期一档显示时间");
                            if (mode == DockClockDisplayMode.TimeAndDate)
                            {
                                Assert(Named("打开托盘图标") is null, "Dock 的时间旁不显示托盘入口");
                                if (edge == DockEdge.Bottom && !leading)
                                {
                                    var calendar = Descendants(panel).OfType<Button>()
                                        .Single(button => AutomationProperties.GetName(button) == "时间和日期");
                                    calendar.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    var menu = (NonActivatingPopupMenu?)typeof(IceBlueDockWindow)
                                        .GetField("_widgetMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dock);
                                    Assert(menu is { IsOpen: true }, "时间和日期按钮应打开日历浮层");
                                    pump();
                                    var items = (StackPanel)typeof(NonActivatingPopupMenu)
                                        .GetField("_itemsPanel", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(menu)!;
                                    var month = (CalendarPanel)items.Children[0];
                                    string Title() => Descendants(month).OfType<TextBlock>()
                                        .Single(text => text.Text.EndsWith('月') && text.Text.Contains('年')).Text;
                                    var firstTitle = Title();
                                    Descendants(month).OfType<Button>()
                                        .Single(button => AutomationProperties.GetName(button) == "下一月")
                                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                                    pump();
                                    Assert(Title() != firstTitle && month.ActualHeight > 0
                                        && Descendants(month).OfType<Grid>().Any(grid => grid.RowDefinitions.Count == 7),
                                        "Dock 日历与顶栏共用，可以翻月");
                                    menu!.IsOpen = false;
                                    pump();
                                }
                            }
                            Assert(Named("打开冰蓝控制中心") is not null && state.ShowControlCenterButton,
                                $"切换日期应保留控制中心：{edge}，前端={leading}");
                            Assert(panel.Children[leading ? 0 : panel.Children.Count - 1] is Button command
                                && AutomationProperties.GetName(command) == "打开冰蓝控制中心",
                                "控制中心应在更新后的 Dock 中保持指定位置");
                            if (mode == DockClockDisplayMode.DateOnly)
                            {
                                panel.UpdateLayout();
                                double CrossCenter(FrameworkElement element)
                                {
                                    var center = element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), panel);
                                    return DockEdgeRules.IsVertical(edge) ? center.X : center.Y;
                                }
                                var date = Descendants(panel).OfType<Button>()
                                    .Single(button => AutomationProperties.GetName(button).StartsWith("日期：", StringComparison.Ordinal));
                                var appIcon = Descendants(panel).OfType<IceBlueDockWindow.DockItemButton>()
                                    .SelectMany(button => Descendants(button).OfType<Image>()).First();
                                var line = CrossCenter(appIcon);
                                void OnLine(string name, FrameworkElement element) => Assert(Math.Abs(CrossCenter(element) - line) <= 0.5d,
                                    $"{name}应与程序图标在同一条中线上：{edge}，{CrossCenter(element):0.##} 与 {line:0.##}");
                                var page = (FrameworkElement)date.Content;
                                OnLine("日期", page);
                                OnLine("控制中心", Descendants(panel.Children[leading ? 0 : panel.Children.Count - 1]).OfType<Viewbox>().Single());
                                foreach (var prefix in new[] { "天气", "CPU", "网速" })
                                {
                                    OnLine(prefix, (FrameworkElement)Descendants(panel).OfType<Button>()
                                        .Single(button => AutomationProperties.GetName(button).StartsWith(prefix, StringComparison.Ordinal)).Content);
                                }
                                Assert(Math.Abs(page.ActualHeight - appIcon.Height) <= 0.5d, $"日历应与程序图标一样大：{page.ActualHeight:0.##} 与 {appIcon.Height:0.##}");
                            }
                        }
                    }
                }
            }
            finally
            {
                state.Edge = previousEdge;
                state.ShowControlCenterButton = previousCenter;
                state.ControlCenterOnLeft = previousCenterOnLeft;
                DockWidgetRules.SetClockDisplayMode(state, previousClockMode);
            }
        }
        finally
        {
            state.ShowClockWidget = false;
            state.ShowWeatherWidget = false;
            state.ShowDateWidget = false;
            state.ShowCpuWidget = false;
            state.ShowNetSpeedWidget = false;
            dock.ControlCenterServices = null;
            apply.Invoke(dock, [apps]);
        }
        Assert((double)length.Invoke(dock, null)! == DockLayoutMetrics.ContentLengthForItems(apps.Count, state.IconSize),
            "关闭小组件后 Dock 恢复原宽度");

        static IEnumerable<FrameworkElement> Descendants(DependencyObject parent)
        {
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                // A Viewbox holds its content in a plain visual, so look through those as well.
                var visual = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
                if (visual is FrameworkElement child)
                {
                    yield return child;
                }
                foreach (var nested in Descendants(visual))
                {
                    yield return nested;
                }
            }
        }
    }

    internal static void ControlCenterHover(Action<Func<bool>, string> pumpUntil)
    {
        var state = new DockState
        {
            ShowStartMenuButton = false, ShowLauncherButton = false, ShowDesktopButton = false,
            ShowControlCenterButton = true, HoverMagnification = true
        };
        var dock = new IceBlueDockWindow(state) { ControlCenterServices = new FakeControlCenterServices() };
        try
        {
            T Bind<T>(string name) where T : Delegate => typeof(IceBlueDockWindow)
                .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<T>(dock);
            var apply = Bind<Action<IReadOnlyList<DockItem>>>("ApplyItems");
            var queue = Bind<Action<double, double>>("QueueMagnificationTarget");
            var step = Bind<Action>("StepMagnification");
            var scale = Bind<Func<double>>("ReadHoverScale");
            var apps = DockItemComposer.Compose([new DockPinnedApp { ExecutablePath = @"C:\Apps\Example.exe" }], []);
            var panel = (StackPanel)dock.FindName("ItemPanel");
            foreach (var edge in new[] { DockEdge.Bottom, DockEdge.Left, DockEdge.Right })
            foreach (var leading in new[] { false, true })
            {
                state.Edge = edge;
                state.ControlCenterOnLeft = leading;
                var vertical = DockEdgeRules.IsVertical(edge);
                panel.Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal;
                apply(apps);
                panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                panel.Arrange(new Rect(panel.DesiredSize));
                double Center(UIElement element)
                {
                    var point = element.TranslatePoint(new Point(element.RenderSize.Width / 2, element.RenderSize.Height / 2), panel);
                    return vertical ? point.Y : point.X;
                }
                var command = Center(panel.Children[leading ? 0 : 2]);
                var app = Center(panel.Children[leading ? 2 : 0]);
                queue(app, 1.5d);
                queue(command, 1.5d);
                step();
                Assert(scale() == 1d, $"移到控制中心应取消尚未绘制的放大，{edge}，前端={leading}");
                queue(app, 1.5d);
                step();
                Assert(scale() > 1d, "移回相邻应用应正常放大");
                queue(command, 1.5d);
                queue(command, 1.5d);
                pumpUntil(() => scale() == 1d, $"在控制中心内移动时相邻应用应归位，{edge}，前端={leading}");
            }
        }
        finally
        {
            dock.Close();
        }
    }

    private static void TestDockTrayAvailability(Action pump)
    {
        var state = new DockState { IsEnabled = true, VisibilityMode = DockVisibilityMode.SmartHide };
        var pending = false;
        using var host = new DockHost(state, new DesktopStyleState(), () => { }, () => { },
            message => throw new InvalidOperationException(message))
        {
            IsInteractiveQa = true,
            ControlCenterServices = new FakeControlCenterServices(),
            ShouldDeferTrayClose = () => pending
        };
        host.Apply();
        pump();
        Assert(host.HasWindows && !host.HasTrayEntry, "单独开启 Dock 不提供托盘入口");
        state.ShowControlCenterButton = true;
        host.Apply();
        Assert(host.HasTrayEntry, "智能隐藏的 Dock 可以通过控制中心访问托盘");
        pending = true;
        state.ShowControlCenterButton = false;
        host.Apply();
        Assert(host.IsCloseDeferred && !host.HasTrayEntry, "关闭最后的控制中心要等待任务栏恢复，不能再次启用完全隐藏");
        state.ShowControlCenterButton = true;
        host.Apply();
        Assert(host.HasTrayEntry && !host.IsCloseDeferred, "重新开启控制中心应取消延迟关闭");
        state.IsEnabled = false;
        host.Apply();
        host.Apply();
        Assert(host.HasWindows && host.IsCloseDeferred && !host.HasTrayEntry, "恢复期间保留最后一个 Dock 窗口");
        pending = false;
        host.Apply();
        Assert(!host.HasWindows && !host.IsCloseDeferred && !host.HasTrayEntry, "恢复完成后关闭 Dock");
    }

    private static void TestControlCenter(
        IceBlueDockWindow dock,
        DockState state,
        IReadOnlyList<DockItem> apps,
        Panel panel,
        MethodInfo apply,
        MethodInfo length,
        Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        var services = new FakeControlCenterServices();
        state.ShowControlCenterButton = true;
        apply.Invoke(dock, [apps]);
        Assert(panel.Children.Count == 1, "没有服务时不显示控制中心按钮");
        dock.ControlCenterServices = services;
        apply.Invoke(dock, [apps]);
        Assert(panel.Children[^1] is Button center && AutomationProperties.GetName(center) == "打开冰蓝控制中心"
                && panel.Children.Count == 3,
            "控制中心按钮应在应用之后，中间一条分隔线");
        Assert((double)length.Invoke(dock, null)!
                == DockLayoutMetrics.ContentLengthForItems(2, state.IconSize) + DockLayoutMetrics.DividerDip,
            "控制中心按钮应计入 Dock 宽度与分隔线");

        var originalEdge = state.Edge;
        foreach (var edge in new[] { DockEdge.Bottom, DockEdge.Left, DockEdge.Right })
        {
            state.Edge = edge;
            foreach (var leading in new[] { true, false })
            {
                state.ControlCenterOnLeft = leading;
                apply.Invoke(dock, [apps]);
                Assert(panel.Children.Count == 3 && panel.Children[1] is Border
                    && panel.Children[leading ? 0 : 2] is Button command
                    && AutomationProperties.GetName(command) == "打开冰蓝控制中心"
                    && panel.Children[leading ? 2 : 0] is IceBlueDockWindow.DockItemButton
                    && (double)length.Invoke(dock, null)!
                        == DockLayoutMetrics.ContentLengthForItems(2, state.IconSize) + DockLayoutMetrics.DividerDip,
                    $"控制中心应随方向换端且只占一格：{edge}，前端={leading}");
            }
        }
        state.Edge = originalEdge;
        apply.Invoke(dock, [apps]);

        var saved = 0;
        void OnSaved() => saved++;
        dock.DockStateChanged += OnSaved;
        try
        {
            var environment = (TopBarWindowTests.FakeEnvironment)services.Environment;
            var battery = environment.ReadBatterySnapshotAsync().Result;
            var pendingBattery = new TaskCompletionSource<TopBarBatterySnapshot>();
            var pendingRadios = new TaskCompletionSource<(DockRadioState, DockRadioState)>();
            environment.BatteryReadTask = pendingBattery.Task;
            services.RadioReadTask = pendingRadios.Task;
            var menuField = typeof(IceBlueDockWindow).GetField("_openMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var button = (Button)panel.Children[^1];
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(menuField.GetValue(dock) is null && services.AudioListenerCount == 0,
                "亮度未读完时不应先弹出缺少滑块的面板");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pendingBattery.SetResult(battery);
            pump();
            Assert(menuField.GetValue(dock) is null && services.AudioListenerCount == 0,
                "等待滑块时再次点击应取消打开");
            pendingBattery = new TaskCompletionSource<TopBarBatterySnapshot>();
            environment.BatteryReadTask = pendingBattery.Task;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // The Dock refreshes its row on its own schedule, so a click can outlive its button.
            state.ShowDesktopButton = true;
            apply.Invoke(dock, [apps]);
            state.ShowDesktopButton = false;
            apply.Invoke(dock, [apps]);
            Assert(!panel.Children.Contains(button), "测试应在等待期间重建按钮");
            pumpUntil(() => menuField.GetValue(dock) is not null, "等待期间 Dock 重建按钮后仍应限时打开面板");
            var menu = menuField.GetValue(dock)!;
            var items = (StackPanel)menu.GetType().GetField("_itemsPanel", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(menu)!;
            var root = (FrameworkElement)items.Children[0];
            Assert(AutomationProperties.GetName(root) == "控制中心", "面板应放在 Dock 的弹出菜单里");
            pump();
            FrameworkElement Find(string name) =>
                Descendants(root).FirstOrDefault(element => AutomationProperties.GetName(element) == name)
                ?? throw new InvalidOperationException($"找不到“{name}”");
            Find("音量：60%");
            Assert(!Find("正在读取屏幕亮度").IsHitTestVisible && Find("外接屏 1亮度") is Slider { Value: 40 },
                "首帧应预留慢设备的轨道，并显示已经可用的滑块");
            var initialHeight = root.ActualHeight;
            pendingBattery.SetResult(battery);
            environment.BatteryReadTask = null;
            pump();
            var volumeSlider = (Slider)Find("音量");
            var builtIn = (Slider)Find("屏幕亮度");
            var external = (Slider)Find("外接屏 1亮度");
            Assert(root.ActualHeight == initialHeight && volumeSlider.Value == 60 && builtIn.Value == 70 && external.Value == 40,
                "亮度就绪时应保持首帧高度，不必等待无线状态");
            services.RadioReadTask = null;
            pendingRadios.SetResult((DockRadioState.On, services.Bluetooth));
            pump();
            Find("WLAN：Home5G");
            Assert(root.ActualHeight == initialHeight && initialHeight > 0
                && ReferenceEquals(volumeSlider, Find("音量")) && ReferenceEquals(builtIn, Find("屏幕亮度"))
                && ReferenceEquals(external, Find("外接屏 1亮度")),
                "无线状态更新不应改变面板高度或重建滑块");
            Find("打开托盘图标");
            var tiles = Descendants(root).Count(element => element is Border { CornerRadius.TopLeft: 12 });
            var pendingVolume = new TaskCompletionSource<bool>();
            environment.MasterVolumeWriteOverride = _ => pendingVolume.Task;
            volumeSlider.Value = 50;
            Find("音量：50%");
            Assert(ReferenceEquals(volumeSlider, Find("音量")), "拖动音量时应保留滑块控件");
            environment.AudioMasterPercent = 38;
            services.NotifyAudioChanged();
            pump();
            Find("音量：50%");
            pendingVolume.SetResult(true);
            pump();
            environment.MasterVolumeWriteOverride = null;
            environment.AudioMasterPercent = 72;
            services.NotifyAudioChanged();
            pump();
            Find("音量：72%");
            Assert(volumeSlider.Value == 72 && ReferenceEquals(volumeSlider, Find("音量")),
                "外部音量变化应更新原有滑块");
            environment.AudioMasterMuted = true;
            services.NotifyAudioChanged();
            pump();
            Find("音量：已静音");
            Find("取消静音");
            environment.AudioWriteSucceeds = false;
            volumeSlider.Value = 35;
            pump();
            Find("音量：已静音");
            Assert(volumeSlider.Value == 72, "音量写入失败后应回读系统实际值");
            environment.AudioWriteSucceeds = true;
            environment.AudioMasterMuted = false;
            services.NotifyAudioChanged();
            pump();
            Click(Find("蓝牙：已关闭"));
            pump();
            Assert(services.Bluetooth == DockRadioState.On && Descendants(root).Any(element => AutomationProperties.GetName(element) == "蓝牙：已开启"),
                "点蓝牙磁贴应直接切换蓝牙开关");
            Click(Find("WLAN详细设置"));
            pump();
            Assert(Descendants(root).Any(element => AutomationProperties.GetName(element) == "返回控制中心")
                    && Descendants(root).Any(element => element is TextBlock { Text: "信号 90%" }),
                "点 WLAN 应在面板里翻到 WLAN 页，而不是打开设置");
            Click(Find("连接到已保存 WLAN Office5G"));
            pump();
            Assert(environment.ConnectedWifiProfiles.SequenceEqual(["Office5G"]), "在 WLAN 页可直接连接已保存的网络");
            Click(Find("返回控制中心"));
            pump();
            Click(Find("音量详细设置"));
            pump();
            environment.AudioDefaultDeviceId = "dev-bt";
            services.NotifyAudioChanged();
            pump();
            Find("蓝牙耳机（使用中）");
            environment.AudioDefaultDeviceId = "dev-spk";
            services.NotifyAudioChanged();
            pump();
            Click(Find("切换到 蓝牙耳机"));
            pump();
            Assert(environment.SwitchedAudioDevices.SequenceEqual(["dev-bt"]), "在声音页可直接切换输出设备");
            Assert(Descendants(root).Any(element => AutomationProperties.GetName(element) == "Edge 音量"), "声音页列出应用音量");
            Click(Find("返回控制中心"));
            pump();
            Assert(environment.OpenedSettingsUris.Count == 0, "以上操作都不应打开 Windows 设置");
            Click(Find("重启"));
            pump();
            Assert(Descendants(root).Any(element => AutomationProperties.GetName(element) == "确认重启"),
                "重启要先点一次进入确认");
            Thread.Sleep(PowerConfirmStateMachine.DefaultDoubleClickGuard + TimeSpan.FromMilliseconds(80));
            Click(Find("确认重启"));
            pump();
            Assert(Descendants(root).Any(element => element is TextBlock { Text: "电源操作暂不可用。" }),
                "电源操作的结果写在面板里");
            Assert(tiles == 7, $"默认 7 个磁贴，实际 {tiles} 个");

            Click(Find("增删或排列磁贴"));
            pump();
            Click(Find("+ 冰蓝提醒静音"));
            pump();
            Click(Find("结束编辑"));
            pump();
            Click(Find("冰蓝提醒静音：已关闭"));
            pump();
            Assert(services.AlertsMuted && Descendants(root).Any(element => AutomationProperties.GetName(element) == "冰蓝提醒静音：提醒暂不弹出"),
                "提醒静音磁贴应切换冰蓝自己的提醒并更新状态");
            saved = 0;

            Click(Find("增删或排列磁贴"));
            pump();
            Click(Find("+ 锁屏"));
            pump();
            Assert(DockControlCenterRules.EffectiveSmall(state).Contains(DockControlCenterRules.Lock) && saved == 1,
                "编辑时加入的磁贴应写回 Dock 设置并保存");
            Click(Find("移除锁屏"));
            pump();
            Assert(!DockControlCenterRules.EffectiveSmall(state).Contains(DockControlCenterRules.Lock) && saved == 2,
                "编辑时移除的磁贴应写回并保存");
            var screenshot = Find("截图");
            screenshot.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(screenshot) ?? PresentationSource.FromVisual(dock)!, 0, System.Windows.Input.Key.Right)
            {
                RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent
            });
            pump();
            AssertSequence(["projection", "screenshot", "show-desktop", "dnd"], DockControlCenterRules.EffectiveSmall(state),
                "编辑时方向键应把磁贴往后挪一格并保存");
            Assert(saved == 3, "键盘排序应保存");
            Click(Find("+ 通知中心"));
            pump();
            Assert(DockControlCenterRules.EffectiveSmall(state).Contains(DockControlCenterRules.NotificationCenter)
                && saved == 4, "添加通知中心应立即保存");
            Click(Find("结束编辑"));
            pump();
            Find("通知中心");
            var popup = (NonActivatingPopupMenu)menu;
            var closed = false;
            popup.Closed += (_, _) => closed = true;
            popup.IsOpen = false;
            pumpUntil(() => closed, "控制中心关闭动画没有结束");
            Assert(services.AudioListenerCount == 0, "关闭控制中心应注销音量变化监听");
        }
        finally
        {
            dock.DockStateChanged -= OnSaved;
            DockControlCenterRules.Reset(state);
            state.ShowControlCenterButton = false;
            dock.ControlCenterServices = null;
            apply.Invoke(dock, [apps]);
        }

        static void AssertSequence(IReadOnlyList<string> expected, IEnumerable<string> actual, string message) =>
            Assert(expected.SequenceEqual(actual), $"{message}：{string.Join(",", actual)}");

        static void Click(FrameworkElement element) =>
            element.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });

        static IEnumerable<FrameworkElement> Descendants(DependencyObject parent)
        {
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
                if (child is FrameworkElement element)
                {
                    yield return element;
                }
                foreach (var nested in Descendants(child))
                {
                    yield return nested;
                }
            }
        }
    }

    internal static void ControlActivity(Action<Window> show, Action<Func<bool>, string> until)
    {
        var button = new Button { Content = "控制中心" };
        var host = new Window { Content = button, ShowActivated = false, ShowInTaskbar = false, Width = 300, Height = 80 };
        show(host);
        var menu = new NonActivatingPopupMenu(button, System.Windows.Controls.Primitives.PlacementMode.Top);
        var services = new FakeControlCenterServices();
        var environment = (TopBarWindowTests.FakeEnvironment)services.Environment;
        var panel = new DockControlCenterPanel(menu, new DockState(), services,
            new DockControlCenterPanel.Readings(services), 42, () => { }, _ => { });
        Task Invoke(string name, params object?[] args) => (Task)typeof(DockControlCenterPanel)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, args)!;
        void Finish(Task task)
        {
            until(() => task.IsCompleted, "控制中心调节结果未返回");
            task.GetAwaiter().GetResult();
        }
        try
        {
            menu.IsOpen = true;
            var delayed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            environment.MasterVolumeWriteOverride = value => value == 13 ? delayed.Task : Task.FromResult(value != 17);
            var old = Invoke("SetVolumeAsync", 13);
            Finish(Invoke("SetVolumeAsync", 65));
            delayed.SetResult(true);
            Finish(old);
            Finish(Invoke("SetVolumeAsync", 17));
            Finish(Invoke("SetBrightnessAsync", 48, null));
            Finish(Invoke("SetBrightnessAsync", 25, "External"));
            Assert(services.Feedback.All(f => f.Monitor == 42) && services.Feedback.Select(f => f.Activity).SequenceEqual(
                [new(TopBarActivityKind.Volume, 65), new(TopBarActivityKind.Brightness, 48), new(TopBarActivityKind.Brightness, 25)]),
                "不应提示失败或迟到的写入，内外屏调节都应发给操作所在屏幕");
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            environment.MasterVolumeWriteOverride = _ => pending.Task;
            var closing = Invoke("SetVolumeAsync", 90);
            menu.IsOpen = false;
            until(() => services.AudioListenerCount == 0, "菜单关闭时应解除订阅");
            pending.SetResult(true);
            Finish(closing);
            Assert(services.Feedback.Count == 3, "关闭控制中心后丢弃迟到的调节反馈");
        }
        finally { menu.IsOpen = false; host.Close(); }
    }

    private sealed class FakeControlCenterServices : IDockControlCenterServices
    {
        public ITopBarEnvironment Environment { get; } = new TopBarWindowTests.FakeEnvironment();

        private Action? _audioChanged;
        internal int AudioListenerCount => _audioChanged?.GetInvocationList().Length ?? 0;
        public IDisposable? SubscribeAudioChanges(Action changed)
        {
            _audioChanged += changed;
            return new AudioSubscription(() => _audioChanged -= changed);
        }
        internal void NotifyAudioChanged() => _audioChanged?.Invoke();
        private sealed class AudioSubscription(Action unsubscribe) : IDisposable
        {
            public void Dispose() => unsubscribe();
        }

        public bool AlertsMuted { get; private set; }

        public void SetAlertsMuted(bool muted) => AlertsMuted = muted;

        internal DockRadioState Bluetooth { get; private set; } = DockRadioState.Off;

        internal Task<(DockRadioState Wifi, DockRadioState Bluetooth)>? RadioReadTask { get; set; }

        public Task<(DockRadioState Wifi, DockRadioState Bluetooth)> ReadRadiosAsync() =>
            RadioReadTask ?? Task.FromResult((DockRadioState.On, Bluetooth));

        public Task<IReadOnlyList<ExternalMonitorBrightness>> ReadExternalMonitorsAsync() =>
            Task.FromResult<IReadOnlyList<ExternalMonitorBrightness>>([new ExternalMonitorBrightness(@"\\.\DISPLAY2", "外接屏 1", 40)]);

        internal List<(nint Monitor, TopBarActivity Activity)> Feedback { get; } = [];
        public void ReportActivity(nint monitor, TopBarActivity activity) => Feedback.Add((monitor, activity));

        internal List<(string Device, int Percent)> BrightnessWrites { get; } = [];

        public Task<bool> SetExternalBrightnessAsync(string deviceName, int percent)
        {
            BrightnessWrites.Add((deviceName, percent));
            return Task.FromResult(true);
        }

        public Task<RadioSwitchResult> SetRadioAsync(int kind, bool on)
        {
            if (kind == RadioNativeInterop.BluetoothKind) Bluetooth = on ? DockRadioState.On : DockRadioState.Off;
            return Task.FromResult(RadioSwitchResult.Done);
        }
    }

    private static void TestDockInstanceMenu(IceBlueDockWindow dock)
    {
        string[] Commands(DockItem item)
        {
            var menu = dock.BuildItemMenu(item, item.DisplayName);
            var rows = (List<Border>)typeof(NonActivatingPopupMenu)
                .GetField("_itemRows", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(menu)!;
            return rows.Select(row => AutomationProperties.GetName(row)).ToArray();
        }

        const string path = @"D:\Apps\Weixin\Weixin.exe";
        var pin = DockPinRules.CreateFromExecutable(path)!;
        var pinnedTray = DockItemComposer.Compose([pin], [], runningTrayExecutables: [path]).Single();
        var unpinnedTray = DockItemComposer.Compose([], [], runningTrayExecutables: [path]).Single();
        Assert(pinnedTray.IsRunningInBackground && unpinnedTray.TrayApp is not null, "应覆盖固定和未固定的托盘应用");
        var packaged = new DockPinnedApp { AppUserModelId = "Example_123!App", DisplayName = "示例" };
        foreach (var item in new[] { pinnedTray, unpinnedTray }.Concat(DockItemComposer.Compose([pin, packaged], [])))
        {
            var commands = Commands(item);
            Assert(commands.Count(command => command == "启动新实例") == 1 && !commands.Contains("关闭窗口"),
                "应用没有窗口时应可启动新实例，且不显示关闭窗口");
            Assert(commands.Count(command => command == "以管理员身份运行") == (item.Pinned?.ExecutablePath == path ? 1 : 0),
                "仅固定桌面程序提供管理员启动，不向未固定托盘项或打包应用提供");
        }

        var window = new TrackedWindow(1, 100, "微信", null, path, false, false);
        var single = Commands(DockItemComposer.Compose([pin], WindowGrouping.Group([window])).Single());
        Assert(single.Count(command => command == "启动新实例") == 1 && single.Contains("关闭窗口"),
            "单窗口应用应可启动新实例和关闭窗口");
        Assert(single.Count(command => command == "以管理员身份运行") == 1,
            "已运行的固定桌面程序应能从右键菜单请求管理员启动");
        var group = WindowGrouping.Group([window, window with { Handle = 2, ProcessId = 101 }]);
        var multiple = Commands(DockItemComposer.Compose([], group).Single());
        Assert(multiple.Count(command => command == "启动新实例") == 1 && multiple.Contains("关闭全部 2 个窗口"),
            "多窗口应用应只有一个启动新实例入口，并保留关闭全部窗口");
        var file = DockPinRules.CreateFromPath(@"D:\Notes.txt")!;
        Assert(!Commands(DockItemComposer.Compose([file], []).Single()).Contains("启动新实例"),
            "固定文件不应显示启动新实例");
        Assert(!Commands(DockItemComposer.Compose([file], []).Single()).Contains("以管理员身份运行")
            && !multiple.Contains("以管理员身份运行"), "固定文件和未固定窗口组不提供管理员启动");
        var recycleBin = DockPinRules.CreateFromSystemPlace("shell:RecycleBinFolder")!;
        var recycleCommands = Commands(DockItemComposer.Compose([recycleBin], []).Single());
        Assert(recycleCommands.Count(command => command == "清空回收站…") == 1
            && recycleCommands.Contains("从 Dock 取消固定")
            && !recycleCommands.Contains("以管理员身份运行"), "回收站清空须为单独命令并保留取消固定");
        foreach (var other in new[] { file, DockPinRules.CreateFromPath(@"D:\回收站", "回收站")!,
            DockPinRules.CreateFromSystemPlace("shell:MyComputerFolder")! })
        {
            Assert(!Commands(DockItemComposer.Compose([other], []).Single()).Contains("清空回收站…"),
                "其他系统入口和同名路径不应出现清空回收站命令");
        }
    }

    private static void TestTaskbarLayoutRefresh(IceBlueDockWindow dock, DockState state, Action pump,
        Action<Func<bool>, string> pumpUntil)
    {
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        // The Dock also widens when another program opens a window meanwhile; only its place counts here.
        static bool SamePlace(PixelRect a, PixelRect b) =>
            Math.Abs(a.Left + a.Right - b.Left - b.Right) <= 4 && a.Top == b.Top && a.Bottom == b.Bottom;
        var appBar = (DockAppBarController)typeof(IceBlueDockWindow)
            .GetField("_appBar", privateInstance)!.GetValue(dock)!;
        var monitor = appBar.Monitor!;
        var cache = (Dictionary<PixelRect, (long ReadAt, TaskbarEdgeGuard.NativeTaskbarLayout? Layout)>)
            typeof(TaskbarEdgeGuard).GetField("NativeLayouts", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null)!;
        var otherMonitor = new PixelRect(int.MinValue, 0, int.MinValue + 1920, 1080);
        var unrelated = (Environment.TickCount64, (TaskbarEdgeGuard.NativeTaskbarLayout?)null);
        var previous = cache.TryGetValue(otherMonitor, out var previousValue);
        var stale = new TaskbarEdgeGuard.NativeTaskbarLayout(DockEdge.Left,
            monitor.Bounds with { Right = monitor.Bounds.Left + monitor.Bounds.Width / 3 }, false);
        var hook = typeof(DockAppBarController).GetMethod("WindowProc", privateInstance)!;
        try
        {
            TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(monitor.Bounds);
            dock.ApplyState();
            var expectedBounds = appBar.Bounds;
            var nativeLayout = TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds);
            cache[otherMonitor] = unrelated;

            foreach (var message in new[] { NativeMethods.WmSettingChange,
                DockNativeMethods.WmDisplayChange, DockNativeMethods.WmDpiChanged })
            {
                cache[monitor.Bounds] = (Environment.TickCount64, stale);
                dock.ApplyState();
                Assert(!SamePlace(appBar.Bounds, expectedBounds),
                    "缓存中的旧侧边应复现 Dock 水平位置错误，普通内容重排仍复用缓存");
                hook.Invoke(appBar, [(nint)0, message,
                    message == NativeMethods.WmSettingChange ? (nint)NativeMethods.SpiSetWorkArea : (nint)0,
                    (nint)0, false]);
                // Another consumer may read the old layout before the queued work runs.
                cache[monitor.Bounds] = (Environment.TickCount64, stale);
                pump();
                Assert(SamePlace(appBar.Bounds, expectedBounds)
                    && TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds) == nativeLayout,
                    "工作区、显示器或缩放变化应在重排前刷新当前显示器的任务栏位置");
                Assert(cache[otherMonitor] == unrelated,
                    "当前显示器的布局通知不能清空其他显示器的缓存");
            }

            cache[monitor.Bounds] = (Environment.TickCount64, stale);
            var taskbarCreated = (uint)typeof(DockAppBarController)
                .GetField("_taskbarCreatedMessage", privateInstance)!.GetValue(appBar)!;
            hook.Invoke(appBar, [(nint)0, (int)taskbarCreated, (nint)0, (nint)0, false]);
            pump();
            Assert(SamePlace(appBar.Bounds, expectedBounds)
                && TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds) == nativeLayout,
                "Explorer 重建后智能隐藏 Dock 应使用新读取的原生任务栏位置");

            // A DPI transition can repeat TaskbarCreated without restarting Explorer.
            // Keep the real registration alive across the broadcast to exercise ABM_NEW.
            try
            {
                state.VisibilityMode = DockVisibilityMode.ReserveWorkArea;
                dock.ApplyState();
                pumpUntil(() => appBar.IsReserved && !appBar.IsRecovering
                    && MonitorCatalog.GetLiveWorkingArea(monitor).Bottom <= appBar.Bounds.Top,
                    "应先取得真实的 Dock 工作区预留");
                var reservedBounds = appBar.Bounds;
                var reservedWorkArea = MonitorCatalog.GetLiveWorkingArea(monitor);
                for (var i = 0; i < 2; i++)
                    hook.Invoke(appBar, [(nint)0, (int)taskbarCreated, (nint)0, (nint)0, false]);
                Assert(!appBar.IsReserved, "收到重建通知应等待重新注册");
                pumpUntil(() => appBar.IsReserved && !appBar.IsRecovering
                    && SamePlace(appBar.Bounds, reservedBounds)
                    && MonitorCatalog.GetLiveWorkingArea(monitor) == reservedWorkArea,
                    "同一 Explorer 重发通知后应恢复一份预留，不能丢失或叠加");
            }
            finally
            {
                state.VisibilityMode = DockVisibilityMode.SmartHide;
                dock.ApplyState();
            }

            if (!dock.IsVisible) dock.Show();
            var fixture = new System.Windows.Interop.WindowInteropHelper(dock).Handle;
            Assert(DockNativeMethods.GetWindowRect(fixture, out var liveRect), "应能读取已显示 Dock 的 HWND 矩形");
            var liveBounds = new PixelRect(liveRect.Left, liveRect.Top, liveRect.Right, liveRect.Bottom);
            var staleBounds = new PixelRect(monitor.Bounds.Right + 100, monitor.Bounds.Bottom + 100,
                monitor.Bounds.Right + 200, monitor.Bounds.Bottom + 200);
            cache[monitor.Bounds] = (Environment.TickCount64,
                new TaskbarEdgeGuard.NativeTaskbarLayout(DockEdge.Bottom, staleBounds, true, fixture));
            Assert(TaskbarEdgeGuard.IsVisibleTaskbarOverlapping(monitor, liveBounds),
                "Dock 让位恢复应读取当前显示器已登记窗口的实时矩形");
            Assert(!TaskbarEdgeGuard.IsVisibleTaskbarOverlapping(monitor, staleBounds),
                "缓存的布局矩形即使相交也不能阻止 Dock 恢复");
        }
        finally
        {
            TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(monitor.Bounds);
            if (previous) cache[otherMonitor] = previousValue;
            else cache.Remove(otherMonitor);
        }
    }

    private static void TestOverflowChevron()
    {
        static TrayOverflowController.TrayButtonInfo Chevron(string name, double left) =>
            new("SystemTrayIcon", "SystemTray.NormalButton", name, left, left + 24);
        static TrayOverflowController.TrayButtonInfo Pinned(double left) =>
            new("NotifyItemIcon", "SystemTray.NormalButton", "应用", left, left + 24);
        static TrayOverflowController.TrayButtonInfo Ime(double left) =>
            new("SystemTrayIcon", "SystemTray.NormalButton", "IME", left, left + 24);
        static TrayOverflowController.TrayButtonInfo Omni(double left) =>
            new("SystemTrayIcon", "SystemTray.OmniButton", "Network", left, left + 80);
        int Find(TrayOverflowController.TrayButtonInfo[] buttons, int focused, int remembered = -1) =>
            TrayOverflowController.FindOverflowChevron(buttons, focused, remembered, out _);

        Assert(Find([Pinned(100), Chevron("Show hidden icons", 60)], -1) == 1, "已验证名称应直接匹配");
        Assert(Find([Chevron("显示隐藏的图标", 60)], -1) == 0, "中文名称无需固定图标也能匹配");
        TrayOverflowController.TrayButtonInfo[] german = [Chevron("Ausgeblendete Symbole einblenden", 60), Pinned(100), Pinned(124), Ime(160), Omni(200)];
        Assert(Find(german, 0) == 0, "其他语言下 Win+B 聚焦的首个箭头应可调用");
        Assert(Find(german, 3) == -1, "焦点在输入法模式按钮上时不能调用");
        Assert(Find(german, -1) == -1, "没有焦点证据时不能按位置猜测");
        Assert(Find([Chevron("Afficher", 60), Ime(160), Omni(200)], 0) == -1, "没有固定图标时无法区分箭头与输入法按钮，应失败");
        Assert(Find([Pinned(100), Ime(160), Omni(200)], 1) == -1, "没有箭头时不能把输入法按钮当成箭头");
        Assert(Find([Chevron("رموز", 300), Pinned(200), Pinned(176)], 0) == 0, "从右到左的任务栏应同样识别");
        Assert(Find([Chevron("x", 110), Pinned(100)], 0) == -1, "与固定图标重叠的按钮不能当作箭头");
        Assert(Find(german, -1, remembered: 0) == 0, "关闭时应复用本次已调用的箭头");
        Assert(Find(german, -1, remembered: 4) == -1, "记录的元素若已不是普通托盘按钮则不能调用");

        TrayOverflowController.TrayButtonInfo[] folded =
            [Chevron("名称已变", 60) with { Glyph = '\uE971' }, Ime(160) with { Glyph = '\uE982' }, Omni(200)];
        Assert(TrayOverflowController.FindGlyphChevron(folded) == 0, "没有固定图标且名称未知时应按箭头图形识别");
        Assert(TrayOverflowController.FindGlyphChevron(folded[1..]) == -1, "输入法按钮的图形不能当作箭头");
        Assert(TrayOverflowController.FindGlyphChevron([Chevron("x", 60), Ime(160)]) == -1, "读不到图形时不能猜测");
        Assert(TrayOverflowController.FindGlyphChevron([folded[0], folded[0]]) == -1, "出现两个箭头图形时不能猜测");
        Assert(TrayOverflowController.FindGlyphChevron([Pinned(100) with { Glyph = '\uE971' }]) == -1, "应用图标不能当作箭头");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
