using System.Windows;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void OpenSettings() => OpenSettings((WidgetWindowBase?)null);

    private void OpenSettings(string page)
    {
        OpenSettings((WidgetWindowBase?)null);
        _settingsWindow?.ShowSettingsPage(page);
    }

    private void OpenTopBarSettings(TopBarModuleKind? focusModule)
    {
        OpenSettings("TopBar");
        if (focusModule is { } kind)
        {
            _settingsWindow?.SelectTopBarModule(kind);
        }
    }

    private void OpenSettings(DesktopComponentKind componentKind)
    {
        OpenSettings((WidgetWindowBase?)null);
        _settingsWindow?.ShowComponentSettings(componentKind);
    }

    private void OpenSettings(WidgetWindowBase? target)
    {
        if (_onboardingWindow is { IsVisible: true } activeOnboarding && !_state.OnboardingCompleted)
        {
            if (activeOnboarding.WindowState == WindowState.Minimized)
            {
                activeOnboarding.WindowState = WindowState.Normal;
            }
            activeOnboarding.Activate();
            return;
        }
        if (_peek.IsActive)
        {
            _peek.End(restoreForeground: false);
        }
        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Show();
            if (target is not null)
            {
                _settingsWindow.ShowWidgetSettings(target);
            }
            BringSettingsWindowToForeground(_settingsWindow);
            return;
        }

        var informationState = _state.InformationWidgets.FirstOrDefault();
        if (informationState is null)
        {
            informationState = new InformationWidgetState();
            _state.InformationWidgets.Add(informationState);
        }

        var state = informationState;
        // A test run with its own data folder never offers to uninstall the real copy.
        var uninstaller = _startup.CanModify ? AppUninstaller.Find(Environment.ProcessPath) : null;
        var settings = new SettingsWindow(
            _citySearchService,
            state,
            _state.DesktopExperience,
            ApplyGreeting,
            ApplyCity,
            ApplyDesktopExperience,
            ApplyLayoutPreset,
            () => _windows.ToList(),
            ApplyWidgetLock,
            _state.Dock,
            ApplyDock,
            _state.Taskbar,
            ApplyTaskbar,
            () => (_taskbar.ActiveMode, _taskbar.Problem),
            new SettingsMaintenance
            {
                SetTaskbarFullHide = SetTaskbarFullHide,
                TaskbarFullHideStatus = ReadTaskbarFullHideStatus,
                IsTaskbarFullHideActiveOrRestoring = () => _taskbarFullHide.IsActive || _taskbarFullHide.NeedsRestore,
                IsTopBarHiddenForDesktopIcons = () => _topBar.IsSuppressedBy(Core.TopBar.TopBarSuppressionReason.DesktopIconsVisible),
                IsTaskbarTransparentTripped = () => _taskbar.CanRetryXamlTransparent,
                RetryTaskbarTransparent = () => _ = RetryTaskbarTransparentAsync(),
                RetryTaskbarTransparentAsync = RetryTaskbarTransparentAsync,
                ForceRefreshPeripheralBattery = () =>
                {
                    var started = _topBarEnvironment.TryForceRefreshPeripheralBattery();
                    if (started)
                    {
                        _topBar.RefreshPeripheralBattery();
                    }
                    return started;
                },
                CanChangeStartup = _startup.CanModify,
                IsStartupEnabled = _startup.IsEnabled,
                TrySetStartupEnabled = _startup.TrySetEnabled,
                IsHostUnexpectedlyElevated = RefreshHostUnexpectedlyElevated,
                RestartUnelevatedAsync = RestartUnelevatedAsync,
                PrimaryTodoId = () => ScreenProfileAccessor.GetPrimaryTodoId(_state, screenKey: null),
                DataDirectory = _store.DataDirectory,
                OpenDataDirectory = OpenDataDirectory,
                IsDiagnosticRecordingEnabled = () => RuntimeDiagnostics.IsDetailedRecordingEnabled,
                SetDiagnosticRecordingEnabled = enabled =>
                    RuntimeDiagnostics.SetDetailedRecordingEnabled(enabled, BuildDiagnosticEnvironmentSnapshot()),
                BuildDiagnosticSummary = () => RuntimeDiagnostics.BuildSummary(BuildDiagnosticEnvironmentSnapshot()),
                BuildDiagnosticSummaryAsync = () =>
                {
                    var snapshot = BuildDiagnosticEnvironmentSnapshot();
                    return Task.Run(() => RuntimeDiagnostics.BuildSummary(snapshot));
                },
                ExportDiagnosticBundle = path => RuntimeDiagnostics.ExportBundle(path, BuildDiagnosticEnvironmentSnapshot()),
                ExportDiagnosticBundleAsync = path =>
                {
                    var snapshot = BuildDiagnosticEnvironmentSnapshot();
                    return Task.Run(() => RuntimeDiagnostics.ExportBundle(path, snapshot));
                },
                CreateBackup = () =>
                {
                    CaptureAll();
                    return _store.CreateBackup(_state);
                },
                ListBackups = _store.ListBackups,
                DeleteBackup = _store.DeleteBackup,
                RestoreBackup = RestoreBackupAndRestart,
                PendingRestorePath = _store.PendingRestorePath,
                KeepCurrentState = _store.KeepCurrentState,
                ResetWidgetPlacement = ResetWidgetPlacement,
                ImportRainmeterLook = ApplyRainmeterLook,
                QuickPlaces = () => _state.QuickPlaces,
                FocusAssistant = () => _state.FocusAssistant,
                SaveFocusAssistant = SaveFocusAssistantFromSettings,
                SetQuickPlaces = items =>
                {
                    _state.QuickPlaces = QuickPlaceRules.Normalize(items);
                    ApplyQuickPlaces();
                    ScheduleSave();
                },
                SetWidgetVisibility = SetWidgetVisibility,
                ToggleFileBoxEdgeDock = (box, enabled) => _edgeDock.ToggleEdgeDock(box, enabled),
                MergeFileBoxes = MergeFileBoxes,
                DetachFileBoxTab = DetachFileBoxTab,
                SplitFileBoxGroup = SplitFileBoxGroup,
                DeleteWidget = window =>
                {
                    var wasVisible = window.IsVisible;
                    DeleteWidget(window);
                    return !_windows.Contains(window) || (wasVisible && !window.IsVisible);
                },
                ApplyAuthorLook = ApplyAuthorLookAsync,
                UndoAuthorLook = UndoAuthorLookAsync,
                CanUndoAuthorLook = () => _state.BeforeAuthorLook is not null,
                ExportTheme = ExportTheme,
                ReadTheme = ReadTheme,
                ImportTheme = ImportThemeAsync,
                PinBoundApp = PinBoundApp,
                IsCleanDesktopEnabled = () => _state.CleanDesktopEnabled,
                ReadUnclaimedDesktopSettings = ReadUnclaimedDesktopSettings,
                ReadUnclaimedDesktopStatus = ReadUnclaimedDesktopStatus,
                SetUnclaimedDesktopEnabled = SetUnclaimedDesktopEnabled,
                SetUnclaimedDesktopFrameless = SetUnclaimedDesktopFrameless,
                ShowUnclaimedDesktopNow = ShowUnclaimedDesktopNow,
                FindDuplicateMappings = FindDuplicateMappings,
                RemoveDuplicateMappings = RemoveDuplicateMappings,
                IsCleanDesktopAvailable = IsCleanDesktopAvailable,
                SetCleanDesktop = SetCleanDesktopAsync,
                IsDoubleClickDesktopToToggleIconsEnabled = () => _state.DoubleClickDesktopToToggleIcons == true,
                SetDoubleClickDesktopToToggleIcons = SetDoubleClickDesktopToToggleIcons,
                IsFileBoxAutomationEnabled = () => _state.FileBoxAutomationEnabled,
                SetFileBoxAutomation = SetFileBoxAutomation,
                IsFileBoxDeleteOriginalsEnabled = () => _state.FileBoxDeleteOriginalsEnabled,
                IsHeaderToolsOnHover = () => _state.HeaderToolsOnHover,
                SetHeaderToolsOnHover = enabled =>
                {
                    _state.HeaderToolsOnHover = enabled;
                    foreach (var card in _windows)
                    {
                        card.HeaderToolsOnHover = enabled;
                    }
                    ScheduleSave();
                },
                Hotkeys = _state.Hotkeys,
                ProbeGlobalHotkey = (kind, text) => _hotkeys.Probe(kind, text),
                ApplyGlobalHotkeys = () =>
                {
                    GlobalHotkeyRules.Normalize(_state.Hotkeys);
                    _state.TopBar.SearchHotkey = _state.Hotkeys.Launcher;
                    SyncGlobalHotkeys();
                    _topBar.Apply();
                    ScheduleSave();
                },
                GetGameModeStatus = () => GameMode,
                IsAutomaticGameModeEnabled = () => _state.AutomaticGameModeEnabled,
                SetAutomaticGameMode = SetAutomaticGameMode,
                SetGameMode = SetGameMode,
                GetLastSettingsPage = () => _state.LastSettingsPage,
                SetLastSettingsPage = page =>
                {
                    var normalized = SettingsNavigationRules.NormalizePageKey(page);
                    if (!string.Equals(_state.LastSettingsPage, normalized, StringComparison.Ordinal))
                    {
                        _state.LastSettingsPage = normalized;
                        ScheduleSave();
                    }
                },
                SetFileBoxDeleteOriginals = enabled =>
                {
                    _state.FileBoxDeleteOriginalsEnabled = enabled;
                    ScheduleSave();
                },
                CleanDesktopNotice = CleanDesktopNotice,
                CleanDesktopIconsOrphaned = CleanDesktopIconsOrphanedAsync,
                RestoreCleanDesktopIcons = RestoreCleanDesktopIconsAsync,
                Style = _state.Style,
                ApplyStyle = ApplyStyle,
                LauncherAppearance = _state.LauncherAppearance,
                IsLauncherEnabled = () => _state.LauncherEnabled,
                SetLauncherEnabled = SetLauncherEnabled,
                IsLauncherShowRecentFiles = () => _state.LauncherPreferences.ShowRecentFiles,
                SetLauncherShowRecentFiles = enabled =>
                {
                    _state.LauncherPreferences.ShowRecentFiles = enabled;
                    ScheduleSave();
                    _launcherPanel?.RefreshRecentPreference();
                },
                IsLauncherUseEverything = () => _state.LauncherPreferences.UseEverything,
                SetLauncherUseEverything = enabled =>
                {
                    _state.LauncherPreferences.UseEverything = enabled;
                    ScheduleSave();
                },
                GetLauncherDefaultTab = () => _state.LauncherPreferences.DefaultTab,
                SetLauncherDefaultTab = tab =>
                {
                    _state.LauncherPreferences.DefaultTab = tab;
                    ScheduleSave();
                },
                GetLauncherIconSize = () => _state.LauncherPreferences.IconSize,
                SetLauncherIconSize = level =>
                {
                    _state.LauncherPreferences.IconSize = level;
                    ScheduleSave();
                },
                IsLauncherAutoFrequentApps = () => _state.LauncherPreferences.AutoFrequentApps,
                SetLauncherAutoFrequentApps = enabled =>
                {
                    _state.LauncherPreferences.AutoFrequentApps = enabled;
                    ScheduleSave();
                },
                IsLauncherHideSystemTools = () => _state.LauncherPreferences.HideSystemToolsInOverview,
                SetLauncherHideSystemTools = enabled =>
                {
                    _state.LauncherPreferences.HideSystemToolsInOverview = enabled;
                    ScheduleSave();
                    _launcherPanel?.RefreshAppVisibilityPreferences();
                    _ = RefreshResidentLaunchersAsync();
                },
                ShowLauncherHiddenAppsInSidebar = () => _state.LauncherPreferences.ShowHiddenAppsInSidebar,
                SetLauncherHiddenAppsInSidebar = visible =>
                {
                    _state.LauncherPreferences.ShowHiddenAppsInSidebar = visible;
                    ScheduleSave();
                    _launcherPanel?.RefreshAppVisibilityPreferences();
                },
                GetLauncherHiddenAppCount = () => _state.LauncherPreferences.HiddenAppKeys.Count,
                ClearLauncherHiddenApps = () =>
                {
                    var cleared = _state.LauncherPreferences.ClearHiddenApps();
                    if (cleared > 0)
                    {
                        ScheduleSave();
                        _launcherPanel?.RefreshAppVisibilityPreferences();
                        _ = RefreshResidentLaunchersAsync();
                    }
                    return cleared;
                },
                IsResidentLauncherVisible = () =>
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible,
                SetResidentLauncherVisible = visible =>
                {
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = visible;
                    ApplyDesktopExperience(_state.DesktopExperience);
                    _settingsWindow?.RefreshDesktopExperience();
                },
                GetLauncherResidentPreferences = () => _state.LauncherPreferences.Resident,
                SaveLauncherResidentPreferences = () =>
                {
                    _state.LauncherPreferences.Resident.Normalize();
                    ApplyResidentLauncherPreferences();
                    ScheduleSave();
                },
                GetLauncherFavoriteMode = () => _state.LauncherPreferences.FavoriteMode,
                SetLauncherFavoriteMode = mode =>
                {
                    _state.LauncherPreferences.FavoriteMode = mode;
                    ScheduleSave();
                },
                GetLauncherBackdropMode = () => _state.LauncherPreferences.BackdropMode,
                SetLauncherBackdropMode = mode =>
                {
                    _state.LauncherPreferences.BackdropMode = mode;
                    ScheduleSave();
                },
                ApplyLauncherAppearance = () =>
                {
                    _launcherPanel?.ApplyAppearance();
                    ScheduleSave();
                },
                AddWidget = kind =>
                {
                    switch (kind)
                    {
                        case NewWidgetKind.Note:
                            AddNote();
                            return _windows.OfType<NoteWidgetWindow>().LastOrDefault();
                        case NewWidgetKind.FileBox:
                            AddFileBox();
                            return _windows.OfType<FileBoxWindow>().LastOrDefault();
                        default:
                            AddTodo();
                            return _windows.OfType<TodoWidgetWindow>().LastOrDefault();
                    }
                },
                ExitApp = Exit,
                ReplayOnboarding = () => ShowOnboarding(isMandatory: false),
                CanUninstall = uninstaller is not null,
                Uninstall = () =>
                {
                    if (uninstaller is null)
                    {
                        return "没有找到卸载程序";
                    }
                    // The app then exits normally, saving its state and putting the taskbar
                    // and desktop icons back, instead of being stopped by the uninstaller.
                    if (!TryPrepareExit(interactive: false))
                    {
                        return "当前设置未保存，已取消卸载";
                    }
                    if (AppUninstaller.Start(uninstaller) is { } error)
                    {
                        return error;
                    }
                    StartupLog.Write("启动卸载程序");
                    _ = ExitAfterSaveAsync();
                    return null;
                },
                Updater = _updater,
                ApplyGlass = ApplyGlass,
                ImportTaskbarPins = () =>
                {
                    var added = _dock.ImportTaskbarPins();
                    _dock.Apply();
                    SaveNow();
                    return added;
                },
                MultiScreen = BuildMultiScreenSettingsBridge()
            },
            topBarState: _state.TopBar,
            applyTopBar: ApplyTopBar,
            probeTopBarSearchHotkey: text => _hotkeys.Probe(GlobalHotkeyKind.Launcher, text));
        settings.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, settings))
            {
                _settingsWindow = null;
            }
            ScheduleIdleMemoryTrim(WindowClosedMemoryTrimDelay);
        };
        _settingsWindow = settings;
        if (target is not null)
        {
            settings.ShowWidgetSettings(target);
        }
        settings.Show();
        BringSettingsWindowToForeground(settings);
    }

    private static void BringSettingsWindowToForeground(SettingsWindow window)
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (handle != 0)
        {
            if (NativeMethods.IsIconic(handle))
            {
                NativeMethods.ShowWindow(handle, DockNativeMethods.SwRestore);
            }
            _ = DockNativeMethods.SetForegroundWindow(handle);
        }
        window.Activate();
    }

    private void ApplyDesktopExperience(DesktopExperienceState experience) =>
        ApplyDesktopExperienceWithSave(experience, saveImmediate: true);

    private void ApplyDesktopExperienceWithSave(DesktopExperienceState experience, bool saveImmediate)
    {
        ApplyCardSettings(() => ApplyDesktopExperienceCore(experience), saveImmediate && CanPresentRootWidgets);
        _topBar?.RefreshClock();
    }

    private void ApplyCardSettings(Action apply, bool saveImmediate)
    {
        var previous = _isApplyingDesktopExperience;
        _isApplyingDesktopExperience = true;
        try
        {
            // The editor already updated the model. Reveal callbacks must not copy
            // the old window appearance back before applying those settings.
            if (_desktopHidden)
            {
                ToggleDesktop();
            }
            RefreshCardLayout(apply);
            UpdateSamplingMode();
            if (saveImmediate)
            {
                SaveNow();
            }
            else
            {
                ScheduleSave();
            }
        }
        finally
        {
            _isApplyingDesktopExperience = previous;
        }
    }

    private void ApplyDesktopExperienceCore(DesktopExperienceState experience)
    {
        DesktopExperienceRules.Normalize(experience);
        _state.DesktopExperience = experience;
        // Until the cards have been restored at startup, only the settings change: a card opened
        // here would be opened a second time by the restore.
        if (!CanPresentRootWidgets || !_cardRuntimeStarted)
        {
            return;
        }
        if (HasVisibleInformationComponent() && !_state.InformationWidgets.Any())
        {
            _state.InformationWidgets.Add(new InformationWidgetState());
        }
        var todoComponent = experience.GetComponent(DesktopComponentKind.Todo);
        var primaryTodos = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null);
        if (todoComponent.IsVisible && primaryTodos.Count == 0)
        {
            var created = TodoService.CreateDefaultWidget();
            CopyTodoLookFromComponent(created, todoComponent);
            _state.TodoWidgets.Add(created);
            primaryTodos = [created];
        }
        ApplyRootInformationCards(experience);

        if (todoComponent.IsVisible)
        {
            foreach (var state in primaryTodos)
            {
                var window = _windows
                    .OfType<TodoWidgetWindow>()
                    .FirstOrDefault(candidate => !IsSecondaryWindow(candidate) && candidate.State.Id == state.Id);
                if (window is null)
                {
                    window = CreateTodoWindow(state);
                }
                if (IsPrimaryTodo(state))
                {
                    SanitizeRootPlacement(todoComponent.Placement);
                    CopyTodoLookFromComponent(state, todoComponent);
                    ApplyTodoComponent(window, todoComponent);
                    state.IsLocked = todoComponent.IsLocked;
                    state.Placement = todoComponent.Placement;
                }
                window.ApplyPlacement(state.Placement, state.IsLocked);
                ShowRootWindow(window);
            }
        }
        else
        {
            foreach (var window in _windows.OfType<TodoWidgetWindow>().Where(win => !IsSecondaryWindow(win)))
            {
                window.HideFromApp();
            }
        }
        ApplyQuickPlaces();
        ApplyPeripheralBatteryCard();
        ApplyFocusAssistantCard();
        ApplyResidentLauncherCard();
    }

    private void ApplyRootInformationCards(DesktopExperienceState experience)
    {
        if (HasVisibleInformationComponent())
        {
            foreach (var state in _state.InformationWidgets)
            {
                foreach (var kind in InformationComponentKinds)
                {
                    var component = experience.GetComponent(kind);
                    var window = _windows
                        .OfType<InformationWidgetWindow>()
                        .FirstOrDefault(candidate =>
                            !IsSecondaryWindow(candidate) &&
                            candidate.State.Id == state.Id &&
                            candidate.ComponentKind == kind);
                    if (!component.IsVisible || IsInformationCardSuppressed(null, kind))
                    {
                        if (window is not null)
                        {
                            _windowsHiddenFromTray.Remove(window);
                            window.HideFromApp();
                        }
                        continue;
                    }
                    if (window is null)
                    {
                        window = CreateInformationWindow(state, kind);
                    }
                    window.ApplyDesktopExperience(experience);
                    window.ApplyPlacement(component.Placement, component.IsLocked);
                    ShowRootWindow(window);
                }
            }
        }
        else
        {
            foreach (var window in _windows.OfType<InformationWidgetWindow>().Where(win => !IsSecondaryWindow(win)))
            {
                window.HideFromApp();
            }
        }

    }

    // The row of system places follows its component: shown, placed and coloured by it.
    private void ApplyQuickPlaces()
    {
        var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
        var window = _windows.OfType<QuickPlacesWindow>().FirstOrDefault(win => !IsSecondaryWindow(win));
        if (!CanPresentRootWidgets || !component.IsVisible)
        {
            window?.HideFromApp();
            return;
        }
        if (window is null)
        {
            SanitizeRootPlacement(component.Placement);
            window = new QuickPlacesWindow();
            Wire(window);
            _windows.Add(window);
        }
        window.SetItems(_state.QuickPlaces);
        window.ApplyComponent(component);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);
    }

    private void ApplyLayoutPreset(DesktopExperienceState experience)
    {
        DesktopExperienceRules.Normalize(experience);
        _state.DesktopExperience = experience;
        if (_rootMonitor is { } monitor && _multiScreen is { } host)
        {
            ScreenProfileAccessor.ApplyPresetToScreen(_state, null, experience.ActivePreset,
                monitor.WorkingArea, monitor.Dpi, MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors));
        }
        else if (!UsesPhysicalDesktops)
        {
            ApplyPresetPlacements(experience.ActivePreset);
        }
        ApplyDesktopExperience(experience);
    }

    private void ApplyDock()
    {
        ApplyItemSurface();
        _dock.Apply();
        RefreshInformationCardVisibility();
        NotifyMultiScreenUiChanged();
        _cornerReveal.RaiseIfBehindTaskbar();
        SaveNow();
    }

    private void ApplyTopBar()
    {
        if (!HasEnabledTopBarTarget() || !_state.TopBar.HideWhenDesktopIconsVisible)
        {
            ClearTopBarDesktopIconsSuppression();
        }
        _topBar.Apply();
        _topBarEnvironment.UpdatePeripheralBatterySource();
        _topBarEnvironment.UpdateMediaService();
        _topBar.RefreshPeripheralBattery();
        _topBar.RefreshLyrics();
        RefreshPeripheralBatteryCards();
        if ((HasEnabledTopBarTarget() && TopBarRules.IsModuleOn(_state.TopBar.Modules, TopBarModuleKind.PeripheralBattery))
            || HasActivePeripheralBatteryCard())
        {
            _topBarEnvironment.RefreshPeripheralBatteryIfDue();
        }
        _dock.Apply();
        RefreshInformationCardVisibility();
        NotifyMultiScreenUiChanged();
        _cornerReveal.RaiseIfBehindTaskbar();
        SyncGlobalHotkeys();
        UpdateSamplingMode();
        _ = SyncTopBarDesktopIconsSuppressionAsync();
        ScheduleSave();
    }
}
