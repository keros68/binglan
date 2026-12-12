using BingLan.App.Dock;
using BingLan.App.Services;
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
                if (_cleanDesktop.IsActive && _state.CleanDesktopEnabled && _startup.IsEnabled())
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
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "MediaService", _topBarEnvironment.StopMediaService);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "PeripheralBattery", _topBarEnvironment.StopPeripheralBattery);
            RunTeardownStep("WidgetCoordinator.FinalizeSessionEnd", "FocusRuntime", () => StopFocusRuntime(disposing: true));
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
        RunTeardownStep("WidgetCoordinator.Dispose", "SettingsWindow", () =>
        {
            _settingsWindow?.Close();
            _settingsWindow = null;
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "SystemEvents", () =>
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            WindowScreenRecovery.LayoutChanged -= OnDisplayLayoutChanged;
            AccessibilityThemeManager.HighContrastChanged -= OnHighContrastChanged;
            _fullScreenWatcher.Changed -= OnFullScreenWatcherChanged;
        });
        RunTeardownStep("WidgetCoordinator.Dispose", "Peek", _peek.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "FullScreenWatcher", _fullScreenWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopSurfaceWatcher", _desktopSurfaceWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopIconsWatcher", _desktopIconsWatcher.Dispose);
        RunTeardownStep("WidgetCoordinator.Dispose", "DesktopDoubleClick", StopDesktopDoubleClickWatcher);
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
        RunTeardownStep("WidgetCoordinator.Dispose", "MediaService", _topBarEnvironment.StopMediaService);
        RunTeardownStep("WidgetCoordinator.Dispose", "PeripheralBattery", _topBarEnvironment.StopPeripheralBattery);
        RunTeardownStep("WidgetCoordinator.Dispose", "FocusRuntime", () => StopFocusRuntime(disposing: true));
        RunTeardownStep("WidgetCoordinator.Dispose", "TrayOverflow", () => _trayOverflow?.Dispose());
        RunTeardownStep("WidgetCoordinator.Dispose", "PerformanceSampler", _performanceSampler.Dispose);
    }

    /// <summary>A newer start asked this instance to make way; same path as the tray's Exit.</summary>
    internal void RequestExit() => Exit();

    private async void Exit() => await ExitAsync();

    private async Task ExitAsync()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }
        _exitRequested = true;
        _sessionEndingPending = false;
        RunTeardownStep("WidgetCoordinator.ExitAsync", "CancelKeepHiddenForReboot", _cleanDesktop.CancelKeepHiddenForReboot);
        try
        {
            var trayClosed = await CloseTrayOverflowAsync();
            if (trayClosed != "closed")
            {
                StartupLog.Write($"退出时托盘面板状态：{trayClosed}");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.WriteCrash("WidgetCoordinator.ExitAsync.CloseTrayOverflow", exception);
        }
        if (_sessionEndedHandled)
        {
            return;
        }
        _isExiting = true;
        try
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "StopSaveTimer", () =>
            {
                StopOverlapRefreshTimer();
                _saveTimer.Stop();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "LegacyRootNotice", CloseLegacyRootNoticeWindow);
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
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Save", SaveNow);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Launcher", () =>
            {
                if (_launcherPanel is { IsClosingOrClosed: false } panel) panel.Close();
            });
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Peek", _peek.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopIconsWatcher", _desktopIconsWatcher.Dispose);
            RunTeardownStep("WidgetCoordinator.ExitAsync", "DesktopDoubleClick", StopDesktopDoubleClickWatcher);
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
        }
        finally
        {
            RunTeardownStep("WidgetCoordinator.ExitAsync", "Shutdown", () => System.Windows.Application.Current?.Shutdown());
        }
    }
}
