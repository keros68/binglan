using BingLan.App.Dock;
using BingLan.App.Windows;
using BingLan.Core.Dock;

internal static class LauncherPanelPlacementTests
{
    // Monitor selection is pure and does not create windows or inject input.
    internal static void Run()
    {
        var primary = new MonitorSnapshot(1, "primary", new PixelRect(0, 0, 2560, 1600),
            new PixelRect(0, 0, 2560, 1540), true, 144);
        var portrait = new MonitorSnapshot(2, "portrait", new PixelRect(-1080, -300, 0, 1620),
            new PixelRect(-1080, -300, 0, 1580), false, 96);
        var right = new MonitorSnapshot(3, "right", new PixelRect(2560, 0, 6400, 2160),
            new PixelRect(2560, 0, 6400, 2100), false, 192);
        MonitorSnapshot[] monitors = [primary, portrait, right];

        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor(monitors, portrait, 0), portrait),
            "首次打开应使用入口所在屏幕");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor(monitors, primary, 2), portrait),
            "主屏打开后移至左侧竖屏，重排应使用当前屏及其 DPI");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor(monitors, portrait, 3), right),
            "连续跨屏移动后应使用最新屏幕，而非打开屏幕");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor(monitors, portrait, 1), primary),
            "从副屏移回主屏后应使用主屏");
        var changedDpi = portrait with { Dpi = 120 };
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor([primary, changedDpi], portrait, 2), changedDpi),
            "缩放更改后应使用最新屏幕快照");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor([primary], portrait, 2), primary),
            "当前屏幕断开后应回到可用屏幕");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor(monitors, portrait, 99), portrait),
            "当前屏幕查询失效时应保留可用的初始屏幕");
        Check(ReferenceEquals(LauncherPanelWindow.ResolvePanelMonitor([], portrait, 0), portrait),
            "枚举暂时失败时应保留初始屏幕快照");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
