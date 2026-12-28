using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Services;

namespace BingLan.App.Services;

/// <summary>
/// Starts programs, files and folders off the UI thread. ShellExecute can wait seconds
/// on the target's handler (a replacement file manager, a DDE verb, antivirus checks),
/// and a UI thread waiting there freezes every card and the dock with it.
/// </summary>
internal static class ShellLauncher
{
    // Explorer parses /select, separately from the quoted path. ArgumentList would
    // quote the switch along with a path containing spaces.
    internal static ProcessStartInfo CreateSelectInExplorerRequest(string path)
    {
        var target = path.TrimEnd('\\', '/');
        var driveRoot = target.Length == 2 && target[1] == ':' && Path.IsPathFullyQualified(path);
        return new("explorer.exe", "/select," + (driveRoot ? target + "\\" : DockFileDropRules.QuoteArgument(target)));
    }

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
        try
        {
            AllowLaunchedForeground();
            return StartAsync(start, request => Process.Start(request)?.Dispose(),
                request => ShortcutDefaultAction.OpenAsync(request.FileName, request.WorkingDirectory, request.WindowStyle),
                File.Exists, message => RuntimeDiagnostics.Record("ShellLaunch", message));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Task.FromResult<Exception?>(exception);
        }
    }

    internal static Task<Exception?> StartAsync(
        ProcessStartInfo start,
        Action<ProcessStartInfo> launch,
        Func<ProcessStartInfo, Task<Exception?>> retryDefaultAction,
        Func<string, bool> fileExists,
        Action<string> record)
    {
        return Task.Run<Exception?>(async () =>
        {
            try
            {
                await EnvironmentSyncService.EnsureFreshBeforeLaunchAsync().ConfigureAwait(false);
                ApplyDefaultWorkingDirectoryIfEligible(start, fileExists);
                try
                {
                    launch(start);
                    return null;
                }
                catch (Win32Exception error) when (CanRetryShortcutDefaultAction(start, error.NativeErrorCode))
                {
                    if (!fileExists(start.FileName)) return error;
                }

                var failure = await retryDefaultAction(start).ConfigureAwait(false);
                try
                {
                    var code = (failure as Win32Exception)?.NativeErrorCode ?? failure?.HResult ?? 0;
                    record($"shortcutDefaultAction={(failure is null ? "ok" : "failed")} error={code}");
                }
                catch (Exception diagnosticError) when (diagnosticError is not OutOfMemoryException)
                {
                    // Diagnostics must not change the outcome of an already completed launch.
                }
                return failure;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return exception;
            }
        });
    }

    private static void ApplyDefaultWorkingDirectoryIfEligible(ProcessStartInfo start, Func<string, bool> fileExists)
    {
        var hasArguments = start.Arguments.Length > 0 || start.ArgumentList.Count > 0;
        if (ShortcutLaunchRules.TryResolveDefaultWorkingDirectory(
                start.FileName,
                start.WorkingDirectory,
                hasArguments,
                fileExists) is { } resolvedDirectory)
        {
            start.WorkingDirectory = resolvedDirectory;
        }
    }

    internal static bool CanRetryShortcutDefaultAction(ProcessStartInfo start, int nativeErrorCode) =>
        nativeErrorCode == ShortcutLaunchRules.ErrorNoAssociation
        && !start.ErrorDialog
        && start.ErrorDialogParentHandle == 0
        && ShortcutLaunchRules.CanRetryDefaultAction(
            start.FileName,
            nativeErrorCode,
            start.UseShellExecute,
            start.Verb,
            start.Arguments.Length > 0 || start.ArgumentList.Count > 0,
            start.UserName.Length > 0 || start.Domain.Length > 0
                || start.Password is not null || start.PasswordInClearText is not null);

    internal static string OpenFailureMessage(Exception failure, string? displayName = null)
    {
        var reason = DescribeFailure(failure);
        if (failure is ShortcutDefaultAction.PendingException or Win32Exception { NativeErrorCode: 1223 }) return reason;
        return string.IsNullOrWhiteSpace(displayName) ? $"无法打开：{reason}" : $"无法打开 {displayName}：{reason}";
    }

    internal static string DescribeFailure(Exception failure) => failure is Win32Exception win32
        ? win32.NativeErrorCode switch
        {
            0 => "Windows 未能完成打开操作",
            ShortcutLaunchRules.ErrorNoAssociation => "Windows 未能找到此项目的打开方式",
            1223 => "已取消打开",
            5 => "访问被拒绝，请检查文件权限",
            2 or 3 => "文件或目标已不存在，请检查原文件位置",
            _ => new Win32Exception(win32.NativeErrorCode).Message
        }
        : failure.Message;
}
