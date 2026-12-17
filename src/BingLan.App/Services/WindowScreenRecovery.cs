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
    private static DisplayProfile? _profile;
    private static volatile bool _layoutChangeRaised;
    private static bool _waitingForMonitors;
    private static int _deferShowRecoveryDepth;
    private static bool _arrangingCards;

    // Show and ApplyPlacement raise synchronous callbacks before neighbouring cards
    // have been placed. Only the final positions belong to this desktop.
    internal static void ArrangeCards(Action refresh, Action recover)
    {
        var previous = _arrangingCards;
        _arrangingCards = true;
        try
        {
            refresh();
            recover();
        }
        finally
        {
            _arrangingCards = previous;
        }
    }

    internal static bool CanCapturePlacement(bool isVisible, WindowState state) =>
        !_arrangingCards && isVisible && state == WindowState.Normal;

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

    // Resolve physical paths on display/session events, never on every card capture.
    internal static DisplayProfile RefreshProfile(bool independent) => _profile = ReadProfile(independent);

    internal static bool HasProfileChanged(bool independent) =>
        ReadProfile(independent).LayoutKey != _profile?.LayoutKey;

    private static DisplayProfile ReadProfile(bool independent)
    {
        var monitors = MonitorIdentityResolver.ResolveConnected();
        return new DisplayProfile(monitors.Select(monitor => new LayoutScreen(
            monitor.IsPersistentIdentity ? monitor.MonitorKey : string.Empty,
            monitor.Bounds, monitor.WorkingArea, monitor.Dpi, monitor.IsPrimary)),
            independent, DisplaySession.IsRemote());
    }

    internal static DisplayProfile? ProfileFor(string layout) =>
        _profile?.LayoutKey == layout ? _profile : null;

    internal static bool IsRemote => _profile?.Remote == true;

    internal static (string Layout, PixelRect Bounds)? CommitEditedSize(
        WindowPlacement placement, DisplayProfile profile, string? ownerKey, PixelRect? live, PixelRect? original)
    {
        // The settings picker can still have the previous arrangement's bounds.
        var owner = ownerKey is null ? null : profile.FindPhysicalScreen(ownerKey);
        if (ownerKey is not null && owner is null) return null;
        if (_arrangingCards || IsLayoutTransitioning())
        {
            // A pending size edit can outlive the desktop where it was typed.
            // Use the target profile's saved or projected corner until placement settles.
            live = null;
            original = null;
        }
        var edited = DisplayLayoutRules.RememberEditedSize(placement, profile, live, owner?.Bounds, original);
        return original is not null && edited is { } bounds ? (profile.LayoutKey, bounds) : null;
    }

    internal static void CommitEditedPlacement(WindowPlacement placement)
    {
        var layout = CurrentLayout();
        if (ProfileFor(layout) is not { } profile) return;
        var screen = profile.Screens.FirstOrDefault(candidate => candidate.IsPrimary);
        if (screen is null) return;
        var scale = ScreenProfileAccessor.ResolveScale(screen.Dpi);
        var left = (int)Math.Round(placement.Left * scale);
        var top = (int)Math.Round(placement.Top * scale);
        var bounds = new PixelRect(left, top, left + (int)Math.Round(placement.Width * scale),
            top + (int)Math.Round(placement.Height * scale));
        DisplayLayoutRules.Remember(placement, layout, bounds, profile);
    }

    internal static string CurrentLayout() => LayoutKey(ConnectedMonitors());

    // Geometry and identity have to describe the same monitors, also when a test supplies them.
    private static IReadOnlyList<MonitorSnapshot> ConnectedMonitors() =>
        MonitorIdentityResolver.ResolveOverrideForTests?.Invoke().Select(monitor => new MonitorSnapshot(
            monitor.MonitorHandle, monitor.DeviceName, monitor.Bounds, monitor.WorkingArea, monitor.IsPrimary, monitor.Dpi)).ToArray()
        ?? MonitorCatalog.GetAll();

    private static string LayoutKey(IReadOnlyList<MonitorSnapshot> monitors) =>
        KeyForGeometry(DisplayLayoutRules.Key(monitors.Select(monitor => (monitor.Bounds, monitor.Dpi))));

    internal static string KeyForGeometry(string geometry) =>
        _profile?.GeometryKey == geometry ? _profile.LayoutKey : geometry;

    internal static void CaptureLayout(WindowPlacement placement, string layout, PixelRect bounds)
    {
        if (ProfileFor(layout) is { } profile)
            DisplayLayoutRules.Capture(placement, profile, bounds);
        else if (_profile is null)
            DisplayLayoutRules.Remember(placement, layout, bounds);
    }

    // The original resolution can return before Windows has finished moving HWNDs.
    // Keep writes suspended through that interval, even when the key matches again.
    internal static void BeginLayoutChange() => _layoutChangeRaised = true;

    // Keep writes suspended, but re-arm notifications even when the same layout returns.
    internal static void WaitForMonitors() => _waitingForMonitors = true;

    /// <summary>Starts remembering card positions for the arrangement now in use.</summary>
    internal static bool SettleLayout(string? expectedLayout = null)
    {
        var profile = RefreshProfile(_profile?.Independent == true);
        var monitors = ConnectedMonitors();
        var key = LayoutKey(monitors);
        if (monitors.Count == 0 || (expectedLayout is not null && key != expectedLayout)
            || profile.LayoutKey != key)
        {
            return false;
        }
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
    internal static bool RememberLayout(BingLan.App.Windows.WidgetWindowBase window, WindowPlacement placement, PixelRect? bounds = null)
    {
        if (!window.CanCapturePlacement) return false;
        if (IsLayoutTransitioning())
        {
            NotifyLayoutChangedIfNeeded(displayMessage: true);
            return false;
        }
        if (_settledLayout is not { } layout)
        {
            return true;
        }

        if (bounds is { } spot)
        {
            CaptureLayout(placement, layout, spot);
            return true;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle != 0 && DockNativeMethods.GetWindowRect(handle, out var native))
        {
            CaptureLayout(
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

        var scale = ResolveTargetScale(target, ConnectedMonitors(), window);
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
        var monitors = ConnectedMonitors();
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

        var profile = ProfileFor(LayoutKey(monitors));
        var entries = new List<(nint Handle, PixelRect Current, PixelRect Desired, Window Window)>();
        foreach (var (window, placement) in arrivals)
        {
            if (ReadRect(window) is { } current)
            {
                var desired = placement is not null && profile is not null
                    ? DisplayLayoutRules.Project(placement, profile) ?? current
                    : current;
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
                        && area.ContainsPoint(topCenterX, card.Top));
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

    internal static bool EnsureOnScreen(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        // Hidden cards are recovered too: a monitor may have been unplugged while the
        // desktop was toggled away, and the spot it comes back to must already be fixed.
        if (handle == 0 || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return false;
        }

        var monitors = ConnectedMonitors();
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

        var monitors = ConnectedMonitors();
        if (monitors.Count == 0)
        {
            return false;
        }

        var primary = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var layout = LayoutKey(monitors);
        var desired = current;
        if (placement is not null)
        {
            if (DisplayLayoutRules.TryRecall(placement, layout, out var recalled))
                desired = recalled;
            else if (ProfileFor(layout) is { } profile)
                desired = DisplayLayoutRules.Project(placement, profile) ?? current;
        }
        var scale = ResolveTargetScale(desired, monitors, window, primary.Dpi / 96d);
        var minWidth = window.MinWidth > 0d ? (int)Math.Ceiling(window.MinWidth * scale) : 1;
        var minHeight = window.MinHeight > 0d ? (int)Math.Ceiling(window.MinHeight * scale) : 1;
        var target = PlacementResolver.ResolveShownBounds(
            desired,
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
                if (monitor.Bounds.ContainsPoint(centerX, centerY))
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
    internal static PixelRect? ReservedEdgeTarget(PixelRect bounds) => ReservedEdgeTarget(bounds, null);

    internal static PixelRect? ReservedEdgeTarget(PixelRect bounds, Func<MonitorSnapshot, int?>? bottomAnchor)
    {
        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        var monitor = ConnectedMonitors().FirstOrDefault(candidate =>
            candidate.Bounds.ContainsPoint(centerX, centerY));
        if (monitor is null || !bounds.HasArea) return null;
        var target = PlacementResolver.KeepOutOfReservedEdges(bounds, monitor.Bounds, monitor.WorkingArea);
        if (bottomAnchor?.Invoke(monitor) is not { } top) return target;
        var safeArea = TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds);
        return PlacementResolver.AlignAboveBottomDock(target, safeArea, top);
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

        var monitors = ConnectedMonitors();
        if (monitors.Count == 0)
        {
            return null;
        }

        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        var monitor = monitors.FirstOrDefault(candidate =>
                candidate.Bounds.ContainsPoint(centerX, bounds.Top))
            ?? monitors.FirstOrDefault(candidate =>
                candidate.Bounds.ContainsPoint(centerX, centerY))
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
