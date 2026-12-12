using System.Runtime.InteropServices;
using System.Windows.Automation;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;

namespace BingLan.App.Tray;

/// <summary>Opens Explorer's Windows 10 tray picker when an app's icon owner cannot be resolved.</summary>
internal static class Windows10TrayOverflow
{
    private static int _opening;

    internal static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10)
        && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    internal static async Task<bool> TryOpenAsync(CancellationToken cancellationToken)
    {
        if (!IsSupported || cancellationToken.IsCancellationRequested
            || Interlocked.CompareExchange(ref _opening, 1, 0) != 0) return false;

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lifetime.CancelAfter(TimeSpan.FromSeconds(2));
        var token = lifetime.Token;
        var work = Task.Run(async () =>
        {
            try
            {
                if (!CanOpen(token)) return false;
                var tray = Native.FindWindowW("Shell_TrayWnd", null);
                var explorerPid = TrayReader.ReadExplorerProcessId();
                if (tray == 0 || explorerPid == 0 || TaskbarFullHideWindows.ReadExplorerStart(explorerPid) is null)
                    return false;
                if (IsOpen(explorerPid)) return true;

                var notify = NativeMethods.FindWindowExW(tray, 0, "TrayNotifyWnd", null);
                if (!BelongsToExplorer(notify, explorerPid)) return false;
                // The native notification area has one direct Button child for hidden icons.
                // An unfamiliar or ambiguous structure keeps the existing user-facing hint.
                var chevron = NativeMethods.FindWindowExW(notify, 0, "Button", null);
                if (!BelongsToExplorer(chevron, explorerPid)
                    || NativeMethods.FindWindowExW(notify, chevron, "Button", null) != 0) return false;
                var button = AutomationElement.FromHandle(chevron);
                var current = button.Current;
                if (current.NativeWindowHandle != chevron || current.ProcessId != explorerPid
                    || current.ClassName != "Button" || current.ControlType != ControlType.Button
                    || !current.IsEnabled || current.IsOffscreen
                    || !button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)
                    || pattern is not InvokePattern invoke) return false;

                if (!CanOpen(token) || !BelongsToExplorer(chevron, explorerPid)
                    || TrayReader.ReadExplorerProcessId() != explorerPid) return false;
                if (IsOpen(explorerPid)) return true;
                _ = DockNativeMethods.AllowSetForegroundWindow(explorerPid);
                invoke.Invoke();
                for (var attempt = 0; attempt < 10; attempt++)
                {
                    if (token.IsCancellationRequested) return false;
                    if (IsOpen(explorerPid)) return true;
                    await Task.Delay(40, token).ConfigureAwait(false);
                }
                return false;
            }
            catch (Exception exception) when (exception is OperationCanceledException
                or ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException
                or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or COMException)
            {
                return false;
            }
            finally
            {
                Volatile.Write(ref _opening, 0);
            }
        });
        // A stalled accessibility provider retains the gate until it returns. Cancellation
        // is checked after discovery so it cannot dispatch a late toggle after the caller leaves.
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        finally
        {
            if (work.IsCompleted) lifetime.Dispose();
            else _ = work.ContinueWith(_ => lifetime.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static bool CanOpen(CancellationToken token) =>
        !token.IsCancellationRequested
        && !ShellSurfaceNativeMethods.HasHeldModifier()
        && !FullScreenWatcher.IsTrueFullScreenContext(DockNativeMethods.GetForegroundWindow());

    private static bool BelongsToExplorer(nint window, uint explorerPid) => window != 0
        && Native.GetWindowThreadProcessId(window, out var pid) != 0 && pid == explorerPid;

    private static bool IsOpen(uint explorerPid)
    {
        var overflow = Native.FindWindowW("NotifyIconOverflowWindow", null);
        return BelongsToExplorer(overflow, explorerPid) && Native.IsWindowVisible(overflow);
    }
}
