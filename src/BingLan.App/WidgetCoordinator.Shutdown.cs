using System.IO;
using System.Windows;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using Microsoft.Win32;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    internal void OnQueryEndSession()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        // WM_QUERYENDSESSION can still be cancelled by another application; save now without
        // disposing Shell adapters or locking in reboot behaviour until WM_ENDSESSION confirms.
        _sessionEndingPending = true;
        _saveTimer.Stop();
        SaveNow();
    }

    private void OnSessionEndingResolved(bool ending)
    {
        if (!ending)
        {
            _sessionEndingPending = false;
            _cleanDesktop.CancelKeepHiddenForReboot();
            return;
        }

        FinalizeSessionEnd();
    }

    private void FinalizeSessionEnd()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }

        _isExiting = true;
        _sessionEndedHandled = true;
        _sessionEndingPending = false;
        // Each step is isolated so a failure never skips the taskbar restore below.
        try
        {
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "MarkSessionEnding", Dock.DockCompositionBackdrop.MarkSessionEnding);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "StopTimers", () =>
            {
                _saveTimer.Stop();
                StopIdleMemoryTrimTimer();
            });
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "Save", SaveNow);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "CleanDesktop", () =>
            {
                if (_cleanDesktop.IsActive && _state.CleanDesktopEnabled && _startup.IsEnabled() == true)
                {
                    _cleanDesktop.KeepHiddenForReboot();
                }
                else
                {
                    _cleanDesktop.Dispose();
                }
            });
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "Launcher", () =>
            {
                if (_launcherPanel is { IsClosingOrClosed: false } panel) panel.Close();
            });
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "Dock", _dock.Dispose);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "TopBar", _topBar.Dispose);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "PeripheralBattery", _topBarEnvironment.StopPeripheralBattery);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "FocusRuntime", () => StopFocusRuntime(disposing: true));
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "TodoReminderRuntime", () => StopTodoReminderRuntime(disposing: true));
        }
        finally
        {
            DisposeTaskbar();
        }
    }

    private static void RunTeardownStep(string scope, string step, Action action) =>
        TeardownIsolation.RunStep(step, action, (name, exception) => StartupLog.WriteCrash($"{scope}.{name}", exception));

    public void Dispose()
    {
        if (_sessionEndingPending && !_sessionEndedHandled)
        {
            FinalizeSessionEnd();
        }
        var shouldSaveBeforeExit = !_isExiting;
        _isExiting = true;
        RunTeardownStep("WidgetCoordinator.Dispose", "MultiScreenHost", () =>
        {
            var canCaptureSecondaryPlacement = !WindowScreenRecovery.IsLayoutTransitioning()
                && MonitorIdentityResolver.HasMultipleMonitors();
            DisposeMultiScreenHost(capturePlacement: canCaptureSecondaryPlacement);
        });
        if (shouldSaveBeforeExit)
        {
            RunTeardownStep("WidgetCoordinator.Dispose", "Save", SaveNow);
        }
        RunTeardownStep("WidgetCoordinator.Dispose", "Timers", () =>
        {
            StopIdleMemoryTrimTimer();
            StopOverlapRefreshTimer();
            _saveTimer.Stop();
            _displayLayoutDebounceTimer?.Stop();
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "TrayIcon", () =>
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "Launcher", () =>
        {
            if (_launcherPanel is { IsClosingOrClosed: false } panel) panel.Close();
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "LegacyRootNotice", CloseLegacyRootNoticeWindow);
        RunTeardownStep("WidgetCoordinator.Dispose", "Windows10Notice", CloseWindows10NoticeWindow);
        RunTeardownStep("WidgetCoordinator.Dispose", "SettingsWindow", () =>
        {
            _settingsWindow?.Close();
            _settingsWindow = null;
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "SystemEvents", () =>
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _trayIcon.DeviceNodesChanged -= CheckDisplayIdentity;
            _trayIcon.EnvironmentSettingsChanged -= OnEnvironmentSettingsChanged;
            _trayIcon.ShellSettingsOrDisplayChanged -= OnShellSettingsOrDisplayChanged;
            EnvironmentSyncService.Stop();
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            WindowScreenRecovery.LayoutChanged -= OnDisplayLayoutChanged;
            AccessibilityThemeManager.HighContrastChanged -= OnHighContrastChanged;
            _fullScreenWatcher.Changed -= OnFullScreenWatcherChanged;
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "WallpaperFrost", () => Services.WallpaperFrostService.SetEnabled(false));
        RunTeardownStep("WidgetCoordinator.Dispose", "Peek", _peek.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "FullScreenWatcher", _fullScreenWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopSurfaceWatcher", _desktopSurfaceWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopIconsWatcher", _desktopIconsWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopDoubleClick", StopDesktopDoubleClickWatcher);
        RunTeardownStep("WidgetCoordinator.Dispose", "PowerMonitor", () => _powerMonitor?.Dispose());
        RunTeardownStep("WidgetCoordinator.Dispose", "Hotkeys", _hotkeys.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "MappingWatcher", _mappingWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "FolderViewWatcher", _folderViewWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "EdgeDock", _edgeDock.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "Dock", _dock.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "TaskbarMinimizeFocusGuard", _taskbarMinimizeFocusGuard.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "CornerReveal", _cornerReveal.Dispose);
        DisposeTaskbar();
        RunTeardownStep("WidgetCoordinator.Dispose", "CleanDesktop", _cleanDesktop.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "Updater", _updater.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "TopBar", _topBar.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "PeripheralBattery", _topBarEnvironment.StopPeripheralBattery);
        RunTeardownStep("WidgetCoordinator.Dispose", "FocusRuntime", () => StopFocusRuntime(disposing: true));
        RunTeardownStep("WidgetCoordinator.Dispose", "TodoReminderRuntime", () => StopTodoReminderRuntime(disposing: true));
        RunTeardownStep("WidgetCoordinator.Dispose", "TrayOverflow", () => _trayOverflow?.Dispose());
        RunTeardownStep("WidgetCoordinator.Dispose", "PerformanceSampler", _performanceSampler.Dispose);
    }

    private bool _checkingExitSave;
    private bool _exitWithoutSaving;

    internal async void RequestExit()
    {
        if (TryPrepareExit(interactive: false)) await ExitAfterSaveAsync();
    }

    private async void Exit()
    {
        if (TryPrepareExit(interactive: true))
        {
            await ExitAfterSaveAsync();
        }
        else if (!_checkingExitSave && !_isExiting && !_exitRequested && !_sessionEndingPending
            && OnboardingFlowRules.ShouldBlockInitialDesktopSurfaces(_showOnboarding, _state.OnboardingCompleted))
        {
            ShowOnboarding(isMandatory: true);
        }
    }

    private bool TrySaveAndLaunch(Action launch) => TryLaunchBeforeExit(launch, restoring: false);

    private bool TryLaunchBeforeExit(Action launch, bool restoring)
    {
        if (!TryPrepareExit(interactive: false, restoring: restoring)) return false;
        _exitRequested = true;
        try
        {
            launch();
            return true;
        }
        catch
        {
            _exitRequested = false;
            ScheduleSave();
            throw;
        }
    }

    private bool TryPrepareExit(bool interactive, bool restoring = false)
    {
        if (_checkingExitSave || _isExiting || _exitRequested || _sessionEndingPending || _sessionEndedHandled)
        {
            return false;
        }

        _checkingExitSave = true;
        try
        {
            while (!_isExiting && !_sessionEndingPending)
            {
                // Only an explicitly confirmed restore can use the verified session backup
                // written by ScheduleRestore instead of overwriting a fallback-loaded state.
                if (restoring && _store.RequiresReloadBeforeSaving)
                {
                    CaptureAll();
                    return true;
                }
                // TrySaveNow captures both primary and secondary windows before any are closed.
                if (TrySaveNow()) return true;
                if (!interactive) break;
                var dialog = new ExitSaveDialog(_store.RequiresReloadBeforeSaving);
                dialog.ShowDialog();
                if (_isExiting || _sessionEndingPending) return false;
                if (dialog.Choice == ExitSaveChoice.Retry) continue;
                if (dialog.Choice == ExitSaveChoice.Cancel) break;
                if (dialog.Choice == ExitSaveChoice.Backup)
                {
                    var folder = new OpenFolderDialog { Title = "选择备份文件夹" };
                    if (folder.ShowDialog() != true) break;
                    try
                    {
                        CaptureAll();
                        var path = _store.SaveBackupCopy(_state, folder.FolderName);
                        if (MessageBox.Show($"已另存到 {path}。下次启动仍会读取原设置。\n如需恢复，请把此文件复制到数据目录的 Backups 文件夹，在「备份与诊断」中选择它。\n\n要现在退出吗？",
                            "已保存独立备份", MessageBoxButton.YesNo, MessageBoxImage.Information,
                            MessageBoxResult.No) != MessageBoxResult.Yes) break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        MessageBox.Show($"另存未完成，冰蓝将继续运行。\n{ex.Message}", "备份失败",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                        break;
                    }
                }
                else if (MessageBox.Show("未保存的修改会丢失。仍要放弃修改并退出吗？", "放弃修改",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) break;
                if (_isExiting || _sessionEndingPending) return false;
                _exitWithoutSaving = true;
                return true;
            }
            if (!_isExiting && !_sessionEndingPending) ScheduleSave();
            return false;
        }
        finally
        {
            _checkingExitSave = false;
        }
    }

    private async void ExitInitialTrial()
    {
        if (_desktopRuntimeStarted || _state.OnboardingCompleted)
        {
            Exit();
            return;
        }
        if (_isExiting || _exitRequested || _sessionEndingPending || _sessionEndedHandled) return;
        await ExitAfterSaveAsync(skipFinalSave: true);
    }

    private Task ExitAfterSaveAsync() => ExitAfterSaveAsync(skipFinalSave: false);

    private async Task ExitAfterSaveAsync(bool skipFinalSave)
    {
        _exitRequested = true;
        _sessionEndingPending = false;
        RunTeardownStep("WidgetCoordinator.ExitAsync", "CancelKeepHiddenForReboot", _cleanDesktop.CancelKeepHiddenForReboot);
        // Close editing surfaces on this dispatcher turn, before yielding to tray cleanup.
        _isExiting = true;
        try
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "StopSaveTimer", () =>
            {
                StopOverlapRefreshTimer();
                _saveTimer.Stop();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "LegacyRootNotice", CloseLegacyRootNoticeWindow);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Windows10Notice", CloseWindows10NoticeWindow);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "SettingsWindow", () =>
            {
                _settingsWindow?.Close();
                _settingsWindow = null;
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "MultiScreenHost", () =>
            {
                var canCaptureSecondaryPlacement = !WindowScreenRecovery.IsLayoutTransitioning()
                    && MonitorIdentityResolver.HasMultipleMonitors();
                DisposeMultiScreenHost(capturePlacement: canCaptureSecondaryPlacement);
            });
            if (!_exitWithoutSaving && !skipFinalSave)
            {
                RunTeardownStep("WidgetCoordinator.ExitAsync", "Save", () =>
                {
                    if (!TrySaveNow()) StartupLog.Write("退出收尾保存失败，保留退出前已保存的版本");
                });
            }
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Launcher", () =>
            {
                if (_launcherPanel is { IsClosingOrClosed: false } panel) panel.Close();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Peek", _peek.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopIconsWatcher", _desktopIconsWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopDoubleClick", StopDesktopDoubleClickWatcher);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "PowerMonitor", () => _powerMonitor?.Dispose());
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Hotkeys", _hotkeys.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "MappingWatcher", _mappingWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "FolderViewWatcher", _folderViewWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Dock", _dock.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TaskbarMinimizeFocusGuard", _taskbarMinimizeFocusGuard.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "CornerReveal", _cornerReveal.Dispose);
            DisposeTaskbar();
            RunTeardownStep("WidgetCoordinator.ExitAsync", "CleanDesktop", _cleanDesktop.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Updater", _updater.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TopBar", _topBar.Dispose);
            foreach (var window in _windows.ToList())
            {
                RunTeardownStep("WidgetCoordinator.ExitAsync", "WidgetWindow", () =>
                {
                    window.CanClose = true;
                    window.Close();
                });
            }
            _windows.Clear();
            RunTeardownStep("WidgetCoordinator.ExitAsync", "TrayIcon", () => _trayIcon.Visible = false);
            try
            {
                var trayClosed = await CloseTrayOverflowAsync();
                if (trayClosed != "closed") StartupLog.Write($"退出时托盘面板状态：{trayClosed}");
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                StartupLog.WriteCrash("WidgetCoordinator.ExitAsync.CloseTrayOverflow", exception);
            }
        }
        finally
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Shutdown", () => System.Windows.Application.Current?.Shutdown());
        }
    }
}
