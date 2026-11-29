using System.ComponentModel;
using System.Runtime.InteropServices;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Taskbar;
using static BingLan.App.Interop.DockNativeMethods;
using static BingLan.App.Interop.TaskbarNativeMethods;

namespace BingLan.App.Taskbar;

internal sealed class TaskbarFullHideWindows
{
    private const string PrimaryClass = "Shell_TrayWnd";
    private const uint SmtoErrorOnExit = 0x0020;
    private readonly Dictionary<nint, (uint Pid, string Class)> _known = [];
    private (uint Pid, long Start) _explorer;

    internal TaskbarFullHideWindows(TaskbarFullHideShell? shell = null)
    {
        if (shell is null || ReadExplorerStart(shell.ExplorerPid) != shell.ExplorerStartedUtcTicks) return;
        _explorer = (shell.ExplorerPid, shell.ExplorerStartedUtcTicks);
        foreach (var handle in shell.TaskbarHandles)
        {
            var window = (nint)handle;
            var name = ShellSurfaceNativeMethods.ClassNameOf(window);
            if (ShellSurfaceWindows.IsTaskbar(name) && PidOf(window) == shell.ExplorerPid)
                _known[window] = (shell.ExplorerPid, name);
        }
    }

    internal (nint Primary, uint Pid, long Start, nint[] Bars) Read()
    {
        foreach (var (window, info) in _known.ToArray())
        {
            if (!IsWindow(window) || PidOf(window) != info.Pid || ShellSurfaceNativeMethods.ClassNameOf(window) != info.Class)
                _known.Remove(window);
        }

        var primary = NativeMethods.FindWindowExW(0, 0, PrimaryClass, null);
        if (primary == 0) primary = TaskbarNativeMethods.FindWindowW(PrimaryClass, null);
        if (primary == 0) primary = _known.FirstOrDefault(pair => pair.Value.Class == PrimaryClass).Key;
        if (primary == 0)
        {
            DockNativeMethods.EnumWindows((window, _) =>
            {
                if (ShellSurfaceNativeMethods.ClassNameOf(window) != PrimaryClass) return true;
                primary = window;
                return false;
            }, 0);
        }
        var pid = PidOf(primary);
        if (pid == 0) return (0, 0, 0, []);
        if (_explorer.Pid != pid || !_known.Any(pair => pair.Value.Pid == pid))
        {
            if (ReadExplorerStart(pid) is not { } started) return (0, 0, 0, []);
            _explorer = (pid, started);
        }

        // FindWindowEx complements EnumWindows, which can omit bars during shell panels.
        foreach (var name in new[] { PrimaryClass, "Shell_SecondaryTrayWnd" })
        {
            for (nint window = NativeMethods.FindWindowExW(0, 0, name, null); window != 0;
                 window = NativeMethods.FindWindowExW(0, window, name, null))
                Remember(window, name);
        }

        DockNativeMethods.EnumWindows((window, _) =>
        {
            if (!_known.ContainsKey(window) && PidOf(window) == pid)
            {
                var name = ShellSurfaceNativeMethods.ClassNameOf(window);
                if (ShellSurfaceWindows.IsTaskbar(name)) Remember(window, name);
            }
            return true;
        }, 0);

        void Remember(nint window, string name)
        {
            if (PidOf(window) == pid) _known[window] = (pid, name);
        }

        Remember(primary, PrimaryClass);
        return (primary, pid, _explorer.Start, _known.Where(pair => pair.Value.Pid == pid).Select(pair => pair.Key).Order().ToArray());
    }

    internal static long? ReadExplorerStart(uint pid)
    {
        try
        {
            using var process = TaskbarFullHideRecovery.OpenProcess((int)pid);
            return process is not null && ShellSurfaceWindows.IsExplorer(process.ProcessName)
                ? process.StartTime.ToUniversalTime().Ticks : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    internal static uint PidOf(nint window) =>
        window != 0 && DockNativeMethods.GetWindowThreadProcessId(window, out var pid) != 0 ? pid : 0;

    internal static int ReadFlags(nint primary)
    {
        var data = AppBar(primary);
        return (int)TaskbarNativeMethods.SHAppBarMessage(AbmGetState, ref data);
    }

    internal static bool SetFlags(nint primary, uint pid, int flags)
    {
        if (!IsSameBar(primary, pid) || !Responsive(primary) || !IsSameBar(primary, pid)) return false;
        if (ReadFlags(primary) == flags) return true;
        var data = AppBar(primary);
        data.Parameter = flags;
        TaskbarNativeMethods.SHAppBarMessage(AbmSetState, ref data);
        return ReadFlags(primary) == flags;
    }

    private static TaskbarNativeMethods.AppBarData AppBar(nint primary) =>
        new() { Size = (uint)Marshal.SizeOf<TaskbarNativeMethods.AppBarData>(), Window = primary };

    internal static bool Responsive(nint window) =>
        SendMessageTimeoutW(window, WmNull, 0, 0, DockNativeMethods.SmtoAbortIfHung | SmtoErrorOnExit, 150, out _) != 0;

    private static bool IsSameBar(nint window, uint pid) =>
        PidOf(window) == pid && ShellSurfaceWindows.IsTaskbar(ShellSurfaceNativeMethods.ClassNameOf(window));

    internal static bool ApplyInput(nint window, uint pid, bool enabled)
    {
        if (!IsSameBar(window, pid)) return false;
        if (IsWindowEnabled(window) != enabled)
        {
            if (!Responsive(window) || !IsSameBar(window, pid)) return false;
            EnableWindow(window, enabled);
        }
        return IsSameBar(window, pid) && IsWindowEnabled(window) == enabled;
    }

    internal static bool ApplyVisibility(nint window, uint pid, bool show, bool forceRequest = false)
    {
        if (!IsSameBar(window, pid) || !TaskbarFullHideRules.CanChangeVisibility(show, IsWindowEnabled(window)))
            return false;
        if (!forceRequest && IsWindowVisible(window) == show) return true;
        ShowWindowAsync(window, show ? SwShowNoActivate : SwHide);
        return false; // Visibility is applied asynchronously by Explorer and checked again.
    }

    internal static bool PointerOverBar(IEnumerable<nint> bars) =>
        GetCursorPos(out var point) && bars.Any(window => IsWindowVisible(window) && GetWindowRect(window, out var rect)
            && point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom);

    internal static nint ReadForeground()
    {
        var window = GetForegroundWindow();
        var root = GetAncestor(window, GaRoot);
        return root != 0 ? root : window;
    }
}
