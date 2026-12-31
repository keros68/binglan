using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using Color = System.Windows.Media.Color;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    private nint OnCompositionMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Each bar receives its own broadcasts, including those on secondary
        // screens that do not own the shared SystemEvents subscription.
        if (message is DockNativeMethods.WmDisplayChange or DockNativeMethods.WmDpiChanged
            || (message == TaskbarNativeMethods.WmPowerBroadcast && wParam == TaskbarNativeMethods.PbtApmResumeAutomatic))
        {
            if (RequestsReservation) _reservationRecovery.Restart(Environment.TickCount64);
        }
        else if (message == NativeMethods.WmDwmCompositionChanged)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ReapplyAcrylicAfterEnvironmentChange);
        }
        else if (message == WmSettingChange && wParam == SpiSetDeskWallpaper)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => UpdateBackdropSampling(immediate: true));
        }
        return 0;
    }

    private void OnExplorerRestarted()
    {
        CloseTrayPanel();
        ReapplyAcrylicAfterEnvironmentChange();
        RenderModules();
    }

    private void ReapplyAcrylicAfterEnvironmentChange()
    {
        _lastRequestedAcrylicTint = null;
        RefreshAppearance();
    }

    private bool ApplyAcrylicBackdrop(Color? tint, bool retryFailed)
    {
        // The WCA tint is ABGR. Cache the tint as well as the accent state so changes
        // to a frosted bar's color or opacity reach the native backdrop immediately.
        var nextTint = tint is { } color ? (uint)color.A << 24 | (uint)color.B << 16 | (uint)color.G << 8 | color.R : 0u;
        if (_handle != 0 && (nextTint != _lastRequestedAcrylicTint || (retryFailed && _acrylicRequestFailed)))
        {
            // Retry failed native calls when reapplying settings, never on idle foreground checks.
            _lastRequestedAcrylicTint = nextTint;
            var accent = nextTint == 0 ? TaskbarNativeMethods.AccentDisabled : TaskbarNativeMethods.AccentEnableAcrylicBlurBehind;
            _acrylicRequestFailed = !TaskbarNativeMethods.TrySetAccent(_handle, accent, nextTint);
            if (!_acrylicRequestFailed)
            {
                _appliedAcrylicTint = nextTint;
            }
            else if (_appliedAcrylicTint != 0
                && TaskbarNativeMethods.TrySetAccent(_handle, TaskbarNativeMethods.AccentDisabled, 0))
            {
                _appliedAcrylicTint = 0;
                _acrylicRequestFailed = nextTint != 0;
            }
        }
        return nextTint != 0 && !_acrylicRequestFailed && _appliedAcrylicTint == nextTint;
    }

    internal void RefreshAppearance()
    {
        if (_closing)
        {
            return;
        }

        RefreshPopupAppearance();
        ApplySurface(retryFailedAcrylic: true);
        UpdateBackdropSampling(immediate: true);
    }

    internal bool UsesDarkInk => _palette.UseDarkInk;

    private void OnHighContrastChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            CloseTodoFlyout(animate: false);
            CloseClockFlyout();
            CloseInputMethodFlyout();
            CloseSystemFlyouts();
            RefreshAppearance();
        });

    private void ApplySurface(bool retryFailedAcrylic = false)
    {
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var glass = DesktopStyleRules.TopBar(_style, _state);
        var surfaceBrush = FrozenBrush(glass.Surface);
        var frosted = !highContrast && DesktopStyleRules.SupportsTopBarFrostedScrim(glass.Surface);
        var acrylic = ApplyAcrylicBackdrop(!IsCapsule && frosted ? surfaceBrush.Color : null, retryFailedAcrylic);
        _acrylicBackdrop = acrylic;
        Surface.BorderThickness = IsCapsule ? new Thickness(1) : new Thickness(0, 0, 0, 1);
        Surface.CornerRadius = IsCapsule ? new CornerRadius(20) : new CornerRadius(0);
        Surface.HorizontalAlignment = IsCapsule ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        Surface.VerticalAlignment = IsCapsule ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        Surface.Width = IsCapsule ? (_capsuleExpanded ? CapsuleExpandedWidth : _capsuleCompactWidth) : double.NaN;
        Surface.Height = IsCapsule ? (_capsuleExpanded ? _capsuleExpandedHeight : CapsuleHeight) : double.NaN;
        if (IsCapsule)
        {
            _backdropTimer.Stop();
            ClearBackdropSample();
            ApplyInkShadow(null);
            _hasAppliedAdaptivePalette = false;
            _appliedAdaptivePalette = null;
            _appliedAdaptiveInkShadow = null;
            if (!frosted)
            {
                _capsuleGlass?.Dispose();
                _capsuleGlass = null;
            }
            if (_capsuleGlass is null)
            {
                Surface.SetResourceReference(Border.BackgroundProperty, "FloatingGlassSurfaceBrush");
                Surface.SetResourceReference(Border.BorderBrushProperty, "FloatingGlassBorderBrush");
                if (frosted)
                    _capsuleGlass = new DockGlassSurface(this, Surface, "FloatingGlassSurfaceBrush",
                        "FloatingGlassBorderBrush", "FloatingGlassCapsuleBrush");
            }
            _searchPopup?.ApplyLook(ResolveSearchLook());
            return;
        }
        _capsuleGlass?.Dispose();
        _capsuleGlass = null;
        if (highContrast || _state.InkMode != TopBarInkMode.Auto || !BarAdaptiveInkRules.NeedsBackdropSampling(glass.Surface))
        {
            ClearBackdropSample();
            _backdropTimer.Stop();
        }
        ApplyAdaptivePalette(glass, acrylic, highContrast);
        var surfaceColor = surfaceBrush.Color;
        // Keep the whole surface hit-testable while the accent supplies its tint.
        Surface.Background = highContrast ? SystemColors.WindowBrush
            : acrylic ? CreateFrozenColorBrush(Color.FromArgb(1, surfaceColor.R, surfaceColor.G, surfaceColor.B))
            : surfaceBrush;
        Surface.BorderBrush = highContrast
            ? SystemColors.WindowTextBrush
            : FrozenBrush(_palette.BarBorderColor);
        _searchPopup?.ApplyLook(ResolveSearchLook());
    }

    /// <summary>
    /// Shades each module on its own. An effect redraws everything it covers, so one shadow
    /// across the bar would blur the whole screen width again whenever a single number changes.
    /// </summary>
    private void ApplyInkShadow(System.Windows.Media.Effects.Effect? shadow)
    {
        InkShadow = shadow;
        foreach (UIElement module in LeftModules.Children)
        {
            module.Effect = shadow;
        }
        foreach (UIElement module in RightModules.Children)
        {
            module.Effect = shadow;
        }
        CenterHost.Effect = shadow;
    }

    /// <summary>The contrast shadow behind the bar's text, or null when the surface needs none.</summary>
    internal System.Windows.Media.Effects.Effect? InkShadow { get; private set; }

    private void ApplyAdaptivePalette(DockGlass glass, bool acrylic, bool highContrast)
    {
        var palette = BarAdaptiveInkRules.ResolveTopBarPalette(
            glass,
            acrylic,
            _sampledBackdrop,
            _state.InkMode);
        var inkShadowDark = !highContrast && BarAdaptiveInkRules.NeedsBackdropSampling(glass.Surface)
            ? (bool?)palette.UseDarkInk : null;
        _palette = palette;

        if (_hasAppliedAdaptivePalette
            && _appliedAdaptiveHighContrast == highContrast
            && _appliedAdaptiveInkShadow == inkShadowDark
            && (highContrast || Equals(_appliedAdaptivePalette, palette)))
        {
            return;
        }

        _hasAppliedAdaptivePalette = true;
        _appliedAdaptiveHighContrast = highContrast;
        _appliedAdaptiveInkShadow = inkShadowDark;
        _appliedAdaptivePalette = palette;

        ApplyInkShadow(inkShadowDark is { } usesDarkInk
            ? PopupGlassBackdrop.InkShadow(usesDarkInk)
            : null);

        if (highContrast)
        {
            Resources["TopBarInkBrush"] = SystemColors.WindowTextBrush;
            Resources["TopBarMutedInkBrush"] = SystemColors.WindowTextBrush;
            Resources["TopBarHoverBrush"] = SystemColors.HighlightBrush;
            Resources["TopBarPressedBrush"] = SystemColors.HighlightBrush;
            Resources["TopBarSearchBackgroundBrush"] = SystemColors.ControlBrush;
            Resources["TopBarSearchHoverBrush"] = SystemColors.HighlightBrush;
            Resources["TopBarSearchBorderBrush"] = SystemColors.WindowTextBrush;
            Resources["TopBarBadgeBackgroundBrush"] = SystemColors.ControlBrush;
            Resources["TopBarAttentionBrush"] = SystemColors.HighlightBrush;
            return;
        }

        Resources["TopBarInkBrush"] = FrozenBrush(palette.Foreground);
        Resources["TopBarMutedInkBrush"] = FrozenBrush(palette.MutedForeground);
        Resources["TopBarHoverBrush"] = FrozenBrush(palette.HoverBackground);
        Resources["TopBarPressedBrush"] = FrozenBrush(palette.PressedBackground);
        Resources["TopBarSearchBackgroundBrush"] = FrozenBrush(palette.SearchBackground);
        Resources["TopBarSearchHoverBrush"] = FrozenBrush(palette.SearchHoverBackground);
        Resources["TopBarSearchBorderBrush"] = FrozenBrush(palette.SearchBorder);
        Resources["TopBarBadgeBackgroundBrush"] = FrozenBrush(palette.BadgeBackground);
        Resources["TopBarAttentionBrush"] = FrozenBrush(palette.AttentionForeground);
    }

    internal void SetSessionLocked(bool locked)
    {
        if (_closing || _sessionLocked == locked)
        {
            return;
        }
        _sessionLocked = locked;
        UpdatePerformanceVisibility();
        if (locked)
        {
            _backdropTimer.Stop();
            _foregroundTimer.Stop();
            _ambientTimer.Stop();
            _clockTimer.Stop();
            return;
        }
        if (RequestsReservation) _reservationRecovery.Restart(Environment.TickCount64);
        _foregroundTimer.Start();
        _ambientTimer.Start();
        if (IsVisible && IsLoaded) RenderModules();
        ArmClockTimer();
        UpdateBackdropSampling(immediate: true);
        RefreshSystemFacts();
        UpdateForForeground();
    }

    private bool CanSampleBackdrop => !_closing && !_sessionLocked && !IsCapsule && IsVisible && !_trueFullScreenForeground
        && _state.InkMode == TopBarInkMode.Auto
        && !AccessibilityThemeManager.IsHighContrastEnabled && !SystemParameters.HighContrast;

    private bool IsBackdropSampleObstructed => HasAnyOpenFlyout || _searchPopup is not null || _menuOpen
        || _appBar is { IsReserved: true, IsFullScreenDetected: true };

    private void ClearBackdropSample()
    {
        _sampledBackdrop = null;
        _pendingInkChange = false;
    }

    private void UpdateBackdropSampling(bool immediate)
    {
        if (!CanSampleBackdrop)
        {
            _backdropTimer.Stop();
            return;
        }

        var glass = DesktopStyleRules.TopBar(_style, _state);
        if (!BarAdaptiveInkRules.NeedsBackdropSampling(glass.Surface))
        {
            _backdropTimer.Stop();
            return;
        }

        if (immediate)
        {
            _pendingInkChange = false;
            _backdropUnchangedStreak = 0;
            _backdropTimer.Interval = TimeSpan.FromMilliseconds(BarAdaptiveInkRules.BackdropSampleInitialIntervalMs);
        }
        if (!_backdropTimer.IsEnabled)
        {
            _backdropTimer.Start();
        }
        if (immediate)
        {
            ScheduleBackdropSample();
        }
    }

    private void ResetBackdropSamplingInterval()
    {
        _backdropUnchangedStreak = 0;
        var initial = TimeSpan.FromMilliseconds(BarAdaptiveInkRules.BackdropSampleInitialIntervalMs);
        if (_backdropTimer.Interval > initial)
        {
            _backdropTimer.Interval = initial;
        }
    }

    private void ScheduleBackdropSample()
    {
        if (!CanSampleBackdrop || IsBackdropSampleObstructed)
        {
            return;
        }

        var bounds = _appBar?.Bounds;
        if (bounds is not { HasArea: true } barBounds)
        {
            return;
        }

        var glass = DesktopStyleRules.TopBar(_style, _state);
        if (!BarAdaptiveInkRules.NeedsBackdropSampling(glass.Surface))
        {
            _backdropTimer.Stop();
            return;
        }

        if (Interlocked.CompareExchange(ref _backdropSampleInFlight, 1, 0) != 0)
        {
            return;
        }

        var surface = glass.Surface;
        var sampledAcrylic = _acrylicBackdrop;
        var sampledOverlap = _smartHideOverlappingWindow;
        Task.Run(() =>
        {
            try
            {
                if (_closing) return;
                var sampled = ScreenBackdropSampler.SampleTopBarBackdrop(barBounds, surface);
                if (_closing || sampled is null) return;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!CanSampleBackdrop || IsBackdropSampleObstructed || _appBar?.Bounds != barBounds
                        || sampledOverlap != _smartHideOverlappingWindow) return;
                    var currentGlass = DesktopStyleRules.TopBar(_style, _state);
                    if (surface != currentGlass.Surface || sampledAcrylic != _acrylicBackdrop) return;
                    var previousBackdrop = _sampledBackdrop;
                    (_sampledBackdrop, _pendingInkChange) = BarAdaptiveInkRules.FilterTopBarBackdrop(
                        surface, previousBackdrop, sampled.Value, _pendingInkChange);
                    if (_pendingInkChange)
                    {
                        ResetBackdropSamplingInterval();
                        return;
                    }
                    var previousDark = _palette.UseDarkInk;
                    ApplyAdaptivePalette(currentGlass, _acrylicBackdrop, highContrast: false);
                    var changed = previousDark != _palette.UseDarkInk
                        || BarAdaptiveInkRules.HasMeaningfulBackdropChange(previousBackdrop, sampled);
                    _backdropUnchangedStreak = changed ? 0 : Math.Min(_backdropUnchangedStreak + 1, 10);
                    _backdropTimer.Interval = TimeSpan.FromMilliseconds(
                        BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(_backdropUnchangedStreak));
                    if (previousDark != _palette.UseDarkInk)
                    {
                        Surface.BorderBrush = FrozenBrush(_palette.BarBorderColor);
                    }
                });
            }
            finally
            {
                Interlocked.Exchange(ref _backdropSampleInFlight, 0);
            }
        });
    }

    /// <summary>Whether the last successful native accent command installed a tint.</summary>
    internal bool IsAcrylicSurface => _appliedAcrylicTint != 0;
}
