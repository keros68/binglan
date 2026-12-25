using System.Windows;
using System.Windows.Media.Animation;
using BingLan.App.Services;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private readonly System.Windows.Threading.DispatcherTimer _idleHideTimer = new()
    {
        Interval = TimeSpan.FromSeconds(FileBoxHoverRevealRules.DefaultHideDelaySeconds)
    };
    private bool _isIdleHiddenVisual;
    private bool _isPeekRevealed;
    private bool _isSettingsRevealed;
    private bool _isMergeHighlightVisible;
    private long _overlapRecencyOrder;
    private CardShadow _effectiveCardShadow = CardShadow.None;

    internal event Action<FileBoxWindow>? OverlapLayoutChanged;

    internal bool IsIdleHiddenVisual => _isIdleHiddenVisual;

    internal bool IsIdleHideTimerRunning => _idleHideTimer.IsEnabled;

    internal void TouchOverlapRecency() => _overlapRecencyOrder = System.Diagnostics.Stopwatch.GetTimestamp();

    internal void NotifyOverlapLayoutChanged() => OverlapLayoutChanged?.Invoke(this);

    // Expanded boxes hide the cards they cover through the shared WidgetWindowBase state, so
    // file boxes, weather cards and notes all come back the same way when the box closes.
    protected override FrameworkElement? OcclusionVisual => WindowContentRoot;

    internal override bool CanBeOccludedByExpandedBox => !IsEdgeDocked && !IsUnclaimedDesktop;

    internal FileBoxOverlapEntry? TryCreateOverlapEntry()
    {
        if (!IsVisible || !IsLoaded || IsEdgeDocked || IsUnclaimedDesktop)
        {
            return null;
        }

        if (CurrentExpansionBounds() is not { HasArea: true } bounds)
        {
            return null;
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var interacting = IsDraggingOrResizing
            || IsTitleEditing
            || IsKeyboardFocusWithin
            || _modalDialogDepth > 0
            || _isTileOrFileDragActive
            || _externalDragOver
            || _isMergeHighlightVisible
            || _isSettingsRevealed
            || _isPeekRevealed
            || HasOpenContextMenu();

        return new FileBoxOverlapEntry(
            Id: State.Id,
            ScreenKey: State.ScreenKey,
            Bounds: bounds,
            DpiScaleX: dpi.DpiScaleX,
            DpiScaleY: dpi.DpiScaleY,
            IsCollapsed: State.IsCollapsed,
            IsEligibleOccluder: !State.IsCollapsed && !IsDraggingOrResizing && !_isIdleHiddenVisual,
            IsEligibleTarget: !interacting,
            RecencyOrder: _overlapRecencyOrder);
    }

    private void InitializeHoverReveal()
    {
        _idleHideTimer.Tick += (_, _) => OnIdleHideTimerTick();
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            RefreshHoverRevealState();
            NotifyOverlapLayoutChanged();
        };
        ApplyHoverRevealVisual(animate: false);
    }

    private void DisposeHoverReveal()
    {
        _idleHideTimer.Stop();
    }

    protected override void ApplyEffectiveCardShadow(CardShadow shadow)
    {
        _effectiveCardShadow = shadow;
        if (BodySurface is null)
        {
            return;
        }

        // 卡片窗口的客户区就是卡片本身，投影画在卡片外侧会被窗口裁掉，实际可见的是透过
        // 半透明底色压在卡片背后的暗色层。把 DropShadowEffect 挂在正文上每帧都要按整卡面积
        // 重新模糊，会拖慢展开/收起收尾重绘；改用位于 BodySurface 内部的圆角底片还原暗色层，
        // 既随 BodySurface 同步裁剪与淡入淡出，又省去逐帧模糊开销。
        // 底片浓度按其他卡片 DropShadowEffect 透过底色的实际暗度取值：投影透明度 × 底色不透明度，
        // 同样外观设置下文件盒与待办等卡片深浅一致。
        BodySurface.Effect = null;
        var shadowLabels = !AccessibilityThemeManager.IsHighContrastEnabled
            && EffectiveWidgetTextColor.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase)
            && (IsFramelessVisual || (CurrentStyle.TextInk == TextInk.Auto && shadow != CardShadow.None
                && WidgetAppearance.BackgroundOpacity < ColorContrastRules.NearClearBackgroundOpacityThreshold));
        Resources["FileLabelContrastShadow"] = shadowLabels ? Resources["FramelessIconTextShadow"] : null;
        if (CardShadowPlateFill is not null)
        {
            var backgroundAlpha = WidgetBackgroundBrush is System.Windows.Media.SolidColorBrush background
                ? background.Color.A / 255d * background.Opacity
                : 0d;
            CardShadowPlateFill.Opacity = AccessibilityThemeManager.IsHighContrastEnabled || IsFramelessVisual
                ? 0d
                : (CreateCardShadowEffect(shadow)?.Opacity ?? 0d) * backgroundAlpha;
        }
    }

    protected override void OnSelectionChanged(bool isSelected)
    {
        base.OnSelectionChanged(isSelected);
        RefreshHoverRevealState();
    }

    protected override void OnCardInkChanged() => RefreshEdgeDockContrast();

    protected override void OnAppearanceRefreshed()
    {
        base.OnAppearanceRefreshed();
        SyncGroupSharedProperties();
        RefreshHoverRevealState();
    }

    public void SetHideWhenIdle(bool enabled)
    {
        if (State.HideWhenIdle == enabled)
        {
            RefreshHoverRevealState();
            return;
        }

        State.HideWhenIdle = enabled;
        SyncGroupSharedProperties();
        ApplyHoverRevealVisual(animate: IsLoaded);
        RefreshFramelessVisualState();
        NotifyStateChanged();
    }

    public void SetIdleHideDelay(double seconds)
    {
        var coerced = FileBoxHoverRevealRules.CoerceDelaySeconds(seconds);
        if (State.IdleHideDelaySeconds is { } current && Math.Abs(current - coerced) < 0.001d)
        {
            return;
        }

        State.IdleHideDelaySeconds = coerced;
        SyncGroupSharedProperties();
        RefreshHoverRevealState();
        NotifyStateChanged();
    }

    internal void SetPeekRevealed(bool revealed)
    {
        if (_isPeekRevealed == revealed)
        {
            return;
        }

        _isPeekRevealed = revealed;
        RefreshHoverRevealState();
        NotifyOverlapLayoutChanged();
    }

    internal void SetSettingsRevealed(bool revealed)
    {
        if (_isSettingsRevealed == revealed)
        {
            return;
        }

        _isSettingsRevealed = revealed;
        RefreshHoverRevealState();
        NotifyOverlapLayoutChanged();
    }

    internal void TriggerIdleHideTickForTesting() => OnIdleHideTimerTick();

    internal void RefreshHoverRevealState()
    {
        RefreshFramelessVisualState();
        if (BodySurface is null || IdleHitSurface is null)
        {
            return;
        }

        var useHitSurface = State.HideWhenIdle && !IsEdgeDocked;
        IdleHitSurface.Visibility = useHitSurface ? Visibility.Visible : Visibility.Collapsed;

        var interactionOpen = _modalDialogDepth > 0
            || _isTileOrFileDragActive
            || _externalDragOver
            || _isMergeHighlightVisible
            || HasOpenContextMenu();

        var stayVisible = FileBoxHoverRevealRules.ShouldStayVisible(
            State.HideWhenIdle,
            IsEdgeDocked,
            AccessibilityThemeManager.IsHighContrastEnabled,
            IsMouseOver,
            IsTitleEditing,
            interactionOpen,
            IsDraggingOrResizing,
            IsWidgetSelected,
            IsKeyboardFocusWithin,
            _isPeekRevealed,
            _isSettingsRevealed);

        if (stayVisible)
        {
            _idleHideTimer.Stop();
            if (_isIdleHiddenVisual)
            {
                SetIdleHiddenVisual(hidden: false, animate: IsLoaded);
            }
            return;
        }

        if (_isIdleHiddenVisual)
        {
            _idleHideTimer.Stop();
            return;
        }

        _idleHideTimer.Stop();
        _idleHideTimer.Interval = FileBoxHoverRevealRules.ResolveDelay(State.IdleHideDelaySeconds);
        _idleHideTimer.Start();
    }

    private void ApplyHoverRevealVisual(bool animate)
    {
        if (BodySurface is null || IdleHitSurface is null)
        {
            return;
        }

        var useHitSurface = State.HideWhenIdle && !IsEdgeDocked;
        IdleHitSurface.Visibility = useHitSurface ? Visibility.Visible : Visibility.Collapsed;

        if (!useHitSurface)
        {
            _idleHideTimer.Stop();
            SetIdleHiddenVisual(hidden: false, animate: animate);
            return;
        }

        var interactionOpen = _modalDialogDepth > 0
            || _isTileOrFileDragActive
            || _externalDragOver
            || _isMergeHighlightVisible
            || HasOpenContextMenu();

        var stayVisible = FileBoxHoverRevealRules.ShouldStayVisible(
            State.HideWhenIdle,
            IsEdgeDocked,
            AccessibilityThemeManager.IsHighContrastEnabled,
            IsMouseOver,
            IsTitleEditing,
            interactionOpen,
            IsDraggingOrResizing,
            IsWidgetSelected,
            IsKeyboardFocusWithin,
            _isPeekRevealed,
            _isSettingsRevealed);

        if (stayVisible)
        {
            _idleHideTimer.Stop();
            SetIdleHiddenVisual(hidden: false, animate: animate);
        }
        else if (!animate)
        {
            _idleHideTimer.Stop();
            SetIdleHiddenVisual(hidden: true, animate: false);
        }
        else
        {
            RefreshHoverRevealState();
        }
    }

    private void OnIdleHideTimerTick()
    {
        _idleHideTimer.Stop();
        var interactionOpen = _modalDialogDepth > 0
            || _isTileOrFileDragActive
            || _externalDragOver
            || _isMergeHighlightVisible
            || HasOpenContextMenu();

        if (!FileBoxHoverRevealRules.ShouldRunHideTimer(
                State.HideWhenIdle,
                IsEdgeDocked,
                AccessibilityThemeManager.IsHighContrastEnabled,
                IsMouseOver,
                IsTitleEditing,
                interactionOpen,
                IsDraggingOrResizing,
                IsWidgetSelected,
                IsKeyboardFocusWithin,
                _isPeekRevealed,
                _isSettingsRevealed))
        {
            return;
        }

        SetIdleHiddenVisual(hidden: true, animate: IsLoaded);
    }

    private void SetIdleHiddenVisual(bool hidden, bool animate)
    {
        var changed = _isIdleHiddenVisual != hidden;
        _isIdleHiddenVisual = hidden;
        RefreshUnclaimedHighlights();
        if (changed)
        {
            NotifyOverlapLayoutChanged();
        }
        if (IsEdgeDocked && !IsEdgeDockExpanded)
        {
            return;
        }

        var targetOpacity = hidden ? 0d : 1d;
        if (!animate || !CardMotionAnimator.IsAnimationEnabled)
        {
            BodySurface.BeginAnimation(OpacityProperty, null);
            BodySurface.Opacity = targetOpacity;
            _revealFade++;
            ReleaseRevealCache();
            return;
        }

        var durationMs = hidden
            ? FileBoxHoverRevealRules.HideAnimationMilliseconds
            : FileBoxHoverRevealRules.RevealAnimationMilliseconds;
        var animation = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        // Without a cache, fading the body redraws every tile into a layer on every frame of
        // software rendering. The fold animation may already hold a cache of its own; it is
        // left alone then.
        if (BodySurface.CacheMode is null)
        {
            _revealCache = CardMotionAnimator.CreateMotionCache();
            BodySurface.CacheMode = _revealCache;
        }
        // A newer fade replaces this one without raising Completed, so only the latest
        // fade releases the cache.
        var fade = ++_revealFade;
        animation.Completed += (_, _) =>
        {
            if (fade == _revealFade)
            {
                ReleaseRevealCache();
            }
        };
        BodySurface.BeginAnimation(OpacityProperty, animation);
    }

    private System.Windows.Media.BitmapCache? _revealCache;
    private int _revealFade;

    private void ReleaseRevealCache()
    {
        if (_revealCache is not null && ReferenceEquals(BodySurface.CacheMode, _revealCache))
        {
            BodySurface.CacheMode = null;
        }
        _revealCache = null;
    }
}
