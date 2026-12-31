using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Tray;

internal sealed partial class TrayPanelWindow
{
    private const string ClashVergeAppId = "io.github.clash-verge-rev.clash-verge-rev";
    private const int MaximumClashConfigBytes = 256 * 1024;

    internal static bool IsClashVergeMainWindow(string title, string windowClass) =>
        title == TrayIconArtwork.ClashVergeName && windowClass == "Tauri Window";

    internal static Task<bool?> ActivateTrayAppAsync(TrayActivationOwner owner, CancellationToken cancellation) =>
        TrayIconArtwork.IsClashVergeExecutable(owner.ExecutablePath)
            ? ActivateClashVergeAsync(owner, cancellation)
            : ActivateMainWindowAsync(owner.ProcessId, owner.ExecutablePath, cancellation);

    // Returns false when nothing was started, so the caller can click the icon as usual.
    private static async Task<bool> TryRelaunchFromTrayAsync(string? iconExecutablePath)
    {
        if (DockPinRules.ResolveTrayRelaunchExecutable(iconExecutablePath) is not { } launcher
            || !await Task.Run(() => IsRunning(launcher)))
        {
            return false;
        }

        var failure = await Services.ShellLauncher.StartAsync(new ProcessStartInfo(launcher)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(launcher)!
        });
        Services.RuntimeDiagnostics.Record("Tray",
            $"relaunch target={Path.GetFileName(launcher)} result={(failure is null ? "ok" : "failed")}");
        return failure is null;
    }

    // A leftover icon of an app that has exited must not start it again.
    private static bool IsRunning(string executablePath)
    {
        var running = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)))
        {
            using (process)
            {
                running = running || string.Equals(WindowCatalog.ExecutablePathOf((uint)process.Id), executablePath,
                    StringComparison.OrdinalIgnoreCase);
            }
        }
        return running;
    }

    private static async Task<bool?> ActivateClashVergeAsync(TrayActivationOwner owner, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!UsesClashVergeMainWindowAction(owner.ExecutablePath)
            || FindClashVergeMainWindow(owner.ProcessId) is null
            || Native.GetWindowThreadProcessId(owner.Window, out var iconProcessId) == 0
            || iconProcessId != owner.ProcessId)
        {
            return null;
        }

        // Clash's single-instance entry shows the window through Tauri, which also handles close-to-tray.
        cancellation.ThrowIfCancellationRequested();
        using var instance = StartClashVerge(owner);
        if (instance is null) return null;
        await instance.WaitForExitAsync(cancellation);
        return instance.ExitCode == 0;
    }

    private static Process? StartClashVerge(TrayActivationOwner owner)
    {
        try
        {
            _ = DockNativeMethods.AllowSetForegroundWindow(owner.ProcessId);
            return Process.Start(new ProcessStartInfo(owner.ExecutablePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(owner.ExecutablePath)!
            });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    internal static nint? FindClashVergeMainWindow(uint processId)
    {
        nint? match = null;
        Native.EnumWindows((window, _) =>
        {
            if (!IsClashVergeWindow(window, processId)) return true;
            if (match is null)
            {
                match = window;
                return true;
            }
            match = null;
            return false;
        }, 0);
        return match;
    }

    private static bool IsClashVergeWindow(nint window, uint processId)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out var ownerPid) == 0 || ownerPid != processId
            || DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner) != window
            || NativeMethods.IsWindowCloaked(window))
        {
            return false;
        }
        var title = new StringBuilder(64);
        DockNativeMethods.GetWindowTextW(window, title, title.Capacity);
        return IsClashVergeMainWindow(title.ToString(), Native.ClassName(window));
    }

    internal static bool UsesClashVergeMainWindowAction(string path)
    {
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            if (version.ProductName != TrayIconArtwork.ClashVergeName || version.ProductVersion != TrayIconArtwork.ClashVergeVersion)
                return false;
            // v2.5.10 uses this standard per-user folder. Require the exact emitted scalar.
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!Path.IsPathFullyQualified(appData)) return false;
            using var stream = new FileStream(Path.Combine(appData, ClashVergeAppId, "verge.yaml"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > MaximumClashConfigBytes) return false;
            using var config = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true));
            return ReadsClashVergeMainWindowAction(config);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or SecurityException or Win32Exception or DecoderFallbackException)
        {
            return false;
        }
    }

    internal static bool ReadsClashVergeMainWindowAction(TextReader config)
    {
        var found = false;
        while (config.ReadLine() is { } line)
        {
            if (!line.Contains("tray_event", StringComparison.Ordinal)) continue;
            if (found || line is not ("tray_event: null" or "tray_event: main_window")) return false;
            found = true;
        }
        return found;
    }

    private static async Task<bool?> ActivateMainWindowAsync(uint processId, string executablePath, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (TrayAppProfile.ForExecutable(executablePath) is not { MainWindowClass: not null } app) return null;
        var processMainWindow = ReadProcessMainWindow(processId);
        if (processMainWindow == 0)
        {
            return null;
        }

        var windows = new WindowCatalog().Capture()
            .Where(window => window.ProcessId == processId
                && string.Equals(window.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (windows is not [var target] || target.Handle != processMainWindow
            || Application.Current?.Dispatcher is not { } dispatcher)
        {
            return null;
        }

        return await dispatcher.InvokeAsync(async Task<bool?> () =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (NativeMethods.GetWindowThreadProcessId(target.Handle, out var currentProcessId) == 0
                || currentProcessId != processId
                || !WindowCatalog.ShouldInclude(target.Handle, DockNativeMethods.GetShellWindow()))
            {
                return null;
            }

            var title = new StringBuilder(8);
            DockNativeMethods.GetWindowTextW(target.Handle, title, title.Capacity);
            if (!app.MatchesMainWindow(title.ToString(), Native.ClassName(target.Handle)))
            {
                return null;
            }

            var result = await WindowCommandService.FocusAsync(
                target, NativeMethods.IsIconic(target.Handle), flashOnFailure: false);
            return result.Succeeded;
        }, DispatcherPriority.Input, cancellation).Task.Unwrap();
    }

    private static nint ReadProcessMainWindow(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.MainWindowHandle;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return 0;
        }
    }
}
