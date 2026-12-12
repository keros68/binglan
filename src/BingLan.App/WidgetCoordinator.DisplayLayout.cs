using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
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
        OnDisplayLayoutChanged();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (_isExiting)
        {
            return;
        }
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))
        {
            return;
        }

        var locked = e.Reason == SessionSwitchReason.SessionLock;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.BeginInvoke(() => ApplySessionLockState(locked));
            return;
        }
        ApplySessionLockState(locked);
    }

    private void ApplySessionLockState(bool locked)
    {
        if (_isExiting || _sessionLocked == locked)
        {
            return;
        }
        _sessionLocked = locked;
        if (!locked)
        {
            _desktopIconsWatcher.Rebind();
        }
        _fullScreenWatcher.SetPaused(locked);
        _dock.SetSessionLocked(locked);
        _topBar.SetSessionLocked(locked);
        UpdateSamplingMode();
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
        _displayLayoutCandidate = WindowScreenRecovery.CurrentLayout();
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

                var layout = WindowScreenRecovery.CurrentLayout();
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
                UpdateLegacyRootNotice(allowAutoShow: true);
                _topBar.Apply();
                _dock.Apply();
                RefreshInformationCardVisibility();
                UpdateSamplingMode();
                NotifyMultiScreenUiChanged();
                if (!ScreenProfileAccessor.IsMultiScreenEnabled(_state))
                {
                    ApplyDisplayRecovery();
                }
                // A restored spot can sit under the taskbar or dock of this arrangement.
                foreach (var window in _windows)
                {
                    window.ApplyReservedEdges(WindowScreenRecovery.ReservedEdgeTarget);
                }
                // Saving captures the cards again, now remembered for this arrangement.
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
                ScheduleSave();
            });
    }

    // Cards meet the arrangement of monitors now in use: ones that sat on it before go
    // back to their remembered spot, first-time arrivals are gathered into view clear
    // of the cards that already settled.
    private void ApplyDisplayRecovery()
    {
        if (ScreenProfileAccessor.IsMultiScreenEnabled(_state))
        {
            foreach (var window in _windows.Where(window => !IsSecondaryWindow(window) && window.IsVisible))
            {
                PlaceRootWindow(window);
            }
            return;
        }

        var arrivals = new List<(Window Window, WindowPlacement? Placement)>();
        var settled = new List<WidgetWindowBase>();
        bool TakesPart(WidgetWindowBase window) => window.IsVisible || _windowsHiddenFromTray.Contains(window);
        foreach (var window in _windows)
        {
            if (IsSecondaryWindow(window))
            {
                continue;
            }

            if (window.HasDisplayLayoutMemory())
            {
                window.RestoreDisplayLayout();
                WindowScreenRecovery.EnsureOnScreen(window);
                if (TakesPart(window))
                {
                    settled.Add(window);
                }
            }
            else if (TakesPart(window))
            {
                arrivals.Add((window, GetWindowPlacement(window)));
            }
            else
            {
                WindowScreenRecovery.EnsureOnScreen(window);
            }
        }
        WindowScreenRecovery.GatherOnArrival(arrivals, settled);
    }
}
