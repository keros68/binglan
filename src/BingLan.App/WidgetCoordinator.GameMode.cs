using BingLan.App.Services;
using BingLan.Core.TopBar;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    internal void ToggleGameMode()
    {
        _fullScreenWatcher.RefreshNow();
        SyncGameMode(!IsGameModeActive);
    }

    internal void SetGameMode(bool active)
    {
        _fullScreenWatcher.RefreshNow();
        SyncGameMode(active);
    }

    private void SelectGameModeFromTray(GameModeStatus displayed)
    {
        _fullScreenWatcher.RefreshNow();
        if (GameMode == displayed)
        {
            RunWhenDesktopReady(() => SyncGameMode(!IsGameModeActive));
        }
    }

    internal void SetAutomaticGameMode(bool enabled)
    {
        if (_isExiting || _exitRequested || enabled == _state.AutomaticGameModeEnabled)
        {
            return;
        }
        _state.AutomaticGameModeEnabled = enabled;
        _fullScreenWatcher.RefreshNow();
        SyncGameMode();
        ScheduleSave();
    }

    private void SyncGameMode(bool? userRequest = null)
    {
        var next = FullScreenAvoidanceRules.ResolveGameMode(
            GameMode, _state.AutomaticGameModeEnabled, HasVisibleFullScreen, userRequest);
        if (_isExiting || _exitRequested || _sessionEndedHandled || next == GameMode)
        {
            return;
        }

        var wasManual = IsManualGameMode;
        GameMode = next;
        RuntimeDiagnostics.Record("GameMode", next.ToString());
        if (IsGameModeActive)
        {
            ReleaseActiveFocusAlertLifts();
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
            _launcherPanel?.Dismiss(restoreForeground: false);
            if (_peek.IsActive)
            {
                _peek.End(restoreForeground: false);
            }
        }
        else
        {
            ReleaseSuppressedTodoReminders();
        }

        // Full-screen surfaces already yield on their own monitors. Releasing AppBars
        // here would change the game's work area and hide controls on other screens.
        if (wasManual != IsManualGameMode)
        {
            ApplyManualGameMode(IsManualGameMode);
        }
        if (_gameModeMenuItem is not null)
        {
            _gameModeMenuItem.Click = () => SelectGameModeFromTray(next);
            _gameModeMenuItem.Text = next switch
            {
                GameModeStatus.Automatic => "本次全屏退出免打扰",
                GameModeStatus.Manual => "退出免打扰（游戏模式）",
                GameModeStatus.PausedForFullScreen => "恢复本次全屏免打扰",
                _ => "免打扰（游戏模式）"
            };
        }
        _trayIcon.SetText(next switch
        {
            GameModeStatus.Automatic => $"{_trayBaseText}（全屏自动免打扰）",
            GameModeStatus.Manual => $"{_trayBaseText}（免打扰模式）",
            _ => _trayBaseText
        });
        UpdateSamplingMode();
        _settingsWindow?.RefreshGameMode();
    }

    private void ApplyManualGameMode(bool active)
    {
        var generation = ++_gameModeTransitionGeneration;
        _deferredGameModeTaskbarRestore = false;
        SyncUnclaimedDesktopWindow();
        _topBarEnvironment.UpdatePeripheralBatterySource();
        if (!active)
        {
            _topBarEnvironment.RefreshPeripheralBatteryIfDue();
        }
        _ = SyncDesktopDoubleClickWatcher();
        _edgeDock.SetSuspended(active);
        _cornerReveal.SetManualSuspended(active);
        if (active)
        {
            _dock.SetSuppressed(true);
            _fullScreenWatcher.RefreshNow();
            if (FullScreenAvoidanceRules.ShouldDeferTaskbarRestoreOnGameMode(
                    gameModeActive: true,
                    taskbarFullHideActive: _taskbarFullHide.IsActive,
                    HasVisibleFullScreen))
            {
                // Keep TopBar (already yielded beneath the full-screen game) and the currently active
                // full-hide taskbar untouched until no visible full-screen surface remains.
                _deferredGameModeTaskbarRestore = true;
            }
            else if (HasPendingTaskbarFullHideRestore())
            {
                // Restore native taskbar first so there is never a gap with both TopBar and taskbar missing.
                _ = CompleteGameModeTaskbarAndTopBarSuppressionAsync(generation);
            }
            else
            {
                _topBar.SetSuppressed(TopBarSuppressionReason.GameMode, true);
            }
        }
        else
        {
            _topBar.SetSuppressed(TopBarSuppressionReason.GameMode, false);
            _dock.SetSuppressed(false);
            SyncTaskbarWithTray();
            ResumeDeferredDisplayLayoutChange();
        }

        RefreshInformationCardVisibility();
        SyncGlobalHotkeys();
        if (_launcherMenuItem is not null)
        {
            _launcherMenuItem.Visible = !active && _state.LauncherEnabled;
        }
        if (_peekMenuItem is not null)
        {
            _peekMenuItem.Visible = !active;
        }
        _settingsWindow?.RefreshTaskbarSettings();
    }

    private bool HasPendingTaskbarFullHideRestore() =>
        _taskbarFullHide.IsActive
        || _taskbarFullHide.NeedsRestore
        || (!_interactiveQa && _fullHideRecoveryPending);

    private void ReconcileGameModeTopBarSuppression()
    {
        if (_isExiting
            || _exitRequested
            || _sessionEndedHandled
            || !IsManualGameMode
            || _deferredGameModeTaskbarRestore)
        {
            return;
        }

        if (!HasPendingTaskbarFullHideRestore() && !_topBar.IsSuppressedBy(TopBarSuppressionReason.GameMode))
        {
            _topBar.SetSuppressed(TopBarSuppressionReason.GameMode, true);
            RefreshInformationCardVisibility();
            UpdateSamplingMode();
        }
        _settingsWindow?.RefreshTaskbarSettings();
    }

    private async Task CompleteGameModeTaskbarAndTopBarSuppressionAsync(int generation)
    {
        if (!_taskbarSettingsReady || _isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        _fullHideAvailable = CanRunTaskbarFullHide();
        _fullHideRequest++;
        await ApplyTaskbarModeAsync();

        if (generation == _gameModeTransitionGeneration)
        {
            ReconcileGameModeTopBarSuppression();
        }
    }
}
