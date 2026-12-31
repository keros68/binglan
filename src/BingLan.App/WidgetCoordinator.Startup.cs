using System.IO;
using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Themes;
using BingLan.Core.Dock;
using Microsoft.Win32;
using BingLan.Core.Themes;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    public void Start()
    {
        EnvironmentSyncService.Start(fullSyncOnStartup: EnvironmentSyncService.IsPostUpdateRelaunch(Environment.GetCommandLineArgs()));
        _trayIcon.EnvironmentSettingsChanged += OnEnvironmentSettingsChanged;
        _trayIcon.ShellSettingsOrDisplayChanged += OnShellSettingsOrDisplayChanged;
        _startup.UpgradeLegacyCommandIfEnabled();
        _trayIcon.Visible = true;
        if (File.Exists(_store.PendingRestorePath))
        {
            _trayIcon.ShowBalloonTip(6000, "上次恢复未完成",
                "已保留当前设置。可在「通用设置 → 备份与诊断」重试恢复或保留当前版本。", TrayTipKind.Warning);
        }
        // Leaving high contrast puts the default row surface back; the material's one returns.
        AccessibilityThemeManager.HighContrastChanged += OnHighContrastChanged;
        _lastDisplayTopologyKey = ReadDisplayTopologyKey();
        _fullScreenWatcher.Changed += OnFullScreenWatcherChanged;
        _cornerReveal.Raised += () => _dock.EnsureAboveDesktop();
        _taskbar.ExplorerRestarted += () =>
        {
            ClearProcessIconCachesOnExplorerRestart();
            _taskbarFullHide.NotifyEnvironmentOrDisplayChanged();
            _cornerReveal.Update();
            _edgeDock.ApplyAll();
            _desktopIconsWatcher.Rebind();
        };

        if (OnboardingFlowRules.ShouldBlockInitialDesktopSurfaces(_showOnboarding, _state.OnboardingCompleted))
        {
            // Keep the first-run screen clean and uncluttered until the user finishes the mandatory guide.
            ShowOnboarding(isMandatory: true);
            return;
        }

        StartDesktopRuntime();
    }

    // Before the first-run guide finishes the desktop is not running yet; tray actions that
    // would create or change desktop surfaces bring the guide forward instead.
    private void RunWhenDesktopReady(Action action)
    {
        if (!_desktopRuntimeStarted)
        {
            ShowOnboarding(isMandatory: true);
            return;
        }
        action();
    }

    private static void OnEnvironmentSettingsChanged() => EnvironmentSyncService.NotifyEnvironmentBroadcast();

    private void OnShellSettingsOrDisplayChanged(bool displayChangedOrResumed)
    {
        if (displayChangedOrResumed && _state.Taskbar.FullHide)
        {
            _fullHideGuardRecovery.NoteDisplayChangeOrResume(Environment.TickCount64);
            if (_fullHideFailure == TaskbarFullHideFailureKind.HideTimeout)
                TryQueueDisplayRecovery();
        }
        _taskbarFullHide.NotifyEnvironmentOrDisplayChanged();
    }

    private Task _shellModules = Task.CompletedTask;

    // Completes once the top bar and the Dock are up; the taskbar can take several seconds longer.
    private readonly TaskCompletionSource _barsApplied = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void StartDesktopRuntime()
    {
        if (_desktopRuntimeStarted)
        {
            return;
        }
        _desktopRuntimeStarted = true;
        _cardRuntimeStarted = true;
        WindowScreenRecovery.BeginLayoutChange();
        var startupLayout = WindowScreenRecovery.RefreshProfile(ScreenProfileAccessor.IsMultiScreenEnabled(_state)).LayoutKey;
        EnsureUnclaimedDesktopBox();
        SyncMultiScreenRuntime();
        // Once per run, whichever monitors are connected: replugging the main screen must not skip reminders.
        StartTodoReminderRuntime();
        ApplyDisplayRecovery();
        if (!WindowScreenRecovery.SettleLayout(startupLayout))
            OnDisplayLayoutChanged();
        // Catches offline deletions and populates the desktop view before live watcher updates.
        ApplyFileBoxAutomation();
        var startupTask = _shellModules = StartShellModulesAsync();
        startupTask.ContinueWith(
            task => StartupLog.Write($"启动未完成：{task.Exception?.GetBaseException().Message}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        _fullScreenWatcher.Start();
        _edgeDock.ApplyAll();
        _desktopSurfaceWatcher.Changed += OnDesktopSurfaceChanged;
        _desktopSurfaceWatcher.CardOrderInvalidated += () => WidgetWindowBase.RestoreRestingOrder(_windows);
        _desktopSurfaceWatcher.Start();
        _taskbarMinimizeFocusGuard.Start();
        SyncGlobalHotkeys();
        // Display changes re-present the dock and cards, so they are only watched once the desktop runs.
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _trayIcon.DeviceNodesChanged += CheckDisplayIdentity;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        WindowScreenRecovery.LayoutChanged += OnDisplayLayoutChanged;
        var saved = TrySaveNow();
        if (!_interactiveQa)
        {
            _ = UpdateStartupConfirmation.ConfirmAsync(Environment.GetCommandLineArgs(), startupTask, () => _isExiting, saved);
        }
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            () =>
            {
                UpdateLegacyRootNotice(allowAutoShow: true);
                ShowWindows10NoticeIfNeeded(Environment.OSVersion.Version.Build);
            });
    }

    private void RestoreRootWindows()
    {
        using (WindowScreenRecovery.DeferShowRecovery())
        {
            var informationVisible = HasVisibleInformationComponent();
            foreach (var information in _state.InformationWidgets.ToList())
            {
                if (informationVisible)
                {
                    foreach (var kind in InformationComponentKinds.Where(
                                 kind => _state.DesktopExperience.GetComponent(kind).IsVisible
                                     && !IsInformationCardSuppressed(null, kind)))
                    {
                        ShowInformation(information, kind);
                    }
                }
            }
            ApplyQuickPlaces();
            ApplyPeripheralBatteryCard();
            ApplyFocusAssistantCard();
            ApplyResidentLauncherCard();
            var todoComponent = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
            var primaryTodos = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null);
            // Reconcile legacy/inconsistent state where Todo remained marked visible with no cards,
            // so later unrelated settings changes cannot resurrect a default to-do card.
            if (todoComponent.IsVisible && primaryTodos.Count == 0)
            {
                todoComponent.IsVisible = false;
            }
            var todoVisible = todoComponent.IsVisible;
            var primaryTodoId = primaryTodos.FirstOrDefault()?.Id;
            foreach (var todo in primaryTodos)
            {
                if (todoVisible)
                {
                    if (todo.Id == primaryTodoId)
                    {
                        todo.Placement = todoComponent.Placement;
                        todo.IsLocked = todoComponent.IsLocked;
                    }
                    ShowTodo(todo);
                }
            }
            foreach (var note in ScreenProfileAccessor.GetNotesForScreen(_state, screenKey: null))
            {
                ShowNote(note);
            }
            foreach (var group in FileBoxGroupRules.PartitionIntoHosts(
                         ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes)
                             .Where(box => !box.IsUnclaimedDesktop).ToList()))
            {
                ShowFileBoxGroup(group);
            }
        }
        SyncUnclaimedDesktopWindow();
    }

    /// <summary>
    /// Starts the parts that talk to Explorer: desktop icon recovery, the dock's reserved
    /// space, the taskbar look and clean desktop. Right after logon Explorer is still
    /// building the desktop and taskbar, so they wait until it is ready and settled
    /// instead of competing with it; none of it runs on the UI thread's critical path.
    /// </summary>
    private async Task StartShellModulesAsync()
    {
        StartupLog.Write("启动");
        if (Environment.TickCount64 < LogonWindow.TotalMilliseconds)
        {
            await WaitForExplorerAsync();
            if (Environment.TickCount64 < EarlyLogonWindow.TotalMilliseconds)
            {
                StartupLog.Write("资源管理器就绪，短暂等待桌面稳定");
                await Task.Delay(LogonSettleDelay);
            }
        }
        if (_isExiting)
        {
            return;
        }

        var path = CleanDesktopCheckpointPath(_store.DataDirectory);
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_state.CleanDesktopEnabled)
            {
                var (succeeded, restoredWhenFailed, originalKnown, _) = await _cleanDesktop.ResumeOrEnableAsync();
                if (succeeded)
                {
                    _cleanDesktopRestoreFailed = false;
                    _cleanDesktopRecovered = true;
                    StartupLog.Write("清爽桌面已应用");
                }
                else
                {
                    _cleanDesktopRestoreFailed = !restoredWhenFailed;
                    _cleanDesktopRecovered = restoredWhenFailed && originalKnown;
                    SetCleanDesktopPreference(false);
                    _settingsWindow?.RefreshCleanDesktopSettings();
                }
            }
            else
            {
                var restored = _cleanDesktop.IsShellMutationDisabled
                    || await Task.Run(() => CleanDesktopAdapter.RecoverNow(path));
                _cleanDesktopRestoreFailed = !restored;
                _cleanDesktopRecovered = restored
                    && (_cleanDesktop.IsShellMutationDisabled || CleanDesktopAdapter.IsOriginalStateKnown(path));
            }
        }
        finally
        {
            _cleanDesktopGate.Release();
        }
        StartupLog.Write("桌面图标状态检查完成");
        if (_isExiting)
        {
            return;
        }

        RunShellStep("桌面空白双击监听", () => _ = SyncDesktopDoubleClickWatcher());
        _settingsWindow?.RefreshCleanDesktopSettings();

        await SyncTopBarDesktopIconsSuppressionAsync();
        RunShellStep("顶端信息条", _topBar.Apply);
        RunShellStep("Dock ", _dock.Apply);
        RefreshInformationCardVisibility();
        _barsApplied.TrySetResult();
        // A bar-only desktop has no information card whose load would start the shared
        // sampler, so the bar brings it up itself here.
        RunShellStep("共享采样", UpdateSamplingMode);
        _taskbarSettingsReady = true;
        _fullHideAvailable = CanRunTaskbarFullHide();
        await ApplyTaskbarModeAsync();
        StartupLog.Write("任务栏模式已应用");
        if (!_isExiting) TopBarWindow.EnableTrayPanelWarmup();
        if (!_cleanDesktopRecovered)
        {
            // The original icon state is unknown or could not be put back; stay off
            // instead of recording a hidden desktop as the new original.
            SetCleanDesktopPreference(false);
            _settingsWindow?.RefreshCleanDesktopSettings();
            if (_cleanDesktopRestoreFailed)
            {
                _trayIcon.ShowBalloonTip(
                    5000,
                    "清爽桌面",
                    "上次隐藏的桌面图标未能自动恢复，可在设置的“桌面”页点“重新恢复”再试。",
                    TrayTipKind.Warning);
            }
        }
        ScheduleSave();
        if (_isHostUnexpectedlyElevated && !_interactiveQa)
        {
            _balloonClicked = () => OpenSettings("General");
            _trayIcon.ShowBalloonTip(
                6000,
                ProcessElevationWarningRules.StartupBalloonTitle,
                ProcessElevationWarningRules.StartupBalloonMessage,
                TrayTipKind.Warning);
        }
        else if (!_interactiveQa && UnclaimedDesktopRules.ShouldShowAutoCollectHint(_state))
        {
            _state.FileBoxAutoCollectHintShown = true;
            ScheduleSave();
            _balloonClicked = () =>
            {
                OpenSettings("Components");
                _settingsWindow?.ShowUnclaimedDesktopSettings();
            };
            _trayIcon.ShowBalloonTip(
                8000,
                "新文件自动放进对应的盒子",
                "新版默认按各盒勾选的类型自动归位，你的设置里这项仍是关闭的，新文件会先留在“未归类”。点击查看并决定是否打开。",
                TrayTipKind.Info);
        }
        _updater.Start();
        ScheduleIdleMemoryTrim(StartupMemoryTrimDelay);
        ScheduleLauncherWarmUp();
    }

    private void OnReleaseFound(UpdateRelease release)
    {
        var version = release.Version.ToString(3);
        if (_updateMenuItem is not null)
        {
            _updateMenuItem.Text = $"新版本 {version} 可用…";
            _updateMenuItem.Visible = true;
        }
        _balloonClicked = () => OpenSettings("About");
        _trayIcon.ShowBalloonTip(
            8000,
            "冰蓝桌面有新版本",
            $"{version} 已发布，点击查看更新。",
            TrayTipKind.Info);
    }

    private void OnHighContrastChanged(object? sender, EventArgs e) => ApplyItemSurface();

    /// <summary>
    /// Gives every card the look read from a Rainmeter skin: text colour, backing colour
    /// and opacity, accent, corner and, when it is installed, the font. The current
    /// settings are backed up first, so the change can be undone from the backup list.
    /// </summary>
    private string ApplyRainmeterLook(RainmeterLook look, string skinName)
    {
        if (look.IsEmpty)
        {
            return $"“{skinName}”中没有找到字体或颜色设置";
        }

        CaptureAll();
        try
        {
            _store.CreateBackup(_state, allowWhenReloadRequired: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"备份未完成：{exception.Message}";
        }
        var style = _state.Style;
        if (look.TextColor is { } text)
        {
            style.TextInk = TextInk.Custom;
            style.CustomTextColor = text;
        }
        if (look.AccentColor is { } accent)
        {
            style.AccentColor = accent;
        }
        var color = look.BackgroundColor;
        if (look.BackgroundOpacity is { } opacity)
        {
            // A backing the eye barely sees reads as no backing at all.
            style.Glass = opacity < 0.08d
                ? GlassMode.Clear
                : IsDarkColor(color) ? GlassMode.Dark : GlassMode.Light;
            style.GlassDensity = opacity;
        }
        ApplyGlass();

        if (color is not null && style.Glass != GlassMode.Clear)
        {
            foreach (var component in _state.DesktopExperience.Components.Where(component =>
                         component.Kind != DesktopComponentKind.Greeting))
            {
                component.Appearance.BackgroundColor = color;
            }
            foreach (var window in _windows.Where(window => window is not InformationWidgetWindow))
            {
                window.SetWidgetBackgroundColor(color);
                window.SetWidgetHeaderColor(color);
            }
        }
        if (look.CornerRadius is { } radius)
        {
            foreach (var component in _state.DesktopExperience.Components)
            {
                component.CornerRadius = radius;
            }
            foreach (var window in _windows.Where(window => window is not InformationWidgetWindow))
            {
                window.WidgetCornerRadius = radius;
            }
        }
        var fontNote = "";
        if (look.FontFace is { } font)
        {
            var installed = InstalledFontCatalog.Names.FirstOrDefault(
                name => string.Equals(name, font, StringComparison.CurrentCultureIgnoreCase));
            if (installed is null)
            {
                fontNote = $"；字体“{font}”本机未安装，沿用原字体";
            }
            else
            {
                foreach (var kind in InformationComponentKinds)
                {
                    _state.DesktopExperience.GetComponent(kind).FontFamily = installed;
                }
            }
        }
        ApplyDesktopExperience(_state.DesktopExperience);
        CaptureAll();
        SaveNow();
        return $"已按“{skinName}”调整卡片外观，原设置已备份{fontNote}";
    }

    private static bool IsDarkColor(string? color)
    {
        if (color is null || System.Windows.Media.ColorConverter.ConvertFromString(color) is not System.Windows.Media.Color value)
        {
            return false;
        }
        return (0.299 * value.R) + (0.587 * value.G) + (0.114 * value.B) < 128;
    }

    /// <summary>Tells the user an action did not finish, at most once a minute.</summary>
    internal void ReportFailedAction()
    {
        if (DateTime.UtcNow - _lastFailureNotice < TimeSpan.FromMinutes(1))
        {
            return;
        }
        _lastFailureNotice = DateTime.UtcNow;
        _trayIcon.ShowBalloonTip(
            4000,
            "冰蓝桌面",
            "刚才的操作没有完成。",
            TrayTipKind.Warning);
    }

    // A step that fails is logged and the other modules still start.
    private static void RunShellStep(string name, Action step)
    {
        try
        {
            step();
            StartupLog.Write($"{name}已应用");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            StartupLog.Write($"{name}未能应用：{exception.GetType().Name} {exception.Message}");
        }
    }

    // Explorer is ready once the taskbar, desktop window and Shell desktop view are reachable.
    private static async Task WaitForExplorerAsync()
    {
        var deadline = DateTime.UtcNow + ExplorerWaitLimit;
        while (DateTime.UtcNow < deadline)
        {
            if (Interop.TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null) != 0
                && Interop.TaskbarNativeMethods.FindWindowW("Progman", null) != 0
                && await Task.Run(IsDesktopShellViewReady))
            {
                return;
            }
            await Task.Delay(250);
        }
    }

    private static bool IsDesktopShellViewReady()
    {
        try
        {
            using var view = DesktopShellView.Open();
            _ = view.ReadFolderFlags();
            return true;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException
            or InvalidCastException or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private InformationWidgetState InformationState()
    {
        if (_state.InformationWidgets.FirstOrDefault() is { } existing)
        {
            return existing;
        }

        var created = new InformationWidgetState();
        _state.InformationWidgets.Add(created);
        return created;
    }

    private void ApplyGreeting(string greetingName, bool use24HourClock)
    {
        var state = InformationState();
        state.GreetingName = greetingName;
        state.Use24HourClock = use24HourClock;
        foreach (var information in _windows.OfType<InformationWidgetWindow>())
        {
            information.ApplyDesktopExperience(GetExperienceForWindow(information));
            information.RefreshConfiguredValues(false);
        }
        _topBar?.RefreshClock();
        SaveNow();
    }

    private void ApplyCity(CitySearchResult city)
    {
        var state = InformationState();
        state.WeatherCity = city.DisplayName;
        state.WeatherLatitude = city.Latitude;
        state.WeatherLongitude = city.Longitude;
        foreach (var information in _windows.OfType<InformationWidgetWindow>())
        {
            information.RefreshConfiguredValues(true);
        }
        SaveNow();
    }

    private void ShowOnboarding(bool isMandatory = true)
    {
        if (_onboardingWindow is { IsVisible: true } existing)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }
            existing.Activate();
            return;
        }

        var initialMode = isMandatory
            ? OnboardingFlowRules.DefaultDesktopMode
            : DesktopModeRules.Match(_state.Dock, _state.Taskbar, _state.TopBar).Mode;
        var startupChangeFailed = false;
        var useAuthorLook = false;
        var startupStatus = _startup.CanModify
            ? _startup.ReadStatus()
            : (Enabled: (bool?)false, HasExistingChoice: true);
        var guide = new OnboardingWindow(new OnboardingActions
        {
            IsMandatory = isMandatory,
            InitialDesktopMode = initialMode,
            InitialGlassMode = _state.Style.Glass,
            InitialCleanDesktop = _state.CleanDesktopEnabled,
            // Before the first start nothing has looked at the icons yet; the choice is only recorded,
            // and the start hides them or takes the choice back when it cannot.
            CanCleanDesktop = _desktopRuntimeStarted ? IsCleanDesktopAvailable() : !_cleanDesktop.IsShellMutationDisabled,
            CurrentWeatherCity = InformationState().WeatherCity,
            CitySearch = _citySearchService,
            Monitors = MonitorIdentityResolver.ResolveConnected()
                .Where(monitor => monitor.IsPrimary || monitor.IsPersistentIdentity)
                .Select(monitor => new OnboardingMonitor(monitor.IsPrimary ? null : monitor.MonitorKey,
                    monitor.IsPrimary ? "跟随 Windows 主显示器" : monitor.DisplayLabel, monitor.IsPrimary))
                .ToList(),
            ApplyMonitor = monitorKey =>
            {
                _state.Dock.MonitorKey = monitorKey;
                _state.Dock.MonitorDeviceName = null;
                if (_desktopRuntimeStarted)
                {
                    _dock.Apply();
                }
                ScheduleSave();
            },
            DownloadsFolder = Interop.KnownFolders.GetDownloadsPath() is { } downloads && Directory.Exists(downloads) ? downloads : null,
            GreetingName = InformationState().GreetingName,
            CanChangeStartup = _startup.CanModify,
            InitialStartupEnabled = OnboardingFlowRules.InitialStartupEnabled(
                isMandatory, _updater.IsInstalled, startupStatus.Enabled, startupStatus.HasExistingChoice),
            UseAuthorLook = () => useAuthorLook = true,
            ApplyPreset = preset =>
            {
                _state.DesktopExperience.ActivePreset = preset;
                if (_desktopRuntimeStarted)
                {
                    ApplyLayoutPreset(_state.DesktopExperience);
                }
            },
            ApplyGlassMode = glass =>
            {
                _state.Style.Glass = glass;
                if (glass == GlassMode.Clear)
                {
                    DesktopStyleRules.ApplyRecommendedClearLook(_state.Style);
                }
                if (_desktopRuntimeStarted)
                {
                    ApplyGlass();
                    ApplyStyle();
                }
            },
            ApplyCleanDesktop = enabled =>
            {
                if (_desktopRuntimeStarted)
                {
                    if (_state.CleanDesktopEnabled != enabled)
                    {
                        _ = SetCleanDesktopAsync(enabled);
                    }
                }
                else
                {
                    _state.CleanDesktopEnabled = enabled;
                }
            },
            ReadTheme = ReadTheme,
            ImportTheme = ImportThemeAsync,
            ApplyGreetingName = name =>
            {
                var info = InformationState();
                info.GreetingName = name;
                if (_desktopRuntimeStarted)
                {
                    ApplyGreeting(name, info.Use24HourClock);
                }
            },
            ApplyCity = city =>
            {
                var info = InformationState();
                info.WeatherCity = city.DisplayName;
                info.WeatherLatitude = city.Latitude;
                info.WeatherLongitude = city.Longitude;
                if (_desktopRuntimeStarted)
                {
                    ApplyCity(city);
                }
            },
            DetectEntries = DetectStarterEntriesAsync,
            ApplyEntries = (apps, downloadsFolder) =>
            {
                foreach (var app in apps)
                {
                    DockPinRules.Pin(_state.Dock, app);
                }
                if (downloadsFolder is { } dl && Directory.Exists(dl))
                {
                    var box = _state.FileBoxes.FirstOrDefault();
                    if (box is null)
                    {
                        if (_desktopRuntimeStarted)
                        {
                            AddRootFileBox();
                            box = _state.FileBoxes[^1];
                        }
                        else
                        {
                            box = new FileBoxState { Title = "常用文件" };
                            _state.FileBoxes.Add(box);
                        }
                    }
                    var window = _windows.OfType<FileBoxWindow>().FirstOrDefault(candidate => candidate.State.Id == box.Id);
                    if (window is not null)
                    {
                        _ = window.AddNamedEntryAsync(dl, "下载");
                    }
                    else
                    {
                        FileMappingService.AddSystemEntry(box, dl, "下载");
                    }
                }
                if (_desktopRuntimeStarted)
                {
                    _dock.Apply();
                }
                SaveNow();
            },
            ApplyDesktopMode = mode =>
            {
                DesktopModeRules.Apply(
                    mode,
                    _state.Dock,
                    _state.Taskbar,
                    _state.TopBar,
                    _state.DesktopExperience,
                    updateInformationCards: !ScreenProfileAccessor.IsMultiScreenEnabled(_state),
                    supportsFullHide: TopBarWindow.CanShowTrayPanel);
                if (_desktopRuntimeStarted)
                {
                    _topBar.Apply();
                    _ = SyncTopBarDesktopIconsSuppressionAsync();
                    _dock.Apply();
                    ApplyDesktopExperience(_state.DesktopExperience);
                    RefreshInformationCardVisibility();
                    UpdateSamplingMode();
                    _ = ApplyTaskbarModeAsync();
                }
                SaveNow();
            },
            SetStartupEnabled = enabled => startupChangeFailed = !_startup.TrySetEnabled(enabled),
            Complete = () =>
            {
                if (!_desktopRuntimeStarted)
                {
                    ApplyGlass();
                    PrepareFirstLayout(useAuthorLook);
                    StartDesktopRuntime();
                    // Placed again now that the runtime has resolved the monitors. The guide counts as
                    // finished only once that is done, so an interrupted start shows it again.
                    _ = FinishFirstLayoutAsync(useAuthorLook);
                    _state.OnboardingCompleted = true;
                    SaveNow();
                }
                else
                {
                    if (useAuthorLook)
                    {
                        _ = ApplyAuthorLookAsync(hideTaskbar: true, hideDesktopIcons: _state.CleanDesktopEnabled);
                    }
                    _state.OnboardingCompleted = true;
                    SaveNow();
                    _settingsWindow?.RefreshDesktopExperience();
                    _settingsWindow?.RefreshDockSettings();
                    _settingsWindow?.RefreshTopBarSettings();
                    _settingsWindow?.RefreshTaskbarSettings();
                    _settingsWindow?.LoadStyle();
                    _settingsWindow?.LoadPrivacySettings(startupChangeFailed);
                }
                if (startupChangeFailed)
                {
                    _trayIcon.ShowBalloonTip(5000, "冰蓝桌面",
                        "未能更改开机启动设置。可在「通用设置 → 常规」重试。", TrayTipKind.Warning);
                }
            },
            ExitApp = Exit,
            ExitTrial = ExitInitialTrial,
            OpenSettings = () => OpenSettings()
        });
        _onboardingWindow = guide;
        guide.Closed += (_, _) =>
        {
            if (ReferenceEquals(_onboardingWindow, guide))
            {
                _onboardingWindow = null;
            }
        };
        guide.Show();
        guide.Activate();
    }

    private static async Task<IReadOnlyList<OnboardingEntry>> DetectStarterEntriesAsync()
    {
        var resolver = await Task.Run(ThemeAppResolver.Create);
        return AppSlotCatalog.StarterSlots
            .Select(slot =>
            {
                var binding = new ThemeAppBinding { Slot = slot };
                var app = AppSlotCatalog.CandidatesFor(slot)
                    .Select(candidate => resolver.Resolve(binding, candidate))
                    .FirstOrDefault(candidate => candidate is not null);
                return new OnboardingEntry(slot, app);
            })
            .ToArray();
    }
}
