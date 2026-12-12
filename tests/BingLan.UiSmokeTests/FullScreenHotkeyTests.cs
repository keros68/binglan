using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using BingLan.App;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

internal static class FullScreenHotkeyTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    // FullScreenWatcher deliberately excludes the host process's own windows.
    internal static int RunProbe(Application app)
    {
        app.ShutdownMode = ShutdownMode.OnMainWindowClose;
        return app.Run(new Window
        {
            Title = "冰蓝全屏快捷键测试窗口",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = 320,
            Height = 240
        });
    }

    internal static void Run(Action pump, Action<Func<bool>, string> until)
    {
        var monitors = MonitorCatalog.GetAll();
        var gameMonitor = monitors.First();
        var cursorMonitor = monitors.Last();
        var bounds = gameMonitor.Bounds;
        var cursorBounds = cursorMonitor.Bounds;
        Console.WriteLine($"{monitors.Count} 块显示器，前台窗口 {gameMonitor.Label}，指针 {cursorMonitor.Label}");

        var temp = Directory.CreateTempSubdirectory("BingLan-fullscreen-hotkeys-");
        var state = new AppState { OnboardingCompleted = true };
        state.Hotkeys.Launcher = "Ctrl+Alt+Shift+F9";
        state.Hotkeys.PeekFileBoxes = "Ctrl+Alt+Shift+F10";
        new LocalStateStore(temp.FullName).Save(state);
        var previousForeground = DockNativeMethods.GetForegroundWindow();
        Check(DockNativeMethods.GetCursorPos(out var originalCursor), "无法读取测试前的鼠标位置");

        using var probe = Process.Start(new ProcessStartInfo(
            Path.Combine(AppContext.BaseDirectory, "BingLan.UiSmokeTests.exe"), "--fullscreen-hotkey-probe")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        WidgetCoordinator? coordinator = null;
        FileBoxWindow? box = null;
        try
        {
            coordinator = new WidgetCoordinator(interactiveQa: true, dataDirectory: temp.FullName);
            var hotkeys = Field<GlobalHotkeyHost>(coordinator, "_hotkeys");
            var peek = Field<DesktopPeekController>(coordinator, "_peek");
            var preferences = Field<AppState>(coordinator, "_state").LauncherPreferences;
            box = new FileBoxWindow(new FileBoxState()) { CanClose = true };
            Field<List<WidgetWindowBase>>(coordinator, "_windows").Add(box);
            box.Show();
            GlobalHotkeyKind? received = null;
            hotkeys.HotkeyPressed += kind => received = kind;
            hotkeys.Sync(state.Hotkeys, launcherEnabled: true, cleanDesktopEnabled: false);
            Check(hotkeys.IsRegistered(GlobalHotkeyKind.Launcher) && hotkeys.IsRegistered(GlobalHotkeyKind.PeekFileBoxes),
                "测试快捷键被占用");

            until(() => { probe.Refresh(); return probe.MainWindowHandle != 0; }, "全屏测试窗口未启动");
            var hwnd = probe.MainWindowHandle;
            var work = DockAppBarController.GetLiveWorkingArea(gameMonitor);
            if (!BingLan.Core.Dock.DockVacateRules.CoversMonitor(work, bounds))
            {
                Check(NativeMethods.SetWindowPos(hwnd, 0, work.Left, work.Top, work.Width, work.Height,
                    NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate), "无法铺满工作区");
                TopBarWindowTests.ForceForeground(hwnd);
                until(() => DockNativeMethods.GetForegroundWindow() == hwnd
                    && DockNativeMethods.GetWindowRect(hwnd, out var frame)
                    && frame.Left == work.Left && frame.Top == work.Top
                    && frame.Right == work.Right && frame.Bottom == work.Bottom, "无边框窗口尚未铺满工作区");
                Check(!FullScreenWatcher.IsGameLikeFullScreen(hwnd, gameMonitor.MonitorHandle),
                    "普通无边框窗口只铺满工作区时不能拦截 Dock 点击");
                Console.WriteLine("通过：跨进程无边框窗口铺满工作区时保留 Dock 点击");
            }
            else
            {
                Console.WriteLine("工作区与显示器等大，无法区分仅覆盖工作区的窗口");
            }
            Check(NativeMethods.SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate), "无法设置测试窗口全屏");
            until(() => FullScreenWatcher.IsFullScreen(hwnd, excludeMaximized: true), "测试窗口未覆盖整个显示器");
            TopBarWindowTests.ForceForeground(hwnd);
            until(() => DockNativeMethods.GetForegroundWindow() == hwnd, "测试窗口未获得前台焦点");
            Check(FullScreenWatcher.IsGameLikeFullScreen(hwnd, gameMonitor.MonitorHandle),
                "同一无边框窗口进入真正全屏后应保护 Dock 点击");
            var cursorX = cursorBounds.Left + cursorBounds.Width / 2;
            var cursorY = cursorBounds.Top + cursorBounds.Height / 2;
            Press(GlobalHotkeyKind.Launcher, Key.F9);
            // Verify the path that would minimize other windows only after testing the shared guard.
            preferences.BackdropMode = LauncherBackdropMode.ShowDesktop;
            Press(GlobalHotkeyKind.Launcher, Key.F9);
            Press(GlobalHotkeyKind.PeekFileBoxes, Key.F10);

            // Start the real watcher only after the key-delivery checks; it unregisters
            // business hotkeys when the foreground is full-screen.
            coordinator.Start();
            TopBarWindowTests.ForceForeground(hwnd);
            until(() => coordinator.GameMode == GameModeStatus.Automatic, "启动时已有全屏窗口应自动开启免打扰");
            coordinator.ToggleGameMode();
            Check(coordinator.GameMode == GameModeStatus.PausedForFullScreen, "应允许本次退出全屏免打扰");
            var watcher = Field<FullScreenWatcher>(coordinator, "_fullScreenWatcher");
            watcher.RefreshNow();
            Check(coordinator.GameMode == GameModeStatus.PausedForFullScreen, "刷新不能覆盖本次退出");
            SetProbeFullScreen(false);
            until(() => coordinator.GameMode == GameModeStatus.Off, "全屏结束应清除本次暂停");
            SetProbeFullScreen(true);
            until(() => coordinator.GameMode == GameModeStatus.Automatic, "再次进入全屏应自动开启");
            var exitAutomatic = Field<TrayMenuItem>(coordinator, "_gameModeMenuItem").Click
                ?? throw new InvalidOperationException("自动免打扰菜单应提供退出操作");
            Check(!hotkeys.IsRegistered(GlobalHotkeyKind.Launcher), "游戏保持前台时应让出快捷键");
            SetProbeFullScreen(false);
            until(() => coordinator.GameMode == GameModeStatus.Off && hotkeys.IsRegistered(GlobalHotkeyKind.Launcher),
                "退出全屏应恢复快捷键并关闭自动免打扰");
            exitAutomatic();
            Check(coordinator.GameMode == GameModeStatus.Off, "过期的退出菜单不能开启手动免打扰");
            coordinator.SetAutomaticGameMode(false);
            SetProbeFullScreen(true);
            watcher.RefreshNow();
            Check(coordinator.GameMode == GameModeStatus.Off, "关闭自动开关后不能自动进入游戏模式");
            coordinator.SetAutomaticGameMode(true);
            Check(coordinator.GameMode == GameModeStatus.Automatic, "在全屏期间打开自动开关应立即生效");
            SetProbeFullScreen(false);
            until(() => coordinator.GameMode == GameModeStatus.Off, "退出全屏应恢复桌面");
            Console.WriteLine("通过：全屏自动免打扰、临时退出、再次全屏及快捷键恢复");

            void SetProbeFullScreen(bool full)
            {
                Check(NativeMethods.SetWindowPos(hwnd, 0, bounds.Left, bounds.Top,
                    full ? bounds.Width : 480, full ? bounds.Height : 320,
                    NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate), "测试窗口调整尺寸失败");
                TopBarWindowTests.ForceForeground(hwnd);
                until(() => DockNativeMethods.GetForegroundWindow() == hwnd
                    && FullScreenWatcher.IsGameLikeFullScreen(hwnd, gameMonitor.MonitorHandle) == full,
                    "测试窗口尚未切换全屏状态");
            }

            void Press(GlobalHotkeyKind kind, Key key)
            {
                Check(SetCursorPos(cursorX, cursorY) && DockNativeMethods.GetCursorPos(out var cursor)
                    && cursor.X >= cursorBounds.Left && cursor.X < cursorBounds.Right
                    && cursor.Y >= cursorBounds.Top && cursor.Y < cursorBounds.Bottom,
                    "鼠标未进入指定显示器");
                Check(DockNativeMethods.GetForegroundWindow() == hwnd
                    && FullScreenWatcher.IsFullScreen(hwnd, excludeMaximized: true), "测试前窗口已失焦或退出全屏");
                received = null;
                Check(ShellSurfaceNativeMethods.SendChord([0x11, 0x12, 0x10], (ushort)KeyInterop.VirtualKeyFromKey(key)),
                    $"无法发送 {key}");
                until(() => received == kind, $"冰蓝未收到 {kind} 快捷键");
                pump();
                Check(Field<LauncherPanelWindow?>(coordinator, "_launcherPanel") is null && !peek.IsActive
                    && !DockNativeMethods.IsIconic(hwnd) && DockNativeMethods.GetForegroundWindow() == hwnd,
                    $"{kind} 唤出了面板、最小化测试窗口或改变了前台焦点");
            }
        }
        finally
        {
            if (coordinator is not null)
            {
                Field<DesktopPeekController>(coordinator, "_peek").End(restoreForeground: false);
                coordinator.Dispose();
            }
            box?.Close();
            if (!probe.HasExited && (!probe.CloseMainWindow() || !probe.WaitForExit(2000)))
            {
                probe.Kill();
                probe.WaitForExit(2000);
            }
            SetCursorPos(originalCursor.X, originalCursor.Y);
            if (previousForeground != 0 && DockNativeMethods.IsWindow(previousForeground))
            {
                TopBarWindowTests.ForceForeground(previousForeground);
            }
            pump();
            temp.Delete(recursive: true);
        }
    }

    private static T Field<T>(WidgetCoordinator coordinator, string name) =>
        (T)typeof(WidgetCoordinator).GetField(name, Private)!.GetValue(coordinator)!;

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
