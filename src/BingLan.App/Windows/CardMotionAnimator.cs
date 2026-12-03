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
/// 在透明分层窗口内执行卡片正文的折叠与展开过渡：只动画裁剪区域，正文保持最终布局，
/// 避免逐帧重排 HWND 内的内容。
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

        var startHeight = _bodySurface.ActualHeight > 0d
            ? _bodySurface.ActualHeight
            : _window.ActualHeight > 0d
                ? _window.ActualHeight
                : _window.Height;

        if (!double.IsFinite(startHeight) || startHeight <= collapsedHeight + 0.5d)
        {
            Snap();
            onCollapsedCommitted();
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

        // The body keeps its current layout for the whole transition and only the clip moves,
        // so a box with dozens of tiles never re-flows its content on every frame.
        _bodySurface.VerticalAlignment = anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _bodySurface.Height = startHeight;
        CacheBodyOnce();

        var duration = new Duration(CardMotionRules.ResolveFoldDuration(
            CardMotionAnimator.Motion,
            CardMotionAnimator.AreSystemAnimationsEnabled()));
        // 正文整体做透明度过渡会让 WPF 每帧把整棵正文（几十个磁贴和图标）重新合成一层再混合，
        // 在分层窗口里这一帧的开销远大于裁剪本身，所以正文只在裁剪边缘处进出，不再整体淡入淡出。
        foreach (var element in bodyElements)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1d;
        }

        var clip = PrepareClip(width, startHeight, startHeight, anchorBottom);
        var heightAnim = new RectAnimation(
            clip.Rect,
            ClipRect(width, startHeight, collapsedHeight, anchorBottom),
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

            // 先把窗口收成标题条，再撤裁剪和缓存。反过来的话会有一帧窗口还是全高、裁剪已经撤掉，
            // 整张卡片会“重新展开一次”再收回去——就是那个弹跳。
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
        var startHeight = wasAnimating && _bodySurface.ActualHeight > 0d
            ? Math.Clamp(_bodySurface.ActualHeight, collapsedHeight, Math.Max(collapsedHeight, targetHeight))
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

        // The body is laid out at its final height straight away; the transition is a clip that
        // opens from the anchored edge, which keeps the whole reveal on the compositor.
        _bodySurface.VerticalAlignment = anchorBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        _bodySurface.Height = targetHeight;
        CacheBodyOnce();

        var duration = new Duration(CardMotionRules.ResolveFoldDuration(
            CardMotionAnimator.Motion,
            CardMotionAnimator.AreSystemAnimationsEnabled()));
        // 同折叠：正文不做整层透明过渡，露出的部分直接由裁剪决定。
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

    // 折叠/展开的第一步（正文按最终高度排版、烘位图缓存、窗口高度变化）本身要占掉十几到几十毫秒，
    // 如果动画时钟同时启动，第一帧画出来时已经走完一大半，看上去就像卡片“弹”了一下才继续。
    // 这里把时钟推到这一帧排完之后再起，保证肉眼看到的起点就是收起/展开到一半之前的真实起始态。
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

    // 分层窗口在软件渲染路径上每帧要把整个窗口重画一遍，正文越复杂这一帧越贵。过渡期间把
    // 正文烘成一张位图缓存，后续每帧只需要按裁剪区域搬运像素，不再重画磁贴、文字和底色。
    private void CacheBodyOnce()
    {
        if (_bodySurface.CacheMode is BitmapCache)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(_window);
        _bodySurface.CacheMode = new BitmapCache
        {
            RenderAtScale = Math.Max(1d, dpi.DpiScaleX),
            EnableClearType = true,
            SnapsToDevicePixels = false
        };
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
        var radius = Math.Min(_window.WidgetCornerRadius, Math.Min(width, totalHeight) / 2d);
        var geometry = _clipGeometry ??= new RectangleGeometry();
        geometry.RadiusX = Math.Max(0d, radius);
        geometry.RadiusY = Math.Max(0d, radius);
        geometry.Rect = ClipRect(width, totalHeight, clipHeight, anchorBottom);
        _bodySurface.Clip = geometry;
        return geometry;
    }

    // The card shadow is a blur over the whole surface; re-blurring it on every frame of the
    // transition is what used to make the fold feel heavy. It comes back when the fold lands.
    // The card shadow is a blur over the whole surface; re-blurring it on every frame of the
    // transition is what used to make the fold feel heavy. It comes back when the fold lands.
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
