using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Dock;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private MultiScreenHost? _multiScreen;
    private ResolvedMonitor? _rootMonitor;
    private bool _cardRuntimeStarted;
    private bool _rootWindowsRestored;

    // The remote desktop presents the root cards without rebinding any physical owner.
    private bool UsesPhysicalDesktops =>
        ScreenProfileAccessor.IsMultiScreenEnabled(_state) && !WindowScreenRecovery.IsRemote;

    private bool CanPresentRootWidgets => !UsesPhysicalDesktops || _rootMonitor is not null;

    internal bool HasActiveMultiScreenHost => _multiScreen is not null;

    internal int SecondaryWindowCount => _multiScreen?.SecondaryWindowCount ?? 0;

    internal MultiScreenHost? ActiveMultiScreenHost => _multiScreen;

    internal IReadOnlyList<WidgetWindowBase> GetWindowsForScreen(string? screenKey)
    {
        var normalized = MultiScreenRules.NormalizeScreenKey(screenKey);
        if (normalized is null)
        {
            return _windows.Where(window => !IsSecondaryWindow(window)).ToList();
        }

        return _multiScreen?.GetWindowsForSecondaryScreen(normalized) ?? [];
    }

    partial void NotifyMultiScreenUiChanged(bool refreshComponentList = false);

    private bool IsSecondaryWindow(WidgetWindowBase window) =>
        _multiScreen?.IsSecondaryWindow(window) == true;

    private DesktopExperienceState GetExperienceForWindow(WidgetWindowBase window) =>
        _multiScreen?.TryGetExperienceForWindow(window) ?? _state.DesktopExperience;

    private void SyncMultiScreenRuntime()
    {
        if (_isExiting)
        {
            return;
        }

        if (UsesPhysicalDesktops)
        {
            var monitors = MonitorIdentityResolver.ResolveConnected();
            var rootKey = _state.MultiScreen?.RootMonitorKey;
            _rootMonitor = monitors.FirstOrDefault(m => m.IsPersistentIdentity
                && string.Equals(m.MonitorKey, rootKey, StringComparison.Ordinal));
            _multiScreen ??= CreateMultiScreenHost();
            _multiScreen.SyncConnectedScreens(monitors);
        }
        else
        {
            _rootMonitor = null;
            DisposeMultiScreenHost(capturePlacement: !WindowScreenRecovery.IsLayoutTransitioning());
        }

        if (_cardRuntimeStarted)
        {
            SyncRootWindowLifecycle();
        }
    }

    private void SyncRootWindowLifecycle()
    {
        if (!CanPresentRootWidgets)
        {
            _rootWindowsRestored = false;
            SyncUnclaimedDesktopWindow();
            foreach (var window in _windows.Where(window => !IsSecondaryWindow(window)).ToList())
            {
                Capture(window);
                _windows.Remove(window);
                _windowsHiddenFromTray.Remove(window);
                if (!window.IsClosingOrClosed)
                {
                    window.CanClose = true;
                    using (window.SuppressPlacementCapture())
                    {
                        window.Close();
                    }
                }
            }
        }
        else if (!_rootWindowsRestored)
        {
            _rootWindowsRestored = true;
            RestoreRootWindows();
        }
    }

    private void ShowRootWindow(WidgetWindowBase window, bool autoPlace = true)
    {
        if (!CanPresentRootWidgets)
        {
            return;
        }

        if (_desktopHidden)
        {
            if (!_windowsHiddenFromTray.Contains(window))
            {
                _windowsHiddenFromTray.Add(window);
            }
            return;
        }

        if (_rootMonitor is null)
        {
            var firstShow = autoPlace && window.WindowHandle == 0 && !WindowScreenRecovery.IsShowRecoveryDeferred
                && !WindowScreenRecovery.IsLayoutTransitioning() && !window.HasDisplayLayoutMemory();
            window.Show();
            if (firstShow)
            {
                WindowScreenRecovery.GatherOnArrival([(window, null)],
                    _windows.Where(other => other != window && other.IsVisible));
            }
            return;
        }

        var wasApplying = _isApplyingDesktopExperience;
        _isApplyingDesktopExperience = true;
        try
        {
            using (WindowScreenRecovery.DeferShowRecovery())
            using (window.SuppressPlacementCapture())
            {
                window.Show();
                PlaceRootWindow(window);
            }
        }
        finally
        {
            _isApplyingDesktopExperience = wasApplying;
        }
    }

    private void PlaceRootWindow(WidgetWindowBase window)
    {
        if (_rootMonitor is not { } monitor || _multiScreen is not { } host
            || GetWindowPlacement(window) is not { } placement)
        {
            return;
        }

        var layoutKey = MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors);
        var bounds = MultiScreenHost.ResolveTargetPixelBounds(placement, monitor, layoutKey);
        using (window.SuppressPlacementCapture())
        {
            MultiScreenHost.ApplyPhysicalBounds(window, bounds, monitor.Dpi);
        }
        if (placement.MonitorLocal is null && window.WindowHandle != 0
            && window.CanCapturePlacement && !WindowScreenRecovery.IsLayoutTransitioning())
        {
            WindowScreenRecovery.CaptureLayout(placement, layoutKey, bounds);
            ScreenProfileAccessor.RecordMonitorLocalPlacement(placement, bounds, monitor.WorkingArea, monitor.Dpi);
        }
    }

    private void GatherIndependentCards()
    {
        if (_multiScreen is not { } host) return;
        var layout = MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors);
        foreach (var monitor in host.ConnectedMonitors.Where(m => m.IsPersistentIdentity))
        {
            var windows = new List<WidgetWindowBase>();
            var cards = new List<(WindowPlacement Placement, PixelRect Bounds)>();
            foreach (var window in GetWindowsForScreen(host.GetScreenKeyForMonitor(monitor)))
            {
                if (!window.IsVisible || window is FileBoxWindow { IsEdgeDocked: true }
                    || GetWindowPlacement(window) is not { } placement
                    || MultiScreenHost.TryReadWindowPixelBounds(window) is not { HasArea: true } bounds)
                    continue;
                windows.Add(window);
                cards.Add((placement, bounds));
            }
            var targets = DisplayLayoutRules.GatherOnMonitor(cards, layout, monitor.WorkingArea);
            for (var i = 0; i < windows.Count; i++)
            {
                if (targets[i] == cards[i].Bounds) continue;
                using (windows[i].SuppressPlacementCapture())
                {
                    MultiScreenHost.ApplyPhysicalBounds(windows[i], targets[i], monitor.Dpi);
                }
            }
        }
    }

    private void CaptureRootLocalPosition(WidgetWindowBase window)
    {
        if (_rootMonitor is not { } monitor || _multiScreen is not { } host
            || !window.CanCapturePlacement || window is FileBoxWindow { IsEdgeDocked: true }
            || GetWindowPlacement(window) is not { } placement
            || MultiScreenHost.TryReadWindowPixelBounds(window) is not { } bounds
            || MonitorIdentityResolver.FindByBounds(host.ConnectedMonitors, bounds)?.MonitorKey != monitor.MonitorKey)
        {
            return;
        }

        var layoutKey = MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors);
        bounds = DisplayLayoutRules.TryRecall(placement, layoutKey, out var remembered)
            ? remembered : window.DisplacedFrom(layoutKey) ?? bounds;
        ScreenProfileAccessor.RecordMonitorLocalPlacement(placement, bounds, monitor.WorkingArea, monitor.Dpi);
    }

    // A committed drag or resize is authoritative even when full-screen recovery
    // is deferred, provided the gesture began and ended on the same desktop.
    private void RememberUserPlacement(WidgetWindowBase window, string layout)
    {
        if (_displayDisconnected || WindowScreenRecovery.ProfileFor(layout) is not { } profile
            || !_windows.Contains(window) || window.IsClosingOrClosed || window is FileBoxWindow { IsEdgeDocked: true }
            || GetWindowPlacement(window) is not { } placement
            || MultiScreenHost.TryReadWindowPixelBounds(window) is not { } bounds)
            return;
        var screenKey = _multiScreen?.TryGetScreenKey(window);
        if (_multiScreen is not null)
        {
            var monitor = MonitorIdentityResolver.FindByBounds(MonitorIdentityResolver.ResolveConnected(), bounds);
            if (monitor is null || monitor.MonitorKey != (screenKey ?? _rootMonitor?.MonitorKey)) return;
        }
        DisplayLayoutRules.Remember(placement, layout, bounds, profile);
        if (window is TodoWidgetWindow todo && ScreenProfileAccessor.GetPrimaryTodoId(_state, screenKey) == todo.State.Id)
        {
            GetExperienceForWindow(window).GetComponent(DesktopComponentKind.Todo).Placement =
                ScreenProfileAccessor.ClonePlacement(placement);
        }
        ScheduleSave();
    }

    private WindowPlacement? GetWindowPlacement(WidgetWindowBase window) => window switch
    {
        TodoWidgetWindow todo => todo.State.Placement,
        NoteWidgetWindow note => note.State.Placement,
        FileBoxWindow box => box.State.Placement,
        InformationWidgetWindow { ComponentKind: { } kind } => ComponentPlacement(window, kind),
        QuickPlacesWindow => ComponentPlacement(window, DesktopComponentKind.QuickLaunch),
        PeripheralBatteryWidgetWindow => ComponentPlacement(window, DesktopComponentKind.PeripheralBattery),
        FocusWidgetWindow => ComponentPlacement(window, DesktopComponentKind.FocusAssistant),
        ResidentLauncherWindow => ComponentPlacement(window, DesktopComponentKind.ResidentLauncher),
        _ => null
    };

    private WindowPlacement? ComponentPlacement(WidgetWindowBase window, DesktopComponentKind kind) =>
        GetExperienceForWindow(window).GetComponent(kind).Placement;

    private string? GetFileBoxOwnerDeviceName(FileBoxWindow box)
    {
        if (_multiScreen is not { } host)
        {
            return null;
        }

        var screenKey = host.TryGetScreenKey(box);
        return screenKey is null ? _rootMonitor?.DeviceName
            : host.ConnectedMonitors.FirstOrDefault(m => m.IsPersistentIdentity && m.MonitorKey == screenKey)?.DeviceName;
    }

    private void SanitizeRootPlacement(WindowPlacement placement)
    {
        if (!UsesPhysicalDesktops)
        {
            SanitizePlacement(placement);
        }
    }

    internal bool BindLegacyRootToScreen(string monitorKey)
    {
        if (!ScreenProfileAccessor.IsMultiScreenEnabled(_state))
        {
            return false;
        }

        var liveMonitors = MonitorIdentityResolver.ResolveConnected();
        if (!liveMonitors.Any(m => m.IsPersistentIdentity && string.Equals(m.MonitorKey, monitorKey, StringComparison.Ordinal))
            || !ScreenProfileAccessor.BindLegacyRootToScreen(_state, monitorKey))
        {
            return false;
        }

        SyncMultiScreenRuntime();
        ApplyDisplayRecovery();
        _edgeDock.ApplyAll();
        SaveNow();
        NotifyMultiScreenUiChanged(refreshComponentList: true);
        return true;
    }

    internal void HandleMultiScreenDisplayLayoutChanged()
    {
        if (_isExiting)
        {
            return;
        }

        // Retire disconnected windows before recovery. Refreshing information cards
        // reapplies their individual placements, so gather the group only afterwards.
        SyncMultiScreenRuntime();
        UpdateLegacyRootNotice(allowAutoShow: true);
        _topBar.Apply();
        _dock.Apply();
        WindowScreenRecovery.ArrangeCards(RefreshInformationCardVisibilityCore, ApplyDisplayRecovery);
        UpdateSamplingMode();
        NotifyMultiScreenUiChanged(refreshComponentList: true);
    }

    private void DisposeMultiScreenHost(bool capturePlacement = true)
    {
        if (_multiScreen is null)
        {
            return;
        }

        _multiScreen.Dispose(capturePlacement);
        _multiScreen = null;
        UpdateSamplingMode();
    }

    private MultiScreenHost CreateMultiScreenHost() => new(
        _state,
        _windows,
        _windowsHiddenFromTray,
        new MultiScreenCoordinatorCallbacks
        {
            GetInformationState = InformationState,
            CreateInformationWindow = CreateSecondaryInformationWindow,
            CreateTodoWindow = CreateSecondaryTodoWindow,
            CreateNoteWindow = CreateSecondaryNoteWindow,
            CreateFileBoxWindow = CreateSecondaryFileBoxWindow,
            CreateQuickPlacesWindow = CreateSecondaryQuickPlacesWindow,
            CreatePeripheralBatteryWindow = CreateSecondaryPeripheralBatteryWindow,
            OnPeripheralBatteryChanged = OnSecondaryPeripheralBatteryChanged,
            CreateFocusWidgetWindow = CreateFocusWidgetWindow,
            CreateResidentLauncherWindow = CreateResidentLauncherWindow,
            ApplyTodoComponent = ApplyTodoComponent,
            CopyTodoLookFromComponent = CopyTodoLookFromComponent,
            SyncComponentFromTodo = SyncComponentFromTodo,
            UseSharedLook = UseSharedLook,
            ApplyEdgeDock = () => _edgeDock.ApplyAll(),
            UpdateSamplingMode = UpdateSamplingMode,
            ScheduleSave = ScheduleSave,
            SaveNow = SaveNow,
            RefreshSettingsUi = () => NotifyMultiScreenUiChanged(refreshComponentList: true),
            IsDesktopHidden = () => _desktopHidden,
            ApplyCardSettings = ApplyCardSettings,
            EnsureDesktopVisible = () =>
            {
                if (_desktopHidden)
                {
                    ToggleDesktop();
                }
            },
            RunSuppressingExperienceChanges = action =>
            {
                var previous = _isApplyingDesktopExperience;
                _isApplyingDesktopExperience = true;
                try
                {
                    action();
                }
                finally
                {
                    _isApplyingDesktopExperience = previous;
                }
            },
            IsInformationCardSuppressed = IsInformationCardSuppressed
        });

    private InformationWidgetWindow CreateSecondaryInformationWindow(
        InformationWidgetState state,
        DesktopExperienceState experience,
        DesktopComponentKind kind)
    {
        var window = new InformationWidgetWindow(
            state,
            _performanceSampler,
            _weatherService,
            experience,
            kind)
        {
            ShowInTaskbar = false,
            TodoMarksSource = SummarizeTodoMarks
        };
        ApplyInitialAudioSpectrumSuspension(window);
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private TodoWidgetWindow CreateSecondaryTodoWindow(
        TodoWidgetState state,
        DesktopComponentState? primaryComponent)
    {
        var window = new TodoWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.TodoWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        if (primaryComponent is not null)
        {
            CopyTodoLookFromComponent(state, primaryComponent);
            ApplyTodoComponent(window, primaryComponent);
        }
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private NoteWidgetWindow CreateSecondaryNoteWindow(NoteWidgetState state)
    {
        var window = new NoteWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.NoteWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private FileBoxWindow CreateSecondaryFileBoxWindow(IReadOnlyList<FileBoxState> members)
    {
        var ordered = members.OrderBy(m => m.TabOrder).ToList();
        var lead = ordered.FirstOrDefault(m => m.IsActiveTab) ?? ordered[0];
        if (ordered.Count > 1)
        {
            FileBoxGroupRules.SyncGroupSharedProperties(lead, ordered);
        }

        var window = new FileBoxWindow(ordered)
        {
            ShowInTaskbar = false
        };
        window.OtherBoxes = () => _windows
            .OfType<FileBoxWindow>()
            .Where(other => !ReferenceEquals(other, window))
            .ToList();
        window.SameKindOtherTitles = () => _state.FileBoxes
            .Where(other => other.Id != window.State.Id)
            .Select(other => other.Title);
        window.IsDeleteOriginalsEnabled = () => _state.FileBoxDeleteOriginalsEnabled;
        window.EnableDeleteOriginals = EnableFileBoxDeleteOriginals;
        WireFileBoxWindowEvents(window);
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private QuickPlacesWindow CreateSecondaryQuickPlacesWindow()
    {
        var window = new QuickPlacesWindow
        {
            ShowInTaskbar = false
        };
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private void ApplyGlassToSecondaryProfiles(DesktopStyleState previousStyle, DesktopStyleState nextStyle)
    {
        if (_multiScreen is not null)
        {
            _multiScreen.ApplyGlassToSecondaryScreens(previousStyle, nextStyle);
            return;
        }

        if (_state.MultiScreen is null)
        {
            return;
        }

        foreach (var profile in _state.MultiScreen.Screens.Values)
        {
            foreach (var component in profile.Experience.Components)
            {
                DesktopStyleRules.ApplySharedComponentLook(
                    component,
                    previousStyle,
                    nextStyle,
                    QuickPlacesWindow.ClearBarOpacity);
            }
        }
    }

    private bool HasSavedSecondaryState()
    {
        if (_state.MultiScreen is { Screens.Count: > 0 } or { SurfacePreferences.Count: > 0 } or { RootMonitorKey: not null })
        {
            return true;
        }

        return _state.TodoWidgets.Any(item => !ScreenProfileAccessor.IsPrimary(item.ScreenKey))
            || _state.NoteWidgets.Any(item => !ScreenProfileAccessor.IsPrimary(item.ScreenKey))
            || _state.FileBoxes.Any(item => !ScreenProfileAccessor.IsPrimary(item.ScreenKey));
    }

    internal void SetMultiScreenEnabled(bool enabled)
    {
        if (enabled == ScreenProfileAccessor.IsMultiScreenEnabled(_state))
        {
            return;
        }

        string? primaryKey = null;
        if (enabled && _state.MultiScreen is null)
        {
            // Enabling from the legacy desktop explicitly adopts the current main screen,
            // provided it has no independent profile. Previously enabled v65 state awaits
            // a screen choice because the upgrade-time main screen may be a different device.
            var primary = MonitorIdentityResolver.ResolveConnected().FirstOrDefault(m => m.IsPrimary);
            if (primary is { IsPersistentIdentity: true })
            {
                primaryKey = primary.MonitorKey;
            }
        }

        if (!ScreenProfileAccessor.SetMultiScreenEnabled(_state, enabled, primaryKey, CaptureAll))
        {
            return;
        }

        WindowScreenRecovery.BeginLayoutChange();
        var layout = WindowScreenRecovery.RefreshProfile(enabled).LayoutKey;
        SyncMultiScreenRuntime();
        _topBar.Apply();
        _dock.Apply();
        if (enabled)
        {
            RefreshInformationCardVisibilityCore();
        }
        else if (CanPresentRootWidgets && _cardRuntimeStarted)
        {
            ApplyRootInformationCards(_state.DesktopExperience);
            ApplyPeripheralBatteryCard();
        }
        ApplyDisplayRecovery();
        if (!WindowScreenRecovery.SettleLayout(layout))
            OnDisplayLayoutChanged();
        UpdateSamplingMode();
        SaveNow();
        NotifyMultiScreenUiChanged(refreshComponentList: true);
    }
}
