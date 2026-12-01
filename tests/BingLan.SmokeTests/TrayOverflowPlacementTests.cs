using BingLan.Core.Dock;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

internal static class TrayOverflowPlacementTests
{
    public static void Run()
    {
        TestBuildAndBoundsGates();
        TestDwmExtendedFrameRightAlignedBelow();
        TestLeftAlignedAndHorizontalClamping();
        TestVerticalFlipAndShowAtBottom();
        TestNegativeSecondaryMonitorCoordinates();
        TestTightWorkAreaAdaptiveMarginAndStaleDwmFrame();
        TestCrossMonitorResizeReclampRule();
    }

    private static void TestBuildAndBoundsGates()
    {
        Assert(TrayOverflowPlacementRules.IsSupportedWindowsBuild(22000), "Windows 11 初始 Build 22000 应支持重定位");
        Assert(TrayOverflowPlacementRules.IsSupportedWindowsBuild(26300), "Windows 11 更高 Build 应支持重定位");
        Assert(!TrayOverflowPlacementRules.IsSupportedWindowsBuild(19045), "Windows 10 Build 19045 不应启用 Win11 重定位");

        Assert(TrayOverflowPlacementRules.IsValidOverflowBounds(new PixelRect(0, 0, 351, 101)), "正常折叠区尺寸有效");
        Assert(!TrayOverflowPlacementRules.IsValidOverflowBounds(new PixelRect(0, 0, 0, 0)), "零尺寸窗口不可移动");
        Assert(!TrayOverflowPlacementRules.IsValidOverflowBounds(new PixelRect(10, 10, 30, 30)), "过小的未布局窗口不可移动");
    }

    private static void TestDwmExtendedFrameRightAlignedBelow()
    {
        // Simulates a Win11 XAML overflow window with 8px invisible DWM shadow padding on left/top.
        var workArea = new PixelRect(0, 48, 2560, 1600);
        var anchor = new PixelRect(2380, 6, 2440, 42);
        var outer = new PixelRect(1674, 1419, 2041, 1536);
        var extended = new PixelRect(1682, 1427, 2033, 1528); // 351x101 visible, padLeft=8, padTop=8

        var placement = TrayOverflowPlacementRules.Compute(
            anchor, outer, extended, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: true);

        Assert(!placement.PlacedAbove, "顶栏在顶部时应优先放到下方");
        Assert(placement.ExpectedVisible == new PixelRect(2089, 48, 2440, 149),
            $"右对齐可见区域应紧贴锚点右边与下方间距，实际={placement.ExpectedVisible}");
        Assert(placement.OuterX == 2081 && placement.OuterY == 40,
            $"外框坐标应补偿 DWM 阴影内边距 (8,8)，实际=({placement.OuterX},{placement.OuterY})");
    }

    private static void TestLeftAlignedAndHorizontalClamping()
    {
        var workArea = new PixelRect(0, 40, 1920, 1080);
        var outer = new PixelRect(100, 100, 450, 220); // 350x120

        // Left-aligned button near left screen edge clamps to workArea.Left + margin
        var leftAnchor = new PixelRect(2, 4, 60, 34);
        var leftPlaced = TrayOverflowPlacementRules.Compute(
            leftAnchor, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: false);
        Assert(leftPlaced.ExpectedVisible.Left == 8 && leftPlaced.OuterX == 8,
            $"左边缘应夹紧到工作区左边距 8，实际={leftPlaced.ExpectedVisible.Left}");

        // Right-aligned button too far left still clamps to minX instead of going off-screen left
        var nearLeftRightAligned = new PixelRect(20, 4, 90, 34);
        var clampedLeft = TrayOverflowPlacementRules.Compute(
            nearLeftRightAligned, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: true);
        Assert(clampedLeft.ExpectedVisible.Left == 8, "右对齐超出左边界时必须夹紧到左边距");

        // Left-aligned button near right screen edge clamps to workArea.Right - margin - width
        var rightAnchor = new PixelRect(1850, 4, 1915, 34);
        var clampedRight = TrayOverflowPlacementRules.Compute(
            rightAnchor, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: false);
        Assert(clampedRight.ExpectedVisible.Right == 1912,
            $"超出右边界时应夹紧到工作区右边距，实际 Right={clampedRight.ExpectedVisible.Right}");
    }

    private static void TestVerticalFlipAndShowAtBottom()
    {
        var workArea = new PixelRect(0, 0, 1920, 1040);
        var outer = new PixelRect(0, 0, 320, 160);

        // TopBar at bottom (ShowAtBottom = true) -> prefers above
        var bottomAnchor = new PixelRect(1800, 1044, 1880, 1076);
        var above = TrayOverflowPlacementRules.Compute(
            bottomAnchor, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: true, alignRight: true);
        Assert(above.PlacedAbove, "底栏模式应优先向屏幕上方展开");
        Assert(above.ExpectedVisible.Bottom == 1038 && above.ExpectedVisible.Top == 878,
            $"底栏向上展开坐标应为 Top=878 Bottom=1038，实际={above.ExpectedVisible}");

        // Even with preferAbove=false, if anchor is near bottom edge with no room below, flip above
        var flippedAbove = TrayOverflowPlacementRules.Compute(
            bottomAnchor, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: true);
        Assert(flippedAbove.PlacedAbove && flippedAbove.ExpectedVisible.Bottom == 1038,
            "下方空间不足时应自动翻转到上方");

        // With preferAbove=true, if anchor is near top edge with no room above, flip below
        var topAnchor = new PixelRect(1800, 4, 1880, 36);
        var flippedBelow = TrayOverflowPlacementRules.Compute(
            topAnchor, outer, null, workArea, gapPx: 6, marginPx: 8, preferAbove: true, alignRight: true);
        Assert(!flippedBelow.PlacedAbove && flippedBelow.ExpectedVisible.Top == 42,
            "上方空间不足时应自动翻转到下方");
    }

    private static void TestNegativeSecondaryMonitorCoordinates()
    {
        // Secondary monitor located to the left and slightly above primary monitor.
        var workArea = new PixelRect(-1920, -200, 0, 880);
        var anchor = new PixelRect(-120, -196, -40, -164);
        var outer = new PixelRect(1680, 1400, 2000, 1520); // 320x120
        var extended = new PixelRect(1686, 1404, 1994, 1516); // 308x112, pad=(6,4)

        var placement = TrayOverflowPlacementRules.Compute(
            anchor, outer, extended, workArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: true);

        Assert(!placement.PlacedAbove, "负坐标副屏顶栏应展开在下方");
        Assert(placement.ExpectedVisible == new PixelRect(-348, -158, -40, -46),
            $"负坐标副屏可见区域计算错误，实际={placement.ExpectedVisible}");
        Assert(placement.OuterX == -354 && placement.OuterY == -162,
            $"负坐标副屏外框补偿错误，实际=({placement.OuterX},{placement.OuterY})");
    }

    private static void TestTightWorkAreaAdaptiveMarginAndStaleDwmFrame()
    {
        // Work area 0..800 with 796px wide popup and 8px nominal margin must shrink margin
        // so the popup stays inside 0..800 instead of overflowing to Right=804.
        var tightWorkArea = new PixelRect(0, 0, 800, 200);
        var anchor = new PixelRect(740, 0, 800, 32);
        var outer = new PixelRect(0, 0, 796, 196);
        var placed = TrayOverflowPlacementRules.Compute(
            anchor, outer, null, tightWorkArea, gapPx: 4, marginPx: 8, preferAbove: false, alignRight: true);
        Assert(placed.ExpectedVisible.Left >= tightWorkArea.Left && placed.ExpectedVisible.Right <= tightWorkArea.Right,
            $"窄工作区下水平坐标不得超出工作区，实际={placed.ExpectedVisible}");
        Assert(placed.ExpectedVisible.Top >= tightWorkArea.Top && placed.ExpectedVisible.Bottom <= tightWorkArea.Bottom,
            $"矮工作区下纵向坐标不得超出工作区，实际={placed.ExpectedVisible}");

        // Stale DWM extended frame still reporting primary-monitor coordinates while outerWindow
        // is already on a negative secondary monitor must be ignored rather than creating a huge offset.
        var secondaryWorkArea = new PixelRect(-1920, 0, 0, 1080);
        var secondaryAnchor = new PixelRect(-120, 4, -40, 36);
        var secondaryOuter = new PixelRect(-500, 500, -180, 620);
        var stalePrimaryDwm = new PixelRect(1680, 1400, 2000, 1520);
        var safePlaced = TrayOverflowPlacementRules.Compute(
            secondaryAnchor, secondaryOuter, stalePrimaryDwm, secondaryWorkArea, gapPx: 6, marginPx: 8, preferAbove: false, alignRight: true);
        Assert(safePlaced.OuterX == safePlaced.ExpectedVisible.Left && safePlaced.OuterY == safePlaced.ExpectedVisible.Top,
            $"跨屏异常 DWM 扩展框应被忽略并回退外框，实际 Outer=({safePlaced.OuterX},{safePlaced.OuterY}) Vis={safePlaced.ExpectedVisible}");
    }

    private static void TestCrossMonitorResizeReclampRule()
    {
        var initial = new PixelRect(100, 100, 451, 201); // 351x101
        Assert(!TrayOverflowPlacementRules.ShouldReclampAfterResize(initial, new PixelRect(200, 50, 551, 151)),
            "仅位置变化而宽高不变时不需要重夹紧");
        Assert(TrayOverflowPlacementRules.ShouldReclampAfterResize(initial, new PixelRect(200, 50, 434, 151)),
            "跨屏 DPI 缩放导致宽度变化时应触发一次重夹紧");
        Assert(TrayOverflowPlacementRules.ShouldReclampAfterResize(initial, new PixelRect(200, 50, 551, 180)),
            "高度变化时应触发一次重夹紧");
        Assert(!TrayOverflowPlacementRules.ShouldReclampAfterResize(initial, new PixelRect(200, 50, 210, 60)),
            "无效过小尺寸不得触发重夹紧");

        var workArea = new PixelRect(0, 0, 2560, 1600);
        var expected = new PixelRect(2000, 48, 2351, 149);
        Assert(TrayOverflowPlacementRules.IsNearTarget(new PixelRect(2005, 50, 2356, 151), expected, workArea),
            "容差内且在工作区内的目标位置应判定为已就位");
        Assert(!TrayOverflowPlacementRules.IsNearTarget(new PixelRect(1680, 1420, 2031, 1521), expected, workArea),
            "停留在原任务栏位置时必须判定为未就位");
        Assert(!TrayOverflowPlacementRules.IsNearTarget(
                new PixelRect(22, 10, 818, 130), new PixelRect(2, 10, 798, 130), new PixelRect(0, 0, 800, 600)),
            "即便左上角在 24px 容差内，只要越出工作区右边界也必须判定为未就位");
        Assert(TrayOverflowPlacementRules.ShouldReclampAfterUpdate(
                initial, new PixelRect(1680, 1420, 2031, 1521), expected, new PixelRect(1680, 1420, 2031, 1521), workArea),
            "即使尺寸不变，只要位置被拉回原处也应触发单次重夹紧");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
