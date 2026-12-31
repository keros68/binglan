using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.App.Dock;
using BingLan.App.Windows;
using BingLan.Core.Models;

/// <summary>
/// Drives the dock morph animator directly: convergence centre, completion, and the
/// interruption contract — a replaced flight must never fire its completion, and
/// everything must restore the resting surface.
/// </summary>
internal static class DockMorphAnimatorTests
{
    internal static void AnchoredPanel(Action<Window> show, Action<Func<bool>, string> until)
    {
        var button = new Button { Width = 48, Height = 48, Content = "开关" };
        var host = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Width = 360, Height = 90, Content = button
        };
        var previous = IceBlueDockWindow.Motion;
        show(host);
        try
        {
            foreach (var (motion, pointer) in new[] { (MotionLevel.Standard, true), (MotionLevel.Reduced, true),
                (MotionLevel.Off, true), (MotionLevel.Standard, false) })
            {
                IceBlueDockWindow.Motion = motion;
                var popup = new NonActivatingPopupMenu(button, System.Windows.Controls.Primitives.PlacementMode.Top);
                var content = new Border { Width = 300, Height = 160, Background = Brushes.CornflowerBlue };
                popup.AddContent(content, 400);
                popup.AttachToggle(() => button, pointer);
                var closed = 0;
                popup.Closed += (_, _) => closed++;
                try
                {
                    popup.IsOpen = true;
                    until(() => content.IsLoaded, "控制中心未加载");
                    var card = (Border)typeof(NonActivatingPopupMenu).GetField("_card",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(popup)!;
                    if (motion == MotionLevel.Standard && pointer && SystemParameters.MenuAnimation
                        && CardMotionAnimator.AreSystemAnimationsEnabled() && !SystemParameters.HighContrast)
                    {
                        if (card.RenderTransform is not ScaleTransform scale)
                            throw new InvalidOperationException("指针展开未使用同一套 Dock 形变");
                        until(() => !scale.HasAnimatedProperties, "展开后动画未释放");
                        var point = card.PointFromScreen(button.PointToScreen(new Point(24, 24)));
                        if (Math.Abs(scale.CenterX - Math.Clamp(point.X, 0, card.ActualWidth)) > 1
                            || Math.Abs(scale.CenterY - Math.Clamp(point.Y, 0, card.ActualHeight)) > 1)
                            throw new InvalidOperationException("弹层缩放原点偏离实际触发按钮");
                        popup.ToggleFromButton(true);
                        if (card.IsHitTestVisible) throw new InvalidOperationException("收回期间不应误点磁贴");
                        popup.ToggleFromButton(true);
                        until(() => !scale.HasAnimatedProperties, "快速反向展开后动画未停止");
                        if (!popup.IsOpen || !card.IsHitTestVisible || card.Opacity != 1 || closed != 0)
                            throw new InvalidOperationException("过期的关闭回调不应关闭刚展开的控制中心");
                    }
                    else if (card.RenderTransform is ScaleTransform || card.HasAnimatedProperties)
                        throw new InvalidOperationException("键盘、节能或减少动画时不应创建动画时钟");
                    popup.ToggleFromButton(pointer);
                    until(() => closed == 1 && !popup.IsOpen, "控制中心应只关闭一次");
                }
                finally { popup.IsOpen = false; }
            }
        }
        finally
        {
            IceBlueDockWindow.Motion = previous;
            host.Close();
        }
    }

    internal static void Run(Action<Window> show, Action pump, Action<Func<bool>, string> pumpUntil)
    {
        var surface = new Border { Width = 400, Height = 80, Background = Brushes.CornflowerBlue };
        var host = new Window
        {
            Content = surface,
            Width = 440,
            Height = 140,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent
        };
        show(host);
        var previousMotion = IceBlueDockWindow.Motion;
        IceBlueDockWindow.Motion = MotionLevel.Standard;
        try
        {
            var animator = new DockMorphAnimator(surface);
            var collapsed = 0;
            animator.CollapseCompleted += () => collapsed++;
            var scale = (ScaleTransform)surface.RenderTransform;

            // 收敛中心原样写进缩放变换，允许是表面之外的远端点（悬浮图标在窗口外）。
            animator.BeginCollapse(new Point(430, 62), MotionLevel.Standard);
            if (scale.CenterX != 430 || scale.CenterY != 62)
            {
                throw new InvalidOperationException("收敛中心没有写入缩放变换");
            }
            if (!animator.IsCollapsing || animator.ActiveKind != DockMorphKind.Collapse)
            {
                throw new InvalidOperationException("收起开始后应处于 Collapse 状态");
            }
            pumpUntil(() => collapsed == 1, "收起动画没有在期限内完成");
            if (animator.ActiveKind != DockMorphKind.None)
            {
                throw new InvalidOperationException("收起完成后应回到 None 状态");
            }
            if (Math.Abs(scale.ScaleX - 1d) > 0.001d || Math.Abs(scale.ScaleY - 1d) > 0.001d
                || Math.Abs(surface.Opacity - 1d) > 0.001d)
            {
                throw new InvalidOperationException("收起完成后表面应恢复到满尺寸满透明度基准值");
            }

            // 打断：收起进行中直接反向展开，被替换的收起不得触发完成事件。
            animator.BeginCollapse(new Point(430, 62), MotionLevel.Standard);
            pumpUntil(() => scale.ScaleX < 0.96d, "收起动画未进入中间帧");
            animator.BeginExpand(new Point(40, 5), MotionLevel.Standard);
            if (scale.CenterX != 430 || scale.CenterY != 62)
                throw new InvalidOperationException("中断时鼠标已移动，反向展开不能在第一帧跳到另一个中心");
            pumpUntil(() => animator.ActiveKind == DockMorphKind.None, "反向展开没有完成");
            if (collapsed != 1)
            {
                throw new InvalidOperationException($"被打断的收起不应再触发完成事件（{collapsed} 次）");
            }

            // 瞬清：取消进行中的收起并立即复位，完成事件不得再触发。
            animator.BeginCollapse(new Point(430, 62), MotionLevel.Standard);
            animator.Snap();
            pump();
            pump();
            if (collapsed != 1 || animator.IsCollapsing)
            {
                throw new InvalidOperationException("Snap 后收起应被取消且不再触发完成事件");
            }
            if (Math.Abs(scale.ScaleX - 1d) > 0.001d || Math.Abs(surface.Opacity - 1d) > 0.001d)
            {
                throw new InvalidOperationException("Snap 后表面应立即复位");
            }

            // 条带重现走原地浮出：淡入并自底缘轻微放大，结束后基准值全复位。
            animator.BeginReappear(new Point(200, 80), MotionLevel.Standard);
            pumpUntil(() => animator.ActiveKind == DockMorphKind.None, "原地浮出没有完成");
            if (Math.Abs(surface.Opacity - 1d) > 0.001d || Math.Abs(scale.ScaleX - 1d) > 0.001d)
            {
                throw new InvalidOperationException("原地浮出结束后透明度与缩放都应回到 1");
            }

            RunHandlePulseTests(show, pump, pumpUntil);
        }
        finally
        {
            IceBlueDockWindow.Motion = previousMotion;
            host.Close();
            pump();
        }
    }

    private static void RunHandlePulseTests(Action<Window> show, Action pump, Action<Func<bool>, string> pumpUntil)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            Console.WriteLine("信息：系统关闭了窗口动画，跳过落地脉冲检查");
            return;
        }

        // Hit-testing off keeps the real pointer out: a stray MouseEnter would run the
        // hover zoom and attach its own animation, polluting the pulse assertions.
        var idle = new DockHandleWindow { IsHitTestVisible = false };
        show(idle);
        var pulsing = new DockHandleWindow { IsHitTestVisible = false };
        show(pulsing);
        var previousMotion = IceBlueDockWindow.Motion;
        try
        {
            IceBlueDockWindow.Motion = MotionLevel.Off;
            idle.Pulse();
            pump();
            if (idle.HandleGlyphScale.HasAnimatedProperties)
            {
                throw new InvalidOperationException("Off 档不应有落地脉冲动画");
            }

            IceBlueDockWindow.Motion = MotionLevel.Standard;
            pulsing.Pulse();
            pumpUntil(
                () => pulsing.HandleGlyphScale.ScaleX > 1.05d,
                "落地脉冲应把图标弹起到 1.15");
            pumpUntil(
                () => Math.Abs(pulsing.HandleGlyphScale.ScaleX - 1d) < 0.001d,
                "落地脉冲结束后应回到 1");
        }
        finally
        {
            IceBlueDockWindow.Motion = previousMotion;
            idle.Close();
            pulsing.Close();
            pump();
        }
    }
}
