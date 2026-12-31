using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    internal void RefreshAdaptiveAppearance()
    {
        if (_closing)
        {
            return;
        }

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        if (highContrast)
        {
            _sampledBackdrop = null;
            _lastAdaptiveDarkInk = null;
            _appliedAdaptiveColors = null;
            _backdropTimer.Stop();
            Resources.Remove("DockRunningDotBrush");
            Resources.Remove("DockSurfaceBorderBrush");
            Resources.Remove("DockDividerBrush");
            return;
        }

        var baseGlass = DesktopStyleRules.Dock(_style, _state);
        var needsSampling = BarAdaptiveInkRules.NeedsBackdropSampling(baseGlass.Surface, hasDarkAcrylicScrim: false);
        if (!needsSampling)
        {
            _sampledBackdrop = null;
            _lastAdaptiveDarkInk = null;
            _backdropTimer.Stop();
        }

        ApplyDockAdaptiveResources(baseGlass, needsSampling);
        UpdateBackdropSampling(immediate: needsSampling);
    }

    private void OnHighContrastChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(RefreshAdaptiveAppearance);

    private void ApplyDockAdaptiveResources(DockGlass baseGlass, bool needsSampling)
    {
        var adaptive = BarAdaptiveInkRules.ResolveDockAdaptiveColors(
            baseGlass,
            needsSampling ? _sampledBackdrop : null,
            needsSampling ? _lastAdaptiveDarkInk : null);
        _lastAdaptiveDarkInk = needsSampling ? adaptive.UseDarkInk : null;
        if (Equals(_appliedAdaptiveColors, adaptive))
        {
            return;
        }

        _appliedAdaptiveColors = adaptive;
        Resources["DockRunningDotBrush"] = CreateFrozenBrush(adaptive.RunningDot);
        Resources["DockSurfaceBorderBrush"] = CreateFrozenBrush(adaptive.Border);
        Resources["DockDividerBrush"] = CreateFrozenBrush(adaptive.Divider);
    }

    internal void SetSessionLocked(bool locked)
    {
        if (_closing || _sessionLocked == locked)
        {
            return;
        }
        _sessionLocked = locked;
        UpdatePerformanceDemand();
        _appBar?.SetSessionLocked(locked);
        _watcher.SetPaused(locked);
        if (locked)
        {
            _windowPreview.Close();
            _clockTimer?.Stop();
            _backdropTimer.Stop();
            _foregroundTimer.Stop();
            return;
        }
        _foregroundTimer.Start();
        if (_minuteWidgets && IsVisible) OnClockTick(this, EventArgs.Empty);
        UpdateBackdropSampling(immediate: true);
        UpdateForForeground();
    }

    private void UpdateBackdropSampling(bool immediate)
    {
        if (_closing || _sessionLocked || !IsVisible || _hiddenBySmartHide || _trueFullScreenForeground
            || AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast)
        {
            _backdropTimer.Stop();
            return;
        }

        var baseGlass = DesktopStyleRules.Dock(_style, _state);
        if (!BarAdaptiveInkRules.NeedsBackdropSampling(baseGlass.Surface, hasDarkAcrylicScrim: false))
        {
            _backdropTimer.Stop();
            return;
        }

        if (immediate)
        {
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

    private nint _lastBackdropForegroundWindow;
    private PixelRect _lastBackdropForegroundRect;
    private bool _hasLastBackdropForegroundRect;

    private static bool IntersectsDockBackdropZone(PixelRect dockBounds, PixelRect windowBounds, int marginPixels = 48) =>
        dockBounds.HasArea
        && windowBounds.HasArea
        && windowBounds.Right > dockBounds.Left - marginPixels
        && windowBounds.Left < dockBounds.Right + marginPixels
        && windowBounds.Bottom > dockBounds.Top - marginPixels
        && windowBounds.Top < dockBounds.Bottom + marginPixels;

    private static bool TryReadVisibleForegroundRect(nint window, out PixelRect rect)
    {
        rect = default;
        if (window != 0
            && NativeMethods.IsWindowVisible(window)
            && !NativeMethods.IsIconic(window)
            && DockNativeMethods.GetWindowRect(window, out var raw)
            && raw.Right > raw.Left
            && raw.Bottom > raw.Top)
        {
            rect = new PixelRect(raw.Left, raw.Top, raw.Right, raw.Bottom);
            return true;
        }

        return false;
    }

    private void SyncBackdropForegroundBounds(nint activeWindow)
    {
        if (activeWindow != 0
            && activeWindow == _lastBackdropForegroundWindow
            && TryReadVisibleForegroundRect(activeWindow, out var currentRect))
        {
            _lastBackdropForegroundRect = currentRect;
            _hasLastBackdropForegroundRect = true;
        }
    }

    private void OnForegroundChangedForBackdrop()
    {
        var dockBounds = GetDockSurfacePixelRect();
        if (!dockBounds.HasArea)
        {
            ResetBackdropSamplingInterval();
            return;
        }

        var foreground = DockNativeMethods.GetForegroundWindow();
        var hasRect = TryReadVisibleForegroundRect(foreground, out var currentRect);
        var affectsDock = !_hasLastBackdropForegroundRect
            || IntersectsDockBackdropZone(dockBounds, _lastBackdropForegroundRect)
            || !hasRect
            || IntersectsDockBackdropZone(dockBounds, currentRect);
        _lastBackdropForegroundWindow = foreground;
        _lastBackdropForegroundRect = currentRect;
        _hasLastBackdropForegroundRect = hasRect;
        if (affectsDock)
        {
            ResetBackdropSamplingInterval();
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
        if (_closing || _sessionLocked || !IsVisible || _hiddenBySmartHide || _trueFullScreenForeground
            || AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast)
        {
            return;
        }

        if (_appBar?.Monitor is not { } monitor)
        {
            return;
        }

        var baseGlass = DesktopStyleRules.Dock(_style, _state);
        if (!BarAdaptiveInkRules.NeedsBackdropSampling(baseGlass.Surface, hasDarkAcrylicScrim: false))
        {
            _backdropTimer.Stop();
            return;
        }

        var dockBounds = GetDockSurfacePixelRect();
        if (!dockBounds.HasArea)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _backdropSampleInFlight, 1, 0) != 0)
        {
            return;
        }

        var monitorBounds = monitor.Bounds;
        var edge = CurrentEdge;
        Task.Run(() =>
        {
            try
            {
                if (_closing) return;
                var sampled = ScreenBackdropSampler.SampleDockBackdrop(dockBounds, monitorBounds, edge);
                if (_closing || sampled is null) return;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_closing || _sessionLocked || !IsVisible || _hiddenBySmartHide) return;
                    if (AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast) return;
                    var previousBackdrop = _sampledBackdrop;
                    var previousDark = _lastAdaptiveDarkInk;
                    _sampledBackdrop = sampled;
                    var currentGlass = DesktopStyleRules.Dock(_style, _state);
                    var stillNeedsSampling = BarAdaptiveInkRules.NeedsBackdropSampling(
                        currentGlass.Surface,
                        hasDarkAcrylicScrim: false);
                    ApplyDockAdaptiveResources(currentGlass, stillNeedsSampling);
                    var changed = previousDark != _lastAdaptiveDarkInk
                        || BarAdaptiveInkRules.HasMeaningfulBackdropChange(previousBackdrop, sampled);
                    _backdropUnchangedStreak = changed ? 0 : Math.Min(_backdropUnchangedStreak + 1, 10);
                    _backdropTimer.Interval = TimeSpan.FromMilliseconds(
                        BarAdaptiveInkRules.ResolveBackdropSampleIntervalMs(_backdropUnchangedStreak));
                });
            }
            finally
            {
                Interlocked.Exchange(ref _backdropSampleInFlight, 0);
            }
        });
    }

    private PixelRect GetDockSurfacePixelRect()
    {
        if (_glass.BackgroundBounds is { HasArea: true } backdropBounds)
        {
            return backdropBounds;
        }
        if (_handle != 0 && DockNativeMethods.GetWindowRect(_handle, out var native))
        {
            return new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        }
        return _appBar?.Bounds ?? default;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)!);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateUnreadPillBrush()
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x3B, 0x30));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateAttentionBrush()
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x7A, 0x2F));
        brush.Freeze();
        return brush;
    }
}
