using BingLan.Core.Dock;

internal static class DockTaskbarCoexistenceTests
{
    internal static void HoverExpansion()
    {
        var monitor = new PixelRect(0, 0, 1920, 1080);
        var dock = new PixelRect(600, 1020, 1320, 1080);
        var expanded = new PixelRect(0, 1032, 1920, 1080);
        // No foreground identity participates: hover alone must be enough.
        Check(DockVacateRules.ShouldYieldToVisibleTaskbar(expanded, monitor, dock, DockEdge.Bottom),
            "任务栏未取得前台但实际遮挡 Dock 时仍须让位");
        foreach (var visiblePixels in new[] { 0, 2, 4, 8 })
        {
            var strip = new PixelRect(0, 1080 - visiblePixels, 1920, 1128 - visiblePixels);
            Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(strip, monitor, dock, DockEdge.Bottom),
                "收拢条不应让零边距 Dock 持续隐藏");
        }
        Check(DockVacateRules.ShouldYieldToVisibleTaskbar(
            new PixelRect(0, 1071, 1920, 1119), monitor, dock, DockEdge.Bottom),
            "任务栏滑动到收拢阈值之外时开始让位");
        Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(expanded, monitor, dock, DockEdge.Bottom,
            silentTrayBootstrapActive: true), "静默托盘初始化不得造成闪避");
        Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(expanded, monitor,
            dock with { Top = 960, Bottom = 1020 }, DockEdge.Bottom),
            "常显任务栏与 Dock 并排时不应隐藏 Dock");
        Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(expanded, monitor,
            new PixelRect(0, 300, 68, 900), DockEdge.Bottom),
            "底部任务栏不遮挡侧边 Dock 时不得让位");
        Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(default, monitor, dock, DockEdge.Bottom),
            "失效窗口矩形不应产生遮挡");
    }

    internal static void MonitorsAndEdges()
    {
        // Negative screen coordinates and native pixel dimensions cover mixed-DPI geometry.
        var monitor = new PixelRect(-2560, -1440, 0, 0);
        var dock = new PixelRect(-1800, -102, -700, 0);
        var expanded = new PixelRect(-2560, -72, 0, 0);
        Check(DockVacateRules.ShouldYieldToVisibleTaskbar(expanded, monitor, dock, DockEdge.Bottom),
            "负坐标副屏上的任务栏按本屏实时像素让位");
        Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(new PixelRect(0, -72, 1920, 0),
            monitor, dock, DockEdge.Bottom), "相邻屏幕任务栏不能抑制本屏 Dock");
        (DockEdge Edge, PixelRect Bar, PixelRect Strip, PixelRect Dock)[] cases =
        [
            (DockEdge.Top, new(-2560, -1440, 0, -1368), new(-2560, -1504, 0, -1432),
                new(-1800, -1440, -700, -1338)),
            (DockEdge.Left, new(-2560, -1440, -2488, 0), new(-2624, -1440, -2552, 0),
                new(-2560, -1100, -2458, -300)),
            (DockEdge.Right, new(-72, -1440, 0, 0), new(-8, -1440, 64, 0),
                new(-102, -1100, 0, -300))
        ];
        foreach (var item in cases)
        {
            Check(DockVacateRules.ShouldYieldToVisibleTaskbar(item.Bar, monitor, item.Dock, item.Edge),
                "四边展开均应按实际相交让位");
            Check(!DockVacateRules.ShouldYieldToVisibleTaskbar(item.Strip, monitor, item.Dock, item.Edge),
                "四边收拢条均不应阻止唤出");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
