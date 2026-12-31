using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal sealed record DockWindowTransfer(TrackedWindow Window, PixelRect OriginalBounds, MonitorSnapshot Source,
    IReadOnlyList<MonitorSnapshot> Screens)
{
    internal static DockWindowTransfer? Capture(TrackedWindow window)
    {
        if (!CanMove(window) || !DockNativeMethods.GetWindowRect(window.Handle, out var rect)) return null;
        var screens = MonitorCatalog.GetAll();
        var monitor = DockNativeMethods.MonitorFromWindow(window.Handle, DockNativeMethods.MonitorDefaultToNearest);
        var source = screens.FirstOrDefault(s => s.MonitorHandle == monitor);
        return source is null ? null : new(window, new(rect.Left, rect.Top, rect.Right, rect.Bottom), source, screens);
    }

    internal (MonitorSnapshot Screen, PixelRect Bounds)? Destination(int x, int y, IReadOnlyList<MonitorSnapshot>? screens = null)
    {
        var target = (screens ?? Screens).FirstOrDefault(s => s.Bounds.ContainsPoint(x, y));
        if (target is null || target.DeviceName == Source.DeviceName) return null;
        var landing = DockWindowTransferRules.Landing(OriginalBounds, Source.Dpi, target.WorkingArea, target.Dpi, x, y);
        return landing is { } bounds ? (target, bounds) : null;
    }

    internal bool Move(int x, int y)
    {
        // Recheck the process, placement and display topology after the user releases the mouse.
        if (!CanMove(Window) || !DockNativeMethods.GetWindowRect(Window.Handle, out var current)
            || OriginalBounds != new PixelRect(current.Left, current.Top, current.Right, current.Bottom)) return false;
        var screens = MonitorCatalog.GetAll();
        if (!screens.Any(s => s.DeviceName == Source.DeviceName && s.Bounds == Source.Bounds && s.Dpi == Source.Dpi)) return false;
        if (Destination(x, y) is not { } expected || Destination(x, y, screens) is not { } destination
            || expected.Screen.DeviceName != destination.Screen.DeviceName
            || expected.Screen.Bounds != destination.Screen.Bounds || expected.Screen.Dpi != destination.Screen.Dpi) return false;
        var rect = destination.Bounds;
        if (!Place()) return false;
        // Crossing to a monitor with different DPI triggers WM_DPICHANGED resizing on the first move.
        // Requests are asynchronous, so queue a second pass instead of reading the size back.
        return destination.Screen.Dpi == Source.Dpi || Place();

        bool Place() => NativeMethods.SetWindowPos(Window.Handle, 0, rect.Left, rect.Top, rect.Width, rect.Height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate | DockNativeMethods.SwpAsyncWindowPos);
    }

    private static bool CanMove(TrackedWindow window) => window.ProcessId != 0
        && WindowCommandService.IsLiveFocusWindow(window)
        && DockNativeMethods.IsWindowEnabled(window.Handle)
        // Some standalone windows have a hidden owner solely to keep them off the taskbar.
        && !NativeMethods.IsWindowVisible(NativeMethods.GetWindow(window.Handle, NativeMethods.GwOwner))
        && !NativeMethods.IsIconic(window.Handle) && !DockNativeMethods.IsZoomed(window.Handle)
        && !NativeMethods.IsChildWindow(window.Handle)
        && ((long)NativeMethods.GetWindowLongPtr(window.Handle, NativeMethods.GwlStyle) & NativeMethods.WsCaption) == NativeMethods.WsCaption
        && (NativeMethods.GetExStyleOf(window.Handle) & (NativeMethods.WsExToolWindow | NativeMethods.WsExTopmost)) == 0
        && ShellSurfaceNativeMethods.QueryProcessElevationStatus(window.ProcessId, requireVerification: true) == WindowElevationStatus.Normal;
}
