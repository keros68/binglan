using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Dock;

internal sealed record WindowCommandResult(
    bool Succeeded,
    string Message,
    bool NoLiveWindows = false,
    bool OpenTrayRecommended = false,
    bool OfferTaskbarReveal = false,
    WindowElevationStatus BlockedByElevation = WindowElevationStatus.Normal,
    bool OfferEnableElevatedControl = false,
    nint BlockedWindowHandle = 0,
    uint BlockedWindowProcessId = 0,
    string BlockedDisplayName = "",
    ElevatedWindowOperation BlockedOperation = ElevatedWindowOperation.None,
    IReadOnlySet<uint>? DirectTrayProcessIds = null,
    Tray.TrayAppRequest? TrayChoices = null)
{
    internal static WindowCommandResult TrayRevealFailed(
        string displayName,
        IReadOnlySet<uint>? directTrayProcessIds = null) =>
        new(false, TrayAppRevealRules.FormatTrayRevealHint(displayName),
            OpenTrayRecommended: true,
            DirectTrayProcessIds: directTrayProcessIds);
}

internal static class WindowCommandService
{
    private const int ForegroundConfirmationPasses = 6;
    private const int ForegroundConfirmationDelayMs = 50;
    private const int ForegroundRequestLifetimeMs = 360;
    private const uint GwEnabledPopup = 6;
    private const int ErrorNoMoreFiles = 18;

    internal static async Task<WindowCommandResult> ToggleAsync(
        WindowGroup group,
        DockToggleCooldown cooldown,
        string? displayName = null,
        nint preferredMinimizedHandle = 0,
        CancellationToken cancellationToken = default,
        ElevatedWindowHelperClient? elevatedHelper = null,
        bool allowElevatedWindowControl = false)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? group.DisplayName : displayName;
        if (group.Windows.Count == 0)
        {
            return new WindowCommandResult(false, "窗口组为空", NoLiveWindows: true);
        }

        var live = FilterLiveCandidates(group.Windows);
        if (live.Count == 0)
        {
            return new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true);
        }

        var foreground = DockNativeMethods.GetForegroundWindow();
        var foregroundInGroup = live
            .Select(entry => entry.Window)
            .FirstOrDefault(window => window.Handle == foreground)
            ?? live.Select(entry => entry.Window)
                .FirstOrDefault(window => WindowActivationRules.IsWindowOrOwnedPopup(
                    window.Handle, foreground, ReadWindowOwner));
        var selected = WindowActivationRules.SelectActivationTarget(
            live.Select(entry => entry.Candidate).ToArray(),
            preferredMinimizedHandle: preferredMinimizedHandle)!;
        var target = live.First(entry => entry.Window.Handle == selected.Handle).Window;

        // A minimized foreground is either stale (the pointer has not moved on yet) or
        // an already-minimized window the system still names; both mean "restore".
        var foregroundIsMinimized = foregroundInGroup is { } active
            && (NativeMethods.IsIconic(active.Handle) || cooldown.RecentlyMinimized(active.Handle));
        var action = WindowActionPolicy.Decide(
            foregroundInGroup is not null,
            foregroundIsMinimized,
            NativeMethods.IsIconic(target.Handle));
        if (action == DockClickAction.MinimizeForeground)
        {
            var handle = foregroundInGroup!.Handle;
            var elevation = ShellSurfaceNativeMethods.GetWindowElevationStatus(handle);
            var minimizeAccepted = NativeMethods.ShowWindowAsync(handle, DockNativeMethods.SwMinimize);
            if (!minimizeAccepted)
            {
                return await HandleMinimizeBlockedAsync(
                    handle, name, elevation, cooldown, elevatedHelper, allowElevatedWindowControl, cancellationToken);
            }
            if (elevation != WindowElevationStatus.Normal)
            {
                try
                {
                    await Task.Delay(60, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new WindowCommandResult(false, string.Empty);
                }
                if (DockNativeMethods.IsWindow(handle) && !NativeMethods.IsIconic(handle))
                {
                    return await HandleMinimizeBlockedAsync(
                        handle, name, elevation, cooldown, elevatedHelper, allowElevatedWindowControl, cancellationToken);
                }
            }
            cooldown.MarkMinimized(handle);
            return new WindowCommandResult(true, $"已最小化 {name}");
        }

        if (foregroundInGroup is { } restored)
        {
            cooldown.Clear(restored.Handle);
        }
        return await FocusAsync(
            target,
            action == DockClickAction.RestoreAndActivate,
            name,
            cancellationToken: cancellationToken,
            elevatedHelper: elevatedHelper,
            allowElevatedWindowControl: allowElevatedWindowControl);
    }

    internal static Task<WindowCommandResult> FocusAttentionAsync(
        IReadOnlyList<TrackedWindow> instanceWindows,
        nint attentionWindow,
        string displayName,
        CancellationToken cancellationToken = default,
        ElevatedWindowHelperClient? elevatedHelper = null,
        bool allowElevatedWindowControl = false)
    {
        var live = FilterLiveCandidates(instanceWindows);
        var selected = WindowActivationRules.SelectActivationTarget(
            live.Select(entry => entry.Candidate).ToArray(),
            handle => handle == attentionWindow ? 2 : 0);
        return selected is null
            ? Task.FromResult(new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true))
            : FocusAsync(
                live.First(entry => entry.Window.Handle == selected.Handle).Window,
                selected.IsMinimized,
                displayName,
                flashOnFailure: false,
                cancellationToken: cancellationToken,
                elevatedHelper: elevatedHelper,
                allowElevatedWindowControl: allowElevatedWindowControl);
    }

    internal static async Task<WindowCommandResult> FocusAsync(
        TrackedWindow target,
        bool restore,
        string? displayName = null,
        bool flashOnFailure = true,
        CancellationToken cancellationToken = default,
        ElevatedWindowHelperClient? elevatedHelper = null,
        bool allowElevatedWindowControl = false)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? target.Title : displayName;
        var handle = target.Handle;
        if (!IsLiveFocusWindow(target))
        {
            return new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true);
        }

        var targetRoot = GetRootOwnerOrSelf(handle);
        var originalForeground = GetRootOwnerOrSelf(DockNativeMethods.GetForegroundWindow());
        var inputTick = ShellSurfaceNativeMethods.GetLastInputTick();
        var deadline = Environment.TickCount64 + ForegroundRequestLifetimeMs;
        var needsRestore = restore || NativeMethods.IsIconic(handle);
        var restoreAccepted = true;
        if (needsRestore)
        {
            restoreAccepted = NativeMethods.ShowWindowAsync(handle, DockNativeMethods.SwRestore);
            RuntimeDiagnostics.RecordDetail("Dock.Focus", $"action=restore accepted={restoreAccepted}");
            if (!restoreAccepted)
            {
                var targetElevation = ShellSurfaceNativeMethods.GetWindowElevationStatus(handle);
                if (targetElevation != WindowElevationStatus.Normal)
                {
                    return await HandleFocusBlockedAsync(
                        handle, name, flashOnFailure, stillMinimized: true,
                        elevatedHelper, allowElevatedWindowControl, cancellationToken);
                }
            }
        }

        var activationTarget = ResolvePopupOrSelf(handle);
        var requestAccepted = DockNativeMethods.SetForegroundWindow(activationTarget);
        var allowRetryForeground = true;
        for (var pass = 0; pass <= ForegroundConfirmationPasses; pass++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new WindowCommandResult(false, string.Empty);
            }

            if (!IsLiveFocusWindow(target))
            {
                return new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true);
            }

            var foreground = DockNativeMethods.GetForegroundWindow();
            var foregroundRoot = GetRootOwnerOrSelf(foreground);
            var minimized = NativeMethods.IsIconic(handle);
            if (!minimized && WindowActivationRules.IsWindowOrOwnedPopup(handle, foreground, ReadWindowOwner))
            {
                if (needsRestore) RuntimeDiagnostics.RecordDetail("Dock.Focus", "action=restore result=foreground");
                return new WindowCommandResult(true, $"已切换到 {name}");
            }

            var userSwitchedElsewhere = foregroundRoot != 0
                && foregroundRoot != originalForeground
                && foregroundRoot != targetRoot;
            if (pass > 0 && userSwitchedElsewhere && !minimized)
            {
                if (needsRestore) RuntimeDiagnostics.RecordDetail("Dock.Focus", "action=restore result=foreground-changed");
                return new WindowCommandResult(false, string.Empty);
            }

            if (pass > 0 && !WindowActivationRules.CanRetryForegroundRequest(
                    originalForeground, foregroundRoot, inputTick, ShellSurfaceNativeMethods.GetLastInputTick(), targetRoot))
            {
                // Stop retrying focus once the user moves the pointer or interacts elsewhere,
                // but keep observing whether the window finishes restoring so blocked restores
                // still report actionable feedback instead of failing silently.
                allowRetryForeground = false;
            }

            if (!requestAccepted && (ShellSurfaceNativeMethods.GetWindowElevationStatus(activationTarget) != WindowElevationStatus.Normal
                    || ShellSurfaceNativeMethods.GetForegroundElevationStatus() != WindowElevationStatus.Normal))
            {
                // If an async restore was accepted for a still-minimized window, stop contesting
                // foreground focus but keep observing until the deadline so busy windows are not
                // misreported as failed after a single 50 ms tick.
                if (minimized && restoreAccepted)
                {
                    allowRetryForeground = false;
                }
                else
                {
                    break;
                }
            }

            if (Environment.TickCount64 > deadline)
            {
                break;
            }

            if (allowRetryForeground && pass is > 0 and < ForegroundConfirmationPasses)
            {
                if (minimized && pass == 1 && !restoreAccepted)
                {
                    restoreAccepted = NativeMethods.ShowWindowAsync(handle, DockNativeMethods.SwRestore);
                }
                if (!minimized)
                {
                    activationTarget = ResolvePopupOrSelf(handle);
                    requestAccepted = DockNativeMethods.SetForegroundWindow(activationTarget);
                }
            }

            if (pass < ForegroundConfirmationPasses)
            {
                // A cross-thread restore/foreground request completes when the target processes it.
                try
                {
                    await Task.Delay(ForegroundConfirmationDelayMs, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return new WindowCommandResult(false, string.Empty);
                }
            }
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new WindowCommandResult(false, string.Empty);
        }

        return await HandleFocusBlockedAsync(
            handle, name, flashOnFailure, stillMinimized: NativeMethods.IsIconic(handle),
            elevatedHelper, allowElevatedWindowControl, cancellationToken);
    }

    internal static async Task<(WindowCommandResult Result, bool Authorized)> RetryBlockedWithElevatedHelperAsync(
        ElevatedWindowHelperClient elevatedHelper,
        nint handle,
        uint expectedPid,
        string displayName,
        ElevatedWindowOperation operation,
        DockToggleCooldown? cooldown = null,
        CancellationToken cancellationToken = default)
    {
        if (handle == 0 || !DockNativeMethods.IsWindow(handle))
        {
            return (new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true), false);
        }

        if (expectedPid == 0)
        {
            NativeMethods.GetWindowThreadProcessId(handle, out expectedPid);
        }
        if (expectedPid == 0)
        {
            return (new WindowCommandResult(false, "窗口已关闭", NoLiveWindows: true), false);
        }

        var startStatus = await elevatedHelper.EnsureStartedAsync(allowPromptWhenDeclined: true, cancellationToken);
        if (startStatus != ElevatedHelperStartStatus.Started)
        {
            return (BuildHelperStartFailureResult(startStatus, handle, expectedPid, displayName, operation), false);
        }

        var call = await elevatedHelper.ExecuteAsync(operation, handle, expectedPid, cancellationToken);
        if (call.Succeeded)
        {
            if (operation == ElevatedWindowOperation.Minimize)
            {
                cooldown?.MarkMinimized(handle);
                return (new WindowCommandResult(true, $"已最小化 {displayName}"), true);
            }
            return (new WindowCommandResult(true, $"已切换到 {displayName}"), true);
        }

        return (BuildHelperExecutionFailureResult(call, displayName, operation), true);
    }

    private static async Task<WindowCommandResult> HandleMinimizeBlockedAsync(
        nint handle,
        string name,
        WindowElevationStatus elevation,
        DockToggleCooldown cooldown,
        ElevatedWindowHelperClient? elevatedHelper,
        bool allowElevatedWindowControl,
        CancellationToken cancellationToken)
    {
        NativeMethods.GetWindowThreadProcessId(handle, out var targetPid);
        var decision = ElevatedWindowControlRules.DecideWhenBlocked(
            Environment.IsPrivilegedProcess,
            allowElevatedWindowControl,
            elevatedHelper?.IsRunning == true,
            elevatedHelper?.UacDeclinedThisSession == true,
            elevation,
            ElevatedWindowOperation.Minimize);

        if (elevatedHelper is not null && targetPid != 0
            && decision is ElevatedHelperDecision.UseRunningHelper or ElevatedHelperDecision.PromptUacAndUseHelper)
        {
            var startStatus = decision == ElevatedHelperDecision.UseRunningHelper
                ? ElevatedHelperStartStatus.Started
                : await elevatedHelper.EnsureStartedAsync(allowPromptWhenDeclined: false, cancellationToken);

            if (startStatus == ElevatedHelperStartStatus.Started)
            {
                var call = await elevatedHelper.ExecuteAsync(
                    ElevatedWindowOperation.Minimize, handle, targetPid, cancellationToken);
                if (call.Succeeded)
                {
                    cooldown.MarkMinimized(handle);
                    return new WindowCommandResult(true, $"已最小化 {name}");
                }
                return BuildHelperExecutionFailureResult(call, name, ElevatedWindowOperation.Minimize);
            }

            if (startStatus is ElevatedHelperStartStatus.HelperMissing or ElevatedHelperStartStatus.Failed)
            {
                return BuildHelperStartFailureResult(
                    startStatus, handle, targetPid, name, ElevatedWindowOperation.Minimize);
            }
        }

        return new WindowCommandResult(
            false,
            WindowActivationRules.FormatMinimizeBlockedMessage(name, elevation),
            BlockedByElevation: elevation,
            OfferEnableElevatedControl: elevatedHelper is not null && targetPid != 0 && decision != ElevatedHelperDecision.None,
            BlockedWindowHandle: handle,
            BlockedWindowProcessId: targetPid,
            BlockedDisplayName: name,
            BlockedOperation: ElevatedWindowOperation.Minimize);
    }

    private static async Task<WindowCommandResult> HandleFocusBlockedAsync(
        nint handle,
        string name,
        bool flashOnFailure,
        bool stillMinimized,
        ElevatedWindowHelperClient? elevatedHelper,
        bool allowElevatedWindowControl,
        CancellationToken cancellationToken)
    {
        var fallback = BuildFocusFailureResult(handle, name, flashOnFailure, stillMinimized);
        RuntimeDiagnostics.Record("Dock.Focus", $"result=blocked minimized={stillMinimized} elevation={fallback.BlockedByElevation}");
        NativeMethods.GetWindowThreadProcessId(handle, out var targetPid);
        var targetElevation = ShellSurfaceNativeMethods.GetWindowElevationStatus(ResolvePopupOrSelf(handle));
        var decision = ElevatedWindowControlRules.DecideWhenBlocked(
            Environment.IsPrivilegedProcess,
            allowElevatedWindowControl,
            elevatedHelper?.IsRunning == true,
            elevatedHelper?.UacDeclinedThisSession == true,
            targetElevation,
            ElevatedWindowOperation.RestoreAndFocus);

        if (elevatedHelper is not null && targetPid != 0
            && decision is ElevatedHelperDecision.UseRunningHelper or ElevatedHelperDecision.PromptUacAndUseHelper)
        {
            var startStatus = decision == ElevatedHelperDecision.UseRunningHelper
                ? ElevatedHelperStartStatus.Started
                : await elevatedHelper.EnsureStartedAsync(allowPromptWhenDeclined: false, cancellationToken);

            if (startStatus == ElevatedHelperStartStatus.Started)
            {
                var call = await elevatedHelper.ExecuteAsync(
                    ElevatedWindowOperation.RestoreAndFocus, handle, targetPid, cancellationToken);
                RuntimeDiagnostics.Record(
                    "Dock.Elevated",
                    $"op=RestoreAndFocus decision={decision} result={(call.Succeeded ? "ok" : call.CommunicationFailed ? "commFailed" : $"win32={call.Win32Error}")}");
                if (call.Succeeded)
                {
                    return new WindowCommandResult(true, $"已切换到 {name}");
                }
                return BuildHelperExecutionFailureResult(call, name, ElevatedWindowOperation.RestoreAndFocus);
            }

            RuntimeDiagnostics.Record(
                "Dock.Elevated",
                $"op=RestoreAndFocus decision={decision} start={startStatus}");
            if (startStatus is ElevatedHelperStartStatus.HelperMissing or ElevatedHelperStartStatus.Failed)
            {
                return BuildHelperStartFailureResult(
                    startStatus, handle, targetPid, name, ElevatedWindowOperation.RestoreAndFocus);
            }
        }
        else if (targetElevation == WindowElevationStatus.Elevated)
        {
            RuntimeDiagnostics.Record(
                "Dock.Elevated",
                $"op=RestoreAndFocus blocked decision={decision} allowed={allowElevatedWindowControl} helperRunning={elevatedHelper?.IsRunning == true}");
        }

        return fallback with
        {
            OfferEnableElevatedControl = elevatedHelper is not null && targetPid != 0 && decision != ElevatedHelperDecision.None,
            BlockedWindowHandle = handle,
            BlockedWindowProcessId = targetPid,
            BlockedDisplayName = name,
            BlockedOperation = ElevatedWindowOperation.RestoreAndFocus
        };
    }

    private static WindowCommandResult BuildHelperStartFailureResult(
        ElevatedHelperStartStatus status,
        nint handle,
        uint targetPid,
        string displayName,
        ElevatedWindowOperation operation) =>
        status switch
        {
            ElevatedHelperStartStatus.UserCancelled or ElevatedHelperStartStatus.DeclinedThisSession =>
                new WindowCommandResult(
                    false,
                    operation == ElevatedWindowOperation.Minimize
                        ? WindowActivationRules.FormatMinimizeBlockedMessage(displayName, WindowElevationStatus.Elevated)
                        : WindowActivationRules.FormatSwitchBlockedMessage(
                            displayName,
                            WindowElevationStatus.Elevated,
                            WindowElevationStatus.Normal,
                            stillMinimized: NativeMethods.IsIconic(handle)),
                    OfferTaskbarReveal: operation == ElevatedWindowOperation.RestoreAndFocus,
                    BlockedByElevation: WindowElevationStatus.Elevated,
                    OfferEnableElevatedControl: true,
                    BlockedWindowHandle: handle,
                    BlockedWindowProcessId: targetPid,
                    BlockedDisplayName: displayName,
                    BlockedOperation: operation),
            ElevatedHelperStartStatus.HelperMissing =>
                new WindowCommandResult(
                    false,
                    ElevatedWindowControlRules.HelperMissingMessage,
                    OfferTaskbarReveal: operation == ElevatedWindowOperation.RestoreAndFocus,
                    BlockedByElevation: WindowElevationStatus.Elevated),
            _ =>
                new WindowCommandResult(
                    false,
                    ElevatedWindowControlRules.HelperStartFailedMessage,
                    OfferTaskbarReveal: operation == ElevatedWindowOperation.RestoreAndFocus,
                    BlockedByElevation: WindowElevationStatus.Elevated)
        };

    private static WindowCommandResult BuildHelperExecutionFailureResult(
        ElevatedHelperCallResult call,
        string displayName,
        ElevatedWindowOperation operation) =>
        new(
            false,
            call.CommunicationFailed
                ? ElevatedWindowControlRules.HelperStartFailedMessage
                : ElevatedWindowControlRules.FormatHelperStillBlockedMessage(displayName, operation),
            OfferTaskbarReveal: operation == ElevatedWindowOperation.RestoreAndFocus,
            BlockedByElevation: WindowElevationStatus.Elevated);

    /// <summary>
    /// Restores and brings a running window forward during drag hover without flashing
    /// the taskbar if Windows refuses foreground focus transfer.
    /// </summary>
    internal static void RaiseForDrag(WindowGroup group)
    {
        if (group.Windows.Count == 0)
        {
            return;
        }

        var target = group.Windows.FirstOrDefault(window => IsLiveFocusWindow(window) && !NativeMethods.IsIconic(window.Handle))
            ?? group.Windows.FirstOrDefault(IsLiveFocusWindow);
        if (target is not null) RaiseForDrag(target);
    }

    internal static void RaiseForDrag(TrackedWindow target)
    {
        if (!IsLiveFocusWindow(target)) return;
        if (NativeMethods.IsIconic(target.Handle))
        {
            NativeMethods.ShowWindowAsync(target.Handle, DockNativeMethods.SwRestore);
        }

        if (DockNativeMethods.SetForegroundWindow(target.Handle))
        {
            return;
        }

        // Only nudge the window to the top of normal windows; leave already-topmost
        // windows untouched so we do not strip WS_EX_TOPMOST from them.
        if ((NativeMethods.GetExStyleOf(target.Handle) & NativeMethods.WsExTopmost) != 0)
        {
            return;
        }

        const uint flags = NativeMethods.SwpNoMove
            | NativeMethods.SwpNoSize
            | NativeMethods.SwpNoActivate
            | DockNativeMethods.SwpAsyncWindowPos;
        NativeMethods.SetWindowPos(target.Handle, DockNativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        NativeMethods.SetWindowPos(target.Handle, DockNativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
    }

    internal static async Task<WindowCommandResult> OpenFilesAsync(
        DockItem item,
        string displayName,
        IReadOnlyList<DroppedPathInfo> droppedPaths)
    {
        var preparation = await Task.Run(() =>
        {
            var files = DockFileDropRules.SelectOpenTargets(droppedPaths).Where(File.Exists).ToArray();
            var launch = files.Length > 0 ? ResolveFileLaunch(item) : default;
            return (Files: files, Launch: launch);
        });
        var existingFiles = preparation.Files;
        if (existingFiles.Length == 0)
        {
            return new WindowCommandResult(false, "所拖入的文件已不存在");
        }

        if (preparation.Launch.ExecutablePath is { } executablePath)
        {
            var result = await LaunchWithFilesAsync(item, executablePath, preparation.Launch.WorkingDirectory, displayName, existingFiles);
            if (result.Succeeded && item.Group is { Windows.Count: > 0 } group)
            {
                RaiseForDrag(group);
            }
            return result;
        }

        var appUserModelId = item.LaunchTarget?.AppUserModelId ?? DockAppResolver.GetGroupAppUserModelId(item.Group);
        if (!string.IsNullOrWhiteSpace(appUserModelId))
        {
            if (await Task.Run(() => ActivatePackagedAppForFiles(appUserModelId, existingFiles)))
            {
                if (item.Group is { Windows.Count: > 0 } group)
                {
                    RaiseForDrag(group);
                }
                return new WindowCommandResult(true, $"已用 {displayName} 打开所拖入的文件");
            }

            var fallbackLaunch = await Task.Run(() => ResolveFileLaunch(item, allowPackagedExecutable: true));
            if (fallbackLaunch.ExecutablePath is { } fallbackExe)
            {
                var fallback = await LaunchWithFilesAsync(item, fallbackExe, fallbackLaunch.WorkingDirectory, displayName, existingFiles);
                if (fallback.Succeeded && item.Group is { Windows.Count: > 0 } group)
                {
                    RaiseForDrag(group);
                }
                return fallback;
            }

            return new WindowCommandResult(false, $"无法用 {displayName} 打开所拖入的文件");
        }

        return new WindowCommandResult(false, $"找不到 {displayName} 的程序文件");
    }

    // Explicit launch, including the "启动新实例" command. Ordinary Dock clicks go through
    // RevealOrLaunchAsync so tray-resident apps can restore their own hidden windows.
    internal static async Task<WindowCommandResult> LaunchAsync(DockPinnedApp app)
    {
        if (DockPinRules.IsPathPin(app))
        {
            return await OpenPathAsync(app);
        }

        if (app.AppUserModelId is not null)
        {
            var result = await StartAsync(DockAppResolver.AppsFolderPath(app.AppUserModelId), app.DisplayName);
            if (result.Succeeded || app.ExecutablePath is null)
            {
                return result;
            }
        }

        var executablePath = app.ExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new WindowCommandResult(false, $"找不到 {app.DisplayName} 的程序文件");
        }
        var preferredWorkingDirectory = app.WorkingDirectory;
        var launch = await Task.Run(() =>
        {
            if (!File.Exists(executablePath))
            {
                return (Exists: false, WorkingDirectory: (string?)null);
            }
            // A shortcut's working directory may be on an offline network share.
            var workingDirectory = preferredWorkingDirectory is { } folder && Directory.Exists(folder)
                ? folder
                : Path.GetDirectoryName(executablePath);
            return (Exists: true, WorkingDirectory: workingDirectory);
        });
        if (!launch.Exists)
        {
            return new WindowCommandResult(false, $"找不到 {app.DisplayName} 的程序文件");
        }

        var started = await StartAsync(executablePath, app.DisplayName, app.Arguments, launch.WorkingDirectory);
        RuntimeDiagnostics.Record("Dock.Launch",
            $"target={Path.GetFileName(executablePath)} result={(started.Succeeded ? "ok" : "failed")}");
        return started;
    }

    internal static async Task<WindowCommandResult> LaunchAsAdministratorAsync(DockPinnedApp app)
    {
        var targetPath = LauncherElevationRules.ResolveElevatedTargetPath(
            TopBarSearchItemKind.App,
            app,
            candidatePath: null);
        if (targetPath is null)
        {
            return new WindowCommandResult(false, $"{app.DisplayName} 不支持以管理员身份运行");
        }

        var arguments = DockPinRules.IsPathPin(app) ? null : app.Arguments;
        var preferredWorkingDirectory = DockPinRules.IsPathPin(app) ? null : app.WorkingDirectory;
        return await StartElevatedFileAsync(targetPath, app.DisplayName, arguments, preferredWorkingDirectory);
    }

    internal static Task<WindowCommandResult> StartAsAdministratorAsync(string path, string displayName)
    {
        if (!LauncherElevationRules.SupportsRunAs(path))
        {
            return Task.FromResult(new WindowCommandResult(false, $"{displayName} 不支持以管理员身份运行"));
        }

        return StartElevatedFileAsync(path.Trim(), displayName, arguments: null, preferredWorkingDirectory: null);
    }

    private static async Task<WindowCommandResult> StartElevatedFileAsync(
        string targetPath,
        string displayName,
        string? arguments,
        string? preferredWorkingDirectory)
    {
        var launch = await Task.Run(() =>
        {
            if (!File.Exists(targetPath))
            {
                return (Exists: false, WorkingDirectory: (string?)null);
            }

            var workingDirectory = preferredWorkingDirectory is { } folder && Directory.Exists(folder)
                ? folder
                : Path.GetDirectoryName(targetPath);
            return (Exists: true, WorkingDirectory: workingDirectory);
        });
        if (!launch.Exists)
        {
            return new WindowCommandResult(false, $"找不到 {displayName} 的程序文件");
        }

        return await StartAsync(targetPath, displayName, arguments, launch.WorkingDirectory, runAsAdministrator: true);
    }

    // A pinned folder opens in Explorer and a file in its default program.
    private static async Task<WindowCommandResult> OpenPathAsync(DockPinnedApp item)
    {
        var path = item.TargetPath!;
        if (!DockPinRules.IsSystemPlace(path)
            && !await Task.Run(() => Directory.Exists(path) || File.Exists(path)))
        {
            return new WindowCommandResult(false, "文件或文件夹已不存在");
        }

        var failure = await ShellLauncher.StartAsync(new ProcessStartInfo(path) { UseShellExecute = true });
        return failure is null
            ? new WindowCommandResult(true, $"已打开 {item.DisplayName}")
            : new WindowCommandResult(false, $"无法打开 {item.DisplayName}：{failure.Message}");
    }

    // Forcing SW_SHOW on a hidden Qt window can leave it blank or unable to receive input.
    // Ask the app to restore itself through its own tray icon.
    internal static async Task<WindowCommandResult> RevealOrLaunchAsync(
        DockPinnedApp app,
        uint? preferredProcessId = null,
        DockLaunchCooldown? launchCooldown = null,
        CancellationToken cancellationToken = default,
        RecentTrayProcesses? recentApps = null,
        string? runningTrayPath = null)
    {
        var executablePath = TrayAppRevealRules.ResolvePinnedExecutable(app, runningTrayPath);
        var result = await RevealOrLaunchCoreAsync(app, executablePath, preferredProcessId, launchCooldown,
            cancellationToken, recentApps);
        if (result.OpenTrayRecommended && result.TrayChoices is null && Tray.ClassicTrayOverflow.IsSupported)
        {
            var opened = await Tray.ClassicTrayOverflow.TryOpenAsync(cancellationToken);
            RuntimeDiagnostics.Record("Dock.Wake", $"path=ClassicTray result={(opened ? "opened" : "unavailable")}");
            if (opened)
                return result with { OpenTrayRecommended = false, Message = string.Empty };
        }
        return result;
    }

    private static async Task<WindowCommandResult> RevealOrLaunchCoreAsync(
        DockPinnedApp app,
        string? executablePath,
        uint? preferredProcessId,
        DockLaunchCooldown? launchCooldown,
        CancellationToken cancellationToken,
        RecentTrayProcesses? recentApps)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return new WindowCommandResult(false, string.Empty);
        }
        if (DockPinRules.IsPathPin(app))
        {
            return await OpenPathAsync(app);
        }

        var targetPid = preferredProcessId.GetValueOrDefault();
        HashSet<uint>? instancePids = null;
        if (targetPid != 0)
        {
            var preferred = await Task.Run(() => ResolveInstanceInfo(targetPid, executablePath));
            if (cancellationToken.IsCancellationRequested)
            {
                return new WindowCommandResult(false, string.Empty);
            }
            instancePids = preferred.ProcessIds;
            executablePath = TrayAppRevealRules.ResolveRevealExecutable(executablePath, preferred.RootExecutablePath);
            if (TrayAppProfile.ForHelper(executablePath) is not null)
            {
                var targetExited = instancePids.Count == 0
                    && await Task.Run(() => ReadParentProcessIds([targetPid]) is { Count: 0 });
                if (cancellationToken.IsCancellationRequested)
                {
                    return new WindowCommandResult(false, string.Empty);
                }
                return targetExited
                    ? new WindowCommandResult(false, $"{app.DisplayName} 的提醒窗口已关闭", NoLiveWindows: true)
                    : new WindowCommandResult(false,
                        TrayAppRevealRules.FormatChooseTrayInstanceHint(app.DisplayName), OpenTrayRecommended: true);
            }
        }

        var cooldownKey = executablePath ?? app.AppUserModelId;
        if (TrayAppProfile.ForExecutable(executablePath) is not { } profile)
        {
            if (launchCooldown is not null && !launchCooldown.TryAcquire(cooldownKey))
            {
                return new WindowCommandResult(true, $"正在启动 {app.DisplayName}");
            }
            return await LaunchAsync(app);
        }

        var (hierarchy, ownershipComplete) = await Task.Run(() => RunningProcessHierarchy(executablePath!));
        if (cancellationToken.IsCancellationRequested)
        {
            return new WindowCommandResult(false, string.Empty);
        }
        var processIds = hierarchy.Where(entry => entry.IsIdentityVerified).Select(entry => entry.ProcessId).ToHashSet();

        // If a specific flashing instance was targeted (e.g. from the top bar or dock attention),
        // check all processes belonging to that root instance (an alert may come from a hidden
        // helper process while the main process has a window).
        var windowPids = instancePids ?? processIds;
        if (windowPids.Count > 0)
        {
            var shown = FindShownWindow(windowPids);
            if (shown != 0 && NativeMethods.GetWindowThreadProcessId(shown, out var shownPid) != 0
                && windowPids.Contains(shownPid))
            {
                return await FocusRevealedHandleAsync(shown, shownPid, app,
                    flashOnFailure: !preferredProcessId.HasValue, cancellationToken);
            }
        }

        // A known visible window does not need a tray callback. A hidden account does.
        if (!ownershipComplete)
        {
            return new WindowCommandResult(false,
                TrayAppRevealRules.FormatChooseTrayInstanceHint(app.DisplayName), OpenTrayRecommended: true);
        }
        var rootCount = TrayAppRevealRules.CountRootInstances(hierarchy);
        var recentPid = TrayAppRevealRules.RecentTarget(executablePath, hierarchy, recentApps?.For(executablePath), targetPid);
        if (recentPid != 0)
        {
            targetPid = recentPid;
            instancePids = TrayAppRevealRules.InstanceProcessIdsFor(hierarchy, recentPid);
        }
        var unresolvedTarget = instancePids is not null && !instancePids.Overlaps(processIds);
        var preferredInstanceExited = false;
        if (unresolvedTarget)
        {
            var targetPids = new HashSet<uint>(instancePids!) { targetPid };
            preferredInstanceExited = await Task.Run(() => ReadParentProcessIds(targetPids) is { Count: 0 });
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new WindowCommandResult(false, string.Empty);
        }
        var preferredInstanceVerified = instancePids is not null
            && TrayAppRevealRules.IsVerifiedTargetInstance(hierarchy, instancePids, targetPid);
        var ambiguousOwner = unresolvedTarget
            || (!preferredInstanceVerified && hierarchy.Any(entry => !entry.IsIdentityVerified));
        var decision = TrayAppRevealRules.DecideWhenHidden(
            rootCount, targetPid != 0, preferredInstanceExited, ambiguousOwner, preferredInstanceVerified);
        var directTrayCandidates = instancePids is { Count: > 0 } ? instancePids : processIds;
        var directTrayProcessIds = TrayAppRevealRules.AllowsDirectTrayInvoke(
            decision, directTrayCandidates.Count, ambiguousOwner)
            ? directTrayCandidates
            : null;
        switch (decision)
        {
            case TrayRevealAction.NotifyTargetUnavailable:
                return new WindowCommandResult(false, $"{app.DisplayName} 的提醒窗口已关闭", NoLiveWindows: true);
            case TrayRevealAction.LaunchNewProcess:
                if (launchCooldown is not null && !launchCooldown.TryAcquire(cooldownKey))
                {
                    return new WindowCommandResult(true, $"正在启动 {app.DisplayName}");
                }
                return await LaunchAsync(app);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new WindowCommandResult(false, string.Empty);
        }
        var request = new Tray.TrayAppRequest(profile, executablePath!, hierarchy, targetPid);
        await request.FindButtonsAsync(directTrayProcessIds, cancellationToken);
        if (cancellationToken.IsCancellationRequested) return new WindowCommandResult(false, string.Empty);
        RuntimeDiagnostics.RecordDetail("Dock.Wake",
            $"path=TraySearch classic={request.UsesClassicTray} instances={rootCount} buttons={request.Buttons.Length} direct={directTrayProcessIds is not null}");
        if (directTrayProcessIds is not null && request.UniqueButton(directTrayProcessIds) is { } button)
        {
            var woke = await Tray.TrayReader.TryInvokeAppAsync(request, button, directTrayProcessIds, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return new WindowCommandResult(false, string.Empty);
            RuntimeDiagnostics.Record("Dock.Wake",
                $"target={Path.GetFileName(executablePath)} path=DirectTray pids={directTrayProcessIds.Count} result={(woke ? "ok" : "fallback")}");
            if (woke) return new WindowCommandResult(true, $"已唤回 {app.DisplayName}");
            return WindowCommandResult.TrayRevealFailed(app.DisplayName, directTrayProcessIds);
        }
        return WindowCommandResult.TrayRevealFailed(app.DisplayName, directTrayProcessIds) with
        {
            TrayChoices = TrayAppRevealRules.ShouldOfferChoice(profile, rootCount, request.Buttons.Length) ? request : null
        };
    }

    internal static async Task<bool> EnsureRevealedWindowFocusedAsync(
        nint handle,
        IReadOnlySet<uint> targetProcessIds,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested || handle == 0
            || NativeMethods.GetWindowThreadProcessId(handle, out var processId) == 0
            || processId == 0 || !targetProcessIds.Contains(processId))
        {
            return false;
        }
        var minimized = NativeMethods.IsIconic(handle);
        var tracked = new TrackedWindow(
            handle,
            processId,
            string.Empty,
            null,
            null,
            false,
            minimized);
        if (!minimized && DockNativeMethods.GetForegroundWindow() == handle)
        {
            return IsLiveFocusWindow(tracked);
        }
        var result = await FocusAsync(tracked, minimized, flashOnFailure: false, cancellationToken: cancellationToken);
        return result.Succeeded;
    }

    private static Task<WindowCommandResult> FocusRevealedHandleAsync(
        nint handle,
        uint processId,
        DockPinnedApp app,
        bool flashOnFailure,
        CancellationToken cancellationToken)
    {
        var tracked = new TrackedWindow(
            handle,
            processId,
            app.DisplayName,
            app.AppUserModelId,
            app.ExecutablePath,
            false,
            NativeMethods.IsIconic(handle));
        return FocusAsync(tracked, tracked.IsMinimized, app.DisplayName, flashOnFailure, cancellationToken);
    }

    internal static WindowCommandResult CloseSingle(TrackedWindow window)
    {
        if (window.Handle == 0 || !DockNativeMethods.IsWindow(window.Handle))
        {
            return new WindowCommandResult(true, "窗口已关闭");
        }

        if (window.ProcessId == 0)
        {
            return new WindowCommandResult(false, "未能确认目标窗口进程，已取消关闭。");
        }

        NativeMethods.GetWindowThreadProcessId(window.Handle, out var currentProcessId);
        if (currentProcessId == 0 || currentProcessId != window.ProcessId)
        {
            return new WindowCommandResult(true, "窗口已关闭");
        }

        if (DockNativeMethods.PostMessageW(
                window.Handle,
                DockNativeMethods.WmSysCommand,
                DockNativeMethods.ScClose,
                0))
        {
            return new WindowCommandResult(true, "已请求关闭窗口");
        }

        var error = Marshal.GetLastWin32Error();
        return error == 5
            ? new WindowCommandResult(false, "该窗口以管理员权限运行，暂无法直接关闭。")
            : new WindowCommandResult(false, "未能关闭该窗口。");
    }

    internal static WindowCommandResult Close(IEnumerable<TrackedWindow> windows)
    {
        var count = 0;
        foreach (var window in windows)
        {
            if (DockNativeMethods.PostMessageW(
                    window.Handle,
                    DockNativeMethods.WmSysCommand,
                    DockNativeMethods.ScClose,
                    0))
            {
                count++;
            }
        }
        return new WindowCommandResult(count > 0, $"已请求关闭 {count} 个窗口");
    }

    internal static Task<WindowCommandResult> QuitAsync(
        DockItem item,
        string displayName,
        IReadOnlyList<DockItem>? allItems = null)
    {
        if (!DockQuitRules.CanOfferQuit(item, allItems))
        {
            return Task.FromResult(new WindowCommandResult(false, $"不能从 Dock 结束 {displayName}"));
        }

        var itemsSnapshot = allItems?.ToArray();
        return Task.Run(() => QuitCore(item, displayName, itemsSnapshot));
    }

    private static WindowCommandResult QuitCore(
        DockItem item,
        string displayName,
        IReadOnlyList<DockItem>? allItems)
    {
        var selfPid = (uint)Environment.ProcessId;
        int currentSessionId;
        using (var current = Process.GetCurrentProcess())
        {
            currentSessionId = current.SessionId;
        }

        var groupExecutablePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groupAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (item.Group is { } group)
        {
            foreach (var window in group.Windows)
            {
                if (!string.IsNullOrWhiteSpace(window.ExecutablePath)
                    && !DockQuitRules.IsProtectedExecutable(window.ExecutablePath))
                {
                    groupExecutablePaths.Add(WindowGrouping.NormalizeExecutablePath(window.ExecutablePath));
                }
                if (!string.IsNullOrWhiteSpace(window.AppUserModelId)
                    && !DockQuitRules.IsProtectedAumid(window.AppUserModelId))
                {
                    groupAumids.Add(window.AppUserModelId.Trim());
                }
            }
        }

        var otherItemExecutablePaths = CollectOtherItemExecutables(item, allItems);
        var launchTarget = item.LaunchTarget;
        var checkAumid = !string.IsNullOrWhiteSpace(launchTarget?.AppUserModelId) || groupAumids.Count > 0;

        var matchedAny = false;
        var terminated = 0;
        var accessDenied = false;

        for (var pass = 0; pass < 2; pass++)
        {
            var passResult = TerminateMatchingPass(
                launchTarget,
                groupExecutablePaths,
                groupAumids,
                otherItemExecutablePaths,
                checkAumid,
                selfPid,
                currentSessionId);

            matchedAny |= passResult.MatchedAny;
            terminated += passResult.Terminated;
            accessDenied |= passResult.AccessDenied;

            if (passResult.Terminated == 0)
            {
                break;
            }

            if (pass == 0)
            {
                // Brief pause off the UI thread so any watchdog/parent-spawned child or
                // tray helper that spun up during pass 1 is caught in the follow-up sweep.
                Thread.Sleep(80);
            }
        }

        if (!matchedAny)
        {
            return new WindowCommandResult(false, $"{displayName} 当前未在运行");
        }

        if (terminated == 0 && accessDenied)
        {
            return new WindowCommandResult(
                false,
                $"{displayName} 正在以管理员身份运行，Windows 不允许普通权限的 Dock 结束它。");
        }
        if (accessDenied)
        {
            return new WindowCommandResult(
                false,
                $"已结束 {displayName} 的部分进程，其余进程需要管理员权限。");
        }
        return new WindowCommandResult(true, $"已结束 {displayName}");
    }

    private static (bool MatchedAny, int Terminated, bool AccessDenied) TerminateMatchingPass(
        DockPinnedApp? launchTarget,
        HashSet<string> groupExecutablePaths,
        HashSet<string> groupAumids,
        HashSet<string> otherItemExecutablePaths,
        bool checkAumid,
        uint selfPid,
        int currentSessionId)
    {
        var allParents = ReadAllParentProcessIds();
        var candidates = new List<ProcessQuitCandidate>();
        var expectedExeByPid = new Dictionary<uint, string?>();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                var pid = (uint)process.Id;
                if (pid <= 4 || pid == selfPid)
                {
                    continue;
                }

                try
                {
                    if (process.SessionId != currentSessionId)
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
                {
                    continue;
                }

                var previewExe = WindowCatalog.ExecutablePathOf(pid);
                if (DockQuitRules.IsProtectedExecutable(previewExe))
                {
                    continue;
                }

                var previewAumid = checkAumid ? WindowCatalog.AppUserModelIdOf(pid) : null;
                if (DockQuitRules.IsProtectedAumid(previewAumid))
                {
                    continue;
                }

                allParents.TryGetValue(pid, out var parentPid);
                candidates.Add(new ProcessQuitCandidate(pid, parentPid, previewExe, previewAumid));
                expectedExeByPid[pid] = string.IsNullOrWhiteSpace(previewExe)
                    ? null
                    : WindowGrouping.NormalizeExecutablePath(previewExe);
            }
        }

        var targets = DockQuitRules.SelectProcessesToTerminate(
            launchTarget,
            groupExecutablePaths,
            groupAumids,
            candidates,
            otherItemExecutablePaths);
        if (targets.Count == 0)
        {
            return (false, 0, false);
        }

        var terminated = 0;
        var accessDenied = false;
        foreach (var targetPid in targets)
        {
            try
            {
                using var process = Process.GetProcessById((int)targetPid);
                if (process.SessionId != currentSessionId)
                {
                    continue;
                }

                // Hold one Process handle across final identity verification and termination so
                // PID reuse cannot target an unrelated process.
                var handle = process.Handle;
                var verifiedExe = WindowCatalog.TryGetExecutablePath(handle);
                var verifiedAumid = checkAumid ? WindowCatalog.TryGetAppUserModelId(handle) : null;
                if (DockQuitRules.IsProtectedExecutable(verifiedExe)
                    || DockQuitRules.IsProtectedAumid(verifiedAumid))
                {
                    continue;
                }

                if (expectedExeByPid.TryGetValue(targetPid, out var expectedExe) && expectedExe is not null)
                {
                    if (string.IsNullOrWhiteSpace(verifiedExe)
                        || !string.Equals(
                            WindowGrouping.NormalizeExecutablePath(verifiedExe),
                            expectedExe,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }
                else if (!DockQuitRules.MatchesProcess(launchTarget, groupExecutablePaths, groupAumids, verifiedExe, verifiedAumid))
                {
                    continue;
                }

                process.Kill();
                terminated++;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                terminated++;
            }
            catch (Exception exception) when (exception is Win32Exception or UnauthorizedAccessException)
            {
                accessDenied = true;
            }
        }

        return (true, terminated, accessDenied);
    }

    private static HashSet<string> CollectOtherItemExecutables(DockItem item, IReadOnlyList<DockItem>? allItems)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (allItems is null)
        {
            return result;
        }

        foreach (var other in allItems)
        {
            if (ReferenceEquals(other, item)
                || string.Equals(other.Key, item.Key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var executablePath = other.LaunchTarget?.ExecutablePath;
            if (!string.IsNullOrWhiteSpace(executablePath))
            {
                result.Add(WindowGrouping.NormalizeExecutablePath(executablePath));
            }
            if (other.Group is not null)
            {
                foreach (var window in other.Group.Windows)
                {
                    if (!string.IsNullOrWhiteSpace(window.ExecutablePath))
                    {
                        result.Add(WindowGrouping.NormalizeExecutablePath(window.ExecutablePath));
                    }
                }
            }
        }

        return result;
    }

    internal static WindowCommandResult OpenFileLocation(string executablePath)
    {
        if (!File.Exists(executablePath) && !Directory.Exists(executablePath))
        {
            return new WindowCommandResult(false, "文件或文件夹已不存在");
        }

        try
        {
            Process.Start(ShellLauncher.CreateSelectInExplorerRequest(executablePath))?.Dispose();
            return new WindowCommandResult(true, "已打开文件位置");
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return new WindowCommandResult(false, $"无法打开文件位置：{exception.Message}");
        }
    }

    internal static bool IsLiveFocusWindow(TrackedWindow window)
    {
        var handle = window.Handle;
        if (handle == 0 || !DockNativeMethods.IsWindow(handle)
            || !NativeMethods.IsWindowVisible(handle) || NativeMethods.IsWindowCloaked(handle))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var currentProcessId);
        return currentProcessId != 0 && (window.ProcessId == 0 || window.ProcessId == currentProcessId);
    }

    private static WindowCommandResult BuildFocusFailureResult(
        nint targetHandle,
        string name,
        bool flashOnFailure,
        bool stillMinimized = false)
    {
        var targetElevation = ShellSurfaceNativeMethods.GetWindowElevationStatus(ResolvePopupOrSelf(targetHandle));
        var foregroundElevation = targetElevation == WindowElevationStatus.Normal
            ? ShellSurfaceNativeMethods.GetForegroundElevationStatus()
            : WindowElevationStatus.Normal;
        if (flashOnFailure && targetElevation == WindowElevationStatus.Normal)
        {
            RuntimeDiagnostics.RecordDetail("Dock.Focus", "action=flash-taskbar");
            var info = new DockNativeMethods.FlashWindowInfo
            {
                Size = (uint)Marshal.SizeOf<DockNativeMethods.FlashWindowInfo>(),
                Window = targetHandle,
                Flags = 2,
                Count = 3,
                Timeout = 0
            };
            DockNativeMethods.FlashWindowEx(ref info);
        }
        var offerTaskbarReveal = stillMinimized
            || targetElevation != WindowElevationStatus.Normal
            || foregroundElevation != WindowElevationStatus.Normal;
        var blockedBy = targetElevation != WindowElevationStatus.Normal
            ? targetElevation
            : foregroundElevation;
        return new WindowCommandResult(
            false,
            WindowActivationRules.FormatSwitchBlockedMessage(name, targetElevation, foregroundElevation, stillMinimized),
            OfferTaskbarReveal: offerTaskbarReveal,
            BlockedByElevation: blockedBy);
    }

    /// <summary>
    /// Brings one of BingLan's own activatable windows (such as the TopBar inline search popup)
    /// to the foreground when triggered from a <c>WS_EX_NOACTIVATE</c> surface like the TopBar.
    /// Requests activation without connecting the foreground application's input queue.
    /// </summary>
    internal static bool TryActivateOwnWindow(nint handle)
    {
        if (handle == 0 || !DockNativeMethods.IsWindow(handle))
        {
            return false;
        }
        return DockNativeMethods.SetForegroundWindow(handle);
    }

    private static List<(TrackedWindow Window, WindowCandidateInfo Candidate)> FilterLiveCandidates(
        IReadOnlyList<TrackedWindow> windows)
    {
        var live = new List<(TrackedWindow Window, WindowCandidateInfo Candidate)>(windows.Count);
        foreach (var window in windows)
        {
            var handle = window.Handle;
            if (!IsLiveFocusWindow(window))
            {
                continue;
            }

            var isMinimized = NativeMethods.IsIconic(handle);
            var isEnabled = DockNativeMethods.IsWindowEnabled(handle);
            var popup = ResolvePopupOrSelf(handle);
            var hasEnabledPopup = popup != handle
                && NativeMethods.IsWindowVisible(popup)
                && DockNativeMethods.IsWindowEnabled(popup);
            var hasTitle = !string.IsNullOrWhiteSpace(window.Title)
                || DockNativeMethods.GetWindowTextLengthW(handle) > 0;
            live.Add((
                window,
                new WindowCandidateInfo(handle, isMinimized, isEnabled, hasEnabledPopup, hasTitle)));
        }
        return live;
    }

    private static nint ResolvePopupOrSelf(nint window)
    {
        var current = window;
        for (var depth = 0; depth < 8 && current != 0; depth++)
        {
            var popup = DockNativeMethods.GetLastActivePopup(current);
            if (popup == 0 || popup == current)
            {
                break;
            }
            if (IsVisibleEnabledPopup(window, popup))
            {
                return popup;
            }
            current = popup;
        }
        if (!DockNativeMethods.IsWindowEnabled(window))
        {
            var enabledPopup = NativeMethods.GetWindow(window, GwEnabledPopup);
            if (IsVisibleEnabledPopup(window, enabledPopup))
            {
                return enabledPopup;
            }
        }
        return window;
    }

    private static bool IsVisibleEnabledPopup(nint window, nint popup) => popup != window
        && NativeMethods.IsWindowVisible(popup)
        && !NativeMethods.IsWindowCloaked(popup)
        && DockNativeMethods.IsWindowEnabled(popup)
        && WindowActivationRules.IsWindowOrOwnedPopup(window, popup, ReadWindowOwner);

    private static nint ReadWindowOwner(nint window) => NativeMethods.GetWindow(window, NativeMethods.GwOwner);

    private static nint GetRootOwnerOrSelf(nint window)
    {
        if (window == 0)
        {
            return 0;
        }
        var rootOwner = DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRootOwner);
        return rootOwner != 0 ? rootOwner : window;
    }

    internal static TrackedWindow SelectBestWindow(IReadOnlyList<TrackedWindow> windows)
    {
        var live = FilterLiveCandidates(windows);
        if (live.Count == 0)
        {
            return windows.FirstOrDefault(window => !window.IsMinimized) ?? windows[0];
        }

        var selected = WindowActivationRules.SelectActivationTarget(
            live.Select(entry => entry.Candidate).ToArray())!;
        return live.First(entry => entry.Window.Handle == selected.Handle).Window;
    }

    internal static HashSet<uint> ResolveInstanceProcessIds(uint processId, string? hintExecutablePath = null) =>
        ResolveInstanceInfo(processId, hintExecutablePath).ProcessIds;

    internal static (HashSet<uint> ProcessIds, string? RootExecutablePath) ResolveInstanceInfo(
        uint processId,
        string? hintExecutablePath = null)
    {
        if (!DockNativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession))
        {
            return ([], hintExecutablePath);
        }

        HashSet<uint>? windowProcessIds = null;
        var callbackScanIncomplete = false;
        bool HasIndependentWindow(uint pid, string verifiedPath)
        {
            if (windowProcessIds is null)
            {
                windowProcessIds = new WindowCatalog().Capture().Select(window => window.ProcessId).ToHashSet();
                if (TrayAppProfile.ForExecutable(verifiedPath)?.CallbackClassSuffix is { } suffix)
                {
                    if (TrayCallbackOwners(suffix) is { } owners) windowProcessIds.UnionWith(owners);
                    else callbackScanIncomplete = true;
                }
            }
            return windowProcessIds.Contains(pid);
        }

        var (processIds, rootExecutablePath) = TrayAppRevealRules.ResolveAppInstance(
            processId,
            ReadAllParentProcessIds(),
            pid => ReadRunningProcessIdentity(pid, currentSession),
            HasIndependentWindow);
        // A partial scan cannot authorize a jump to a parent or sibling account.
        return (callbackScanIncomplete ? [processId] : processIds, rootExecutablePath ?? hintExecutablePath);
    }

    private static TrayProcessIdentity? ReadRunningProcessIdentity(uint pid, uint expectedSession)
    {
        if (pid <= 4 || !DockNativeMethods.ProcessIdToSessionId(pid, out var session) || session != expectedSession)
        {
            return null;
        }

        var process = DockNativeMethods.OpenProcess(DockNativeMethods.ProcessQueryLimitedInformation, false, pid);
        if (process == 0)
        {
            return null;
        }

        try
        {
            return DockNativeMethods.GetProcessTimes(process, out var creationTime, out _, out _, out _)
                && WindowCatalog.TryGetExecutablePath(process) is { } executablePath
                ? new TrayProcessIdentity(WindowGrouping.NormalizeExecutablePath(executablePath), creationTime)
                : null;
        }
        finally
        {
            DockNativeMethods.CloseHandle(process);
        }
    }

    internal static (List<ProcessHierarchyEntry> Hierarchy, bool OwnershipComplete) RunningProcessHierarchy(string executablePath)
    {
        var ids = RunningProcessIds(executablePath);
        var hierarchy = ReadRunningProcessHierarchy(ids,
            path => TrayAppProfile.SameInstallation(executablePath, path));
        if (ids.Count > 1 && TrayAppProfile.ForExecutable(executablePath)?.CallbackClassSuffix is { } suffix)
        {
            // Unknown ownership is neither an empty tree nor one account per process.
            var owners = TrayCallbackOwners(suffix, ids);
            if (owners is null) return (hierarchy, false);
            for (var i = 0; i < hierarchy.Count; i++)
            {
                if (owners.Contains(hierarchy[i].ProcessId))
                    hierarchy[i] = hierarchy[i] with { ParentProcessId = 0 };
            }
        }
        return (hierarchy, true);
    }

    // A child with its own tray callback can represent an independent hidden account.
    private static HashSet<uint>? TrayCallbackOwners(string suffix, IReadOnlySet<uint>? candidates = null)
    {
        var owners = new HashSet<uint>();
        bool CheckOwner(nint window)
        {
            if (NativeMethods.GetWindowThreadProcessId(window, out var pid) != 0
                && (candidates is null || candidates.Contains(pid))
                && Tray.Native.ClassName(window).EndsWith(suffix, StringComparison.Ordinal))
                owners.Add(pid);
            return true;
        }
        return NativeMethods.EnumWindows((window, _) => CheckOwner(window), 0)
            && Tray.Native.VisitMessageWindows(CheckOwner) ? owners : null;
    }

    private static List<ProcessHierarchyEntry> ReadRunningProcessHierarchy(
        HashSet<uint> ids, Func<string, bool> matchesExecutable)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        if (!DockNativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out var session))
        {
            return ids.Select(pid => new ProcessHierarchyEntry(pid, 0, IsIdentityVerified: false)).ToList();
        }

        var parents = ReadParentProcessIds(ids);
        var identityByPid = new Dictionary<uint, TrayProcessIdentity?>(ids.Count);
        foreach (var pid in ids)
        {
            if ((parents is not null && !parents.ContainsKey(pid))
                || (DockNativeMethods.ProcessIdToSessionId(pid, out var candidateSession) && candidateSession != session))
            {
                continue;
            }
            var identity = ReadRunningProcessIdentity(pid, session);
            if (identity is null || matchesExecutable(identity.Value.ExecutablePath))
            {
                identityByPid.Add(pid, identity);
            }
        }
        if (identityByPid.Values.Any(identity => identity is null))
        {
            // A process may exit between enumeration and the identity read. Only discard
            // an unreadable candidate when a complete fresh snapshot confirms it vanished.
            parents = ReadParentProcessIds(ids) ?? parents;
        }
        return TrayAppRevealRules.ConfirmRunningHierarchy(parents, identityByPid);
    }

    private static Dictionary<uint, uint> ReadAllParentProcessIds()
    {
        var result = new Dictionary<uint, uint>();
        var snapshot = DockNativeMethods.CreateToolhelp32Snapshot(DockNativeMethods.Th32csSnapProcess, 0);
        if (snapshot == 0 || snapshot == DockNativeMethods.InvalidHandleValue)
        {
            return result;
        }

        try
        {
            var entry = new DockNativeMethods.ProcessEntry32W
            {
                Size = (uint)Marshal.SizeOf<DockNativeMethods.ProcessEntry32W>()
            };
            if (DockNativeMethods.Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    result[entry.ProcessId] = entry.ParentProcessId;
                }
                while (DockNativeMethods.Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            DockNativeMethods.CloseHandle(snapshot);
        }

        return result;
    }

    private static Dictionary<uint, uint>? ReadParentProcessIds(HashSet<uint> targetPids)
    {
        var result = new Dictionary<uint, uint>(targetPids.Count);
        var snapshot = DockNativeMethods.CreateToolhelp32Snapshot(DockNativeMethods.Th32csSnapProcess, 0);
        if (snapshot == 0 || snapshot == DockNativeMethods.InvalidHandleValue)
        {
            return null;
        }

        try
        {
            var entry = new DockNativeMethods.ProcessEntry32W
            {
                Size = (uint)Marshal.SizeOf<DockNativeMethods.ProcessEntry32W>()
            };
            if (!DockNativeMethods.Process32FirstW(snapshot, ref entry))
            {
                return null;
            }
            do
            {
                if (targetPids.Contains(entry.ProcessId))
                {
                    result[entry.ProcessId] = entry.ParentProcessId;
                }
            }
            while (DockNativeMethods.Process32NextW(snapshot, ref entry));
            return Marshal.GetLastWin32Error() == ErrorNoMoreFiles ? result : null;
        }
        finally
        {
            DockNativeMethods.CloseHandle(snapshot);
        }

    }

    private static HashSet<uint> RunningProcessIds(string executablePath)
    {
        var ids = new HashSet<uint>();
        var normalizedTarget = WindowGrouping.NormalizeExecutablePath(executablePath);
        int currentSessionId;
        using (var current = Process.GetCurrentProcess())
        {
            currentSessionId = current.SessionId;
        }

        if (TrayAppProfile.ForExecutable(normalizedTarget) is not { } profile) return ids;
        foreach (var (name, process) in profile.ProcessNames().SelectMany(name => Process.GetProcessesByName(name), (name, found) => (name, found)))
        {
            using (process)
            {
                var ownName = profile.IsOwnProcessName(name);
                try
                {
                    if (process.SessionId != currentSessionId)
                    {
                        continue;
                    }
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
                {
                    // Keep unreadable candidates until a fresh process snapshot confirms exit.
                    if (ownName) ids.Add((uint)process.Id);
                    continue;
                }

                var candidatePath = WindowCatalog.ExecutablePathOf((uint)process.Id);
                if (string.IsNullOrWhiteSpace(candidatePath)
                    ? ownName : TrayAppProfile.SameInstallation(normalizedTarget, candidatePath))
                {
                    ids.Add((uint)process.Id);
                }
            }
        }
        return ids;
    }

    // The same test the dock uses to list a window, so a hit means the app is back.
    // Selects the best activatable window rather than stopping at the first Z-order match.
    internal static nint FindShownWindow(IReadOnlySet<uint> processIds)
    {
        var shell = DockNativeMethods.GetShellWindow();
        var candidates = new List<TrackedWindow>();
        NativeMethods.EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out var processId);
            if (processIds.Contains(processId) && WindowCatalog.ShouldInclude(window, shell))
            {
                candidates.Add(new TrackedWindow(
                    window,
                    processId,
                    string.Empty,
                    null,
                    null,
                    false,
                    NativeMethods.IsIconic(window)));
            }
            return true;
        }, 0);

        if (candidates.Count == 0)
        {
            return 0;
        }

        return SelectBestWindow(candidates).Handle;
    }

    private static (string? ExecutablePath, string? WorkingDirectory) ResolveFileLaunch(
        DockItem item,
        bool allowPackagedExecutable = false)
    {
        var executablePath = CandidateExecutables(item).FirstOrDefault(path =>
            !DockAppResolver.IsFrameHost(path)
            && (allowPackagedExecutable || !DockAppResolver.IsPackagedPath(path))
            && File.Exists(path));
        var workingDirectory = executablePath is null ? null
            : item.LaunchTarget?.WorkingDirectory is { } folder && Directory.Exists(folder)
                ? folder
                : Path.GetDirectoryName(executablePath);
        return (executablePath, workingDirectory);
    }

    private static IEnumerable<string> CandidateExecutables(DockItem item)
    {
        var launchExecutable = item.LaunchTarget?.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(launchExecutable))
        {
            yield return launchExecutable;
        }

        if (item.Group is not null)
        {
            foreach (var window in item.Group.Windows)
            {
                if (!string.IsNullOrWhiteSpace(window.ExecutablePath))
                {
                    yield return window.ExecutablePath;
                }
            }
        }
    }

    private static Task<WindowCommandResult> LaunchWithFilesAsync(
        DockItem item,
        string executablePath,
        string? workingDirectory,
        string displayName,
        IReadOnlyList<string> filePaths)
    {
        var arguments = DockFileDropRules.BuildLaunchArguments(item.LaunchTarget?.Arguments, filePaths);
        return StartAsync(executablePath, displayName, arguments, workingDirectory);
    }

    private static bool ActivatePackagedAppForFiles(string appUserModelId, IReadOnlyList<string> files)
    {
        var pidls = new List<nint>(files.Count);
        DockNativeMethods.IShellItemArray? itemArray = null;
        object? managerObject = null;
        try
        {
            foreach (var file in files)
            {
                if (DockNativeMethods.SHParseDisplayName(file, 0, out var pidl, 0, out _) != 0 || pidl == 0)
                {
                    return false;
                }
                pidls.Add(pidl);
            }

            if (pidls.Count == 0
                || DockNativeMethods.SHCreateShellItemArrayFromIDLists(
                    (uint)pidls.Count,
                    [.. pidls],
                    out itemArray) != 0)
            {
                return false;
            }

            managerObject = new DockNativeMethods.ApplicationActivationManager();
            var manager = (DockNativeMethods.IApplicationActivationManager)managerObject;
            var hr = manager.ActivateForFile(appUserModelId, itemArray, null, out _);
            return hr >= 0;
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            if (itemArray is not null && Marshal.IsComObject(itemArray))
            {
                Marshal.FinalReleaseComObject(itemArray);
            }
            if (managerObject is not null && Marshal.IsComObject(managerObject))
            {
                Marshal.FinalReleaseComObject(managerObject);
            }
            foreach (var pidl in pidls)
            {
                if (pidl != 0)
                {
                    DockNativeMethods.ILFree(pidl);
                }
            }
        }
    }

    private static async Task<WindowCommandResult> StartAsync(
        string target,
        string displayName,
        string? arguments = null,
        string? workingDirectory = null,
        bool runAsAdministrator = false)
    {
        var startInfo = new ProcessStartInfo(target)
        {
            UseShellExecute = true,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = workingDirectory ?? string.Empty
        };
        if (runAsAdministrator)
        {
            startInfo.Verb = "runas";
        }

        var failure = await ShellLauncher.StartAsync(startInfo);
        if (failure is null)
        {
            return new WindowCommandResult(true, $"已启动 {displayName}");
        }
        if (runAsAdministrator && failure is Win32Exception win32
            && LauncherElevationRules.IsUacCancelled(win32.NativeErrorCode))
        {
            return new WindowCommandResult(true, string.Empty);
        }

        return new WindowCommandResult(false, $"无法启动 {displayName}：{failure.Message}");
    }
}
