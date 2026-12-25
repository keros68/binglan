using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;

namespace BingLan.App.Dock;

internal sealed record SecondaryWindowRecovery(
    nint Window, uint ProcessId, uint ThreadId, nint Monitor, PixelRect Bounds, PixelRect Target)
{
    internal static List<SecondaryWindowRecovery> Capture(
        IReadOnlyList<MonitorSnapshot> monitors, int primaryDockOffset, uint primaryDpi)
    {
        var candidates = new List<SecondaryWindowRecovery>();
        NativeMethods.EnumWindows((window, _) =>
        {
            if (!DockNativeMethods.IsZoomed(window)) return true;
            var handle = DockNativeMethods.MonitorFromWindow(window, 0);
            var screen = monitors.FirstOrDefault(m => m.MonitorHandle == handle && !m.IsPrimary);
            if (screen is null || !TryRead(window, out var pid, out var tid, out var bounds)) return true;
            var recovery = AppBarWorkAreaCheck.RecoveredBounds(screen.WorkingArea, bounds,
                DockNativeMethods.IsZoomed(window), primaryDockOffset, primaryDpi, screen.Dpi,
                TopBarNativeMethods.GetResizeFrameHeight(screen.Dpi), screen.Bounds.Left);
            if (recovery is { } target)
                candidates.Add(new(window, pid, tid, handle, bounds, target));
            else if (bounds.Left > screen.WorkingArea.Left || bounds.Right < screen.WorkingArea.Right)
                RuntimeDiagnostics.RecordDetail("Display",
                    $"Secondary maximized skip bounds={bounds} work={screen.WorkingArea} dpi={primaryDpi}/{screen.Dpi} dock={primaryDockOffset}");
            return true;
        }, 0);
        return candidates;
    }

    internal void TryRecover()
    {
        if (!TryRead(Window, out var pid, out var tid, out var bounds)
            || pid != ProcessId || tid != ThreadId || bounds != Bounds
            || DockNativeMethods.MonitorFromWindow(Window, 0) != Monitor || !DockNativeMethods.IsZoomed(Window))
            return;

        var flags = NativeMethods.SwpNoZOrder
            | NativeMethods.SwpNoActivate | NativeMethods.SwpAsyncWindowPos;
        if (Target.Left == Bounds.Left)
            flags |= NativeMethods.SwpNoMove;
        var queued = NativeMethods.SetWindowPos(Window, 0, Target.Left, Target.Top, Target.Width, Target.Height, flags);
        RuntimeDiagnostics.Record("Display",
            $"Secondary maximized bounds={Bounds} target={Target} queued={queued}");
    }

    private static bool TryRead(nint window, out uint pid, out uint tid, out PixelRect bounds)
    {
        bounds = default;
        tid = NativeMethods.GetWindowThreadProcessId(window, out pid);
        if (tid == 0 || pid == 0 || pid == Environment.ProcessId
            || !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)
            || !DockNativeMethods.IsWindowEnabled(window)
            || DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner) != window
            || (NativeMethods.GetExStyleOf(window) & (NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate
                | NativeMethods.WsExTransparent | NativeMethods.WsExTopmost)) != 0
            || ((long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlStyle)
                & (NativeMethods.WsMaximizeBox | NativeMethods.WsThickFrame)) == 0
            || DockNativeMethods.DwmGetWindowAttribute(window, DockNativeMethods.DwmwaCloaked,
                out int cloaked, sizeof(int)) != 0 || cloaked != 0)
            return false;

        var name = DockNativeMethods.ReadClassName(window, stackalloc char[128]);
        if (name.IsEmpty || ShellSurfaceWindows.IsShellSurface(name)
            || !DockNativeMethods.GetWindowRect(window, out var rect))
            return false;
        bounds = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        return true;
    }
}
