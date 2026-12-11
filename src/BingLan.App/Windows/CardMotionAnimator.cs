using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using BingLan.Core.Models;
using Brushes = System.Windows.Media.Brushes;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace BingLan.App.Windows;

/// <summary>
/// 桌面卡片 120–200 ms 共享过渡动效：正文折叠/展开与条目/图标增删时的淡入滑入、淡出滑出。
/// 同时遵循系统“动画效果”开关与应用内动效等级设置，任一关闭时立即切换且不启动过渡时钟。
/// </summary>
internal static class CardMotionAnimator
{
    private static readonly ConditionalWeakTable<UIElement, StrongBox<int>> RevealFlights = new();

    /// <summary>
    /// 读取系统是否允许窗口过渡动画；测试可替换该委托，在任意宿主系统设置下覆盖有动画与无动画分支。
    /// </summary>
    internal static Func<bool> AreSystemAnimationsEnabled { get; set; } =
        () => SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// 应用内的全局动效等级；与 Dock 共用同一设置项，仅在宿主全局应用设置时同步更新。
    /// </summary>
    internal static MotionLevel Motion { get; set; } = MotionLevel.Standard;

    internal static bool IsAnimationEnabled =>
        CardMotionRules.IsAnimated(Motion, AreSystemAnimationsEnabled());

    internal static IEasingFunction CreateEase() =>
        new QuadraticEase { EasingMode = EasingMode.EaseOut };

    /// <summary>
    /// The cache a card body is drawn into while it folds or fades. Rendered at 1x rather
    /// than the monitor scale: at 175% that is a third of the pixels to bake and blend on
    /// every frame of software rendering, at the cost of slightly soft content for the
    /// 100-200 ms of motion; the cache is dropped as soon as the motion ends. ClearType
    /// does not apply on these transparent windows anyway.
    /// </summary>
    internal static BitmapCache CreateMotionCache() => new()
    {
        RenderAtScale = 1d,
        EnableClearType = false,
        SnapsToDevicePixels = false
    };

    internal static void AnimateItemEnter(FrameworkElement container)
    {
        if (!IsAnimationEnabled || PresentationSource.FromVisual(container) is null)
        {
            return;
        }

        var duration = new Duration(CardMotionRules.ResolveItemDuration(Motion, AreSystemAnimationsEnabled()));
        var transform = new TranslateTransform(0d, -CardMotionRules.ItemSlideOffsetDip);
        container.RenderTransform = transform;
        container.Opacity = 0d;

        var fade = new DoubleAnimation(0d, 1d, duration) { EasingFunction = CreateEase() };
        var slide = new DoubleAnimation(-CardMotionRules.ItemSlideOffsetDip, 0d, duration)
        {
            EasingFunction = CreateEase()
        };
        fade.Completed += (_, _) =>
        {
            if (!ReferenceEquals(container.RenderTransform, transform))
            {
                return;
            }
            container.BeginAnimation(UIElement.OpacityProperty, null);
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            container.Opacity = 1d;
            container.RenderTransform = Transform.Identity;
        };

        container.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    internal static void AnimateItemExit(FrameworkElement itemVisual, Canvas overlayHost)
    {
        if (!IsAnimationEnabled
            || !itemVisual.IsLoaded
            || !itemVisual.IsVisible
            || !overlayHost.IsVisible
            || overlayHost.Children.Count >= 8
            || PresentationSource.FromVisual(itemVisual) is null
            || PresentationSource.FromVisual(overlayHost) is null)
        {
            return;
        }

        var width = itemVisual.ActualWidth;
        var height = itemVisual.ActualHeight;
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1d || height < 1d)
        {
            return;
        }

        var offset = itemVisual.TranslatePoint(new Point(0d, 0d), overlayHost);
        var dpi = VisualTreeHelper.GetDpi(itemVisual);
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(width * dpi.DpiScaleX));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(height * dpi.DpiScaleY));

        // 通过 VisualBrush 绘制离屏快照，避免把容器自身的祖先 VisualOffset 带进快照。
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var brush = new VisualBrush(itemVisual)
            {
                Viewbox = new Rect(0d, 0d, width, height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };
            context.DrawRectangle(brush, null, new Rect(0d, 0d, width, height));
        }

        var bitmap = new RenderTargetBitmap(
            pixelWidth,
            pixelHeight,
            dpi.PixelsPerInchX,
            dpi.PixelsPerInchY,
            PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();

        var transform = new TranslateTransform(0d, 0d);
        var ghost = new Image
        {
            Source = bitmap,
            Width = width,
            Height = height,
            IsHitTestVisible = false,
            RenderTransform = transform
        };
        Canvas.SetLeft(ghost, offset.X);
        Canvas.SetTop(ghost, offset.Y);
        overlayHost.Children.Add(ghost);

        var duration = new Duration(CardMotionRules.ResolveItemDuration(Motion, AreSystemAnimationsEnabled()));
        var fade = new DoubleAnimation(1d, 0d, duration) { EasingFunction = CreateEase() };
        var slide = new DoubleAnimation(0d, -CardMotionRules.ItemSlideOffsetDip, duration)
        {
            EasingFunction = CreateEase()
        };
        fade.Completed += (_, _) => overlayHost.Children.Remove(ghost);

        ghost.BeginAnimation(UIElement.OpacityProperty, fade);
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    internal static void AnimateEmptyStateReveal(FrameworkElement emptyState)
    {
        var flightBox = RevealFlights.GetOrCreateValue(emptyState);
        var flight = ++flightBox.Value;

        if (!IsAnimationEnabled)
        {
            emptyState.BeginAnimation(UIElement.OpacityProperty, null);
            emptyState.Opacity = 1d;
            return;
        }

        emptyState.Opacity = 0d;
        var duration = new Duration(CardMotionRules.ResolveItemDuration(Motion, AreSystemAnimationsEnabled()));
        var fade = new DoubleAnimation(0d, 1d, duration) { EasingFunction = CreateEase() };
        fade.Completed += (_, _) =>
        {
            if (flightBox.Value != flight)
            {
                return;
            }
            emptyState.BeginAnimation(UIElement.OpacityProperty, null);
            emptyState.Opacity = 1d;
        };
        emptyState.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}

/// <summary>
/// 在透明分层窗口内执行卡片正文的折叠与展开过渡：正文保持最终布局，仅动画裁剪区域，
/// 避免逐帧调整 HWND 窗口大小或重排正文内容。
/// </summary>
internal sealed class CardFoldAnimator
{
    private readonly WidgetWindowBase _window;
    private readonly Grid _bodySurface;
    private int _flight;
    private bool _isAnimating;
    private IReadOnlyList<UIElement> _trackedElements = [];
    private RectangleGeometry? _clipGeometry;
    private System.Windows.Media.Effects.Effect? _suspendedEffect;
    private bool _hasSuspendedEffect;

    internal CardFoldAnimator(WidgetWindowBase window, Grid bodySurface)
    {
        _window = window;
        _bodySurface = bodySurface;
        _window.Closed += Window_Closed;
    }

    internal bool IsAnimating => _isAnimating;

    internal void BeginCollapse(
        double collapsedHeight,
        IReadOnlyList<UIElement> bodyElements,
        Action onCollapsedCommitted,
        bool anchorBottom = false)
    {
        if (!CardMotionAnimator.IsAnimationEnabled)
        {
            Snap();
            onCollapsedCommitted();
            return;
        }

        var wasAnimating = _isAnimating;
        var totalHeight = _bodySurface.ActualHeight > 0d
            ? _bodySurface.ActualHeight
            : _window.ActualHeight > 0d
                ? _window.ActualHeight
                : _window.Height;

        if (!double.IsFinite(totalHeight) || totalHeight <= collapsedHeight + 0.5d)
        {
            Snap();
            onCollapsedCommitted();
            return;
        }

        var startClipHeight = wasAnimating
            ? Math.Clamp(CurrentClipHeight(totalHeight), collapsedHeight, totalHeight)
            : totalHeight;

        if (startClipHeight <= collapsedHeight + 0.5d)
        {
            onCollapsedCommitted();
            Snap();
            return;
        }

        var width = BodyWidth();
        if (!double.IsFinite(width) || width <= 1d)
        {
            Snap();
            onCollapsedCommitted();
            return;
        }

        var flight = ++_flight;
        _isAnimating = true;
        _trackedElements = bodyElements;
        SuspendEffect();

        // Keep the body at its full layout height for the whole transition and only animate
        // the clip rect, avoiding per-frame relayout of dozens of file tiles or todo rows.
        _bodySurface.VerticalAlignment = anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _bodySurface.Height = totalHeight;
        CacheBodyOnce();

        var duration = new Duration(CardMotionRules.ResolveFoldDuration(
            CardMotionAnimator.Motion,
            CardMotionAnimator.AreSystemAnimationsEnabled()));
        foreach (var element in bodyElements)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1d;
        }

        var clip = PrepareClip(width, totalHeight, startClipHeight, anchorBottom);
        var heightAnim = new RectAnimation(
            clip.Rect,
            ClipRect(width, totalHeight, collapsedHeight, anchorBottom),
            duration)
        {
            EasingFunction = CardMotionAnimator.CreateEase()
        };
        heightAnim.Completed += (_, _) =>
        {
            if (flight != _flight)
            {
                return;
            }

            // Commit the collapsed window height before clearing the clip and cache so there
            // is never an unclipped full-height frame right before snapping to the header.
            onCollapsedCommitted();
            Snap();
        };
        StartClipAnimation(clip, heightAnim, flight);
    }

    internal void BeginExpand(
        double collapsedHeight,
        double targetHeight,
        IReadOnlyList<UIElement> bodyElements,
        bool anchorBottom = false)
    {
        if (!CardMotionAnimator.IsAnimationEnabled)
        {
            Snap();
            return;
        }

        var width = BodyWidth();
        var wasAnimating = _isAnimating;
        var startHeight = wasAnimating
            ? Math.Clamp(CurrentClipHeight(collapsedHeight), collapsedHeight, Math.Max(collapsedHeight, targetHeight))
            : collapsedHeight;

        if (!double.IsFinite(targetHeight) || !double.IsFinite(width) || width <= 1d || targetHeight <= startHeight + 0.5d)
        {
            Snap();
            return;
        }

        var flight = ++_flight;
        _isAnimating = true;
        _trackedElements = bodyElements;
        SuspendEffect();

        // Lay out the body at its final height straight away and reveal it via clip animation.
        _bodySurface.VerticalAlignment = anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _bodySurface.Height = targetHeight;
        CacheBodyOnce();

        var duration = new Duration(CardMotionRules.ResolveFoldDuration(
            CardMotionAnimator.Motion,
            CardMotionAnimator.AreSystemAnimationsEnabled()));
        foreach (var element in bodyElements)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1d;
        }

        var clip = PrepareClip(width, targetHeight, startHeight, anchorBottom);
        var heightAnim = new RectAnimation(
            clip.Rect,
            ClipRect(width, targetHeight, targetHeight, anchorBottom),
            duration)
        {
            EasingFunction = CardMotionAnimator.CreateEase()
        };
        heightAnim.Completed += (_, _) =>
        {
            if (flight == _flight)
            {
                Snap();
            }
        };
        StartClipAnimation(clip, heightAnim, flight);
    }

    // 折叠/展开第一步（按最终高度排版与烘焙位图缓存）会占掉十几到几十毫秒；把动画时钟推迟到
    // 本帧布局完成后（Render 优先级）起跑，避免第一帧已跳走大半造成肉眼“弹一下”。
    private void StartClipAnimation(RectangleGeometry clip, RectAnimation animation, int flight)
    {
        var dispatcher = _window.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            clip.BeginAnimation(RectangleGeometry.RectProperty, animation);
            return;
        }

        dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() =>
            {
                if (flight == _flight && _isAnimating)
                {
                    clip.BeginAnimation(RectangleGeometry.RectProperty, animation);
                }
            }));
    }

    internal void Snap()
    {
        _flight++;
        _isAnimating = false;
        _clipGeometry?.BeginAnimation(RectangleGeometry.RectProperty, null);
        _bodySurface.Clip = null;
        _bodySurface.CacheMode = null;
        _bodySurface.Height = double.NaN;
        _bodySurface.VerticalAlignment = VerticalAlignment.Stretch;
        RestoreEffect();

        foreach (var element in _trackedElements)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1d;
        }
        _trackedElements = [];
    }

    private double CurrentClipHeight(double fallbackHeight)
    {
        if (_clipGeometry is { } geometry)
        {
            var height = geometry.Rect.Height;
            if (double.IsFinite(height) && height > 0d)
            {
                return height;
            }
        }
        return fallbackHeight;
    }

    private void CacheBodyOnce()
    {
        if (_bodySurface.CacheMode is BitmapCache)
        {
            return;
        }

        _bodySurface.CacheMode = CardMotionAnimator.CreateMotionCache();
    }

    private double BodyWidth()
    {
        var width = _bodySurface.ActualWidth > 0d ? _bodySurface.ActualWidth : _window.ActualWidth;
        if (width <= 1d && _window.Width > 0d)
        {
            width = _window.Width;
        }
        return width;
    }

    private static Rect ClipRect(double width, double totalHeight, double clipHeight, bool anchorBottom)
    {
        var height = Math.Max(0d, Math.Min(totalHeight, clipHeight));
        var top = anchorBottom ? Math.Max(0d, totalHeight - height) : 0d;
        return new Rect(0d, top, Math.Max(0d, width), height);
    }

    private RectangleGeometry PrepareClip(double width, double totalHeight, double clipHeight, bool anchorBottom)
    {
        // A square clip: the software rasterizer takes an axis-aligned fast path for it,
        // while a rounded one is re-rasterized with anti-aliasing on every frame. The card's
        // own rounded outline stays in place; only the moving edge is square, for the
        // length of the fold.
        var geometry = _clipGeometry ??= new RectangleGeometry();
        geometry.BeginAnimation(RectangleGeometry.RectProperty, null);
        geometry.RadiusX = 0d;
        geometry.RadiusY = 0d;
        geometry.Rect = ClipRect(width, totalHeight, clipHeight, anchorBottom);
        _bodySurface.Clip = geometry;
        return geometry;
    }

    private void SuspendEffect()
    {
        if (_hasSuspendedEffect)
        {
            return;
        }

        _suspendedEffect = _bodySurface.Effect;
        _hasSuspendedEffect = true;
        _bodySurface.Effect = null;
    }

    private void RestoreEffect()
    {
        if (!_hasSuspendedEffect)
        {
            return;
        }

        _hasSuspendedEffect = false;
        if (_bodySurface.Effect is null)
        {
            _bodySurface.Effect = _suspendedEffect;
        }
        _suspendedEffect = null;
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        Snap();
        _window.Closed -= Window_Closed;
    }
}
