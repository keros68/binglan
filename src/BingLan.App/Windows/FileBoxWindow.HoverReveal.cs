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
    private bool _isOccludedByExpandedBox;
    private long _overlapRecencyOrder;
    private CardShadow _effectiveCardShadow = CardShadow.None;

    internal event Action<FileBoxWindow>? OverlapLayoutChanged;

    internal bool IsIdleHiddenVisual => _isIdleHiddenVisual;

    internal bool IsOccludedByExpandedBox => _isOccludedByExpandedBox;

    internal bool IsIdleHideTimerRunning => _idleHideTimer.IsEnabled;

    internal void TouchOverlapRecency() => _overlapRecencyOrder = System.Diagnostics.Stopwatch.GetTimestamp();

    internal void NotifyOverlapLayoutChanged() => OverlapLayoutChanged?.Invoke(this);

    internal void SetOccludedByExpandedBox(bool occluded)
    {
        if (_isOccludedByExpandedBox == occluded)
        {
            return;
        }

        _isOccludedByExpandedBox = occluded;
        if (WindowContentRoot is not null)
        {
            // Keep Window.IsVisible true and placement untouched; hiding the root visual inside
            // this AllowsTransparency window makes all pixels alpha=0 (click-through and invisible)
            // without altering persisted state, desktop-layer ownership or Alt+Tab.
            WindowContentRoot.Visibility = occluded ? Visibility.Hidden : Visibility.Visible;
            WindowContentRoot.IsHitTestVisible = !occluded;
        }
    }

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

        // Route the card shadow onto BodySurface rather than the window root so fading BodySurface
        // to opacity 0 while idle leaves no lingering shadow halo over the #01FFFFFF hit surface.
        BodySurface.Effect = AccessibilityThemeManager.IsHighContrastEnabled || IsFramelessVisual
            ? null
            : CreateCardShadowEffect(shadow);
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
