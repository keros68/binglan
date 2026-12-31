using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using Microsoft.Win32;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void OnFullScreenWatcherChanged()
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        SyncGameMode();
        UpdateSamplingMode();
        if (_fullScreenWatcher.IsFullScreenInFront || _fullScreenWatcher.IsTrueFullScreenInFront)
        {
            ReleaseActiveFocusAlertLifts();
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
        }
        else
        {
            ReleaseSuppressedTodoReminders();
        }
        _cornerReveal.SetFullScreenState(
            _fullScreenWatcher.IsGameLikeFullScreenInFront,
            _fullScreenWatcher.VisibleFullScreenMonitors);
        SyncGlobalHotkeys();
        _ = SyncDesktopDoubleClickWatcher();

        if (_deferredGameModeTaskbarRestore
            && IsManualGameMode
            && !HasVisibleFullScreen)
        {
            _deferredGameModeTaskbarRestore = false;
            _ = CompleteGameModeTaskbarAndTopBarSuppressionAsync(_gameModeTransitionGeneration);
        }

        ResumeDeferredDisplayLayoutChange();
    }

    private bool HasVisibleFullScreen => _fullScreenWatcher.IsGameLikeFullScreenInFront
        || _fullScreenWatcher.VisibleFullScreenMonitors.Count > 0;

    private string ReadDisplayTopologyKey()
    {
        var liveMonitors = MonitorCatalog.GetAll();
        if (liveMonitors.Count > 1)
        {
            var resolved = MonitorIdentityResolver.ResolveConnected();
            if (resolved.Count > 0)
            {
                return FullScreenAvoidanceRules.BuildDisplayTopologyKey(
                    resolved.Select(monitor => monitor.MonitorKey));
            }
        }
        return FullScreenAvoidanceRules.BuildDisplayTopologyKey(
            liveMonitors.Select(monitor => monitor.DeviceName));
    }

    // Runs after monitors are added, removed or rearranged, or scaling changes.
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        RuntimeDiagnostics.RecordDetail("Display", $"DisplaySettingsChanged monitors={MonitorCatalog.GetAll().Count}");
        _desktopIconsWatcher.Rebind();
        Services.WallpaperFrostService.OnDisplayChanged();
        OnDisplayLayoutChanged();
    }

    private bool _displayDisconnected;
    private bool _checkingDisplayIdentity;

    // Two different monitors can expose identical geometry without a mode change.
    // Coalesce device broadcasts and leave unrelated USB changes alone.
    private void CheckDisplayIdentity()
    {
        if (_checkingDisplayIdentity || _isExiting || _displayDisconnected
            || Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher) return;
        _checkingDisplayIdentity = true;
        dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            _checkingDisplayIdentity = false;
            if (!_isExiting && !_displayDisconnected && _displayLayoutDebounceTimer?.IsEnabled != true
                && WindowScreenRecovery.HasProfileChanged(ScreenProfileAccessor.IsMultiScreenEnabled(_state)))
                OnDisplayLayoutChanged();
        });
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }
        var reason = e.Reason;
        if (reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            && !DisplaySession.IsConnecting(reason) && !DisplaySession.IsDisconnecting(reason))
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }
        if (reason != SessionSwitchReason.SessionLock)
            WindowScreenRecovery.BeginLayoutChange();
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() => ApplyDisplaySession(reason));
            return;
        }
        ApplyDisplaySession(reason);
    }

    private void ApplyDisplaySession(SessionSwitchReason reason)
    {
        if (_isExiting) return;
        if (reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            ApplySessionLockState(reason == SessionSwitchReason.SessionLock);
        if (reason == SessionSwitchReason.SessionLock) return;
        _displayDisconnected = DisplaySession.IsDisconnecting(reason);
        if (_displayDisconnected)
        {
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
            _displayLayoutGeneration++;
            _displayLayoutDebounceTimer?.Stop();
            return;
        }
        ReleaseSuppressedTodoReminders();
        OnDisplayLayoutChanged();
    }

    private void ApplySessionLockState(bool locked)
    {
        if (_isExiting || _sessionLocked == locked)
        {
            return;
        }
        _sessionLocked = locked;
        if (locked)
        {
            DismissTodoReminderToast(acknowledge: false, requeueAsSuppressed: true);
        }
        else
        {
            _desktopIconsWatcher.Rebind();
            ReleaseSuppressedTodoReminders();
        }
        ApplyDisplayDemand();
    }

    // Cards go back to where they last sat on the arrangement now in use; an arrangement
    // seen for the first time gathers its cards fully into view.
    private void OnDisplayLayoutChanged()
    {
        if (_isExiting)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        WindowScreenRecovery.BeginLayoutChange();
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(OnDisplayLayoutChanged);
            return;
        }

        _displayLayoutGeneration++;
        if (_displayDisconnected) return;
        _displayLayoutCandidate = WindowScreenRecovery.RefreshProfile(
            ScreenProfileAccessor.IsMultiScreenEnabled(_state)).LayoutKey;
        _emptyLayoutRetries = 0;
        if (_displayLayoutDebounceTimer is null)
        {
            _displayLayoutDebounceTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(250),
                DispatcherPriority.Background,
                (_, _) => ExecuteDisplayLayoutChanged(),
                dispatcher);
        }

        _displayLayoutDebounceTimer.Stop();
        _displayLayoutDebounceTimer.Start();
    }

    // While a game or a full-screen app is in front, the new arrangement waits for
    // ResumeDeferredDisplayLayoutChange instead of moving windows under it.
    private bool TryDeferDisplayLayoutChange(out string topology)
    {
        _fullScreenWatcher.RefreshNow();
        topology = ReadDisplayTopologyKey();
        var topologyChanged = !string.IsNullOrEmpty(_lastDisplayTopologyKey)
            && !string.Equals(topology, _lastDisplayTopologyKey, StringComparison.Ordinal);
        if (!FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(
                IsManualGameMode,
                HasVisibleFullScreen,
                topologyChanged))
        {
            return false;
        }
        _pendingDisplayLayoutSync = true;
        return true;
    }

    private void ResumeDeferredDisplayLayoutChange()
    {
        if (_pendingDisplayLayoutSync && !IsManualGameMode && !HasVisibleFullScreen)
        {
            _pendingDisplayLayoutSync = false;
            OnDisplayLayoutChanged();
        }
    }

    private void ExecuteDisplayLayoutChanged()
    {
        _displayLayoutDebounceTimer?.Stop();
        if (_isExiting)
        {
            return;
        }

        if (TryDeferDisplayLayoutChange(out _))
        {
            return;
        }

        var generation = _displayLayoutGeneration;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            () =>
            {
                if (_isExiting || generation != _displayLayoutGeneration)
                {
                    return;
                }

                if (TryDeferDisplayLayoutChange(out var liveTopology))
                {
                    return;
                }

                var layout = WindowScreenRecovery.RefreshProfile(
                    ScreenProfileAccessor.IsMultiScreenEnabled(_state)).LayoutKey;
                if (layout != _displayLayoutCandidate)
                {
                    // DPI and resolution can arrive in separate updates.
                    OnDisplayLayoutChanged();
                    return;
                }
                if (string.IsNullOrEmpty(layout))
                {
                    // Display drivers can report no screens during a mode switch. Bound the
                    // retries, then resume on the next display notification or position save.
                    if (++_emptyLayoutRetries <= 4)
                        _displayLayoutDebounceTimer?.Start();
                    else
                        WindowScreenRecovery.WaitForMonitors();
                    return;
                }
                _pendingDisplayLayoutSync = false;

                HandleMultiScreenDisplayLayoutChanged();
                ApplyCardReservedEdges(layout);
                if (generation != _displayLayoutGeneration || !WindowScreenRecovery.SettleLayout(layout))
                {
                    OnDisplayLayoutChanged();
                    return;
                }
                _lastDisplayTopologyKey = liveTopology;
                if (_state.Taskbar.EdgeRevealMode != TaskbarEdgeRevealMode.AnyEdge)
                {
                    _cornerReveal.Update();
                }
                _edgeDock.InvalidateMonitors();
                _edgeDock.ApplyAll();
                _settingsWindow?.RefreshTaskbarSettings();
                // A second hot-plug can arrive before the deferred save. Keep the
                // source for the next projection in memory as soon as this one settles.
                CaptureAll();
                ScheduleSave();
            });
    }

    private void ApplyCardReservedEdges(string layout)
    {
        foreach (var window in _windows)
        {
            window.ApplyReservedEdges(WindowScreenRecovery.ReservedEdgeTarget, layout);
        }
    }

    // Cards meet the arrangement of monitors now in use: ones that sat on it before go
    // back to their remembered spot, first-time arrivals are gathered into view clear
    // of the cards that already settled.
    private void ApplyDisplayRecovery()
    {
        if (UsesPhysicalDesktops)
        {
            foreach (var window in _windows.Where(window => !IsSecondaryWindow(window) && window.IsVisible))
            {
                PlaceRootWindow(window);
            }
            GatherIndependentCards();
            return;
        }

        var arrivals = new List<(Window Window, WindowPlacement? Placement)>();
        var settled = new List<WidgetWindowBase>();
        foreach (var window in _windows)
        {
            if (!window.IsVisible || IsSecondaryWindow(window))
            {
                continue;
            }

            if (window.HasDisplayLayoutMemory())
            {
                window.RestoreDisplayLayout();
                WindowScreenRecovery.EnsureOnScreen(window);
                settled.Add(window);
            }
            else
            {
                arrivals.Add((window, GetWindowPlacement(window)));
            }
        }
        WindowScreenRecovery.GatherOnArrival(arrivals, settled);
    }
}
