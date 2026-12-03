using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Starts programs, files and folders off the UI thread. ShellExecute can wait seconds
/// on the target's handler (a replacement file manager, a DDE verb, antivirus checks),
/// and a UI thread waiting there freezes every card and the dock with it.
/// </summary>
internal static class ShellLauncher
{
    /// <summary>
    /// Grants foreground activation permission to the next spawned shell target while the
    /// triggering BingLan popup or panel still holds foreground ownership.
    /// </summary>
    internal static void AllowLaunchedForeground()
    {
        if (Application.Current?.Dispatcher.CheckAccess() == true)
        {
            _ = DockNativeMethods.AllowSetForegroundWindow(DockNativeMethods.AsfwAny);
        }
    }

    /// <summary>Starts the target; the task carries the failure, or null on success.</summary>
    internal static Task<Exception?> StartAsync(ProcessStartInfo start)
    {
        // The shell may hand the target to a process it starts on our behalf (for example
        // the system "choose an app" dialog for a file type without a default program).
        // Grant foreground rights only from the UI thread while a user click still holds
        // them; a refusal is ignored so launching continues normally.
        AllowLaunchedForeground();
        return Task.Run<Exception?>(() =>
        {
            try
            {
                Process.Start(start)?.Dispose();
                return null;
            }
            catch (Exception exception) when (exception is Win32Exception
                or InvalidOperationException or FileNotFoundException)
            {
                return exception;
            }
        });
    }
}
