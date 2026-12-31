using BingLan.Core.Dock;

internal static class DockWindowTransferTests
{
    internal static void Run()
    {
        var source = new PixelRect(200, 100, 1000, 700);
        var negativeScreenWork = new PixelRect(-1920, 40, 0, 1080);
        var landing = DockWindowTransferRules.Landing(source, 96, negativeScreenWork, 144, -900, 300);
        Check(landing is { Width: 1200, Height: 900 }, "跨 100% 到 150% 屏幕应保持 DIP 大小");
        Check(landing!.Value.Left >= negativeScreenWork.Left && landing.Value.Right <= negativeScreenWork.Right
            && landing.Value.Top >= negativeScreenWork.Top && landing.Value.Bottom <= negativeScreenWork.Bottom,
            "负坐标与任务栏占用不得让目标窗口越过工作区");
        var smallWork = new PixelRect(2560, -700, 3200, -300);
        var clamped = DockWindowTransferRules.Landing(source, 96, smallWork, 192, 3199, -301)!.Value;
        Check(clamped == smallWork, "小屏或高 DPI 下应将窗口大小和落点一起限制到目标工作区");
        Check(DockWindowTransferRules.Landing(default, 96, smallWork, 96, 0, 0) is null
            && DockWindowTransferRules.Landing(source, 0, smallWork, 96, 0, 0) is null
            && DockWindowTransferRules.Landing(source, 96, default, 96, 0, 0) is null,
            "失效窗口、DPI 或已移除的工作区必须拒绝移动");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
