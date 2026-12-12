using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    /// <summary>Whether the window shows the Mica material instead of the solid page colour.</summary>
    internal bool IsBackdropActive { get; private set; }

    /// <summary>Whether the window uses its dark palette, following the Windows app mode.</summary>
    internal bool IsDarkTheme { get; private set; }

    private const int WmSettingChange = 0x001A;

    private void ReapplyTheme(object? sender, EventArgs e) => ApplyTheme();

    /// <summary>
    /// Light or dark with the Windows app mode, translucent over Mica and solid without
    /// it, and system colours in high contrast. The palette lives in this window's own
    /// resources, so the cards and other dialogs keep their colours.
    /// </summary>
    private void ApplyTheme()
    {
        IsDarkTheme = AccessibilityThemeManager.IsDarkAppMode && !AccessibilityThemeManager.IsHighContrastEnabled;
        IsBackdropActive = SettingsBackdrop.Apply(this, IsDarkTheme);
        SettingsPalette.Apply(
            Resources,
            AccessibilityThemeManager.IsHighContrastEnabled,
            IsDarkTheme,
            translucent: IsBackdropActive,
            includeShared: true);
    }

    // Switching the app mode or the transparency effects arrives as ImmersiveColorSet.
    private nint ThemeMessageHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmSettingChange
            && lParam != 0
            && System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            Dispatcher.BeginInvoke(ApplyTheme);
        }
        return 0;
    }

    private void SystemParameters_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea))
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isClosed)
                {
                    ApplyHostWorkAreaConstraint(recenter: false);
                }
                UpdatePresetPreview(GetSelectedPreset());
            });
        }
        else if (e.PropertyName is nameof(SystemParameters.ClientAreaAnimation) or null or "")
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isClosed)
                {
                    RefreshDockHoverMagnificationHint();
                }
            });
        }
    }

    private void SettingsWindow_DpiChanged(object sender, DpiChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                ApplyHostWorkAreaConstraint(recenter: false);
            }
        });

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!_isClosed)
            {
                ApplyHostWorkAreaConstraint(recenter: false);
                RefreshMultiScreenUi();
                RefreshSurfaceMonitorChoices();
            }
        });

    internal void ApplyWorkAreaConstraint(Rect workArea, bool recenter)
    {
        var bounds = SettingsWindowSizingRules.Resolve(
            workArea.Left,
            workArea.Top,
            workArea.Width,
            workArea.Height);

        MinWidth = bounds.MinWidth;
        MinHeight = bounds.MinHeight;

        if (recenter)
        {
            Width = bounds.Width;
            Height = bounds.Height;
            Left = bounds.Left;
            Top = bounds.Top;
            return;
        }

        if (WindowState != WindowState.Normal)
        {
            return;
        }

        var safeLeft = double.IsFinite(workArea.Left) ? workArea.Left : bounds.Left;
        var safeTop = double.IsFinite(workArea.Top) ? workArea.Top : bounds.Top;
        var safeWidth = double.IsFinite(workArea.Width) && workArea.Width > 0d
            ? workArea.Width
            : bounds.Width;
        var safeHeight = double.IsFinite(workArea.Height) && workArea.Height > 0d
            ? workArea.Height
            : bounds.Height;

        if (!double.IsFinite(Width) || Width > safeWidth)
        {
            Width = Math.Max(bounds.MinWidth, Math.Min(SettingsWindowSizingRules.DefaultWidth, safeWidth));
        }
        if (!double.IsFinite(Height) || Height > safeHeight)
        {
            Height = Math.Max(bounds.MinHeight, Math.Min(SettingsWindowSizingRules.DefaultHeight, safeHeight));
        }

        var currentWidth = double.IsFinite(Width) ? Width : bounds.Width;
        var currentHeight = double.IsFinite(Height) ? Height : bounds.Height;
        var maxLeft = safeLeft + Math.Max(0d, safeWidth - currentWidth);
        var maxTop = safeTop + Math.Max(0d, safeHeight - currentHeight);
        Left = double.IsFinite(Left) ? Math.Clamp(Left, safeLeft, maxLeft) : bounds.Left;
        Top = double.IsFinite(Top) ? Math.Clamp(Top, safeTop, maxTop) : bounds.Top;
    }

    private void ApplyHostWorkAreaConstraint(bool recenter)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = ResolveHostMonitor(handle);
        if (handle == 0 || monitor is null || !monitor.WorkingArea.HasArea)
        {
            ApplyWorkAreaConstraint(ResolveHostWorkAreaDip(), recenter);
            return;
        }

        var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
        var areaWidthDip = monitor.WorkingArea.Width / scale;
        var areaHeightDip = monitor.WorkingArea.Height / scale;
        var bounds = SettingsWindowSizingRules.Resolve(0d, 0d, areaWidthDip, areaHeightDip);

        MinWidth = bounds.MinWidth;
        MinHeight = bounds.MinHeight;

        if (!recenter && WindowState != WindowState.Normal)
        {
            return;
        }

        var workArea = monitor.WorkingArea;
        var targetWidthPx = Math.Clamp((int)Math.Round(bounds.Width * scale), 1, workArea.Width);
        var targetHeightPx = Math.Clamp((int)Math.Round(bounds.Height * scale), 1, workArea.Height);
        int targetLeftPx;
        int targetTopPx;

        if (recenter || !DockNativeMethods.GetWindowRect(handle, out var current))
        {
            targetLeftPx = workArea.Left + Math.Max(0, (workArea.Width - targetWidthPx) / 2);
            targetTopPx = workArea.Top + Math.Max(0, (workArea.Height - targetHeightPx) / 2);
        }
        else
        {
            var currentWidthPx = Math.Max(1, current.Right - current.Left);
            var currentHeightPx = Math.Max(1, current.Bottom - current.Top);
            var minWidthPx = Math.Max(1, (int)Math.Ceiling(bounds.MinWidth * scale));
            var minHeightPx = Math.Max(1, (int)Math.Ceiling(bounds.MinHeight * scale));
            targetWidthPx = currentWidthPx > workArea.Width
                ? Math.Clamp(Math.Max(minWidthPx, targetWidthPx), 1, workArea.Width)
                : currentWidthPx;
            targetHeightPx = currentHeightPx > workArea.Height
                ? Math.Clamp(Math.Max(minHeightPx, targetHeightPx), 1, workArea.Height)
                : currentHeightPx;
            var maxLeftPx = workArea.Left + Math.Max(0, workArea.Width - targetWidthPx);
            var maxTopPx = workArea.Top + Math.Max(0, workArea.Height - targetHeightPx);
            targetLeftPx = Math.Clamp(current.Left, workArea.Left, maxLeftPx);
            targetTopPx = Math.Clamp(current.Top, workArea.Top, maxTopPx);
        }

        var targetRect = new BingLan.Core.Dock.PixelRect(
            targetLeftPx,
            targetTopPx,
            targetLeftPx + targetWidthPx,
            targetTopPx + targetHeightPx);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (DockNativeMethods.GetWindowRect(handle, out var actual)
                && new BingLan.Core.Dock.PixelRect(actual.Left, actual.Top, actual.Right, actual.Bottom) == targetRect)
            {
                break;
            }

            NativeMethods.SetWindowPos(
                handle,
                0,
                targetRect.Left,
                targetRect.Top,
                targetRect.Width,
                targetRect.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
    }

    private MonitorSnapshot? ResolveHostMonitor(nint handle)
    {
        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return null;
        }

        MonitorSnapshot? monitor = null;
        if (handle != 0)
        {
            var monitorHandle = DockNativeMethods.MonitorFromWindow(
                handle,
                DockNativeMethods.MonitorDefaultToNearest);
            monitor = monitors.FirstOrDefault(candidate => candidate.MonitorHandle == monitorHandle);
        }
        else if (DockNativeMethods.GetCursorPos(out var cursor))
        {
            monitor = monitors.FirstOrDefault(candidate =>
                candidate.Bounds.ContainsPoint(cursor.X, cursor.Y));
        }

        return monitor ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary) ?? monitors[0];
    }

    private Rect ResolveHostWorkAreaDip()
    {
        var monitor = ResolveHostMonitor(new WindowInteropHelper(this).Handle);
        if (monitor is null)
        {
            return SystemParameters.WorkArea;
        }

        var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
        return new Rect(
            monitor.WorkingArea.Left / scale,
            monitor.WorkingArea.Top / scale,
            monitor.WorkingArea.Width / scale,
            monitor.WorkingArea.Height / scale);
    }
}
