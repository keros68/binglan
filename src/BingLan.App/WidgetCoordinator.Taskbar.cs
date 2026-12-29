using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    // A temporary desktop-icon reveal must not re-enable the Apple preset's smart hide.
    private TaskbarMode RequestedTaskbarMode =>
        DesktopIconsBarPlan.PauseFullHide ? TaskbarMode.SystemDefault : _state.Taskbar.Mode;

    private void ApplyTaskbar()
    {
        // A desktop preset can switch full hide off without changing the active mode.
        if (!_state.Taskbar.FullHide) _fullHideGuardRecovery.Reset();
        // A restore in progress reads the latest requested mode after StopAsync completes.
        var restoring = _isApplyingTaskbar && _taskbarFullHide.IsRestoring;
        var needsApply = WantsTaskbarFullHide()
            ? !_taskbarFullHide.IsActive
            : Core.Taskbar.TaskbarCornerRules.NeedsModeReapply(_taskbar.ActiveMode, RequestedTaskbarMode,
                _taskbar.Problem, HasPendingTaskbarFullHideRestore(), _isApplyingTaskbar);
        if (!restoring && needsApply)
            _ = ApplyTaskbarModeAsync();
        UpdateTaskbarHelpers();
        RefreshInformationCardVisibility();
        UpdateSamplingMode();
        SaveNow();
    }

    // The taskbar adapter is the riskiest module; any failure leaves the system
    // default taskbar in place and never reaches the desktop widgets or the dock.
    // While a mode the user just chose is being applied, a problem shows in settings
    // rather than as a tray notice. The adapter restores the default on any failure.
    private async Task ApplyTaskbarModeAsync()
    {
        if (!_taskbarSettingsReady || _isExiting || _exitRequested || _sessionEndedHandled) return;
        if (!_state.Taskbar.FullHide) _fullHideGuardRecovery.Reset();
        await _taskbarModeGate.WaitAsync();
        _isApplyingTaskbar = true;
        try
        {
            if (_isExiting || _exitRequested || _sessionEndedHandled) return;
            if (_taskbarFullHide.IsActive && (WantsTaskbarFullHide() || ShouldKeepDeferredTaskbarFullHide()))
            {
                return;
            }
            if (!await _taskbarFullHide.StopAsync()) return;
            if (!_interactiveQa && _fullHideRecoveryPending)
            {
                if (!await Task.Run(() => TaskbarFullHideRecovery.Restore(attempts: 6)))
                {
                    _fullHideProblem = "未能确认 Windows 任务栏已恢复。";
                    return;
                }
                _fullHideRecoveryPending = false;
                _fullHideProblem = null;
            }
            if (_isExiting || _exitRequested || _sessionEndedHandled) return;

            if (WantsTaskbarFullHide())
            {
                var environment = TaskbarAdapter.ReadEnvironment();
                if (environment.CompetingCustomizer is { } competitor)
                {
                    OnTaskbarFullHideFailed($"{competitor} 正在调整任务栏。", retryable: false, request: _fullHideRequest);
                }
                else
                {
                    var request = _fullHideRequest;
                    bool MayStart() => request == _fullHideRequest && WantsTaskbarFullHide();
                    UpdateTaskbarHelpers(suspend: true);
                    await _taskbar.ApplyAsync(TaskbarMode.SystemDefault);
                    if (MayStart() && _taskbar.Problem.Length == 0
                        && await _taskbarFullHide.StartAsync(MayStart))
                    {
                        _fullHideTransientFailures = 0;
                        _fullHideFailure = null;
                        _fullHideProblem = null;
                        return;
                    }
                    if (MayStart())
                        OnTaskbarFullHideFailed("未能启用完全隐藏，请检查 Windows 任务栏和恢复守护程序。", retryable: true, request: request);
                }
            }
            if (!_taskbarFullHide.NeedsRestore && !_isExiting && !_exitRequested && !_sessionEndedHandled)
                await _taskbar.ApplyAsync(RequestedTaskbarMode);
        }
        finally
        {
            _isApplyingTaskbar = false;
            _taskbarModeGate.Release();
            if (!_isExiting && !_exitRequested && !_sessionEndedHandled)
            {
                UpdateTaskbarHelpers();
                ReconcileGameModeTopBarSuppression();
                ReconcileDesktopIconsSuppression();
                if ((_topBar.IsCloseDeferred || _dock.IsCloseDeferred) && !HasPendingTaskbarFullHideRestore())
                {
                    if (_topBar.IsCloseDeferred) _topBar.Apply();
                    _dock.Apply();
                    RefreshInformationCardVisibility();
                    UpdateSamplingMode();
                }
                _settingsWindow?.RefreshTaskbarSettings();
                _settingsWindow?.RefreshTopBarDesktopIconsHint();
            }
        }
    }

    private bool ShouldKeepDeferredTaskbarFullHide() =>
        IsManualGameMode && _deferredGameModeTaskbarRestore && _taskbarFullHide.IsActive;

    private bool HasTopBarTray => _topBar.HasWindow && !_topBar.IsCloseDeferred
        && TopBarRules.IsModuleOn(_state.TopBar.Modules, TopBarModuleKind.TrayOverflow);

    private bool ShouldDeferTrayClose(bool otherTrayAvailable) =>
        Core.Taskbar.TaskbarFullHideRules.ShouldDeferTrayClose(HasPendingTaskbarFullHideRestore(),
            _taskbarFullHide.IsActive && _state.Taskbar.FullHide, otherTrayAvailable);

    private string? TaskbarFullHideUnavailable() => _interactiveQa
        ? "隔离测试模式中不可用。"
        : Core.Taskbar.TaskbarFullHideRules.UnavailableReason(
            TopBarWindow.CanShowTrayPanel && TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) == 0,
            HasTopBarTray, _dock.HasTrayEntry);

    private bool CanRunTaskbarFullHide() =>
        !IsManualGameMode && !_hideTopBarForDesktopIcons && TaskbarFullHideUnavailable() is null;

    private bool WantsTaskbarFullHide() =>
        !_isExiting && !_exitRequested && !_sessionEndedHandled
        && _state.Taskbar.FullHide && _fullHideFailure is null && !_fullHideGuardRecovery.BlocksStart && CanRunTaskbarFullHide();

    private (bool CanChange, string Status) ReadTaskbarFullHideStatus()
    {
        if (!_taskbarFullHide.IsActive && _taskbarFullHide.NeedsRestore)
            return (_state.Taskbar.FullHide, _taskbarFullHide.IsRestoring
                ? "正在恢复 Windows 任务栏。"
                : !_isApplyingTaskbar || !WantsTaskbarFullHide()
                    ? "未能恢复 Windows 任务栏，正在重试。"
                    : "正在启用完全隐藏。");
        if (_fullHideRecoveryPending && _fullHideProblem is { } recoveryProblem)
            return (_state.Taskbar.FullHide, recoveryProblem);
        if (IsManualGameMode) return (_state.Taskbar.FullHide, "免打扰模式期间暂停完全隐藏。");
        if (DesktopIconsBarPlan.PauseFullHide) return (true, "桌面图标显示期间暂停完全隐藏。");
        if (TaskbarFullHideUnavailable() is { } reason) return (!_interactiveQa && _state.Taskbar.FullHide, reason);
        if (_state.Taskbar.FullHide && _fullHideGuardRecovery.BlocksStart)
            return (true, _fullHideGuardRecovery.Stopped
                ? "恢复守护程序多次退出。可关闭后重新开启完全隐藏。"
                : "任务栏恢复后将自动重试完全隐藏。");
        if (_taskbarFullHide.IsActive)
            return (true, $"已开启。关闭后恢复「{DesktopModeRules.GetTaskbarName(_state.Taskbar.Mode)}」。");
        if (_state.Taskbar.FullHide) return (true, _fullHideProblem ?? "正在启用完全隐藏。");
        return (true, _fullHideProblem ?? string.Empty);
    }

    private async Task<string?> RetryTaskbarTransparentAsync()
    {
        var outcome = await _taskbar.ResetXamlBreakerForCurrentKeyAsync();
        if (outcome.BlockedByFutureSchema)
        {
            _settingsWindow?.RefreshTaskbarSettings();
            return BingLan.Core.Taskbar.TaskbarXamlGuardRules.FutureSchemaGuardFileUserMessage;
        }
        if (RequestedTaskbarMode is TaskbarMode.Transparent or TaskbarMode.Blur
            && !WantsTaskbarFullHide() && !_taskbarFullHide.NeedsRestore)
        {
            await ApplyTaskbarModeAsync();
        }
        _settingsWindow?.RefreshTaskbarSettings();
        // The settings page reads the actual apply result, including any new compatibility restriction.
        return null;
    }

    private void SetTaskbarFullHide(bool enabled)
    {
        if (enabled && (IsManualGameMode || TaskbarFullHideUnavailable() is not null)) return;
        if (_interactiveQa) return;
        _fullHideRequest++;
        _fullHideTransientFailures = 0;
        _fullHideGuardRecovery.Reset();
        _fullHideFailure = null;
        _fullHideProblem = null;
        _state.Taskbar.FullHide = enabled;
        if (!enabled && _taskbarFullHide.NeedsRestore) _ = _taskbarFullHide.StopAsync();
        ScheduleSave();
        _settingsWindow?.RefreshTopBarDesktopIconsHint();
        _ = ApplyTaskbarModeAsync();
    }

    private void SyncTaskbarWithDock()
    {
        // Game mode decides whether to defer recovery after suppressing the Dock.
        if (IsManualGameMode) return;
        if (_topBar.IsCloseDeferred && _dock.HasTrayEntry && !ShouldDeferTrayClose(true))
            _topBar.Apply();
        SyncTaskbarWithTray();
    }

    private void SyncTaskbarWithTray()
    {
        if (!_taskbarSettingsReady || _isExiting || _exitRequested || _sessionEndedHandled) return;
        if (ShouldKeepDeferredTaskbarFullHide())
        {
            _settingsWindow?.RefreshTaskbarSettings();
            return;
        }
        var available = CanRunTaskbarFullHide();
        // A preset can turn full hide off while a full-screen game is deferring recovery.
        var release = _taskbarFullHide.IsActive && (!_state.Taskbar.FullHide || !available);
        if (_fullHideAvailable != available || release)
        {
            _fullHideAvailable = available;
            _fullHideRequest++;
            if (_state.Taskbar.FullHide || release)
            {
                _fullHideTransientFailures = 0;
                _fullHideFailure = null;
                _fullHideProblem = null;
                _ = ApplyTaskbarModeAsync();
            }
        }
        _settingsWindow?.RefreshTaskbarSettings();
    }

    private bool TryQueueDisplayRecovery()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled || !_state.Taskbar.FullHide
            || !_fullHideGuardRecovery.ReserveDisplayRestart(Environment.TickCount64)) return false;

        _fullHideFailure = null;
        _fullHideProblem = null;
        RuntimeDiagnostics.Record("Taskbar.FullHide", "display recovery queued");
        // A late wake notification can arrive after StopAsync has already published Restored.
        if (!_taskbarFullHide.NeedsRestore) OnTaskbarFullHideRestored();
        else _settingsWindow?.RefreshTaskbarSettings();
        return true;
    }

    private void OnTaskbarFullHideFailed(TaskbarFullHideFailure failure)
    {
        if (failure.Kind == TaskbarFullHideFailureKind.HideTimeout && TryQueueDisplayRecovery()) return;
        if (failure.Kind != TaskbarFullHideFailureKind.GuardExited)
        {
            OnTaskbarFullHideFailed(failure.Reason, retryable: false, request: _fullHideRequest, kind: failure.Kind);
            return;
        }

        // The guard's restore, delay and restart limit also apply across temporary tray changes.
        var retry = !_isExiting && !_exitRequested && !_sessionEndedHandled
            && _state.Taskbar.FullHide && _fullHideGuardRecovery.ReserveRestart();
        RuntimeDiagnostics.Record("Taskbar.FullHide", $"guard recovery queued={retry}");
        _settingsWindow?.RefreshTaskbarSettings();
    }

    private void OnTaskbarFullHideRestored()
    {
        if (_fullHideGuardRecovery.BeginDelayAfterRestore() is { } delayId)
        {
            _settingsWindow?.RefreshTaskbarSettings();
            _ = RestartTaskbarGuardAsync(delayId);
        }
        else if (!_isApplyingTaskbar)
            _ = ApplyTaskbarModeAsync();
    }

    private async Task RestartTaskbarGuardAsync(int delayId)
    {
        await Task.Delay(Core.Taskbar.TaskbarGuardRecovery.RestartDelayMs);
        if (!_fullHideGuardRecovery.FinishDelay(delayId) || _isExiting || _exitRequested || _sessionEndedHandled
            || !_state.Taskbar.FullHide
            || _taskbarFullHide.NeedsRestore || _taskbarFullHide.IsActive)
        {
            RuntimeDiagnostics.Record("Taskbar.FullHide", "restart cancelled");
            return;
        }

        // If the delay ended in game mode or with no tray, let availability resume hiding.
        _fullHideAvailable = CanRunTaskbarFullHide();
        await ApplyTaskbarModeAsync();
        RuntimeDiagnostics.Record("Taskbar.FullHide", $"restart active={_taskbarFullHide.IsActive}");
    }

    private void OnTaskbarFullHideFailed(string reason, bool retryable, int request,
        TaskbarFullHideFailureKind kind = TaskbarFullHideFailureKind.StateChange)
    {
        _fullHideProblem = reason;
        if (retryable
            && request == _fullHideRequest
            && Core.Taskbar.TaskbarFullHideRules.ShouldRetryStartupFailure(
                ++_fullHideTransientFailures,
                permanentEnvironmentBlock: false,
                isRestoring: _taskbarFullHide.NeedsRestore))
        {
            _settingsWindow?.RefreshTaskbarSettings();
            _ = RetryFullHideStartAsync(request);
            return;
        }
        _fullHideFailure = kind;
        _settingsWindow?.RefreshTaskbarSettings();
        if (!_isApplyingTaskbar && !_taskbarFullHide.NeedsRestore) _ = ApplyTaskbarModeAsync();
    }

    private async Task RetryFullHideStartAsync(int request)
    {
        await Task.Delay(Core.Taskbar.TaskbarFullHideRules.TransientStartupRetryDelayMs);
        _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (request == _fullHideRequest && WantsTaskbarFullHide() && !_isApplyingTaskbar)
            {
                _ = ApplyTaskbarModeAsync();
            }
        });
    }

    private void UpdateTaskbarHelpers(bool suspend = false)
    {
        // Keep desktop-focus recovery active during full-hide so minimizing the last window
        // does not leave passive foreground focus stranded on the hidden taskbar.
        _taskbarMinimizeFocusGuard.SetSuspended(suspend);
        suspend |= _taskbarFullHide.IsActive || _taskbarFullHide.NeedsRestore;
        _cornerReveal.SetMode(suspend ? TaskbarEdgeRevealMode.AnyEdge
            : Core.Taskbar.TaskbarCornerRules.ResolveEdgeRevealMode(RequestedTaskbarMode, _state.Taskbar.EdgeRevealMode));
        TaskbarEdgeGuard.InvalidateNativeTaskbarLayouts();
    }

    private void RetryInitialTaskbarRecovery()
    {
        if (!_interactiveQa && _fullHideRecoveryPending && !_isApplyingTaskbar)
            _ = ApplyTaskbarModeAsync();
    }

    private void DisposeTaskbar()
    {
        RunTeardownStep("WidgetCoordinator.DisposeTaskbar", "DetachCallbacks", () =>
        {
            _topBar.ShellRecovered -= RetryInitialTaskbarRecovery;
            _topBar.AvailabilityChanged -= SyncTaskbarWithTray;
            _dock.Applied -= SyncTaskbarWithDock;
            _dock.ShellRecovered -= RetryInitialTaskbarRecovery;
            _taskbarFullHide.EdgeBlockingChanged -= _cornerReveal.SetFullHideBlocking;
            ShellSurfaceService.PrepareTaskbar = null;
            ShellSurfaceService.PrepareQuickLinkMenu = null;
            ShellSurfaceService.PrepareStartMenu = null;
            ShellSurfaceService.PrepareNativeTrayOverflow = null;
            ShellSurfaceService.PrepareHiddenTaskbarInput = null;
        });
        RunTeardownStep("WidgetCoordinator.DisposeTaskbar", "TaskbarFullHide", _taskbarFullHide.Dispose);
        RunTeardownStep("WidgetCoordinator.DisposeTaskbar", "TaskbarAdapter", _taskbar.Dispose);
    }

    private void OnTaskbarStatusChanged()
    {
        _settingsWindow?.RefreshTaskbarSettings();
        if (!_isApplyingTaskbar && _taskbar.Problem.Length > 0
            && _taskbar.ActiveMode == TaskbarMode.SystemDefault)
        {
            _trayIcon.ShowBalloonTip(
                3500,
                "Windows 任务栏",
                _taskbar.Problem,
                TrayTipKind.Warning);
        }
    }
}
