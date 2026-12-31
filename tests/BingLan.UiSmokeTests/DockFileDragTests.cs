using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.App.Dock;
using BingLan.Core.Dock;

internal static class DockFileDragTests
{
    internal static void Run(Action<Window> show)
    {
        var anchor = new Button { Content = "应用" };
        var owner = new Window { Width = 160, Height = 60, Content = anchor, ShowActivated = false, ShowInTaskbar = false };
        var first = new Window { Width = 180, Height = 100, ShowActivated = false, ShowInTaskbar = false };
        var second = new Window { Width = 180, Height = 100, ShowActivated = false, ShowInTaskbar = false };
        var enabled = true;
        try
        {
            show(first);
            show(second);
            show(owner);
            TrackedWindow Track(Window window) => new(new WindowInteropHelper(window).Handle,
                (uint)Environment.ProcessId, "文档", null, null, false, false);
            var windows = new[] { Track(first), Track(second) };
            Check(ShellSurfaceNativeMethods.QueryProcessElevationStatus(uint.MaxValue, requireVerification: true)
                    == WindowElevationStatus.Unknown, "无法确认进程权限时不能假定为普通窗口");
            Check((DockWindowTransfer.Capture(windows[0]) is not null) == !Environment.IsPrivilegedProcess,
                "仅普通权限的测试窗口应能创建只读跨屏拖动快照");
            Check(DockWindowTransfer.Capture(windows[0] with { ProcessId = uint.MaxValue }) is null,
                "进程身份变化不得移动复用的窗口句柄");
            first.Owner = second;
            try
            {
                Check(DockWindowTransfer.Capture(windows[0]) is null,
                    "有可见父窗口的对话框不能与主窗口分开拖到另一屏");
            }
            finally { first.Owner = null; }
            Check(DockWindowTransfer.Capture(windows[0] with { ProcessId = 0 }) is null,
                "未能记录进程身份时不能移动窗口");
            TaskbarNativeMethods.EnableWindow(windows[0].Handle, false);
            try
            {
                Check(DockWindowTransfer.Capture(windows[0]) is null, "禁用的主窗口应等对话框关闭后再移动");
            }
            finally { TaskbarNativeMethods.EnableWindow(windows[0].Handle, true); }
            first.WindowState = WindowState.Minimized;
            Check(DockWindowTransfer.Capture(windows[0]) is null, "最小化窗口应提示先还原，不提前改变窗口状态");
            first.WindowState = WindowState.Maximized;
            Check(DockWindowTransfer.Capture(windows[0]) is null, "最大化窗口应提示先还原，不提前改变窗口状态");
            first.WindowState = WindowState.Normal;
            var item = new DockItem("test", "应用", null, new WindowGroup("test", "应用", windows));
            using var controller = new DockWindowPreviewController(owner, _ => enabled, _ => item,
                i => i.DisplayName, () => DockEdge.Bottom, () => new PixelRect(0, 600, 1000, 660),
                () => 0, () => new PixelRect(0, 0, 1000, 660), () => 1, () => false, () => false,
                (_, _) => throw new InvalidOperationException("拖放预览不应执行点击激活"),
                (_, _) => throw new InvalidOperationException("拖放预览不应关闭窗口"));
            Check(controller.ShowForFileDrag(anchor) && controller.IsFileDrag, "多窗口拖入应打开选择预览");
            var preview = (DockWindowPreviewWindow)typeof(DockWindowPreviewController)
                .GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(controller)!;
            var targets = (List<(Border Card, TrackedWindow Window)>)typeof(DockWindowPreviewWindow)
                .GetField("_dragTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(preview)!;
            preview.UpdateLayout();
            Check(targets.Count == 2, "同名文档应保留两个不同窗口目标");
            foreach (var (card, target) in targets)
            {
                var point = card.PointToScreen(new Point(card.ActualWidth / 2, card.ActualHeight / 2));
                Check(preview.FileDragTarget((int)point.X, (int)point.Y) == target,
                    "拖动命中应按缩略图位置选择窗口，不能按标题或首个窗口选择");
            }
            Check(preview.FileDragTarget(-10000, -10000) is null, "预览之外不得选中窗口");
            var gap = DockPreviewRules.ComputeSafeBridgeRect(
                DockEdge.Bottom, new PixelRect(0, 600, 1000, 660), controller.PreviewBoundsPx);
            Check(gap.HasArea && controller.ContainsScreenPoint(
                (gap.Left + gap.Right) / 2, (gap.Top + gap.Bottom) / 2), "从预览和图标之间经过时应保留拖动");
            var data = new DataObject(DataFormats.FileDrop, new[] { Environment.ProcessPath! });
            var accepting = typeof(DockWindowPreviewWindow).GetField("_hasFileDrag",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool Tracking() => (bool)accepting.GetValue(preview)!;
            DragDropEffects Send(RoutedEvent routedEvent) =>
                DockInteractionPerformanceTests.RaiseDockDrag(targets[1].Card, data, routedEvent);
            Check(Send(DragDrop.PreviewDragEnterEvent) == DragDropEffects.None && Tracking(),
                "首次进入缩略图就应识别文件，不能向源程序声明将移动文件");
            Send(DragDrop.PreviewDragLeaveEvent);
            Check(!Tracking(), "离开或取消后不能继续抬起旧目标");
            Check(Send(DragDrop.PreviewDragOverEvent) == DragDropEffects.None && Tracking(),
                "再次进入预览时只能选择窗口");
            Check(Send(DragDrop.PreviewDropEvent) == DragDropEffects.None && !Tracking(),
                "直接在预览上松手不能打开、移动或固定文件");
            Check(controller.ShowForFileDrag(anchor), "同一拖动再次悬停应复用预览");
            controller.EndFileDrag(keepAnchor: anchor);
            Check(controller.IsOpen, "经过图标和预览之间的间隙再返回原图标不应关闭");
            controller.EndFileDrag(keepAnchor: new Border());
            Check(!controller.IsOpen && controller.ShowForFileDrag(anchor), "改悬停其他图标应关闭旧预览，原窗口仍可重新选择");
            controller.EndFileDrag();
            Check(!controller.IsOpen && !controller.IsFileDrag && targets.Count == 0,
                "取消拖放应关闭预览并释放窗口目标");
            enabled = false;
            Check(!controller.ShowForFileDrag(anchor), "用户关闭预览后应沿用原有单目标抬起流程");
        }
        finally
        {
            owner.Close();
            first.Close();
            second.Close();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
