using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.SmokeTests;

internal static class FileBoxOverlapTests
{
    internal static void Run()
    {
        var topId = Guid.NewGuid();
        var bottomId = Guid.NewGuid();

        // 1. 两个都折叠时不互相遮挡
        var bothCollapsed = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 148), isCollapsed: true, recency: 10),
            Entry(bottomId, null, new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5)
        ]);
        Assert(bothCollapsed.Count == 0, "折叠态收纳盒不应触发遮挡隐藏");

        // 2. 上方收纳盒展开并覆盖下方折叠盒 -> 下方盒临时隐藏
        var coveredCollapsed = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20),
            Entry(bottomId, null, new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5)
        ]);
        Assert(coveredCollapsed.Count == 1 && coveredCollapsed.Contains(bottomId),
            "上方收纳盒展开覆盖下方收纳盒时，下方收纳盒应临时隐藏");

        // 3. 上方收纳盒收起后 -> 下方盒恢复
        var restored = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 148), isCollapsed: true, recency: 20),
            Entry(bottomId, null, new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5)
        ]);
        Assert(restored.Count == 0, "上方收纳盒收起后下方收纳盒应恢复可见");

        // 4. 两个展开盒连续展开且重叠 -> 后展开者优先，绝不同时消失
        var twoExpanded = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 10),
            Entry(bottomId, null, new PixelRect(100, 180, 460, 480), isCollapsed: false, recency: 30)
        ]);
        Assert(twoExpanded.Count == 1 && twoExpanded.Contains(topId) && !twoExpanded.Contains(bottomId),
            "两个展开盒重叠时应仅隐藏较早展开者，不能双双消失");

        // 5. 微小边缘擦碰（小于阈值）不误隐藏
        var tinyTouch = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20),
            Entry(bottomId, null, new PixelRect(100, 396, 460, 444), isCollapsed: true, recency: 5)
        ]);
        Assert(tinyTouch.Count == 0, "仅 4px 边缘接触不应误触发遮挡隐藏");

        // 6. 不同屏幕上的收纳盒坐标即使相交也互不影响
        var differentScreens = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, "DISPLAY_A", new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20),
            Entry(bottomId, "DISPLAY_B", new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5)
        ]);
        Assert(differentScreens.Count == 0, "不同显示器的收纳盒不应互相遮挡隐藏");

        // 7. 正在交互中的目标盒（IsEligibleTarget = false）或拖动中的展开盒（IsEligibleOccluder = false）不触发隐藏
        var draggingOccluder = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20, eligibleOccluder: false),
            Entry(bottomId, null, new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5)
        ]);
        Assert(draggingOccluder.Count == 0, "拖动中的展开盒不应遮挡隐藏目标盒（保留合并投放视野）");

        var interactingTarget = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20),
            Entry(bottomId, null, new PixelRect(100, 160, 460, 208), isCollapsed: true, recency: 5, eligibleTarget: false)
        ]);
        Assert(interactingTarget.Count == 0, "正在交互或设置选中的目标盒不应被突然隐藏");

        // 8. 高 DPI（150%）下阈值按 DPI 缩放
        var highDpiBelowThreshold = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20, dpi: 1.5),
            Entry(bottomId, null, new PixelRect(100, 386, 460, 458), isCollapsed: true, recency: 5, dpi: 1.5)
        ]);
        Assert(highDpiBelowThreshold.Count == 0, "150% 缩放下 14px 重叠低于 18px 阈值，不应误触发");

        var highDpiAboveThreshold = FileBoxOverlapRules.ResolveOccludedBoxIds(
        [
            Entry(topId, null, new PixelRect(100, 100, 460, 400), isCollapsed: false, recency: 20, dpi: 1.5),
            Entry(bottomId, null, new PixelRect(100, 380, 460, 452), isCollapsed: true, recency: 5, dpi: 1.5)
        ]);
        Assert(highDpiAboveThreshold.Count == 1 && highDpiAboveThreshold.Contains(bottomId),
            "150% 缩放下 20px 重叠达到阈值应触发遮挡隐藏");

        // 9. 普通桌面卡片被展开收纳盒遮挡规则（WidgetOcclusionRules）：要求达到最小重叠且覆盖面积 >= 50%
        var boxRect = new PixelRect(100, 100, 460, 400);
        Assert(!WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(500, 100, 700, 300), 1d, 1d),
            "不相交的卡片不应隐藏");
        Assert(!WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(400, 100, 600, 300), 1d, 1d),
            "仅覆盖 30% 面积的擦边卡片不应隐藏");
        Assert(WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(360, 100, 560, 300), 1d, 1d),
            "覆盖面积达到 50% 的卡片应暂时隐藏");
        Assert(!WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(448, 100, 468, 110), 1d, 1d),
            "重叠高度低于最小阈值时不应隐藏");
        Assert(WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(200, 200, 220, 210), 1d, 1d),
            "完全落入收纳盒内的小尺寸卡片（100% 覆盖）应隐藏");
        Assert(!WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(100, 100, 100, 200), 1d, 1d),
            "零面积卡片不应判定为覆盖");
        Assert(WidgetOcclusionRules.IsCoveredByExpandedBox(boxRect, new PixelRect(200, 150, 400, 350), double.NaN, 0d),
            "异常 DPI 参数回退 1x 缩放且不抛异常");
    }

    private static FileBoxOverlapEntry Entry(
        Guid id,
        string? screenKey,
        PixelRect bounds,
        bool isCollapsed,
        long recency,
        bool eligibleOccluder = true,
        bool eligibleTarget = true,
        double dpi = 1d) =>
        new(id, screenKey, bounds, dpi, dpi, isCollapsed, eligibleOccluder && !isCollapsed, eligibleTarget, recency);

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
