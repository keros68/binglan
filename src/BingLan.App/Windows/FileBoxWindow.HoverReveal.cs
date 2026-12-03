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

        // 卡片窗口的客户区就是卡片本身，投影画在卡片外侧会被窗口裁掉，实际能看见的只有透过
        // 半透明底色压在卡片背后的那层暗色。但把 DropShadowEffect 挂在正文上，每帧都要按卡片面积
        // 重新模糊一遍，展开/收起动画收尾那次重绘会因此被拖到 60–100ms，窗口在那几帧里是空的
        // （就是那下“闪”）。改用一块纯色圆角底片还原那层暗色，重绘不再需要模糊。
        BodySurface.Effect = null;
        if (CardShadowPlateFill is not null)
        {
            CardShadowPlateFill.Opacity = AccessibilityThemeManager.IsHighContrastEnabled || IsFramelessVisual
                ? 0d
                : shadow switch
                {
                    CardShadow.Soft => 0.08d,
                    CardShadow.Strong => 0.14d,
                    _ => 0d
                };
        }
    }

    protected override void OnSelectionChanged(bool isSelected)
    {
        base.OnSelectionChanged(isSelected);
        RefreshHoverRevealState();
    }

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
            return;
        }

        var durationMs = hidden
            ? FileBoxHoverRevealRules.HideAnimationMilliseconds
            : FileBoxHoverRevealRules.RevealAnimationMilliseconds;
        var animation = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BodySurface.BeginAnimation(OpacityProperty, animation);
    }
}
