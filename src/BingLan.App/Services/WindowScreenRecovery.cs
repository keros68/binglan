using System.Windows;
using System.Windows.Interop;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Services;

/// <summary>
/// Moves a desktop card back into view when a monitor is disconnected or the
/// resolution or scaling changes and the card no longer shows on any work area.
/// </summary>
internal static class WindowScreenRecovery
{
    private const int MinimumVisiblePixels = 64;

    // The arrangement of monitors the cards were last placed for. Null until startup has
    // placed them; while it differs from the live arrangement, a display change is still
    // being handled and moves made by Windows or by the recovery are not remembered.
    private static string? _settledLayout;
    private static IReadOnlyList<MonitorSnapshot> _settledMonitors = [];
    private static volatile bool _layoutChangeRaised;
    private static bool _waitingForMonitors;
    private static int _deferShowRecoveryDepth;

    internal static bool IsShowRecoveryDeferred => _deferShowRecoveryDepth > 0;

    internal static IDisposable DeferShowRecovery()
    {
        _deferShowRecoveryDepth++;
        return new ShowRecoveryDeferralScope();
    }

    private sealed class ShowRecoveryDeferralScope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _deferShowRecoveryDepth = Math.Max(0, _deferShowRecoveryDepth - 1);
        }
    }

    /// <summary>
    /// Raised once when a card moves on an arrangement of monitors that has not been
    /// settled yet, for changes that arrive without a display-settings event.
    /// </summary>
    internal static event Action? LayoutChanged;

    internal static string CurrentLayout() =>
        DisplayLayoutRules.Key(MonitorCatalog.GetAll().Select(monitor => (monitor.Bounds, monitor.Dpi)));

    // The original resolution can return before Windows has finished moving HWNDs.
    // Keep writes suspended through that interval, even when the key matches again.
    internal static void BeginLayoutChange() => _layoutChangeRaised = true;

    // Keep writes suspended, but re-arm notifications even when the same layout returns.
    internal static void WaitForMonitors() => _waitingForMonitors = true;

    /// <summary>Starts remembering card positions for the arrangement now in use.</summary>
    internal static bool SettleLayout(string? expectedLayout = null)
    {
        var monitors = MonitorCatalog.GetAll();
        var key = DisplayLayoutRules.Key(monitors.Select(monitor => (monitor.Bounds, monitor.Dpi)));
        if (monitors.Count == 0 || (expectedLayout is not null && key != expectedLayout))
        {
            return false;
        }
        _settledMonitors = monitors;
        _settledLayout = key;
        _waitingForMonitors = false;
        _layoutChangeRaised = false;
        return true;
    }

    internal static bool IsLayoutTransitioning() =>
        _layoutChangeRaised || (_settledLayout is not null && CurrentLayout() != _settledLayout);

    internal static void NotifyLayoutChangedIfNeeded(bool displayMessage = false)
    {
        if (LayoutChanged is not null && (_waitingForMonitors
            ? CurrentLayout().Length > 0
            : !_layoutChangeRaised && _settledLayout is not null && (displayMessage || CurrentLayout() != _settledLayout)))
        {
            _waitingForMonitors = false;
            _layoutChangeRaised = true;
            LayoutChanged?.Invoke();
        }
    }

    /// <summary>
    /// Remembers the card's spot for the arrangement now in use: its current bounds, or
    /// <paramref name="bounds"/> when the card sits pushed aside from where the user put it.
    /// </summary>
    internal static bool RememberLayout(Window window, WindowPlacement placement, PixelRect? bounds = null)
    {
        if (_layoutChangeRaised)
        {
            if (_waitingForMonitors) NotifyLayoutChangedIfNeeded();
            return false;
        }
        if (_settledLayout is null)
        {
            return true;
        }

        var layout = CurrentLayout();
        if (layout != _settledLayout)
        {
            NotifyLayoutChangedIfNeeded(displayMessage: true);
            return false;
        }

        if (bounds is { } spot)
        {
            DisplayLayoutRules.Remember(placement, layout, spot);
            return true;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0 && DockNativeMethods.GetWindowRect(handle, out var native))
        {
            DisplayLayoutRules.Remember(
                placement,
                layout,
                new PixelRect(native.Left, native.Top, native.Right, native.Bottom));
        }
        return true;
    }

    /// <summary>Puts a card back where it last sat on the arrangement of monitors now in use.</summary>
    internal static bool RestoreLayout(Window window, WindowPlacement placement)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || !DisplayLayoutRules.TryRecall(placement, CurrentLayout(), out var target))
        {
            return false;
        }

        var scale = ResolveTargetScale(target, MonitorCatalog.GetAll(), window);
        target = KeepFixedSize(window, target, scale);
        var minWidth = window.MinWidth > 0d ? (int)Math.Ceiling(window.MinWidth * scale) : 1;
        var minHeight = window.MinHeight > 0d ? (int)Math.Ceiling(window.MinHeight * scale) : 1;
        var clampedTarget = new PixelRect(
            target.Left,
            target.Top,
            target.Left + Math.Max(target.Width, minWidth),
            target.Top + Math.Max(target.Height, minHeight));

        var moved = false;
        // Moving onto a monitor with other scaling resizes the window for that scaling;
        // the second pass puts back the size remembered on it.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!DockNativeMethods.GetWindowRect(handle, out var native)
                || new PixelRect(native.Left, native.Top, native.Right, native.Bottom) == clampedTarget)
            {
                break;
            }

            moved |= NativeMethods.SetWindowPos(
                handle,
                0,
                clampedTarget.Left,
                clampedTarget.Top,
                clampedTarget.Width,
                clampedTarget.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
        return moved;
    }

    /// <summary>
    /// Keeps a remembered spot's corner but gives it the size the card's layout fixes, at the
    /// target's scaling; other cards keep the remembered size.
    /// </summary>
    internal static PixelRect KeepFixedSize(Window window, PixelRect target, double scale) =>
        window is BingLan.App.Windows.WidgetWindowBase { FixedLayoutSize: { } size }
            ? new PixelRect(
                target.Left,
                target.Top,
                target.Left + Math.Max(1, (int)Math.Round(size.Width * scale)),
                target.Top + Math.Max(1, (int)Math.Round(size.Height * scale)))
            : target;

    /// <summary>Whether the placement remembers a spot for the arrangement of monitors now in use.</summary>
    internal static bool HasCurrentLayout(WindowPlacement placement) =>
        DisplayLayoutRules.TryRecall(placement, CurrentLayout(), out _);

    /// <summary>
    /// Gathers cards that meet an arrangement of monitors for the first time: cards
    /// without a remembered spot move fully into the nearest work area, cascaded so
    /// they do not stack on one another or on the settled cards. Works while a card
    /// is hidden, so a monitor lost in the meantime does not leave it off-screen
    /// when it is shown again.
    /// </summary>
    internal static void GatherOnArrival(
        IEnumerable<(Window Window, WindowPlacement? Placement)> arrivals, IEnumerable<Window> settled)
    {
        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return;
        }

        PixelRect? ReadRect(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == 0 || !DockNativeMethods.GetWindowRect(handle, out var native))
            {
                return null;
            }
            var rect = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
            return rect.HasArea ? rect : null;
        }

        var reserved = new List<PixelRect>();
        foreach (var window in settled)
        {
            if (ReadRect(window) is { } spot)
            {
                reserved.Add(spot);
            }
        }

        var entries = new List<(nint Handle, PixelRect Current, PixelRect Desired, Window Window)>();
        foreach (var (window, placement) in arrivals)
        {
            if (ReadRect(window) is { } current)
            {
                var desired = ProjectArrival(placement, monitors) ?? current;
                entries.Add((new WindowInteropHelper(window).Handle, current, desired, window));
            }
        }
        if (entries.Count == 0)
        {
            return;
        }

        // The card's own WPF minimum, in pixels of its destination monitor, is how far an
        // overcrowded gather may shrink it; smaller would be pushed back by the window.
        var primaryMonitor = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        (int Width, int Height)? MinimumOf(Window window, PixelRect current)
        {
            if (window.MinWidth <= 0 || window.MinHeight <= 0)
            {
                return null;
            }

            var targetScale = ResolveTargetScale(current, monitors, window, primaryMonitor.Dpi / 96d);
            return ((int)Math.Ceiling(window.MinWidth * targetScale), (int)Math.Ceiling(window.MinHeight * targetScale));
        }
        var minimumSizes = entries
            .Select(entry => MinimumOf(entry.Window, entry.Desired))
            .ToList();
        var workAreas = monitors.Select(monitor => monitor.WorkingArea).ToArray();
        var gatheredCards = entries
            .Select((entry, idx) =>
            {
                if (entry.Window is BingLan.App.Windows.WidgetWindowBase { PreferClampHeightAtBottomEdge: true } widget
                    && minimumSizes[idx] is { } floor)
                {
                    var card = entry.Desired;
                    var topCenterX = (card.Left + card.Right) / 2;
                    var hostArea = workAreas.FirstOrDefault(area =>
                        area.HasArea
                        && topCenterX >= area.Left && topCenterX < area.Right
                        && card.Top >= area.Top && card.Top < area.Bottom);
                    if (hostArea.HasArea && card.Bottom > hostArea.Bottom)
                    {
                        return PlacementResolver.FitExpandedWithinWorkArea(
                            card,
                            hostArea,
                            floor.Height,
                            anchorTop: true,
                            isLocked: widget.IsWidgetLocked);
                    }
                }
                return entry.Desired;
            })
            .ToList();

        var targets = DisplayArrivalRules.Gather(
            gatheredCards,
            workAreas,
            primaryMonitor.WorkingArea,
            reserved,
            minimumSizes);
        for (var index = 0; index < entries.Count; index++)
        {
            var target = targets[index];
            if (target == entries[index].Current)
            {
                continue;
            }
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (DockNativeMethods.GetWindowRect(entries[index].Handle, out var updated)
                    && new PixelRect(updated.Left, updated.Top, updated.Right, updated.Bottom) == target)
                {
                    break;
                }

                NativeMethods.SetWindowPos(
                    entries[index].Handle,
                    0,
                    target.Left,
                    target.Top,
                    target.Width,
                    target.Height,
                    NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
            }
        }
    }

    // During a display switch Windows may already have moved every window into one
    // corner. Derive the first position from the previous stable layout instead.
    private static PixelRect? ProjectArrival(WindowPlacement? placement, IReadOnlyList<MonitorSnapshot> monitors)
    {
        if (placement is null || _settledLayout is null
            || !DisplayLayoutRules.TryRecall(placement, _settledLayout, out var home))
        {
            return null;
        }
        var x = home.Left + home.Width / 2;
        var y = home.Top + home.Height / 2;
        var source = _settledMonitors.FirstOrDefault(monitor =>
            x >= monitor.Bounds.Left && x < monitor.Bounds.Right
            && y >= monitor.Bounds.Top && y < monitor.Bounds.Bottom);
        if (source is null)
        {
            return null;
        }
        var target = monitors.FirstOrDefault(monitor => monitor.DeviceName == source.DeviceName)
            ?? monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var relative = new WindowPlacement();
        ScreenProfileAccessor.RecordMonitorLocalPlacement(relative, home, source.WorkingArea, source.Dpi);
        return ScreenProfileAccessor.ResolveMonitorLocalBounds(relative, target.WorkingArea, target.Dpi);
    }

    internal static bool EnsureOnScreen(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        // Hidden cards are recovered too: a monitor may have been unplugged while the
        // desktop was toggled away, and the spot it comes back to must already be fixed.
        if (handle == 0 || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return false;
        }

        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return false;
        }

        var current = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea)
        {
            return false;
        }

        var primary = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var target = PlacementResolver.EnsureVisible(
            current,
            monitors.Select(monitor => monitor.WorkingArea).ToArray(),
            primary.WorkingArea,
            MinimumVisiblePixels);
        if (target == current)
        {
            return false;
        }

        return NativeMethods.SetWindowPos(
            handle,
            0,
            target.Left,
            target.Top,
            target.Width,
            target.Height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    /// <summary>
    /// Recovers a card's position when it becomes visible: restores a remembered spot on the
    /// live monitor arrangement or gathers an out-of-bounds spot inside the nearest work area.
    /// </summary>
    internal static bool RecoverOnShow(
        Window window,
        WindowPlacement? placement,
        bool anchorTop = false,
        bool isLocked = false)
    {
        if (IsShowRecoveryDeferred || window.WindowState != WindowState.Normal)
        {
            return false;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return false;
        }

        var current = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea)
        {
            return false;
        }

        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return false;
        }

        var primary = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var layout = CurrentLayout();
        var scaleReference = placement is not null && DisplayLayoutRules.TryRecall(placement, layout, out var recalled)
            ? recalled
            : current;
        var scale = ResolveTargetScale(scaleReference, monitors, window, primary.Dpi / 96d);
        var minWidth = window.MinWidth > 0d ? (int)Math.Ceiling(window.MinWidth * scale) : 1;
        var minHeight = window.MinHeight > 0d ? (int)Math.Ceiling(window.MinHeight * scale) : 1;
        var target = PlacementResolver.ResolveShownBounds(
            current,
            placement,
            layout,
            monitors.Select(monitor => monitor.WorkingArea).ToArray(),
            primary.WorkingArea,
            minWidth,
            minHeight,
            MinimumVisiblePixels,
            anchorTop,
            isLocked);
        if (target == current)
        {
            return false;
        }

        var moved = false;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (!DockNativeMethods.GetWindowRect(handle, out var updated)
                || new PixelRect(updated.Left, updated.Top, updated.Right, updated.Bottom) == target)
            {
                break;
            }

            moved |= NativeMethods.SetWindowPos(
                handle,
                0,
                target.Left,
                target.Top,
                target.Width,
                target.Height,
                NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }

        return moved;
    }

    private static double ResolveTargetScale(
        PixelRect reference,
        IReadOnlyList<MonitorSnapshot> monitors,
        Window fallbackWindow,
        double? fallbackScale = null)
    {
        if (monitors.Count > 0)
        {
            var centerX = reference.Left + reference.Width / 2;
            var centerY = reference.Top + reference.Height / 2;
            MonitorSnapshot? best = null;
            long bestOverlap = -1;
            foreach (var monitor in monitors)
            {
                if (centerX >= monitor.Bounds.Left
                    && centerX < monitor.Bounds.Right
                    && centerY >= monitor.Bounds.Top
                    && centerY < monitor.Bounds.Bottom)
                {
                    return monitor.Dpi > 0 ? monitor.Dpi / 96d : 1d;
                }

                var overlapWidth = Math.Max(0, Math.Min(reference.Right, monitor.Bounds.Right) - Math.Max(reference.Left, monitor.Bounds.Left));
                var overlapHeight = Math.Max(0, Math.Min(reference.Bottom, monitor.Bounds.Bottom) - Math.Max(reference.Top, monitor.Bounds.Top));
                var overlap = (long)overlapWidth * overlapHeight;
                if (overlap > bestOverlap)
                {
                    bestOverlap = overlap;
                    best = monitor;
                }
            }

            if (best is not null && bestOverlap > 0)
            {
                return best.Dpi > 0 ? best.Dpi / 96d : 1d;
            }
        }

        if (fallbackScale is > 0d)
        {
            return fallbackScale.Value;
        }

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(fallbackWindow);
        return dpi.DpiScaleX > 0d ? dpi.DpiScaleX : 1d;
    }

    /// <summary>
    /// Moves a card that the taskbar or the dock now covers back into the work area.
    /// Called when the work area changes, for example when the dock starts reserving
    /// the bottom of the screen.
    /// </summary>
    internal static bool KeepOutOfReservedEdges(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0 || !window.IsVisible || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return false;
        }

        var current = new PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        var target = ReservedEdgeTarget(current);
        return target is { } moved && moved != current && NativeMethods.SetWindowPos(
            handle,
            0,
            moved.Left,
            moved.Top,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    /// <summary>
    /// Where a window at these bounds belongs once the reserved edges of the monitor
    /// under its centre are kept clear; null when no monitor is under it.
    /// </summary>
    internal static PixelRect? ReservedEdgeTarget(PixelRect bounds)
    {
        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        var monitor = MonitorCatalog.GetAll().FirstOrDefault(candidate =>
            centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right &&
            centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom);
        return monitor is null || !bounds.HasArea
            ? null
            : PlacementResolver.KeepOutOfReservedEdges(bounds, monitor.Bounds, monitor.WorkingArea);
    }

    internal static PixelRect? ReservedEdgeTargetClampingBottom(
        PixelRect bounds,
        int minimumHeight,
        bool isLocked)
    {
        if (!bounds.HasArea)
        {
            return null;
        }

        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0)
        {
            return null;
        }

        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        var monitor = monitors.FirstOrDefault(candidate =>
                centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right &&
                bounds.Top >= candidate.Bounds.Top && bounds.Top < candidate.Bounds.Bottom)
            ?? monitors.FirstOrDefault(candidate =>
                centerX >= candidate.Bounds.Left && centerX < candidate.Bounds.Right &&
                centerY >= candidate.Bounds.Top && centerY < candidate.Bounds.Bottom)
            ?? monitors
                .Select(candidate => (
                    Monitor: candidate,
                    Area: (long)Math.Max(0, Math.Min(bounds.Right, candidate.Bounds.Right) - Math.Max(bounds.Left, candidate.Bounds.Left))
                        * Math.Max(0, Math.Min(bounds.Bottom, candidate.Bounds.Bottom) - Math.Max(bounds.Top, candidate.Bounds.Top))))
                .Where(item => item.Area > 0)
                .OrderByDescending(item => item.Area)
                .Select(item => item.Monitor)
                .FirstOrDefault();
        return monitor is null
            ? null
            : PlacementResolver.KeepOutOfReservedEdgesClampingBottom(
                bounds,
                monitor.Bounds,
                monitor.WorkingArea,
                minimumHeight,
                isLocked);
    }
}
