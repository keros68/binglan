using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.Themes;
using BingLan.App.TopBar;
using BingLan.App.Tray;
using BingLan.Core.Dock;
using Microsoft.Win32;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator : IDisposable
{
    private static readonly DesktopComponentKind[] InformationComponentKinds =
    [
        DesktopComponentKind.TimeDate,
        DesktopComponentKind.Greeting,
        DesktopComponentKind.Weather,
        DesktopComponentKind.Performance,
        DesktopComponentKind.AudioVisualizer
    ];

    private readonly LocalStateStore _store;
    private readonly List<WidgetWindowBase> _windows = [];
    private readonly DispatcherTimer _saveTimer;
    private readonly TrayIconHost _trayIcon;
    private readonly WindowsPerformanceSamplingService _performanceSampler;
    private readonly WeatherService _weatherService;
    private readonly TopBarEnvironment _topBarEnvironment;
    private readonly CityLookupService _citySearchService;
    private readonly DockHost _dock;
    private readonly TopBarHost _topBar;
    private TrayOverflowController? _trayOverflow;
    private Task<string>? _closingTrayOverflow;
    private TrayExplorerInstance? _syncedTrayExplorer;
    private readonly HashSet<string> _syncedTrayRegisteredKeys = new(StringComparer.Ordinal);
    private Task<(uint Pid, bool? HasChevron, long? Start)>? _hiddenTrayProbe;
    private uint _hiddenTrayProbePid;
    private readonly TaskbarAdapter _taskbar;
    private readonly TaskbarFullHideController _taskbarFullHide = new();
    private readonly ScheduledShutdownService _scheduledShutdown = new();
    private readonly PowerActionService _powerActions = new();
    private readonly SemaphoreSlim _taskbarModeGate = new(1, 1);
    private readonly bool _interactiveQa;
    private bool _taskbarSettingsReady;
    private bool _fullHideAvailable;
    private bool _fullHideFailed;
    private int _fullHideTransientFailures;
    private bool _fullHideRecoveryPending = true;
    private int _fullHideRequest;
    private string? _fullHideProblem;
    private readonly CleanDesktopAdapter _cleanDesktop;
    private readonly TaskbarCornerReveal _cornerReveal = new();
    private readonly TaskbarMinimizeFocusGuard _taskbarMinimizeFocusGuard;
    private readonly DockIconStore _iconStore;
    private readonly AppUpdater _updater;
    private TrayMenuItem? _updateMenuItem;
    private TrayMenuItem? _elevatedModeMenuItem;
    private TrayMenuItem? _launcherMenuItem;
    private TrayMenuItem? _peekMenuItem;
    private Action? _balloonClicked;
    private IReadOnlyDictionary<string, byte[]> _pendingThemeIcons = new Dictionary<string, byte[]>();
    private readonly SemaphoreSlim _cleanDesktopGate = new(1, 1);
    private bool _cleanDesktopRecovered;
    private bool _cleanDesktopRestoreFailed;
    private readonly StartupRegistration _startup;
    private readonly FullScreenWatcher _fullScreenWatcher = new();
    private readonly DesktopSurfaceWatcher _desktopSurfaceWatcher;
    private readonly DesktopIconsVisibilityWatcher _desktopIconsWatcher;
    private int _desktopIconsSyncVersion;
    private int _desktopIconsConsecutiveUnknowns;
    private readonly DesktopBlankHitTester _desktopBlankHitTester = new();
    private DesktopDoubleClickWatcher? _doubleClickWatcher;
    private bool _isHandlingDesktopDoubleClick;
    private readonly GlobalHotkeyHost _hotkeys;
    private readonly DesktopPeekController _peek;
    private readonly FileBoxEdgeDockController _edgeDock;
    private readonly FileMappingWatchService _mappingWatcher;
    private readonly FolderViewWatchService _folderViewWatcher;
    private readonly List<WidgetWindowBase> _windowsHiddenFromTray = [];
    private TrayMenuItem? _toggleDesktopMenuItem;
    private TrayMenuItem? _gameModeMenuItem;
    private string _trayBaseText = "冰蓝桌面";
    internal GameModeStatus GameMode { get; private set; }
    private bool IsManualGameMode => GameMode == GameModeStatus.Manual;
    private bool IsGameModeActive => GameMode is GameModeStatus.Manual or GameModeStatus.Automatic;
    private bool _deferredGameModeTaskbarRestore;
    private int _gameModeTransitionGeneration;
    private DispatcherTimer? _displayLayoutDebounceTimer;
    private bool _pendingDisplayLayoutSync;
    private int _displayLayoutGeneration;
    private string _displayLayoutCandidate = string.Empty;
    private int _emptyLayoutRetries;
    private string _lastDisplayTopologyKey = string.Empty;
    private bool _desktopHidden;
    private bool _temporaryNativeDesktopActive;
    private bool _widgetsHiddenByNativeToggle;
    private int _desktopToggleVersion;
    private int _nativeToggleVersion;
    private bool _saveFailureShown;
    private Task<Exception?>? _deferredSave;
    private readonly string[] _launchArguments;
    private readonly bool _showOnboarding;
    private bool _isHostUnexpectedlyElevated;
    private bool _restartingUnelevated;
    private AppState _state;
    private DesktopStyleState _lastAppliedStyle;
    private SettingsWindow? _settingsWindow;
    private OnboardingWindow? _onboardingWindow;
    private bool _desktopRuntimeStarted;
    private bool _isExiting;
    private bool _exitRequested;
    private bool _sessionEndingPending;
    private bool _sessionEndedHandled;
    private bool _isOrganizingDesktop;
    private bool _isApplyingDesktopExperience;
    private bool _isApplyingTaskbar;
    private bool _isSweepingGoneMappings;
    private bool _sweepGoneAgain;
    private int _fileBoxAutomationRevision;

    public WidgetCoordinator(
        bool interactiveQa = false,
        string? dataDirectory = null,
        bool showOnboarding = false)
    {
        _showOnboarding = showOnboarding;
        _interactiveQa = interactiveQa;
        _isHostUnexpectedlyElevated = EvaluateHostUnexpectedlyElevated();
        _launchArguments = interactiveQa ? ["--interactive-qa"] : [];
        _startup = new StartupRegistration(
            Environment.ProcessPath ?? string.Empty,
            canModify: dataDirectory is null && Environment.ProcessPath is not null);
        _store = new LocalStateStore(dataDirectory, preloadBackupInBackground: true);
        _state = _store.Load();
        _lastAppliedStyle = _state.Style.Clone();
        _performanceSampler = new WindowsPerformanceSamplingService();
        _weatherService = new WeatherService();
        _citySearchService = new CityLookupService();
        _mappingWatcher = new FileMappingWatchService(SweepGoneFileMappings, ImportNewDesktopEntries);
        _folderViewWatcher = new FolderViewWatchService(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        _folderViewWatcher.FolderChanged += RefreshFolderBoxes;
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveTimer.Tick += (_, _) => SaveDeferred();
        _trayIcon = BuildTrayIcon(interactiveQa);
        _desktopSurfaceWatcher = new DesktopSurfaceWatcher(GetDesktopProtectedHandles);
        _desktopIconsWatcher = new DesktopIconsVisibilityWatcher(dispatcher: Dispatcher.CurrentDispatcher);
        _desktopIconsWatcher.VisibilityMaybeChanged += () => _ = SyncTopBarDesktopIconsSuppressionAsync();
        _hotkeys = new GlobalHotkeyHost();
        _hotkeys.HotkeyPressed += OnGlobalHotkeyPressed;
        _peek = new DesktopPeekController(ReturnPeekedFileBoxes, ReturnSingleFileBoxToDesktop);
        _edgeDock = new FileBoxEdgeDockController(_peek, _windows, ScheduleSave, GetFileBoxOwnerDeviceName);
        var isInstalled = _startup.CanModify && AppUninstaller.Find(Environment.ProcessPath) is not null;
        _updater = new AppUpdater(
            _state.Updates, AppVersion, ScheduleSave, ExitAsync, isInstalled, canAutoCheck: dataDirectory is null);
        _updater.ReleaseFound += OnReleaseFound;
        _iconStore = new DockIconStore(Path.Combine(_store.DataDirectory, "icons"));
        DockAppResolver.IconStore = _iconStore;
        ApplyStyleSettings();
        _dock = new DockHost(
            _state.Dock,
            _state.Style,
            () =>
            {
                ScheduleSave();
                _settingsWindow?.RefreshDockSettings();
                NotifyMultiScreenUiChanged();
            },
            () => OpenSettings("Dock"),
            message => _trayIcon.ShowBalloonTip(
                3000,
                "冰蓝 Dock",
                message,
                TrayTipKind.Info));
        _dock.IsInteractiveQa = interactiveQa;
        _dock.AppSettingsRequested += OpenSettings;
        _dock.LauncherRequested += ToggleLauncherPanel;
        _dock.IsLauncherEnabled = () => _state.LauncherEnabled;
        _dock.ControlCenterServices = new DockControlCenterServices(this);
        _dock.PerformanceSampler = _performanceSampler;
        _dock.Applied += () =>
        {
            _topBarEnvironment.UpdateMediaService();
            UpdateSamplingMode();
        };
        _dock.ReadFileBoxes = ReadLauncherFileBoxes;
        _dock.SendToFileBox = SendLauncherPathToFileBoxAsync;
        _dock.ReadScreenPreferences = ReadScreenSurfacePreferences;
        _dock.GetOrCreateScreenPreferences = GetOrCreateScreenSurfacePreferences;
        _dock.ShellRecovered += _desktopSurfaceWatcher.ScheduleCheck;
        _dock.ExplorerNotified += _cornerReveal.ScheduleZOrderCheck;
        _dock.ShowDesktopTriggered += _desktopSurfaceWatcher.ScheduleToggleDesktopCheck;
        _taskbar = new TaskbarAdapter(TaskbarCheckpointPath(_store.DataDirectory));
        _taskbarMinimizeFocusGuard = new TaskbarMinimizeFocusGuard(
            Dispatcher.CurrentDispatcher,
            () => _dock.HasAttention,
            () => _taskbarFullHide.IsActive);
        _taskbar.StatusChanged += OnTaskbarStatusChanged;
        _taskbarFullHide.Failed += OnTaskbarFullHideFailed;
        _taskbarFullHide.Restored += () => _ = ApplyTaskbarModeAsync();
        _taskbarFullHide.EdgeBlockingChanged += _cornerReveal.SetFullHideBlocking;
        _taskbarFullHide.SwitchRevealChanged += () => _dock.RefreshForegroundStates();
        ShellSurfaceService.PrepareTaskbar = _taskbarFullHide.RevealAsync;
        ShellSurfaceService.PrepareQuickLinkMenu = _taskbarFullHide.PrepareQuickLinkMenuAsync;
        ShellSurfaceService.PrepareStartMenu = _taskbarFullHide.PrepareStartMenuAsync;
        ShellSurfaceService.PrepareNativeTrayOverflow = _taskbarFullHide.PrepareNativeTrayOverflowAsync;
        ShellSurfaceService.PrepareHiddenTaskbarInput = _taskbarFullHide.PrepareHiddenInputAsync;
        _taskbar.AutoHideTakenOver += () =>
        {
            _state.Taskbar.Mode = TaskbarMode.SystemDefault;
            ScheduleSave();
            _settingsWindow?.RefreshTaskbarSettings();
        };
        _topBarEnvironment = new TopBarEnvironment(this);
        _topBar = new TopBarHost(
            _state.TopBar,
            _state.Style,
            _topBarEnvironment,
            _performanceSampler,
            message => _trayIcon.ShowBalloonTip(
                3000,
                "顶端信息条",
                message,
                TrayTipKind.Info));
        _topBar.ShellRecovered += _desktopSurfaceWatcher.ScheduleCheck;
        _topBar.ShellRecovered += _desktopIconsWatcher.Rebind;
        _topBar.ShellRecovered += RetryInitialTaskbarRecovery;
        _topBar.AvailabilityChanged += SyncTaskbarWithTopBar;
        _dock.ResolvePanelForeground = current => ResolveLauncherForeground(_topBar.ResolveTrayPanelForeground(current));
        _topBar.ExplorerNotified += _cornerReveal.ScheduleZOrderCheck;
        _topBar.ReadScreenPreferences = ReadScreenSurfacePreferences;
        _scheduledShutdown.Changed += () =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!_isExiting) _topBar.RefreshSystemModules();
            });
        _dock.ResolveTopBarReservedBottomPx = _topBar.GetReservedBottomForMonitor;
        _topBar.ResolveBottomDockTop = _dock.GetBottomDockTopForMonitor;
        _dock.TryOpenTrayForApplication = monitor => TryOpenTrayForApplication(monitor);
        _dock.TryOpenTrayWithAttention = TryOpenTrayForApplication;
        _dock.CanRevealHiddenTaskbar = () => _taskbarFullHide.IsActive;
        _dock.IsTemporaryTaskbarRevealActive = () => _taskbarFullHide.IsTemporarySwitchRevealActive;
        _dock.TryRevealHiddenTaskbarAsync = monitor => _taskbarFullHide.RevealTemporarilyForSwitchAsync(monitor);
        StartupLog.Open(_store.DataDirectory);
        RuntimeDiagnostics.Open(_store.DataDirectory);
        UiDiagnostics.Start(
            Dispatcher.CurrentDispatcher,
            _store.DataDirectory,
            trackOperations: UiDiagnostics.ShouldTrackOperations(
                Environment.GetEnvironmentVariable("BINGLAN_DIAG_HOOKS"),
                App.CurrentHasPreviewMarker));
        _cleanDesktop = new CleanDesktopAdapter(
            CleanDesktopCheckpointPath(_store.DataDirectory),
            disableShellMutations: interactiveQa);
        _cleanDesktop.TakenOver += () =>
        {
            SetCleanDesktopPreference(false);
            _settingsWindow?.RefreshCleanDesktopSettings();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        };
    }

    public static string TaskbarCheckpointPath(string dataDirectory) =>
        Path.Combine(dataDirectory, "taskbar-recovery.json");

    public static string CleanDesktopCheckpointPath(string dataDirectory) =>
        Path.Combine(dataDirectory, "desktop-icons-recovery.json");

    public void Start()
    {
        _startup.UpgradeLegacyCommandIfEnabled();
        _trayIcon.Visible = true;
        // Leaving high contrast puts the default row surface back; the material's one returns.
        AccessibilityThemeManager.HighContrastChanged += OnHighContrastChanged;
        _lastDisplayTopologyKey = ReadDisplayTopologyKey();
        _fullScreenWatcher.Changed += OnFullScreenWatcherChanged;
        _cornerReveal.Raised += () => _dock.EnsureAboveDesktop();
        _taskbar.ExplorerRestarted += () =>
        {
            ClearProcessIconCachesOnExplorerRestart();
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

    private void StartDesktopRuntime()
    {
        if (_desktopRuntimeStarted)
        {
            return;
        }
        _desktopRuntimeStarted = true;
        _cardRuntimeStarted = true;
        EnsureUnclaimedDesktopBox();
        SyncMultiScreenRuntime();
        ApplyDisplayRecovery();
        WindowScreenRecovery.SettleLayout();
        // Catches offline deletions and populates the desktop view before live watcher updates.
        ApplyFileBoxAutomation();
        var startupTask = StartShellModulesAsync();
        if (!_interactiveQa)
        {
            _ = UpdateStartupConfirmation.ConfirmAsync(Environment.GetCommandLineArgs(), startupTask, () => _isExiting);
        }
        startupTask.ContinueWith(
            task => StartupLog.Write($"启动未完成：{task.Exception?.GetBaseException().Message}"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        _fullScreenWatcher.Start();
        _edgeDock.ApplyAll();
        _desktopSurfaceWatcher.Changed += OnDesktopSurfaceChanged;
        _desktopSurfaceWatcher.Start();
        _taskbarMinimizeFocusGuard.Start();
        SyncGlobalHotkeys();
        // Display changes re-present the dock and cards, so they are only watched once the desktop runs.
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        WindowScreenRecovery.LayoutChanged += OnDisplayLayoutChanged;
        SaveNow();
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            () => UpdateLegacyRootNotice(allowAutoShow: true));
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

    private DateTime _lastFailureNotice;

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

    // Started within this long after Windows started counts as starting at logon.
    private static readonly TimeSpan LogonWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan EarlyLogonWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LogonSettleDelay = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ExplorerWaitLimit = TimeSpan.FromSeconds(30);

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
        var guide = new OnboardingWindow(new OnboardingActions
        {
            IsMandatory = isMandatory,
            InitialDesktopMode = initialMode,
            InitialGlassMode = _state.Style.Glass,
            InitialCleanDesktop = _state.CleanDesktopEnabled,
            CanCleanDesktop = IsCleanDesktopAvailable(),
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
            InitialStartupEnabled = !_startup.CanModify || _startup.IsEnabled() || isMandatory,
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
                    updateInformationCards: !ScreenProfileAccessor.IsMultiScreenEnabled(_state));
                if (!TopBarWindow.CanShowTrayPanel) _state.Taskbar.FullHide = false;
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
            SetStartupEnabled = _startup.SetEnabled,
            Complete = () =>
            {
                if (!_desktopRuntimeStarted)
                {
                    ApplyGlass();
                    StartDesktopRuntime();
                    // The guide only records the chosen preset; its card positions need the
                    // monitors the runtime has just resolved. The guide counts as finished
                    // only once they are in place, so an interrupted start shows it again.
                    ApplyLayoutPreset(_state.DesktopExperience);
                    _state.OnboardingCompleted = true;
                    SaveNow();
                }
                else
                {
                    _state.OnboardingCompleted = true;
                    SaveNow();
                    _settingsWindow?.RefreshDesktopExperience();
                    _settingsWindow?.RefreshDockSettings();
                    _settingsWindow?.RefreshTopBarSettings();
                    _settingsWindow?.RefreshTaskbarSettings();
                    _settingsWindow?.LoadStyle();
                }
            },
            ExitApp = Exit,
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

    private void UpdateSamplingMode()
    {
        foreach (var window in _windows.OfType<InformationWidgetWindow>())
        {
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        }

        var hasVisiblePerformanceCard = !_desktopHidden
            && !_sessionLocked
            && _windows.OfType<InformationWidgetWindow>().Any(window =>
                window.IsVisible
                && window.ComponentKind is null or DesktopComponentKind.Performance);
        var hasTopBarPerformance = _topBar.HasWindow
            && !_sessionLocked
            && !IsManualGameMode
            && TopBarRules.IsModuleOn(_state.TopBar.Modules, TopBarModuleKind.Performance);
        var hasDockPerformance = _dock.HasWindows
            && !_sessionLocked
            && !IsManualGameMode
            && BingLan.Core.Dock.DockWidgetRules.NeedsPerformance(_state.Dock);
        if (hasVisiblePerformanceCard || hasTopBarPerformance || hasDockPerformance)
        {
            if (!_performanceSampler.IsRunning)
            {
                _performanceSampler.Start();
            }
            _performanceSampler.SetMode(PerformanceSamplingRules.ResolveMode(
                _fullScreenWatcher.IsFullScreenInFront || IsGameModeActive,
                false));
            return;
        }
        _performanceSampler.Stop();
    }

    /// <summary>
    /// Per-monitor audio spectrum suspension policy:
    /// 1. Manual game mode or any foreground opaque true full-screen surface suspends globally to
    ///    protect full-screen game/video frame pacing.
    /// 2. Otherwise, suspend only when THIS spectrum window's own monitor is covered by an opaque
    ///    full-monitor foreground window (e.g. an opaque maximized app when the taskbar is hidden)
    ///    or an unobstructed visible game-like full-screen surface. A maximized window on another
    ///    monitor, or a transparent/tool/translucent overlay (even full-monitor and unmaximized),
    ///    never blanks the bars.
    /// </summary>
    private bool ShouldSuspendAudioSpectrum(InformationWidgetWindow window)
    {
        if (window.ComponentKind != DesktopComponentKind.AudioVisualizer)
        {
            return false;
        }
        if (_sessionLocked)
        {
            return true;
        }

        var monitorHandle = window.WindowHandle is var handle && handle != 0
            ? DockNativeMethods.MonitorFromWindow(handle, DockNativeMethods.MonitorDefaultToNearest)
            : 0;
        return DesktopExperienceRules.ShouldSuspendAudioSpectrum(
            IsManualGameMode,
            _fullScreenWatcher.IsOpaqueTrueFullScreenInFront,
            monitorHandle,
            _fullScreenWatcher.OpaqueFullScreenMonitorHandle,
            monitorHandle != 0 && _fullScreenWatcher.IsGameLikeFullScreenOnMonitor(monitorHandle));
    }

    private void ApplyInitialAudioSpectrumSuspension(InformationWidgetWindow window)
    {
        if (window.ComponentKind != DesktopComponentKind.AudioVisualizer)
        {
            return;
        }

        window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        window.SourceInitialized += (_, _) =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        window.DragCompleted += _ =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        window.LocationChanged += (_, _) =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
    }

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

        if (!HasVisibleFullScreen
            && _pendingDisplayLayoutSync
            && !IsManualGameMode)
        {
            _pendingDisplayLayoutSync = false;
            OnDisplayLayoutChanged();
        }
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

    private bool _sessionLocked;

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

    private void ExecuteDisplayLayoutChanged()
    {
        _displayLayoutDebounceTimer?.Stop();
        if (_isExiting)
        {
            return;
        }

        _fullScreenWatcher.RefreshNow();
        var currentTopology = ReadDisplayTopologyKey();
        var topologyChanged = !string.IsNullOrEmpty(_lastDisplayTopologyKey)
            && !string.Equals(currentTopology, _lastDisplayTopologyKey, StringComparison.Ordinal);
        if (FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(
                IsManualGameMode,
                HasVisibleFullScreen,
                topologyChanged))
        {
            _pendingDisplayLayoutSync = true;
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

                _fullScreenWatcher.RefreshNow();
                var liveTopology = ReadDisplayTopologyKey();
                var liveTopologyChanged = !string.IsNullOrEmpty(_lastDisplayTopologyKey)
                    && !string.Equals(liveTopology, _lastDisplayTopologyKey, StringComparison.Ordinal);
                if (FullScreenAvoidanceRules.ShouldDeferDisplayLayoutChange(
                        IsManualGameMode,
                        HasVisibleFullScreen,
                        liveTopologyChanged))
                {
                    _pendingDisplayLayoutSync = true;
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
                if (window.IsVisible || _windowsHiddenFromTray.Contains(window))
                {
                    settled.Add(window);
                }
            }
            else
            {
                if (window.IsVisible || _windowsHiddenFromTray.Contains(window))
                {
                    arrivals.Add((window, GetWindowPlacement(window)));
                }
                else
                {
                    WindowScreenRecovery.EnsureOnScreen(window);
                }
            }
        }
        WindowScreenRecovery.GatherOnArrival(arrivals, settled);
    }

    private void ToggleDesktop()
    {
        _desktopToggleVersion++;
        if (_desktopHidden)
        {
            _desktopHidden = false;
            foreach (var window in _windowsHiddenFromTray.Where(_windows.Contains)
                         .Where(window => window is not FileBoxWindow { IsUnclaimedDesktop: true }))
            {
                if (IsSecondaryWindow(window))
                {
                    window.Show();
                }
                else
                {
                    ShowRootWindow(window);
                }
            }
            _windowsHiddenFromTray.Clear();
            SyncMultiScreenRuntime();
        }
        else
        {
            _windowsHiddenFromTray.Clear();
            foreach (var window in _windows.Where(window => window.IsVisible).ToList())
            {
                _windowsHiddenFromTray.Add(window);
                window.HideFromApp();
            }
            _desktopHidden = true;
        }

        if (_toggleDesktopMenuItem is not null)
        {
            _toggleDesktopMenuItem.Text = _desktopHidden ? "显示桌面组件" : "隐藏桌面组件";
        }
        SyncUnclaimedDesktopWindow();
        _topBarEnvironment.UpdatePeripheralBatterySource();
        if (!_desktopHidden)
        {
            _topBarEnvironment.RefreshPeripheralBatteryIfDue();
        }
        UpdateSamplingMode();
    }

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
            _launcherPanel?.Dismiss(restoreForeground: false);
            if (_peek.IsActive)
            {
                _peek.End(restoreForeground: false);
            }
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
        _topBarEnvironment.UpdateMediaService();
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
            SyncTaskbarWithTopBar();
            if (_pendingDisplayLayoutSync && !HasVisibleFullScreen)
            {
                _pendingDisplayLayoutSync = false;
                OnDisplayLayoutChanged();
            }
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

    private bool IsPrimaryTodo(TodoWidgetState state) =>
        ScreenProfileAccessor.GetPrimaryTodoId(_state, screenKey: null) == state.Id;

    private TodoWidgetWindow CreateTodoWindow(TodoWidgetState state)
    {
        SanitizeRootPlacement(state.Placement);
        var window = new TodoWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.TodoWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        if (IsPrimaryTodo(state))
        {
            var component = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
            CopyTodoLookFromComponent(state, component);
            ApplyTodoComponent(window, component);
        }
        Wire(window);
        _windows.Add(window);
        return window;
    }

    private TodoWidgetWindow ShowTodo(TodoWidgetState state)
    {
        var window = CreateTodoWindow(state);
        ShowRootWindow(window);
        return window;
    }

    // The primary todo card follows the built-in Todo component; extra todo cards start
    // with the component's look and keep their own settings afterwards.
    private static void ApplyTodoComponent(TodoWidgetWindow window, DesktopComponentState component)
    {
        window.SetWidgetBackgroundColor(component.Appearance.BackgroundColor);
        window.SetWidgetBackgroundOpacity(component.Appearance.BackgroundOpacity);
        window.SetWidgetHeaderColor(component.Appearance.HeaderColor);
        window.SetWidgetHeaderOpacity(component.Appearance.HeaderOpacity);
        window.SetWidgetTextColor(component.Appearance.TextColor);
        window.SetContentFontScale(component.FontScale);
        window.SetContentFontFamily(component.FontFamily);
        window.WidgetCornerRadius = component.CornerRadius;
    }

    private static void CopyTodoLookFromComponent(TodoWidgetState target, DesktopComponentState component)
    {
        target.Appearance.BackgroundColor = component.Appearance.BackgroundColor;
        target.Appearance.BackgroundOpacity = component.Appearance.BackgroundOpacity;
        target.Appearance.HeaderColor = component.Appearance.HeaderColor;
        target.Appearance.HeaderOpacity = component.Appearance.HeaderOpacity;
        target.Appearance.TextColor = component.Appearance.TextColor;
        target.Appearance.TitleFontFamily = component.Appearance.TitleFontFamily;
        target.Appearance.TitleFontBold = component.Appearance.TitleFontBold;
        target.Appearance.TitleFontItalic = component.Appearance.TitleFontItalic;
        target.CornerRadius = component.CornerRadius;
        target.FontScale = component.FontScale;
        target.FontFamily = component.FontFamily;
    }

    private static void SyncComponentFromTodo(DesktopComponentState component, TodoWidgetState source)
    {
        component.Placement = new WindowPlacement
        {
            Left = source.Placement.Left,
            Top = source.Placement.Top,
            Width = source.Placement.Width,
            Height = source.Placement.Height,
            DisplayLayouts = (source.Placement.DisplayLayouts ?? [])
                .Select(entry => new DisplayLayoutPlacement
                {
                    Layout = entry.Layout,
                    Left = entry.Left,
                    Top = entry.Top,
                    Right = entry.Right,
                    Bottom = entry.Bottom
                })
                .ToList()
        };
        component.IsLocked = source.IsLocked;
        component.Appearance.BackgroundColor = source.Appearance.BackgroundColor;
        component.Appearance.BackgroundOpacity = source.Appearance.BackgroundOpacity;
        component.Appearance.HeaderColor = source.Appearance.HeaderColor;
        component.Appearance.HeaderOpacity = source.Appearance.HeaderOpacity;
        component.Appearance.TextColor = source.Appearance.TextColor;
        component.Appearance.TitleFontFamily = source.Appearance.TitleFontFamily;
        component.Appearance.TitleFontBold = source.Appearance.TitleFontBold;
        component.Appearance.TitleFontItalic = source.Appearance.TitleFontItalic;
        component.CornerRadius = source.CornerRadius;
        component.FontScale = source.FontScale;
        component.FontFamily = source.FontFamily;
    }

    private FileBoxWindow ShowFileBox(FileBoxState state) => ShowFileBoxGroup([state]);

    private void ShowNote(NoteWidgetState state)
    {
        SanitizeRootPlacement(state.Placement);
        var window = new NoteWidgetWindow(state)
        {
            ShowInTaskbar = false
        };
        window.SameKindOtherTitles = () => _state.NoteWidgets
            .Where(other => other.Id != state.Id)
            .Select(other => other.Title);
        Wire(window);
        _windows.Add(window);
        if (!state.IsHidden)
        {
            ShowRootWindow(window);
        }
    }

    private InformationWidgetWindow CreateInformationWindow(
        InformationWidgetState state,
        DesktopComponentKind componentKind)
    {
        var component = _state.DesktopExperience.GetComponent(componentKind);
        SanitizeRootPlacement(component.Placement);
        var window = new InformationWidgetWindow(
            state,
            _performanceSampler,
            _weatherService,
            _state.DesktopExperience,
            componentKind)
        {
            ShowInTaskbar = false,
            TodoMarksSource = SummarizeTodoMarks
        };
        ApplyInitialAudioSpectrumSuspension(window);
        Wire(window);
        _windows.Add(window);
        return window;
    }

    /// <summary>To-do days for the time card's calendar tiles, summed across every to-do card.</summary>
    private TodoCalendarMarks SummarizeTodoMarks(DateTime from, DateTime to) =>
        TodoCalendarRules.Summarize(_state.TodoWidgets, DateTime.Today, from, to);

    private InformationWidgetWindow ShowInformation(
        InformationWidgetState state,
        DesktopComponentKind componentKind)
    {
        var component = _state.DesktopExperience.GetComponent(componentKind);
        var window = CreateInformationWindow(state, componentKind);
        window.ApplyPlacement(component.Placement, component.IsLocked);
        ShowRootWindow(window);
        return window;
    }

    private void Wire(WidgetWindowBase window)
    {
        window.ApplyStyle(_state.Style);
        window.HeaderToolsOnHover = _state.HeaderToolsOnHover;
        if (window is FocusWidgetWindow focusWindow)
        {
            WireFocusWindow(focusWindow);
        }
        // A card that appears while the desktop is shown would be covered by the
        // raised desktop surface; lift it with the others.
        window.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                if (_desktopSurfaceWatcher.IsDesktopShown)
                {
                    PlaceCardAboveShellDesktop(window);
                }
                else
                {
                    window.ReturnBelowOrdinaryWindows();
                }
            }
        };
        window.ContentRendered += (_, _) =>
        {
            if (_desktopSurfaceWatcher.IsDesktopShown && window.IsVisible)
            {
                PlaceCardAboveShellDesktop(window);
            }
        };
        window.ShellRecovered += recovered =>
        {
            if (_desktopSurfaceWatcher.IsDesktopShown && recovered.IsVisible)
            {
                PlaceCardAboveShellDesktop(recovered);
            }
            _desktopSurfaceWatcher.ScheduleCheck();
        };
        window.WidgetChanged += OnWindowStateChanged;
        window.PlacementCommittedDuringRecovery += RememberUserPlacement;
        window.DragCompleted += OnWindowDragCompleted;
        window.Selected += selected =>
        {
            foreach (var candidate in _windows)
            {
                candidate.ApplySelection(ReferenceEquals(candidate, selected));
            }
            RefreshFileBoxOverlapOcclusion();
        };
        if (window is not FileBoxWindow)
        {
            window.SelectionChanged += (_, isSelected) =>
            {
                if (!isSelected)
                {
                    RefreshFileBoxOverlapOcclusion();
                }
            };
            window.IsKeyboardFocusWithinChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.LocationChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.SizeChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.IsVisibleChanged += (_, _) => RefreshFileBoxOverlapOcclusion();
            window.Closed += (_, _) => RefreshFileBoxOverlapOcclusion();
        }
        window.OrganizeDesktopRequested += () =>
            _ = window is FileBoxWindow fileBox ? OrganizeFromBoxAsync(fileBox) : OrganizeDesktopAsync();
        window.OpenAppSettingsRequested += OpenSettings;
        window.DeleteRequested += DeleteWidget;
        window.ExitRequested += Exit;
        window.NewWidgetRequested += kind => RunWhenDesktopReady(() =>
        {
            // 每屏独立桌面下，从副屏卡片新建的卡片留在那块屏上。
            if (_multiScreen?.TryGetScreenKey(window) is { } screenKey
                && _multiScreen.AddWidgetOnScreen(screenKey, kind) is not null)
            {
                return;
            }
            switch (kind)
            {
                case NewWidgetKind.Note:
                    AddNote();
                    break;
                case NewWidgetKind.FileBox:
                    AddFileBox();
                    break;
                default:
                    AddTodo();
                    break;
            }
        });
        window.MarqueeFileBoxRequested += () => RunWhenDesktopReady(StartMarqueeFileBox);
    }

    private IReadOnlyList<nint> GetDesktopProtectedHandles()
    {
        var handles = new List<nint>(_windows.Count + 4);
        foreach (var window in _windows)
        {
            if (window.IsVisible && window.WindowHandle is var handle && handle != 0)
            {
                handles.Add(handle);
            }
        }
        if (_topBar is not null)
        {
            handles.AddRange(_topBar.ActiveDesktopHandles());
        }
        if (_dock is not null)
        {
            handles.AddRange(_dock.ActiveDesktopHandles());
        }
        return handles;
    }

    /// <summary>
    /// The shell just showed or stopped showing the desktop. While it is shown, the
    /// raised desktop surface (<c>WorkerW</c> or <c>Progman</c>) would cover desktop
    /// cards and bars behind the wallpaper. Cards are lifted within the desktop
    /// surface's band, and TopBar/Dock re-assert their own layers.
    /// </summary>
    private void OnDesktopSurfaceChanged()
    {
        if (_peek.IsActive)
        {
            _peek.End(restoreForeground: false);
        }
        _edgeDock.CollapseAllExpanded();
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            SyncUnclaimedDesktopWindow();
            var slot = RaiseCardsAboveDesktop();
            _topBar.SetDesktopShown(true, slot, _desktopSurfaceWatcher.IsTopmostLayerRequired);
            _cornerReveal.Raise();
            _dock.EnsureAboveDesktop();
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows(_windows);
        _topBar.SetDesktopShown(false, 0, topmost: false);
        SyncUnclaimedDesktopWindow();
    }

    private nint RaiseCardsAboveDesktop()
    {
        // Start directly above the wallpaper, then stack the cards in their layout order.
        var slot = FindCardRaiseSlot();
        foreach (var window in _windows.Where(window => window.IsVisible))
        {
            window.RaiseAboveDesktop(slot, _desktopSurfaceWatcher.IsTopmostLayerRequired, keepDesktopOrder: true);
            var handle = window.WindowHandle;
            if (slot != DockNativeMethods.HwndBottom && handle != 0)
            {
                slot = handle;
            }
        }
        return slot;
    }

    private void PlaceCardAboveShellDesktop(WidgetWindowBase window) =>
        window.RaiseAboveDesktop(FindCardRaiseSlot(), _desktopSurfaceWatcher.IsTopmostLayerRequired, keepDesktopOrder: true);

    private nint FindCardRaiseSlot()
    {
        var desktopSurface = DesktopSurfaceWatcher.FindDesktopSurfaceWindow(out _);
        return NativeMethods.GetWindowAboveInBand(desktopSurface, _desktopSurfaceWatcher.IsTopmostLayerRequired);
    }

    private void OnWindowDragCompleted(WidgetWindowBase window)
    {
        var pendingEdgeDock = _pendingEdgeDockRelease;
        if (pendingEdgeDock is { } pending && ReferenceEquals(pending.Box, window))
        {
            _pendingEdgeDockRelease = null;
        }
        else
        {
            pendingEdgeDock = null;
        }

        if (_isApplyingDesktopExperience || window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        if (_multiScreen?.ReconcileWindowScreenAfterMove(window) == true)
        {
            Capture(window);
            ScheduleSave();
        }

        if (pendingEdgeDock is { } edgeDockCandidate
            && !edgeDockCandidate.Box.IsClosingOrClosed
            && _windows.Contains(edgeDockCandidate.Box))
        {
            _edgeDock.TryDockOnDragRelease(
                edgeDockCandidate.Box,
                edgeDockCandidate.CursorX,
                edgeDockCandidate.CursorY);
        }

        RefreshFileBoxOverlapOcclusion();
    }

    private void OnWindowStateChanged(WidgetWindowBase window)
    {
        if (_isApplyingDesktopExperience || window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        Capture(window);
        ScheduleSave();
        if (window is TodoWidgetWindow)
        {
            _topBar.RefreshTodoSummary();
            foreach (var information in _windows.OfType<InformationWidgetWindow>())
            {
                information.RefreshTodoMarks();
            }
        }
        if (window is FileBoxWindow { IsUnclaimedDesktop: true } view)
        {
            UnclaimedDesktopRules.PruneDismissedPaths(_state, view.State);
            SyncUnclaimedDesktopWindow(delayEmptyClose: true);
        }
        else if (window is FileBoxWindow && UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            // Box membership changed; keep the watched folders and the gone sweep current.
            _mappingWatcher.RequestSweep();
        }
    }

    private void Capture(WidgetWindowBase window)
    {
        if (window.IsClosingOrClosed || !_windows.Contains(window))
        {
            return;
        }

        if (_multiScreen?.TryCaptureSecondaryWindow(window) == true)
        {
            return;
        }

        if (IsModelOwnedBySecondaryScreen(window))
        {
            return;
        }

        var independent = ScreenProfileAccessor.IsMultiScreenEnabled(_state);
        var transitioning = independent && WindowScreenRecovery.IsLayoutTransitioning();
        if (transitioning)
        {
            WindowScreenRecovery.NotifyLayoutChangedIfNeeded();
        }
        using var suppressPlacement = independent
            && (_rootMonitor is null || transitioning
                || !MonitorIdentityResolver.IsDeviceConnected(_rootMonitor.DeviceName))
            ? window.SuppressPlacementCapture()
            : null;
        switch (window)
        {
            case TodoWidgetWindow todo:
                todo.CaptureState();
                if (IsPrimaryTodo(todo.State))
                {
                    var component = _state.DesktopExperience
                        .GetComponent(DesktopComponentKind.Todo);
                    component.Placement = todo.State.Placement;
                    component.IsLocked = todo.State.IsLocked;
                }
                break;
            case NoteWidgetWindow note:
                note.CaptureState();
                break;
            case InformationWidgetWindow information:
                information.CaptureState();
                if (information.ComponentKind is { } kind)
                {
                    var component = _state.DesktopExperience.GetComponent(kind);
                    information.CopyPlacementTo(component.Placement);
                    component.IsLocked = information.IsWidgetLocked;
                }
                break;
            case FileBoxWindow box:
                box.CaptureState();
                break;
            case QuickPlacesWindow places:
                var quick = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
                places.CopyPlacementTo(quick.Placement);
                quick.IsLocked = places.IsWidgetLocked;
                break;
            case PeripheralBatteryWidgetWindow batteryWindow:
                var battery = _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery);
                batteryWindow.CopyPlacementTo(battery.Placement);
                battery.IsLocked = batteryWindow.IsWidgetLocked;
                break;
            case FocusWidgetWindow focus:
                CaptureFocusWindow(focus);
                break;
            case ResidentLauncherWindow resident:
                var residentComponent = _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher);
                resident.CopyPlacementTo(residentComponent.Placement);
                residentComponent.IsLocked = resident.IsWidgetLocked;
                break;
        }
        if (suppressPlacement is null)
        {
            CaptureRootLocalPosition(window);
        }
    }

    private static bool IsModelOwnedBySecondaryScreen(WidgetWindowBase window) =>
        window switch
        {
            TodoWidgetWindow todo => !ScreenProfileAccessor.IsPrimary(todo.State.ScreenKey),
            NoteWidgetWindow note => !ScreenProfileAccessor.IsPrimary(note.State.ScreenKey),
            FileBoxWindow box => !ScreenProfileAccessor.IsPrimary(box.State.ScreenKey),
            _ => false
        };

    private void AddTodo()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.Todo))
        {
            AddRootTodo();
        }
    }

    private void AddRootTodo()
    {
        var todoComponent = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo);
        todoComponent.IsVisible = true;
        var primaryTodoCount = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null).Count;
        var offset = primaryTodoCount * 24;
        var state = TodoService.CreateDefaultWidget();
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.TodoWidgets.Select(todo => todo.Title));
        CopyTodoLookFromComponent(state, todoComponent);
        if (primaryTodoCount == 0)
        {
            state.IsLocked = todoComponent.IsLocked;
        }
        state.Placement = primaryTodoCount == 0
            ? todoComponent.Placement
            : new WindowPlacement
            {
                Left = 92 + offset,
                Top = 92 + offset,
                Width = 286,
                Height = 336
            };
        _state.TodoWidgets.Add(state);
        ShowTodo(state);
        ScheduleSave();
    }

    private void AddFileBox()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.FileBox))
        {
            AddRootFileBox();
        }
    }

    private FileBoxWindow AddRootFileBox(WindowPlacement? placement = null)
    {
        var offset = ScreenProfileAccessor.GetFileBoxesForScreen(_state, screenKey: null).Count * 24;
        var state = new FileBoxState
        {
            Placement = placement ?? new WindowPlacement
            {
                Left = 432 + offset,
                Top = 92 + offset,
                Width = 366,
                Height = 306
            }
        };
        InitializeFileBox(state);
        // A marquee specifies the box's exact rectangle, even when it crosses another card.
        var window = ShowFileBoxGroup([state], autoPlace: placement is null);
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
        return window;
    }

    private void InitializeFileBox(FileBoxState state)
    {
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.FileBoxes.Select(box => box.Title));
        UseSharedLook(state.Appearance);
        _state.FileBoxes.Add(state);
    }

    private bool TryAddWidgetOnCurrentMainScreen(NewWidgetKind kind)
    {
        if (_multiScreen is not { } host)
        {
            return false;
        }

        var monitor = host.ConnectedMonitors.FirstOrDefault(candidate => candidate.IsPrimary);
        if (monitor is { IsPersistentIdentity: true })
        {
            var key = host.GetScreenKeyForMonitor(monitor);
            if (key is null)
            {
                return false;
            }

            host.AddWidgetOnScreen(key, kind);
        }
        return true;
    }

    // 框选新建：托盘发起的瞬态全屏遮罩。用户拖出的矩形就是新分组盒的位置与尺寸；
    // 遮罩自己负责取消路径（Esc、右键、失焦），这里只接收最终矩形。
    private void StartMarqueeFileBox()
    {
        var overlay = new BoxMarqueeOverlay();
        overlay.BoxSelected += rect =>
        {
            var placement = new WindowPlacement
            {
                Left = rect.Left,
                Top = rect.Top,
                // 小于分组盒最小可读尺寸的框选按最小值补齐，锚点保持在框选左上角。
                Width = Math.Max(rect.Width, 226),
                Height = Math.Max(rect.Height, 166)
            };
            if (WidgetWindowBase.GridSnapEnabled)
            {
                var cell = DesktopStyleRules.GridCellDip;
                placement.Left = Math.Round(placement.Left / cell) * cell;
                placement.Top = Math.Round(placement.Top / cell) * cell;
            }
            if (_multiScreen is null)
            {
                SanitizePlacement(placement);
                AddRootFileBox(placement);
            }
        };
        overlay.PhysicalBoxSelected += physical => AddMarqueeFileBox(physical);
        overlay.Show();
    }

    internal FileBoxWindow? AddMarqueeFileBox(PixelRect physical)
    {
        if (!physical.HasArea)
        {
            return null;
        }

        var monitors = _multiScreen?.ConnectedMonitors.Select(screen => new MonitorSnapshot(
            screen.MonitorHandle, screen.DeviceName, screen.Bounds, screen.WorkingArea, screen.IsPrimary, screen.Dpi)).ToArray()
            ?? MonitorCatalog.GetAll();
        var centerX = physical.Left + physical.Width / 2;
        var centerY = physical.Top + physical.Height / 2;
        var monitor = monitors.FirstOrDefault(screen =>
            centerX >= screen.Bounds.Left && centerX < screen.Bounds.Right
            && centerY >= screen.Bounds.Top && centerY < screen.Bounds.Bottom);
        if (monitor is null)
        {
            return null;
        }

        var scale = ScreenProfileAccessor.ResolveScale(monitor.Dpi);
        var minWidth = (int)Math.Ceiling(226d * scale);
        var minHeight = (int)Math.Ceiling(166d * scale);
        var work = monitor.WorkingArea;
        var left = physical.Left;
        var top = physical.Top;
        if (WidgetWindowBase.GridSnapEnabled)
        {
            var cell = DesktopStyleRules.GridCellDip * scale;
            left = work.Left + (int)Math.Round(Math.Round((left - work.Left) / cell) * cell);
            top = work.Top + (int)Math.Round(Math.Round((top - work.Top) / cell) * cell);
        }

        var width = Math.Clamp(physical.Width, minWidth, Math.Max(minWidth, work.Width));
        var height = Math.Clamp(physical.Height, minHeight, Math.Max(minHeight, work.Height));
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - width));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - height));
        var bounds = new PixelRect(left, top, left + width, top + height);
        var placement = new WindowPlacement
        {
            Left = left / scale,
            Top = top / scale,
            Width = width / scale,
            Height = height / scale
        };

        if (_multiScreen is { } host)
        {
            var target = host.ConnectedMonitors.FirstOrDefault(candidate => candidate.IsPersistentIdentity
                && candidate.MonitorHandle == monitor.MonitorHandle
                && string.Equals(candidate.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                return null;
            }

            if (!MonitorIdentityResolver.IsDeviceConnected(target.DeviceName)
                || WindowScreenRecovery.IsLayoutTransitioning())
            {
                return null;
            }

            ScreenProfileAccessor.RecordMonitorLocalPlacement(placement, bounds, work, target.Dpi);
            DisplayLayoutRules.Remember(placement, MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors), bounds);
            if (host.GetScreenKeyForMonitor(target) is { } key)
            {
                ScreenProfileAccessor.EnsureScreenProfile(
                    _state, key, target.DeviceName, target.DisplayLabel, target.HardwareId, target.FriendlyName);
                var state = new FileBoxState { ScreenKey = key, Placement = placement };
                InitializeFileBox(state);
                var window = host.ShowDetachedFileBoxOnScreen(key, state);
                NotifyMultiScreenUiChanged(refreshComponentList: true);
                ScheduleSave();
                return window;
            }

            return AddRootFileBox(placement);
        }

        var rootWindow = AddRootFileBox(placement);
        MultiScreenHost.ApplyPhysicalBounds(rootWindow, bounds, monitor.Dpi, placement,
            WindowScreenRecovery.CurrentLayout());
        return rootWindow;
    }

    // A new card starts in the shared card look, like the cards already on the desktop.
    private void UseSharedLook(WidgetAppearanceState appearance)
    {
        var glass = DesktopStyleRules.Appearance(_state.Style);
        appearance.BackgroundColor = glass.BackgroundColor;
        appearance.BackgroundOpacity = glass.BackgroundOpacity;
        appearance.HeaderColor = glass.HeaderColor;
        appearance.HeaderOpacity = glass.HeaderOpacity;
        appearance.TextColor = glass.TextColor;
    }

    private void AddNote()
    {
        if (!TryAddWidgetOnCurrentMainScreen(NewWidgetKind.Note))
        {
            AddRootNote();
        }
    }

    private void AddRootNote()
    {
        var offset = ScreenProfileAccessor.GetNotesForScreen(_state, screenKey: null).Count * 24;
        var state = NoteService.CreateDefaultWidget();
        state.Title = WidgetTitleRules.NextTitle(state.Title, _state.NoteWidgets.Select(note => note.Title));
        UseSharedLook(state.Appearance);
        state.BodyTypography.Color = state.Appearance.TextColor;
        state.Placement = new WindowPlacement
        {
            Left = 232 + offset,
            Top = 148 + offset,
            Width = 306,
            Height = 266
        };
        _state.NoteWidgets.Add(state);
        ShowNote(state);
        ScheduleSave();
    }

    private void AddInformation()
    {
        foreach (var kind in InformationComponentKinds.Where(kind => kind != DesktopComponentKind.AudioVisualizer))
        {
            _state.DesktopExperience.GetComponent(kind).IsVisible = true;
        }

        var state = _state.InformationWidgets.FirstOrDefault();
        if (state is null)
        {
            state = new InformationWidgetState();
            _state.InformationWidgets.Add(state);
        }

        InformationWidgetWindow? first = null;
        foreach (var kind in InformationComponentKinds.Where(kind => kind != DesktopComponentKind.AudioVisualizer))
        {
            var existing = _windows.OfType<InformationWidgetWindow>()
                .FirstOrDefault(window =>
                    window.State.Id == state.Id && window.ComponentKind == kind);
            if (existing is null)
            {
                existing = ShowInformation(state, kind);
            }
            existing.Show();
            first ??= existing;
        }

        if (first is not null)
        {
            if (first.WindowState == WindowState.Minimized)
            {
                first.WindowState = WindowState.Normal;
            }
            first.Activate();
        }
        UpdateSamplingMode();
        ScheduleSave();
    }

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
                SetStartupEnabled = _startup.SetEnabled,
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
                    if (AppUninstaller.Start(uninstaller) is { } error)
                    {
                        return error;
                    }
                    StartupLog.Write("启动卸载程序");
                    Exit();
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
            if (DockNativeMethods.IsIconic(handle))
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
        // Changing which cards show brings back cards hidden from the tray first, so the
        // tray menu and the desktop agree.
        if (_desktopHidden)
        {
            ToggleDesktop();
        }
        _isApplyingDesktopExperience = true;
        try
        {
            ApplyDesktopExperienceCore(experience, saveImmediate);
        }
        finally
        {
            _isApplyingDesktopExperience = false;
        }
        _topBar?.RefreshClock();
    }

    private void ApplyDesktopExperienceCore(DesktopExperienceState experience, bool saveImmediate)
    {
        DesktopExperienceRules.Normalize(experience);
        _state.DesktopExperience = experience;
        if (!CanPresentRootWidgets)
        {
            ScheduleSave();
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
        else if (!ScreenProfileAccessor.IsMultiScreenEnabled(_state))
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
        if (!HasEnabledTopBarTarget()
            || !_state.TopBar.HideWhenDesktopIconsVisible
            || IsTaskbarFullHideBlockingDesktopIconsHide())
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

    private bool HasEnabledTopBarTarget() =>
        _state.TopBar.IsEnabled || _topBar.HasConfiguredTargets();

    private bool IsTaskbarFullHideBlockingDesktopIconsHide() =>
        _state.Taskbar.FullHide
        || _taskbarFullHide.IsActive
        || _taskbarFullHide.NeedsRestore
        || (!_interactiveQa && _fullHideRecoveryPending);

    private bool IsTopBarSuppressedOnlyByDesktopIcons() =>
        !_state.Taskbar.FullHide
        && _topBar.SuppressionReasons == TopBarSuppressionReason.DesktopIconsVisible;

    private void SyncTopBarDesktopIconsWatcher()
    {
        if (!_isExiting
            && !_exitRequested
            && HasEnabledTopBarTarget()
            && _state.TopBar.HideWhenDesktopIconsVisible)
        {
            _desktopIconsWatcher.Start();
        }
        else
        {
            _desktopIconsWatcher.Stop();
        }
    }

    private void ClearTopBarDesktopIconsSuppression()
    {
        _desktopIconsSyncVersion++;
        _desktopIconsConsecutiveUnknowns = 0;
        if (_topBar.IsSuppressedBy(TopBarSuppressionReason.DesktopIconsVisible))
        {
            _topBar.SetSuppressed(TopBarSuppressionReason.DesktopIconsVisible, false);
            _dock.Apply();
            RefreshInformationCardVisibility();
            UpdateSamplingMode();
        }
    }

    private async Task SyncTopBarDesktopIconsSuppressionAsync()
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        SyncTopBarDesktopIconsWatcher();

        if (!HasEnabledTopBarTarget()
            || !_state.TopBar.HideWhenDesktopIconsVisible
            || IsTaskbarFullHideBlockingDesktopIconsHide()
            || _temporaryNativeDesktopActive)
        {
            ClearTopBarDesktopIconsSuppression();
            return;
        }

        var version = ++_desktopIconsSyncVersion;
        DesktopIconsVisibility observed;
        try
        {
            observed = await _cleanDesktop.ReadIconsVisibilityNowAsync();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"读取桌面图标可见状态失败：{exception.Message}");
            observed = DesktopIconsVisibility.Unknown;
        }

        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher?.HasShutdownStarted == true)
        {
            return;
        }
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() => ApplyDesktopIconsSuppressionResult(version, observed));
        }
        else
        {
            ApplyDesktopIconsSuppressionResult(version, observed);
        }
    }

    private void ApplyDesktopIconsSuppressionResult(int version, DesktopIconsVisibility observed)
    {
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        _desktopIconsConsecutiveUnknowns = TopBarVisibilityRules.NextConsecutiveUnknownCount(
            observed,
            _desktopIconsConsecutiveUnknowns);
        var shouldSuppress = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            hideWhenDesktopIconsVisible: HasEnabledTopBarTarget() && _state.TopBar.HideWhenDesktopIconsVisible,
            observedVisibility: observed,
            previousSuppressed: _topBar.IsSuppressedBy(TopBarSuppressionReason.DesktopIconsVisible),
            fullHideBlocked: IsTaskbarFullHideBlockingDesktopIconsHide(),
            temporaryNativeDesktopActive: _temporaryNativeDesktopActive,
            consecutiveUnknownCount: _desktopIconsConsecutiveUnknowns);

        var wasSuppressed = _topBar.IsSuppressed;
        _topBar.SetSuppressed(TopBarSuppressionReason.DesktopIconsVisible, shouldSuppress);
        if (_topBar.IsSuppressed != wasSuppressed)
        {
            _dock.Apply();
            RefreshInformationCardVisibility();
            UpdateSamplingMode();
        }

        if (observed == DesktopIconsVisibility.Unknown && shouldSuppress)
        {
            _ = RetryUnknownDesktopIconsVisibilityAsync(version);
        }
    }

    private async Task RetryUnknownDesktopIconsVisibilityAsync(int version)
    {
        await Task.Delay(500);
        if (_isExiting || _exitRequested || version != _desktopIconsSyncVersion)
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (!_isExiting && !_exitRequested && version == _desktopIconsSyncVersion)
                {
                    _ = SyncTopBarDesktopIconsSuppressionAsync();
                }
            });
        }
        else
        {
            await SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    private void SyncGlobalHotkeys()
    {
        GlobalHotkeyRules.Normalize(_state.Hotkeys);
        var suspendBusiness = FullScreenAvoidanceRules.ShouldSuspendBusinessHotkeys(
            IsManualGameMode,
            _fullScreenWatcher.IsGameLikeFullScreenInFront);
        _hotkeys.Sync(_state.Hotkeys, _state.LauncherEnabled, _state.CleanDesktopEnabled, suspendAll: suspendBusiness);
    }

    private static bool IsTrueFullScreenInFront()
    {
        var foreground = DockNativeMethods.GetForegroundWindow();
        return FullScreenWatcher.IsFullScreen(foreground, excludeMaximized: true)
            || FullScreenWatcher.IsTrueFullScreenContext(foreground);
    }

    private void OnGlobalHotkeyPressed(GlobalHotkeyKind kind)
    {
        if (_isExiting || _exitRequested)
        {
            return;
        }

        if (kind == GlobalHotkeyKind.ToggleGameMode)
        {
            ToggleGameMode();
            return;
        }

        if (IsManualGameMode)
        {
            return;
        }

        // Both panels can change foreground focus across monitors, including when closing each other.
        if ((kind is GlobalHotkeyKind.Launcher or GlobalHotkeyKind.LauncherFiles
                or GlobalHotkeyKind.LauncherGroups or GlobalHotkeyKind.PeekFileBoxes)
            && IsTrueFullScreenInFront())
        {
            return;
        }

        switch (kind)
        {
            case GlobalHotkeyKind.Launcher:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanel();
                break;
            case GlobalHotkeyKind.LauncherFiles:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanelForTab(LauncherMainTab.Files);
                break;
            case GlobalHotkeyKind.LauncherGroups:
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                ToggleLauncherPanelForTab(LauncherMainTab.Groups);
                break;
            case GlobalHotkeyKind.PeekFileBoxes:
                if (_launcherPanel is { } openPanel)
                {
                    openPanel.Dismiss(restoreForeground: false);
                }
                TogglePeekFileBoxes();
                break;
            case GlobalHotkeyKind.ToggleWidgets:
                if (!IsTrueFullScreenInFront())
                {
                    if (_peek.IsActive)
                    {
                        _peek.End(restoreForeground: false);
                    }
                    ToggleDesktop();
                }
                break;
            case GlobalHotkeyKind.QuickTodo:
                if (!IsTrueFullScreenInFront())
                {
                    if (_peek.IsActive)
                    {
                        _peek.End(restoreForeground: false);
                    }
                    TriggerQuickTodo();
                }
                break;
            case GlobalHotkeyKind.ToggleDesktopIcons:
                if (!IsTrueFullScreenInFront() && _state.CleanDesktopEnabled)
                {
                    _ = ToggleTemporaryNativeDesktopAsync(cancelInGameMode: true);
                }
                break;
        }
    }

    internal void TogglePeekFileBoxes()
    {
        if (_isExiting || _exitRequested || IsManualGameMode)
        {
            return;
        }
        if (_desktopHidden)
        {
            ToggleDesktop();
        }
        var boxes = _windows.OfType<FileBoxWindow>().ToList();
        if (boxes.Count == 0)
        {
            _trayIcon.ShowBalloonTip(2500, "文件收纳盒", "当前还没有文件收纳盒，可在托盘菜单新建。", TrayTipKind.Info);
            return;
        }
        _edgeDock.CollapseAllExpanded();
        _peek.Toggle(boxes, CardMotionAnimator.IsAnimationEnabled);
    }

    private void ReturnPeekedFileBoxes(IReadOnlyList<FileBoxWindow> boxes)
    {
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            RaiseCardsAboveDesktop();
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows(boxes);
    }

    private void ReturnSingleFileBoxToDesktop(FileBoxWindow box)
    {
        if (_desktopSurfaceWatcher.IsDesktopShown)
        {
            PlaceCardAboveShellDesktop(box);
            return;
        }
        WidgetWindowBase.ReturnBelowOrdinaryWindows([box]);
    }

    private void TriggerQuickTodo()
    {
        if (_desktopHidden)
        {
            ToggleDesktop();
        }
        var todo = _windows.OfType<TodoWidgetWindow>().FirstOrDefault(window => window.IsVisible)
            ?? _windows.OfType<TodoWidgetWindow>().FirstOrDefault();
        if (todo is null)
        {
            AddTodo();
            todo = _windows.OfType<TodoWidgetWindow>().LastOrDefault();
        }
        else if (!todo.IsVisible)
        {
            todo.Show();
        }
        todo?.QuickAddAndFocus();
    }

    private async Task ToggleTemporaryNativeDesktopAsync(bool cancelInGameMode = false)
    {
        if (_isExiting || _exitRequested || !_state.CleanDesktopEnabled || (cancelInGameMode && IsManualGameMode))
        {
            return;
        }
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (!_state.CleanDesktopEnabled || _isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return;
            }
            if (!_temporaryNativeDesktopActive)
            {
                if (_peek.IsActive)
                {
                    _peek.End(restoreForeground: false);
                }
                // Only undo what this toggle did: widgets the user hid from the tray stay hidden.
                var hidWidgets = !_desktopHidden;
                if (hidWidgets)
                {
                    ToggleDesktop();
                }
                _temporaryNativeDesktopActive = true;
                if (!await _cleanDesktop.DisableAsync())
                {
                    _temporaryNativeDesktopActive = false;
                    if (hidWidgets && _desktopHidden)
                    {
                        ToggleDesktop();
                    }
                    return;
                }
                _widgetsHiddenByNativeToggle = hidWidgets;
                _nativeToggleVersion = _desktopToggleVersion;
            }
            else
            {
                if ((await _cleanDesktop.EnableAsync()).Length > 0)
                {
                    // Icons are still visible, so the temporary native state is still true.
                    return;
                }
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
            }
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    // Shows the widgets only if this toggle hid them and the user has not toggled them since.
    private void RestoreWidgetsHiddenByNativeToggle()
    {
        if (_widgetsHiddenByNativeToggle && _desktopHidden && _desktopToggleVersion == _nativeToggleVersion)
        {
            ToggleDesktop();
        }
        _widgetsHiddenByNativeToggle = false;
        SyncUnclaimedDesktopWindow();
    }

    private bool IsCleanDesktopAvailable() => _cleanDesktopRecovered && !_cleanDesktopRestoreFailed;

    private string SyncDesktopDoubleClickWatcher()
    {
        // Raw mouse input wakes this process on every mouse move; a full-screen game (where the
        // desktop cannot be double-clicked anyway) stops it like the manual game mode does.
        var shouldRun = !_isExiting
            && !_exitRequested
            && !IsManualGameMode
            && !_fullScreenWatcher.IsGameLikeFullScreenInFront
            && _state.DoubleClickDesktopToToggleIcons == true
            && IsCleanDesktopAvailable();
        if (!shouldRun)
        {
            StopDesktopDoubleClickWatcher();
            return string.Empty;
        }

        if (_doubleClickWatcher is { IsRegistered: true })
        {
            return string.Empty;
        }

        StopDesktopDoubleClickWatcher();
        var watcher = new DesktopDoubleClickWatcher(Dispatcher.CurrentDispatcher);
        watcher.DoubleClickDetected += OnDesktopDoubleClickDetected;
        if (!watcher.Start())
        {
            watcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
            watcher.Dispose();
            return "无法启用桌面空白处双击监听，请稍后再试";
        }

        _doubleClickWatcher = watcher;
        return string.Empty;
    }

    private void StopDesktopDoubleClickWatcher()
    {
        if (_doubleClickWatcher is null)
        {
            return;
        }

        _doubleClickWatcher.DoubleClickDetected -= OnDesktopDoubleClickDetected;
        _doubleClickWatcher.Dispose();
        _doubleClickWatcher = null;
    }

    private string SetDoubleClickDesktopToToggleIcons(bool enabled)
    {
        if (!enabled)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            StopDesktopDoubleClickWatcher();
            ScheduleSave();
            return string.Empty;
        }

        if (!IsCleanDesktopAvailable())
        {
            return "隐藏桌面图标当前不可用，请先完成上方恢复";
        }

        _state.DoubleClickDesktopToToggleIcons = true;
        var problem = SyncDesktopDoubleClickWatcher();
        if (problem.Length > 0)
        {
            _state.DoubleClickDesktopToToggleIcons = false;
            ScheduleSave();
            return problem;
        }

        ScheduleSave();
        return string.Empty;
    }

    private async void OnDesktopDoubleClickDetected(int x, int y)
    {
        if (_isExiting
            || _exitRequested
            || IsManualGameMode
            || _isHandlingDesktopDoubleClick
            || _state.DoubleClickDesktopToToggleIcons != true
            || !IsCleanDesktopAvailable()
            || _cleanDesktopGate.CurrentCount == 0)
        {
            return;
        }

        _isHandlingDesktopDoubleClick = true;
        try
        {
            if (!await _desktopBlankHitTester.IsDesktopBlankAtAsync(x, y))
            {
                return;
            }
            if (_isExiting
                || _exitRequested
                || IsManualGameMode
                || _state.DoubleClickDesktopToToggleIcons != true
                || !IsCleanDesktopAvailable())
            {
                return;
            }

            if (_state.CleanDesktopEnabled)
            {
                // Showing the native desktop also tucks the widgets away so they do not cover the icons.
                await ToggleTemporaryNativeDesktopAsync(cancelInGameMode: true);
                return;
            }

            var status = await SetCleanDesktopAsync(true, cancelInGameMode: true);
            if (status.Length > 0)
            {
                _settingsWindow?.RefreshCleanDesktopSettings(status);
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"双击桌面空白处切换桌面图标失败：{exception.Message}");
        }
        finally
        {
            _isHandlingDesktopDoubleClick = false;
        }
    }

    private string CleanDesktopNotice() =>
        _cleanDesktopRestoreFailed
            ? "上次隐藏的桌面图标未能自动恢复。可点“重新恢复”再试。"
            : !_cleanDesktopRecovered
                ? "无法确认隐藏桌面图标前的原状态。可点“重新恢复”显示桌面图标，再开启“隐藏 Windows 桌面图标”。"
                : string.Empty;

    /// <summary>
    /// Whether the desktop icons are hidden while clean desktop is off — the orphaned
    /// leftover of a lost checkpoint, which the settings page offers to restore.
    /// </summary>
    private async Task<bool> CleanDesktopIconsOrphanedAsync() =>
        !_cleanDesktop.IsActive && await _cleanDesktop.AreIconsHiddenNowAsync();

    /// <summary>
    /// Shows the desktop icons again from the settings page: a leftover checkpoint is
    /// honoured first and the icons are shown even without one, so a stuck hidden
    /// desktop is fixed from inside the app instead of the desktop context menu.
    /// </summary>
    private async Task<string> RestoreCleanDesktopIconsAsync()
    {
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting)
            {
                return string.Empty;
            }

            var restored = await _cleanDesktop.RestoreIconsFromSettingsAsync();
            _cleanDesktopRestoreFailed = !restored;
            // The icons are verified visible again, so the state before the mode is
            // known once more; the restore clears an unreadable record's marker.
            _cleanDesktopRecovered = restored
                && CleanDesktopAdapter.IsOriginalStateKnown(CleanDesktopCheckpointPath(_store.DataDirectory));
            _ = SyncDesktopDoubleClickWatcher();
            return restored ? "桌面图标已恢复" : "仍未能恢复，可稍后再试";
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    /// <summary>
    /// Turns clean desktop on or off and returns a status line. Before hiding the icons,
    /// the row of place icons (this PC, the Recycle Bin, Downloads and others) is shown so
    /// they stay reachable.
    /// </summary>
    private Task<string> SetCleanDesktopAsync(bool enabled) =>
        SetCleanDesktopAsync(enabled, cancelInGameMode: false);

    private async Task<string> SetCleanDesktopAsync(bool enabled, bool cancelInGameMode)
    {
        // Requests run in order, so a later turn-off always wins over an earlier turn-on.
        await _cleanDesktopGate.WaitAsync();
        try
        {
            if (_isExiting || (cancelInGameMode && IsManualGameMode))
            {
                return string.Empty;
            }

            if (!enabled)
            {
                _temporaryNativeDesktopActive = false;
                RestoreWidgetsHiddenByNativeToggle();
                SetCleanDesktopPreference(false);
                SyncGlobalHotkeys();
                ScheduleSave();
                return await _cleanDesktop.DisableAsync()
                    ? "桌面图标已恢复"
                    : "桌面图标未能恢复，可点“重新恢复”再试";
            }

            // This PC, the Recycle Bin and the other places stay one click away in the row
            // of place icons while the desktop icons are hidden.
            var places = _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch);
            if (!places.IsVisible)
            {
                places.IsVisible = true;
                ApplyQuickPlaces();
                _settingsWindow?.RefreshDesktopExperience();
            }

            var problem = await _cleanDesktop.EnableAsync();
            _temporaryNativeDesktopActive = false;
            RestoreWidgetsHiddenByNativeToggle();
            SetCleanDesktopPreference(problem.Length == 0);
            SyncGlobalHotkeys();
            // A successful turn-on either recorded visible icons or found them hidden with
            // a known history, so the original state is known again from here on.
            _cleanDesktopRecovered |= problem.Length == 0;
            _ = SyncDesktopDoubleClickWatcher();
            ScheduleSave();
            return problem.Length == 0
                ? "桌面图标已隐藏，可从快捷入口打开此电脑、回收站、下载和桌面"
                : problem;
        }
        finally
        {
            _cleanDesktopGate.Release();
            _ = SyncTopBarDesktopIconsSuppressionAsync();
        }
    }

    // Card spacing, grid alignment and dock motion are read when a card is dragged or an
    // icon hovered, so they take effect at once; the card shadow is redrawn on every open card.
    private void ApplyStyleSettings()
    {
        WidgetWindowBase.CardSpacingDip = _state.Style.CardSpacing;
        WidgetWindowBase.GridSnapEnabled = _state.Style.GridSnap;
        WidgetWindowBase.LitRimEnabled = _state.Style.LitRim;
        ApplyItemSurface();
        IceBlueDockWindow.Motion = _state.Style.Motion;
        CardMotionAnimator.Motion = _state.Style.Motion;
        // The constructor runs this before the dock exists; the dock reads the settings itself
        // when it first applies, so there is nothing to refresh yet.
        if (_dock is not null && _state.Dock.IsEnabled && _state.Dock.HoverMagnification)
        {
            _dock.Apply();
        }
        foreach (var window in _windows)
        {
            window.ApplyStyle(_state.Style);
        }
    }

    /// <summary>
    /// Gives every card the shared material chosen in the settings. It overwrites each
    /// card's own colours once; a card can still be adjusted on its own afterwards.
    /// </summary>
    private void ApplyGlass()
    {
        var style = _state.Style;
        if (style.Glass == GlassMode.Clear && style.CardShadow == CardShadow.None)
        {
            // Text straight on the wallpaper needs a shadow to stay readable.
            style.CardShadow = CardShadow.Soft;
        }

        ApplyStyleSettings();
        var glass = DesktopStyleRules.Appearance(style);
        ApplyItemSurface();
        foreach (var component in _state.DesktopExperience.Components)
        {
            DesktopStyleRules.ApplySharedComponentLook(
                component,
                _lastAppliedStyle,
                style,
                QuickPlacesWindow.ClearBarOpacity);
        }

        var openWindowAppearances = new HashSet<WidgetAppearanceState>(ReferenceEqualityComparer.Instance);
        var openNotes = new HashSet<NoteWidgetState>(ReferenceEqualityComparer.Instance);
        foreach (var window in _windows.Where(window => window is TodoWidgetWindow or FileBoxWindow or NoteWidgetWindow))
        {
            openWindowAppearances.Add(window.WidgetAppearance);
            if (window is FileBoxWindow openFileBox)
            {
                foreach (var tab in openFileBox.Tabs)
                {
                    openWindowAppearances.Add(tab.Appearance);
                }
            }
            var nextTextColor = DesktopStyleRules.ResolveTransitionTextColor(
                window.WidgetAppearance.TextColor,
                _lastAppliedStyle,
                style);
            window.SetWidgetBackgroundColor(glass.BackgroundColor);
            window.SetWidgetBackgroundOpacity(glass.BackgroundOpacity);
            window.SetWidgetHeaderColor(glass.HeaderColor);
            window.SetWidgetHeaderOpacity(glass.HeaderOpacity);
            window.SetWidgetTextColor(nextTextColor);
            window.ApplyStyle(style);
            if (window is NoteWidgetWindow note)
            {
                openNotes.Add(note.State);
                note.SetBodyColor(DesktopStyleRules.ResolveTransitionTextColor(
                    note.State.BodyTypography.Color,
                    _lastAppliedStyle,
                    style));
            }
        }
        foreach (var todoState in _state.TodoWidgets)
        {
            if (!openWindowAppearances.Contains(todoState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(todoState.Appearance, _lastAppliedStyle, style);
            }
        }
        foreach (var boxState in _state.FileBoxes)
        {
            if (!openWindowAppearances.Contains(boxState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(boxState.Appearance, _lastAppliedStyle, style);
            }
        }
        foreach (var noteState in _state.NoteWidgets)
        {
            if (!openWindowAppearances.Contains(noteState.Appearance))
            {
                DesktopStyleRules.ApplySharedCardLook(noteState.Appearance, _lastAppliedStyle, style);
            }
            if (!openNotes.Contains(noteState))
            {
                noteState.BodyTypography.Color = DesktopStyleRules.ResolveTransitionTextColor(
                    noteState.BodyTypography.Color,
                    _lastAppliedStyle,
                    style);
            }
        }
        ApplyGlassToSecondaryProfiles(_lastAppliedStyle, style);
        ApplyDesktopExperienceWithSave(_state.DesktopExperience, saveImmediate: false);
        _lastAppliedStyle = style.Clone();
    }

    // Rows inside cards (to-dos, the weather and performance panels) and the dock take the
    // shared material; a clear desktop has no row surface and a dock of icons only.
    private void ApplyItemSurface()
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled)
        {
            return;
        }
        var resources = System.Windows.Application.Current.Resources;
        var rendered = DesktopStyleRules.ResolveRenderedCard(_state.Style);
        resources["WidgetItemSurfaceBrush"] = Brush(rendered.ItemSurfaceColor);
        resources["WidgetNoteBodySurfaceBrush"] = Brush(rendered.NoteBodySurfaceColor);
        resources["WidgetSubtleControlBrush"] = Brush(rendered.SubtleControlColor);
        resources["WidgetControlBrush"] = Brush(rendered.ControlColor);
        var dock = DesktopStyleRules.Dock(_state.Style, _state.Dock);
        var dockAdaptive = BarAdaptiveInkRules.ResolveDockAdaptiveColors(dock, sampledBackdrop: null, previousUseDarkInk: null);
        resources["DockSurfaceBrush"] = Brush(dock.Surface);
        resources["DockSurfaceBorderBrush"] = Brush(dock.Border);
        resources["DockDividerBrush"] = Brush(dockAdaptive.Divider);
        resources["DockRunningDotBrush"] = Brush(dock.RunningDot);
        FloatingGlassPalette.Apply(resources, dock);
        _dock?.RefreshAdaptiveAppearance();
        _topBar?.RefreshAppearance();
        _launcherPanel?.ApplyAppearance();
        resources["PerformanceAccentBrush"] = Brush("#F5" + _state.Style.AccentColor.TrimStart('#'));
        // A whisper of the accent colour behind an entry whose deadline is due soon.
        resources["TodoDueSoonBrush"] = Brush("#26" + _state.Style.AccentColor.TrimStart('#'));

        static System.Windows.Media.SolidColorBrush Brush(string value)
        {
            var brush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(value)!);
            brush.Freeze();
            return brush;
        }
    }

    private void ApplyStyle()
    {
        ApplyStyleSettings();
        ScheduleSave();
    }

    private void ApplyTaskbar()
    {
        if (!WantsTaskbarFullHide() && !_taskbarFullHide.NeedsRestore
            && Core.Taskbar.TaskbarCornerRules.NeedsModeReapply(_taskbar.ActiveMode, _state.Taskbar.Mode, _taskbar.Problem))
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
                    bool MayStart() => request == _fullHideRequest && WantsTaskbarFullHide() && _topBar.HasWindow;
                    UpdateTaskbarHelpers(suspend: true);
                    await _taskbar.ApplyAsync(TaskbarMode.SystemDefault);
                    if (MayStart() && _taskbar.Problem.Length == 0
                        && await _taskbarFullHide.StartAsync(MayStart))
                    {
                        _fullHideTransientFailures = 0;
                        _fullHideFailed = false;
                        _fullHideProblem = null;
                        return;
                    }
                    if (MayStart())
                        OnTaskbarFullHideFailed("未能启用完全隐藏，请检查 Windows 任务栏和恢复守护程序。", retryable: true, request: request);
                }
            }
            if (!_taskbarFullHide.NeedsRestore && !_isExiting && !_exitRequested && !_sessionEndedHandled)
                await _taskbar.ApplyAsync(_state.Taskbar.Mode);
        }
        finally
        {
            _isApplyingTaskbar = false;
            _taskbarModeGate.Release();
            if (!_isExiting && !_exitRequested && !_sessionEndedHandled)
            {
                UpdateTaskbarHelpers();
                ReconcileGameModeTopBarSuppression();
                if (IsTaskbarFullHideBlockingDesktopIconsHide())
                {
                    ClearTopBarDesktopIconsSuppression();
                }
                else
                {
                    _ = SyncTopBarDesktopIconsSuppressionAsync();
                }
                _settingsWindow?.RefreshTaskbarSettings();
                _settingsWindow?.RefreshTopBarDesktopIconsHint();
            }
        }
    }

    private bool ShouldKeepDeferredTaskbarFullHide() =>
        IsManualGameMode && _deferredGameModeTaskbarRestore && _taskbarFullHide.IsActive;

    private string? TaskbarFullHideUnavailable() => _interactiveQa
        ? "隔离测试模式中不可用。"
        : Core.Taskbar.TaskbarFullHideRules.UnavailableReason(
            _state.TopBar.IsEnabled, TopBarRules.IsModuleOn(_state.TopBar.Modules, TopBarModuleKind.TrayOverflow),
            TopBarWindow.CanShowTrayPanel && TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) == 0,
            _topBar.HasWindow || IsManualGameMode || IsTopBarSuppressedOnlyByDesktopIcons());

    private bool CanRunTaskbarFullHide() => !IsManualGameMode && TaskbarFullHideUnavailable() is null;

    private bool WantsTaskbarFullHide() =>
        !_isExiting && !_exitRequested && !_sessionEndedHandled
        && _state.Taskbar.FullHide && !_fullHideFailed && CanRunTaskbarFullHide();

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
        if (TaskbarFullHideUnavailable() is { } reason) return (!_interactiveQa && _state.Taskbar.FullHide, reason);
        if (IsManualGameMode) return (_state.Taskbar.FullHide, "免打扰模式期间暂停完全隐藏。");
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
        if (_state.Taskbar.Mode == TaskbarMode.Transparent && !WantsTaskbarFullHide() && !_taskbarFullHide.NeedsRestore)
        {
            await ApplyTaskbarModeAsync();
        }
        _settingsWindow?.RefreshTaskbarSettings();
        if (outcome.Cleared && outcome.CurrentExplorerPidExhausted && _taskbar.ActiveMode == TaskbarMode.Blur)
        {
            return $"当前：模糊（{BingLan.Core.Taskbar.TaskbarXamlGuardRules.RetryClearedAwaitingExplorerRestartUserMessage}）";
        }
        return null;
    }

    private void SetTaskbarFullHide(bool enabled)
    {
        if (enabled && (IsManualGameMode || TaskbarFullHideUnavailable() is not null)) return;
        if (_interactiveQa) return;
        _fullHideRequest++;
        _fullHideTransientFailures = 0;
        _fullHideFailed = false;
        _fullHideProblem = null;
        _state.Taskbar.FullHide = enabled;
        if (enabled)
        {
            ClearTopBarDesktopIconsSuppression();
        }
        if (!enabled && _taskbarFullHide.NeedsRestore) _ = _taskbarFullHide.StopAsync();
        ScheduleSave();
        _settingsWindow?.RefreshTopBarDesktopIconsHint();
        _ = ApplyTaskbarModeAsync();
    }

    private void SyncTaskbarWithTopBar()
    {
        if (!_taskbarSettingsReady || _isExiting || _exitRequested || _sessionEndedHandled) return;
        if (ShouldKeepDeferredTaskbarFullHide())
        {
            _settingsWindow?.RefreshTaskbarSettings();
            return;
        }
        var available = CanRunTaskbarFullHide();
        if (_fullHideAvailable != available)
        {
            _fullHideAvailable = available;
            _fullHideRequest++;
            if (_state.Taskbar.FullHide)
            {
                _fullHideTransientFailures = 0;
                _fullHideFailed = false;
                _fullHideProblem = null;
                if (!available && _taskbarFullHide.NeedsRestore) _ = _taskbarFullHide.StopAsync();
                _ = ApplyTaskbarModeAsync();
            }
        }
        _settingsWindow?.RefreshTaskbarSettings();
    }

    private void OnTaskbarFullHideFailed(string reason) =>
        OnTaskbarFullHideFailed(reason, retryable: false, request: _fullHideRequest);

    private void OnTaskbarFullHideFailed(string reason, bool retryable, int request)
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
        _fullHideFailed = true;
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
        _cornerReveal.SetMode(suspend ? TaskbarEdgeRevealMode.AnyEdge : _state.Taskbar.EdgeRevealMode);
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
            _topBar.AvailabilityChanged -= SyncTaskbarWithTopBar;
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

    private void ApplyWidgetLock(WidgetWindowBase window, bool isLocked)
    {
        if (_multiScreen?.TryApplyWidgetLock(window, isLocked) == true)
        {
            SaveNow();
            return;
        }

        window.ApplyWidgetLock(isLocked);
        switch (window)
        {
            case InformationWidgetWindow { ComponentKind: { } kind }:
                _state.DesktopExperience.GetComponent(kind).IsLocked = isLocked;
                break;
            case PeripheralBatteryWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsLocked = isLocked;
                break;
            case FocusWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsLocked = isLocked;
                break;
            case ResidentLauncherWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsLocked = isLocked;
                break;
            case TodoWidgetWindow todo
                when IsPrimaryTodo(todo.State):
                _state.DesktopExperience
                    .GetComponent(DesktopComponentKind.Todo)
                    .IsLocked = isLocked;
                break;
        }
        SaveNow();
    }

    private bool HasVisibleInformationComponent() =>
        InformationComponentKinds.Any(
            kind => _state.DesktopExperience.GetComponent(kind).IsVisible);

    private void ApplyPresetPlacements(DesktopLayoutPreset preset)
    {
        _state.DesktopExperience.GetComponent(DesktopComponentKind.Greeting).Appearance.TextColor = "#FFFFFF";
        var layout = WindowScreenRecovery.CurrentLayout();
        foreach (var (kind, placement) in PresetPlacements(preset))
        {
            DisplayLayoutRules.ApplyPresetPlacement(_state.DesktopExperience.GetComponent(kind), placement, layout);
        }
        if (_state.TodoWidgets.FirstOrDefault(item => ScreenProfileAccessor.IsPrimary(item.ScreenKey)) is { } todo)
        {
            todo.Placement = _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).Placement;
        }
    }

    private IReadOnlyDictionary<DesktopComponentKind, WindowPlacement> PresetPlacements(DesktopLayoutPreset preset)
    {
        var area = SystemParameters.WorkArea;
        return DesktopExperienceRules.PresetPlacements(preset, area.Left, area.Top, area.Right, area.Bottom,
            _state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible);
    }

    /// <summary>Moves one card back to where the current layout preset puts it.</summary>
    private bool ResetWidgetPlacement(WidgetWindowBase? window, DesktopComponentKind? kind)
    {
        var area = SystemParameters.WorkArea;
        var activePreset = _state.DesktopExperience.ActivePreset;
        var rootMonitor = _rootMonitor;
        var layoutKey = _multiScreen is { } host ? MultiScreenHost.CurrentLayoutKey(host.ConnectedMonitors) : null;
        var presets = rootMonitor is { } monitor
            ? ScreenProfileAccessor.ComputePresetPlacementsForMonitor(activePreset, monitor.WorkingArea, monitor.Dpi, layoutKey,
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.AudioVisualizer).IsVisible)
                .ToDictionary(entry => entry.Key, entry => entry.Value.Placement)
            : PresetPlacements(activePreset);
        if (kind is { } componentKind && presets.TryGetValue(componentKind, out var preset))
        {
            DisplayLayoutRules.ApplyPresetPlacement(_state.DesktopExperience.GetComponent(componentKind),
                preset, layoutKey ?? WindowScreenRecovery.CurrentLayout());
            if (componentKind == DesktopComponentKind.Todo
                && _state.TodoWidgets.FirstOrDefault(item => ScreenProfileAccessor.IsPrimary(item.ScreenKey)) is { } todo)
            {
                todo.Placement = preset;
            }
            ApplyDesktopExperience(_state.DesktopExperience);
            return true;
        }

        var resolvedKind = kind ?? window switch
        {
            PeripheralBatteryWidgetWindow => DesktopComponentKind.PeripheralBattery,
            FocusWidgetWindow => DesktopComponentKind.FocusAssistant,
            ResidentLauncherWindow => DesktopComponentKind.ResidentLauncher,
            _ => (DesktopComponentKind?)null
        };
        if (resolvedKind is DesktopComponentKind.PeripheralBattery or DesktopComponentKind.FocusAssistant
            or DesktopComponentKind.ResidentLauncher)
        {
            var component = _state.DesktopExperience.GetComponent(resolvedKind.Value);
            var (defaultLeft, defaultTop, defaultW, defaultH) = resolvedKind.Value switch
            {
                DesktopComponentKind.PeripheralBattery => (536d, 517d, 328d, DesktopExperienceRules.DefaultPeripheralBatteryCardHeight),
                DesktopComponentKind.ResidentLauncher => (DesktopExperienceRules.DefaultResidentLauncherLeft, 92d, DesktopExperienceRules.DefaultResidentLauncherWidth,
                    DesktopExperienceRules.DefaultResidentLauncherHeight),
                _ => (536d, 270d, 328d, DesktopExperienceRules.DefaultFocusAssistantCardHeight)
            };
            var targetWindow = window ?? resolvedKind.Value switch
            {
                DesktopComponentKind.PeripheralBattery =>
                    (WidgetWindowBase?)_windows.OfType<PeripheralBatteryWidgetWindow>().FirstOrDefault(win => !IsSecondaryWindow(win)),
                DesktopComponentKind.ResidentLauncher =>
                    _windows.OfType<ResidentLauncherWindow>().FirstOrDefault(win => !IsSecondaryWindow(win)),
                _ => _windows.OfType<FocusWidgetWindow>().FirstOrDefault(win => !IsSecondaryWindow(win))
            };
            var targetPlacement = component.Placement;
            if (targetWindow is not null)
            {
                Capture(targetWindow);
            }
            var widthDip = targetPlacement.Width > 0 ? targetPlacement.Width : defaultW;
            var heightDip = targetPlacement.Height > 0 ? targetPlacement.Height : defaultH;
            if (rootMonitor is { } target)
            {
                var bounds = ScreenProfileAccessor.LocalDipToPhysicalBounds(defaultLeft, defaultTop,
                    widthDip, heightDip, target.WorkingArea, target.Dpi);
                if (targetWindow is not null)
                {
                    using (targetWindow.SuppressPlacementCapture())
                    {
                        MultiScreenHost.ApplyPhysicalBounds(targetWindow, bounds, target.Dpi, targetPlacement, layoutKey, target.WorkingArea);
                    }
                }
                else
                {
                    MultiScreenHost.RecordPlacementFromPhysicalBounds(targetPlacement, bounds, target.Dpi, layoutKey, target.WorkingArea);
                }
            }
            else
            {
                targetPlacement.Left = area.Left + defaultLeft;
                targetPlacement.Top = area.Top + defaultTop;
                targetPlacement.Width = widthDip;
                targetPlacement.Height = heightDip;
                targetWindow?.ApplyPlacement(targetPlacement, targetWindow.IsWidgetLocked);
            }
            SaveNow();
            return true;
        }

        var (placement, defaultLeftOther, defaultTopOther) = window switch
        {
            NoteWidgetWindow note => (note.State.Placement, 232d, 148d),
            FileBoxWindow box => (box.State.Placement, 432d, 92d),
            TodoWidgetWindow todoWindow => (todoWindow.State.Placement, 92d, 92d),
            _ => (null, 0d, 0d)
        };
        if (window is null || placement is null)
        {
            return false;
        }

        Capture(window);
        if (rootMonitor is { } targetOther)
        {
            var bounds = ScreenProfileAccessor.LocalDipToPhysicalBounds(defaultLeftOther, defaultTopOther,
                placement.Width, placement.Height, targetOther.WorkingArea, targetOther.Dpi);
            using (window.SuppressPlacementCapture())
            {
                MultiScreenHost.ApplyPhysicalBounds(window, bounds, targetOther.Dpi, placement, layoutKey, targetOther.WorkingArea);
            }
        }
        else
        {
            placement.Left = area.Left + defaultLeftOther;
            placement.Top = area.Top + defaultTopOther;
            window.ApplyPlacement(placement, window.IsWidgetLocked);
        }
        SaveNow();
        return true;
    }


    private void SetWidgetVisibility(WidgetWindowBase window, bool visible)
    {
        if (_isExiting || window.IsClosingOrClosed || !_windows.Contains(window)
            || window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }

        switch (window)
        {
            case FileBoxWindow box:
                box.State.IsHidden = !visible;
                box.SyncGroupSharedProperties();
                if (visible)
                {
                    _windowsHiddenFromTray.Remove(box);
                    if (IsSecondaryWindow(box))
                    {
                        if (_multiScreen?.TryShowSecondaryWindow(box) != true)
                        {
                            box.State.IsHidden = true;
                            box.SyncGroupSharedProperties();
                            return;
                        }
                    }
                    else
                    {
                        ShowRootWindow(box);
                    }
                    if (box.IsEdgeDocked)
                    {
                        _edgeDock.ApplyAll();
                    }
                }
                else
                {
                    _windowsHiddenFromTray.Remove(box);
                    box.HideFromApp();
                    if (box.IsEdgeDocked)
                    {
                        _edgeDock.ApplyAll();
                    }
                }
                break;
            case NoteWidgetWindow note:
                note.State.IsHidden = !visible;
                _windowsHiddenFromTray.Remove(note);
                if (visible)
                {
                    if (IsSecondaryWindow(note))
                    {
                        if (_multiScreen?.TryShowSecondaryWindow(note) != true)
                        {
                            note.State.IsHidden = true;
                            return;
                        }
                    }
                    else
                    {
                        ShowRootWindow(note);
                    }
                }
                else
                {
                    note.HideFromApp();
                }
                break;
            default:
                return;
        }

        UpdateSamplingMode();
        ScheduleSave();
    }

    private void DeleteWidget(WidgetWindowBase window)
    {
        if (window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }

        var message = window switch
        {
            NoteWidgetWindow => "将删除此便签及其中的文字。继续吗？",
            InformationWidgetWindow { ComponentKind: { } kind } =>
                $"将从桌面隐藏“{DesktopExperienceRules.GetComponentName(kind)}”。继续吗？",
            QuickPlacesWindow => "将从桌面隐藏“快捷入口”。继续吗？",
            PeripheralBatteryWidgetWindow => "将从桌面隐藏“外设电量”。继续吗？",
            FocusWidgetWindow => "将从桌面隐藏“计时”。继续吗？",
            ResidentLauncherWindow => "将从桌面隐藏“常驻总览卡”。继续吗？",
            InformationWidgetWindow => "将删除此桌面信息组件及其本机设置。继续吗？",
            TodoWidgetWindow => "将删除此待办及其中的项目。继续吗？",
            FileBoxWindow box when box.IsGrouped =>
                $"将删除此分组收纳盒中的全部 {box.Tabs.Count} 个标签页及其映射（不删除原文件）。继续吗？",
            FileBoxWindow => "将删除此文件收纳盒及其中的映射。继续吗？",
            _ => "将删除此组件。继续吗？"
        };
        var answer = System.Windows.MessageBox.Show(
            message,
            "删除组件",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        RemoveWidget(window);
    }

    private void RemoveWidget(WidgetWindowBase window)
    {
        if (window is FileBoxWindow { IsUnclaimedDesktop: true })
        {
            return;
        }
        if (window is FileBoxWindow && _state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }

        if (_multiScreen?.TryRemoveSecondaryWindow(window) == true)
        {
            return;
        }

        switch (window)
        {
            case TodoWidgetWindow todo:
                var wasPrimary = IsPrimaryTodo(todo.State);
                _state.TodoWidgets.RemoveAll(x => x.Id == todo.State.Id);
                var remainingPrimary = ScreenProfileAccessor.GetTodosForScreen(_state, screenKey: null);
                // With the last one gone the to-do card is off, so a later settings change
                // does not bring back an empty one.
                if (remainingPrimary.Count == 0)
                {
                    _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo).IsVisible = false;
                    _settingsWindow?.RefreshDesktopExperience();
                }
                else if (wasPrimary)
                {
                    SyncComponentFromTodo(
                        _state.DesktopExperience.GetComponent(DesktopComponentKind.Todo),
                        remainingPrimary[0]);
                    _settingsWindow?.RefreshDesktopExperience();
                }
                break;
            case NoteWidgetWindow note:
                _state.NoteWidgets.RemoveAll(x => x.Id == note.State.Id);
                break;
            case QuickPlacesWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.QuickLaunch).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case PeripheralBatteryWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible = false;
                _topBarEnvironment.UpdatePeripheralBatterySource();
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case FocusWidgetWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.FocusAssistant).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case ResidentLauncherWindow:
                _state.DesktopExperience.GetComponent(DesktopComponentKind.ResidentLauncher).IsVisible = false;
                _settingsWindow?.RefreshDesktopExperience();
                break;
            case InformationWidgetWindow information:
                if (information.ComponentKind is { } kind)
                {
                    _state.DesktopExperience.GetComponent(kind).IsVisible = false;
                    _settingsWindow?.RefreshDesktopExperience();
                }
                else
                {
                    _state.InformationWidgets.RemoveAll(x => x.Id == information.State.Id);
                    _settingsWindow?.Close();
                }
                break;
            case FileBoxWindow box:
                var tabIds = box.Tabs.Select(tab => tab.Id).ToHashSet();
                _state.FileBoxes.RemoveAll(x => tabIds.Contains(x.Id));
                _settingsWindow?.RefreshUnclaimedDesktopSettings();
                // Category boxes the user deleted are not created again by organising.
                foreach (var tab in box.Tabs)
                {
                    if (tab.DesktopCategory != DesktopGroupCategory.None
                        && !_state.DismissedDesktopCategories.Contains(tab.DesktopCategory))
                    {
                        _state.DismissedDesktopCategories.Add(tab.DesktopCategory);
                    }
                }
                break;
        }
        _windows.Remove(window);
        window.CanClose = true;
        window.Close();
        if (window is PeripheralBatteryWidgetWindow)
        {
            _topBarEnvironment.UpdatePeripheralBatterySource();
        }
        UpdateSamplingMode();
        SaveNow();
    }

    private void Backup()
    {
        CaptureAll();
        try
        {
            var path = _store.CreateBackup(_state);
            _trayIcon.ShowBalloonTip(
                2500,
                "备份完成",
                $"已保存到 {path}",
                TrayTipKind.Info);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportSaveFailure(exception);
        }
    }

    private static Version AppVersion =>
        typeof(WidgetCoordinator).Assembly.GetName().Version ?? new Version(0, 1, 0);

    private static ThemeArea WorkArea()
    {
        var area = SystemParameters.WorkArea;
        return new ThemeArea(area.Left, area.Top, area.Width, area.Height);
    }

    private string ExportTheme(string path, string themeName)
    {
        CaptureAll();
        var package = ThemeRules.Export(_state, themeName, WorkArea(), AppVersion);
        var preview = ThemePreviewRenderer.Render(package);
        var icons = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (_, entry, iconFile) in ThemeRules.IconSources(_state))
        {
            if (_iconStore.ReadPng(iconFile) is { } bytes)
            {
                icons[entry] = bytes;
            }
        }

        bool previewWritten;
        using (var stream = File.Create(path))
        {
            previewWritten = ThemeArchive.Write(stream, package, preview, icons);
        }
        var iconCount = package.Bindings.Apps.Count(binding => binding.IconEntry is not null);
        var message = $"已导出主题“{package.Manifest.Name}”：{package.Tokens.Components.Count} 个组件，{package.Bindings.Apps.Count} 个 Dock 应用槽位";
        if (iconCount > 0)
        {
            message += $"，{iconCount} 个自定义图标";
        }
        return previewWritten ? message : message + "；预览图未能生成，主题包不含预览图";
    }

    private static ThemeReadResult ReadTheme(string path)
    {
        using var stream = File.OpenRead(path);
        return ThemeArchive.Read(stream, AppVersion);
    }

    private async Task<ThemeImportOutcome> ImportThemeAsync(string path)
    {
        var read = ReadTheme(path);
        if (read.Package is not { } package)
        {
            return new ThemeImportOutcome(false, read.Error, []);
        }

        var resolver = await Task.Run(ThemeAppResolver.Create);
        var bindings = ThemeRules.ResolveBindings(package.Bindings, resolver.Resolve);

        CaptureAll();
        _store.CreateBackup(_state, allowWhenReloadRequired: false);
        ThemeRules.ApplyVisuals(package, _state.DesktopExperience, WorkArea());
        ApplyDesktopExperience(_state.DesktopExperience);
        var taskbarBefore = _state.Taskbar.Mode;
        ThemeRules.ApplyStyle(package, _state.Style, _state.Taskbar);
        ApplyStyleSettings();
        _lastAppliedStyle = _state.Style.Clone();
        if (_state.Taskbar.Mode != taskbarBefore)
        {
            _ = ApplyTaskbarModeAsync();
            _settingsWindow?.RefreshTaskbarSettings();
        }

        _pendingThemeIcons = read.Icons ?? new Dictionary<string, byte[]>();
        // The replaced pins' icons stay on disk: the backup just made still refers to them.
        // Each import adds at most MaximumIcons small files; prune unreferenced ones if
        // repeated imports ever make the folder matter.
        for (var index = 0; index < bindings.Resolved.Count; index++)
        {
            bindings.Resolved[index].IconFile = SaveThemeIcon(bindings.ResolvedIconEntries[index]);
        }
        _state.Dock.IsEnabled = package.Bindings.DockEnabled;
        _state.Dock.VisibilityMode = package.Bindings.DockVisibility;
        // Pinned folders and files are personal and not part of a theme; they stay.
        _state.Dock.PinnedApps = bindings.Resolved
            .Concat(_state.Dock.PinnedApps.Where(DockPinRules.IsPathPin))
            .ToList();
        ThemeRules.ApplyTopBar(package, _state.TopBar);
        _topBar.Apply();
        _ = SyncTopBarDesktopIconsSuppressionAsync();
        _dock.Apply();
        RefreshInformationCardVisibility();
        UpdateSamplingMode();
        SaveNow();
        _settingsWindow?.RefreshDockSettings();
        _settingsWindow?.RefreshTopBarSettings();

        var message = $"已应用主题“{package.Manifest.Name}”，原设置已备份";
        if (bindings.Missing.Count == 0)
        {
            return new ThemeImportOutcome(true, message, []);
        }

        message += "；本机未找到："
            + string.Join("、", bindings.Missing.Select(binding =>
                binding.DisplayName.Length > 0 ? binding.DisplayName : AppSlotCatalog.GetName(binding.Slot)))
            + "，可在绑定向导或 Dock 页手动添加";
        var missingSlots = bindings.Missing
            .Select(binding => new ThemeMissingSlot(binding, package.Bindings.Apps.IndexOf(binding)))
            .ToList();
        return new ThemeImportOutcome(true, message, missingSlots);
    }

    private string? SaveThemeIcon(string? entry) =>
        entry is not null && _pendingThemeIcons.TryGetValue(entry, out var bytes)
            ? _iconStore.SaveFromPng(bytes)
            : null;

    /// <summary>Pins the app the binding wizard picked for one missing slot, at that
    /// slot's original position among the theme's dock bindings.</summary>
    private BindOutcome PinBoundApp(ThemeAppBinding binding, string executablePath, int originalIndex)
    {
        if (!string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new BindOutcome(false, "只能绑定应用程序（.exe）或指向应用程序的快捷方式");
        }

        var app = DockPinRules.CreateFromExecutable(executablePath);
        if (app is null)
        {
            return new BindOutcome(false, "无法识别所选应用");
        }
        app.DisplayName = binding.DisplayName.Length > 0
            ? binding.DisplayName
            : DockAppResolver.GetFileDescription(executablePath) ?? app.DisplayName;

        var index = originalIndex >= 0
            ? Math.Min(originalIndex, _state.Dock.PinnedApps.Count)
            : _state.Dock.PinnedApps.Count;
        if (!DockPinRules.Pin(_state.Dock, app, index))
        {
            return new BindOutcome(false, $"{app.DisplayName} 已在 Dock 中");
        }

        app.IconFile = SaveThemeIcon(binding.IconEntry);
        _dock.Apply();
        SaveNow();
        _settingsWindow?.RefreshDockSettings();
        return new BindOutcome(true, $"已将 {app.DisplayName} 绑定到“{AppSlotCatalog.GetName(binding.Slot)}”槽位");
    }

    // The backup is queued and applied by the next instance before it loads any state.
    private void RestoreBackupAndRestart(string backupPath)
    {
        CaptureAll();
        _store.ScheduleRestore(backupPath, _state);
        var executable = Environment.ProcessPath;
        if (executable is not null)
        {
            var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
            foreach (var argument in _launchArguments.Append(App.WaitForPreviousInstanceSwitch))
            {
                startInfo.ArgumentList.Add(argument);
            }
            Process.Start(startInfo)?.Dispose();
        }
        Exit();
    }

    private static bool EvaluateHostUnexpectedlyElevated() =>
        ProcessElevationWarningRules.ShouldWarnElevatedHost(
            Environment.IsPrivilegedProcess,
            ShellSurfaceNativeMethods.GetExplorerElevationStatus());

    private bool RefreshHostUnexpectedlyElevated()
    {
        _isHostUnexpectedlyElevated = EvaluateHostUnexpectedlyElevated();
        if (_elevatedModeMenuItem is not null)
        {
            _elevatedModeMenuItem.Visible = _isHostUnexpectedlyElevated;
        }
        return _isHostUnexpectedlyElevated;
    }

    private async Task<string?> RestartUnelevatedAsync()
    {
        if (_restartingUnelevated || _isExiting)
        {
            return null;
        }
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            return ProcessElevationWarningRules.RestartFailedMessage;
        }

        _restartingUnelevated = true;
        string? handoffPath = null;
        try
        {
            if (!TrySaveNow())
            {
                return ProcessElevationWarningRules.RestartSaveFailedMessage;
            }

            Directory.CreateDirectory(_store.DataDirectory);
            handoffPath = Path.Combine(_store.DataDirectory, $"handoff-{Guid.NewGuid():N}.status");
            var args = _launchArguments
                .Append(App.WaitForPreviousInstanceSwitch)
                .Append($"{App.WaitForPreviousPidSwitchPrefix}{Environment.ProcessId}")
                .Append($"{App.UnelevatedHandoffSwitchPrefix}{handoffPath}")
                .Select(arg => arg.Contains(' ') ? $"\"{arg}\"" : arg);
            var arguments = string.Join(" ", args);

            var launched = await ShellSurfaceNativeMethods.TryLaunchUnelevatedViaExplorerAsync(
                executable,
                arguments,
                timeoutMs: 5000);
            if (!launched)
            {
                return ProcessElevationWarningRules.RestartFailedMessage;
            }

            var handoffStatus = await WaitForHandoffStatusAsync(handoffPath, timeoutMs: 5000);
            if (string.Equals(handoffStatus, "normal", StringComparison.OrdinalIgnoreCase))
            {
                Exit();
                return null;
            }
            if (string.Equals(handoffStatus, "elevated", StringComparison.OrdinalIgnoreCase))
            {
                return ProcessElevationWarningRules.RestartStillElevatedMessage;
            }
            return ProcessElevationWarningRules.RestartUnconfirmedMessage;
        }
        finally
        {
            if (handoffPath is not null)
            {
                try
                {
                    if (File.Exists(handoffPath))
                    {
                        File.Delete(handoffPath);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine($"清理降权重启握手文件失败：{exception}");
                }
            }
            _restartingUnelevated = false;
        }
    }

    private static async Task<string?> WaitForHandoffStatusAsync(string handoffPath, int timeoutMs)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (File.Exists(handoffPath))
            {
                try
                {
                    var text = File.ReadAllText(handoffPath).Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // File may still be flushing; retry briefly.
                }
            }

            if (Environment.TickCount64 >= deadline)
            {
                return null;
            }
            await Task.Delay(80);
        }
    }

    private void OpenDataDirectory()
    {
        Directory.CreateDirectory(_store.DataDirectory);
        Process.Start(new ProcessStartInfo(_store.DataDirectory) { UseShellExecute = true });
    }

    private DiagnosticEnvironmentSnapshot BuildDiagnosticEnvironmentSnapshot()
    {
        var liveMonitors = MonitorCatalog.GetAll();
        var monitorInfos = new List<DiagnosticMonitorInfo>(liveMonitors.Count);
        for (var i = 0; i < liveMonitors.Count; i++)
        {
            var m = liveMonitors[i];
            monitorInfos.Add(new DiagnosticMonitorInfo(
                Index: i + 1,
                IsPrimary: m.IsPrimary,
                Width: m.Bounds.Width,
                Height: m.Bounds.Height,
                DpiPercent: (int)(m.Dpi * 100 / 96),
                WorkLeft: m.WorkingArea.Left,
                WorkTop: m.WorkingArea.Top,
                WorkWidth: m.WorkingArea.Width,
                WorkHeight: m.WorkingArea.Height));
        }

        var match = DesktopModeRules.Match(_state.Dock, _state.Taskbar, _state.TopBar);
        var modeName = match.Mode switch
        {
            DesktopMode.AppleStyle => "通透苹果桌面",
            DesktopMode.IceBlueHybrid => "冰蓝经典",
            _ => "原生桌面"
        };
        var modeSummary = match.Differences.Count == 0
            ? modeName
            : $"{modeName}（自定义 {match.Differences.Count} 项）";

        var dockSummary = !_state.Dock.IsEnabled
            ? "关"
            : $"{_state.Dock.Edge}/{_state.Dock.VisibilityMode}" +
              (_state.Dock.ReleaseWhenMaximized ? "/最大化让位" : string.Empty);
        for (var i = 0; i < liveMonitors.Count; i++)
        {
            if (_dock.DescribeLayout(liveMonitors[i].MonitorHandle) is { } layout)
                dockSummary += $" [屏{i + 1} {layout}]";
        }

        var taskbarSummary = _taskbarFullHide.IsActive
            ? "完全隐藏(运行中)"
            : _state.Taskbar.FullHide
                ? $"完全隐藏(未生效:{ReadTaskbarFullHideStatus().Status})"
                : string.IsNullOrEmpty(_taskbar.Problem)
                    ? $"{_state.Taskbar.Mode}(当前:{_taskbar.ActiveMode})"
                    : $"{_state.Taskbar.Mode}(当前:{_taskbar.ActiveMode}，异常:{_taskbar.Problem})";

        var topBarSummary = !_state.TopBar.IsEnabled
            ? "关"
            : $"{_state.TopBar.DisplayMode}/{_state.TopBar.VisibilityMode}";

        var cleanDesktopSummary = _state.CleanDesktopEnabled
            ? $"开(未归类={(_state.UnclaimedDesktopEnabled ? "开" : "关")})"
            : "关";

        var multiScreenEnabled = _state.MultiScreen?.IsEnabled == true;
        var savedScreenCount = _state.MultiScreen?.Screens.Count ?? 0;
        var multiScreenSummary = multiScreenEnabled
            ? $"每屏独立(档案:{savedScreenCount})"
            : "共用桌面";

        return new DiagnosticEnvironmentSnapshot(
            AppVersion: StartupLog.BuildVersion,
            OsVersion: RuntimeDiagnostics.ReadOsVersionDescription(),
            Is64BitProcess: Environment.Is64BitProcess,
            CultureName: System.Globalization.CultureInfo.CurrentCulture.Name,
            OemCodePage: System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage,
            IsElevated: Environment.IsPrivilegedProcess,
            ElevatedHelperEnabled: _state.Dock.AllowElevatedWindowControl,
            ElevatedHelperRunning: _dock.IsElevatedHelperRunning,
            IsRemoteSession: TaskbarNativeMethods.GetSystemMetrics(TaskbarNativeMethods.SmRemoteSession) != 0,
            InteractiveQa: _interactiveQa,
            CapturedAt: DateTimeOffset.Now,
            Monitors: monitorInfos,
            DesktopModeSummary: modeSummary,
            DockSummary: dockSummary,
            TaskbarSummary: taskbarSummary,
            TopBarSummary: topBarSummary,
            CleanDesktopSummary: cleanDesktopSummary,
            MultiScreenSummary: multiScreenSummary,
            GameModeActive: IsGameModeActive,
            DetailedRecordingEnabled: RuntimeDiagnostics.IsDetailedRecordingEnabled,
            ActiveWidgetCount: _windows.Count,
            FileBoxCount: _state.FileBoxes.Count);
    }

    private FileBoxState? EnsureUnclaimedDesktopBox()
    {
        if (!_state.CleanDesktopEnabled)
        {
            return null;
        }

        var box = _state.FileBoxes.FirstOrDefault(box => box.IsUnclaimedDesktop);
        if (box is null)
        {
            var offset = (_state.FileBoxes.Count % 5) * 24;
            box = new FileBoxState
            {
                IsUnclaimedDesktop = true,
                Title = UnclaimedDesktopRules.Title,
                Placement = new WindowPlacement
                {
                    Left = 432 + offset,
                    Top = 92 + offset,
                    Width = 366,
                    Height = 306
                }
            };
            UseSharedLook(box.Appearance);
            _state.FileBoxes.Add(box);
        }
        return box;
    }

    private void SetCleanDesktopPreference(bool enabled)
    {
        if (_state.CleanDesktopEnabled == enabled)
        {
            return;
        }

        _fileBoxAutomationRevision++;
        _state.CleanDesktopEnabled = enabled;
        _unclaimedDesktopNeedsScan = enabled;
        _unclaimedHighlightPaths.Clear();
        SyncUnclaimedDesktopWindow();
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ApplyFileBoxAutomation();
        _settingsWindow?.RefreshWidgetsAfterGroupChange(null);
        ScheduleSave();
    }

    /// <summary>
    /// Updates file-box mappings and watched folders after startup, watcher notices or box changes.
    /// Filesystem checks run off the UI thread.
    /// </summary>
    private async Task SweepGoneFileMappings()
    {
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            return;
        }
        if (_isSweepingGoneMappings)
        {
            _sweepGoneAgain = true;
            return;
        }
        _isSweepingGoneMappings = true;
        try
        {
            do
            {
                _sweepGoneAgain = false;
                // Renamed originals keep their mappings instead of being cleared as gone.
                await FollowExternalRenamesAsync();
                var revision = _fileBoxAutomationRevision;
                var items = _state.FileBoxes.Where(box => !box.IsUnclaimedDesktop)
                    .SelectMany(box => box.Items).Select(item => (item.Id, item.Path)).ToArray();
                var excluded = _state.FileBoxes.SelectMany(box => box.AutoCollectExcludedPaths).Distinct().ToArray();
                // Mappings mid-way through a rename chain are not gone yet.
                var goneCandidates = items.Where(item => !IsRenameInFlight(item.Path)).ToArray();
                var goneExclusionCandidates = excluded.Where(path => !IsRenameInFlight(path)).ToArray();
                var readDesktop = _state.CleanDesktopEnabled;
                var (gonePaths, parents, desktop, goneExclusions) = await Task.Run(() =>
                {
                    var desktop = readDesktop ? FileMappingService.ReadDesktopEntries(DesktopDirectories()) : null;
                    return (FileMappingService.CollectGonePaths(goneCandidates),
                        FileMappingService.CollectExistingParentDirectories(items.Select(item => item.Path)),
                        desktop,
                        FileMappingService.CollectGoneAutoCollectionExclusions(goneExclusionCandidates));
                });
                if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
                {
                    return;
                }
                if (revision != _fileBoxAutomationRevision)
                {
                    continue;
                }

                if (FileMappingService.RemoveAutoCollectionExclusions(_state.FileBoxes, goneExclusions) > 0)
                {
                    ScheduleSave();
                }

                if (gonePaths.Count > 0)
                {
                    foreach (var box in _windows.OfType<FileBoxWindow>())
                    {
                        var clearedHere = box.RemoveGoneMappings(gonePaths);
                        if (clearedHere > 0)
                        {
                            box.SetOperationStatus($"已自动移除 {clearedHere} 项已失效映射");
                        }
                    }
                }
                _mappingWatcher.UpdateWatchedDirectories(parents);
                if (_state.CleanDesktopEnabled && desktop is not null)
                {
                    RefreshUnclaimedDesktopMappings(desktop);
                }
            }
            while (_sweepGoneAgain && !_isExiting);
        }
        finally
        {
            _isSweepingGoneMappings = false;
        }
    }

    private static string[] DesktopDirectories() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
    ];

    private static IReadOnlyList<string> CollectImportableDesktopEntries() =>
        FileMappingService.EnumerateDirectChildren(DesktopDirectories());

    /// <summary>
    /// Turns file-box automation on or off and applies it: on starts watching the mapped
    /// folders and the desktops, off tears every watcher down so the feature costs nothing.
    /// </summary>
    private void SetFileBoxAutomation(bool enabled)
    {
        if (_state.FileBoxAutomationEnabled == enabled)
        {
            return;
        }

        _fileBoxAutomationRevision++;
        _state.FileBoxAutomationEnabled = enabled;
        _state.FileBoxAutoCollectHintShown = true;
        ApplyFileBoxAutomation();
        ScheduleSave();
    }

    private void ApplyFileBoxAutomation()
    {
        if (UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            _mappingWatcher.UpdateImportDirectories(DesktopDirectories().Where(path => path.Length > 0));
            // The sweep establishes the watched folders and clears anything already gone.
            _mappingWatcher.RequestSweep();
        }
        else
        {
            _mappingWatcher.UpdateImportDirectories([]);
            _mappingWatcher.UpdateWatchedDirectories([]);
        }
    }

    /// <summary>
    /// Imports items that appeared on the desktop while the app was running into the boxes
    /// that already exist (custom collect rules and the category boxes). No new boxes are
    /// created and partial downloads are skipped; they arrive when renamed to the final
    /// name. Runs off the watcher; the scan stays off the UI thread.
    /// </summary>
    private async Task<IReadOnlySet<string>> ImportNewDesktopEntries(IReadOnlyList<string> paths)
    {
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            return System.Collections.Frozen.FrozenSet<string>.Empty;
        }
        // A renamed desktop item already mapped in a box stays there instead of arriving as new.
        await FollowExternalRenamesAsync();
        var revision = _fileBoxAutomationRevision;
        var prepared = await Task.Run(() => FileMappingService.PrepareAutomaticDesktopEntries(paths));
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state) || revision != _fileBoxAutomationRevision)
        {
            return System.Collections.Frozen.FrozenSet<string>.Empty;
        }
        if (_state.CleanDesktopEnabled)
        {
            _mappingWatcher.RequestSweep();
        }
        if (prepared.Entries.Count == 0 || !UnclaimedDesktopRules.ShouldAutoCollectIntoOrdinaryBoxes(_state))
        {
            return prepared.TemporarilyHiddenPaths;
        }

        // Route and commit together on the UI thread after the filesystem checks finish.
        var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
        var distribution = FileMappingService.DistributePreparedAutomatically(prepared, boxes, _state.FileBoxes);
        foreach (var (boxId, candidates) in distribution.ByBox)
        {
            if (FindPrimaryFileBoxWindow(boxId) is { } boxWindow)
            {
                var added = boxWindow.AddPreparedAutomaticMappingsToBox(boxId, candidates);
                if (added > 0)
                {
                    boxWindow.SetOperationStatus($"已自动收纳 {added} 项新桌面项目");
                }
            }
            else if (_state.CleanDesktopEnabled
                && FileMappingService.AddPrepared(boxes.First(box => box.Id == boxId), candidates, explicitImport: false) > 0)
            {
                // The saved primary layout can exist while its display is disconnected.
                ScheduleSave();
            }
        }
        return prepared.TemporarilyHiddenPaths;
    }

    /// <summary>
    /// The "自动整理" button of one box. Only the unclaimed desktop view triggers the full
    /// desktop setup (tray "一键整理桌面"). A regular box — including the active tab of a
    /// grouped multi-tab box — operates strictly on <c>window.State</c>: if it has collect
    /// rules or a category, it takes only what its own rules match and clears its own gone
    /// mappings; if it has no collect rules, it only cleans its own confirmed-gone mappings.
    /// </summary>
    private async Task OrganizeFromBoxAsync(FileBoxWindow window)
    {
        var activeTab = window.State;
        var plan = FileMappingService.PlanSingleBoxOrganize(activeTab);
        if (plan.Action == SingleBoxOrganizeAction.FullDesktop)
        {
            await OrganizeDesktopAsync();
            return;
        }
        if (_isOrganizingDesktop)
        {
            return;
        }

        _isOrganizingDesktop = true;
        try
        {
            CaptureAll();
            var items = activeTab.Items.Select(item => (item.Id, item.Path)).ToArray();
            var gonePaths = await Task.Run(() => FileMappingService.CollectGonePaths(items));
            if (_isExiting)
            {
                return;
            }
            var cleared = gonePaths.Count > 0 ? window.RemoveGoneMappings(gonePaths, activeTab.Id) : 0;

            if (plan.Action == SingleBoxOrganizeAction.ActiveBoxCleanOnly)
            {
                if (cleared > 0)
                {
                    SaveNow();
                }
                window.SetOperationStatus(cleared > 0
                    ? $"已清除 {cleared} 项已失效映射；本盒未设置收纳规则，可在设置中配置规则或用托盘“一键整理桌面”整理全部"
                    : "本盒未设置收纳规则，可在设置中配置规则或用托盘“一键整理桌面”整理全部");
                return;
            }

            var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
            var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
            var distribution = await Task.Run(() =>
                FileMappingService.Distribute(CollectImportableDesktopEntries(), boxes, claimed));
            if (_isExiting)
            {
                return;
            }
            var (mine, elsewhere) = FileMappingService.SliceForBoxes(distribution, plan.TargetBoxIds);
            var added = 0;
            foreach (var (boxId, paths) in mine)
            {
                added += await window.AddMappingsToBoxAsync(boxId, paths);
            }

            SaveNow();
            var status = $"整理完成：新增 {added} 项";
            if (cleared > 0)
            {
                status += $"；清除 {cleared} 项已失效映射";
            }
            if (elsewhere > 0)
            {
                status += $"；另有 {elsewhere} 项不属于本盒，可用托盘“一键整理桌面”整理全部";
            }
            window.SetOperationStatus(status);
        }
        catch (Exception ex)
        {
            window.SetOperationStatus("整理未完成");
            StartupLog.Write($"自动整理单个收纳盒失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _isOrganizingDesktop = false;
        }
    }

    private async Task OrganizeDesktopAsync()
    {
        if (_isOrganizingDesktop)
        {
            return;
        }

        _isOrganizingDesktop = true;
        try
        {
            CaptureAll();
            var boxes = ScreenProfileAccessor.FilterPrimaryFileBoxes(_state.FileBoxes);
            var items = boxes.SelectMany(box => box.Items).Select(item => (item.Id, item.Path)).ToArray();
            var gonePaths = await Task.Run(() => FileMappingService.CollectGonePaths(items));
            if (_isExiting)
            {
                return;
            }
            var cleared = 0;
            if (gonePaths.Count > 0)
            {
                foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
                {
                    cleared += box.RemoveGoneMappings(gonePaths);
                }
            }

            var claimed = FileMappingService.ClaimedPaths(_state.FileBoxes);
            var distribution = await Task.Run(() =>
                FileMappingService.Distribute(CollectImportableDesktopEntries(), boxes, claimed));

            var added = 0;
            var created = 0;
            var left = 0;
            foreach (var (boxId, paths) in distribution.ByBox)
            {
                if (FindPrimaryFileBoxWindow(boxId) is { } boxWindow)
                {
                    added += await boxWindow.AddMappingsToBoxAsync(boxId, paths);
                }
            }

            // Items no box collects go to the original category boxes, created as needed.
            foreach (var category in new[]
                     {
                         DesktopGroupCategory.Applications,
                         DesktopGroupCategory.Folders,
                         DesktopGroupCategory.Files
                     })
            {
                if (!distribution.Unclaimed.TryGetValue(category, out var paths) || paths.Count == 0)
                {
                    continue;
                }
                if (_state.DismissedDesktopCategories.Contains(category))
                {
                    left += paths.Count;
                    continue;
                }

                FileBoxWindow window;
                var state = _state.FileBoxes.FirstOrDefault(
                    box => ScreenProfileAccessor.IsPrimary(box.ScreenKey) &&
                           !box.IsUnclaimedDesktop &&
                           box.DesktopCategory == DesktopGroupCategory.None &&
                           box.SourceFolder is null &&
                           box.Items.Count == 0 &&
                           box.CollectExtensions.Count == 0 &&
                           !box.CollectFolders &&
                           WidgetTitleRules.IsDefaultFileBoxTitle(box.Title));
                if (state is null)
                {
                    state = CreateCategorizedFileBox(category);
                    _state.FileBoxes.Add(state);
                    window = ShowFileBox(state);
                    created++;
                }
                else
                {
                    window = FindPrimaryFileBoxWindow(state.Id)!;
                    if (window.State.Id == state.Id)
                    {
                        window.AssignDesktopCategory(category, GetCategoryTitle(category));
                    }
                    else
                    {
                        state.DesktopCategory = category;
                        state.Title = GetCategoryTitle(category);
                        window.RefreshTabStripItems();
                    }
                }

                added += await window.AddMappingsToBoxAsync(state.Id, paths);
            }

            MoveSystemPlacesToFolderBox();
            SaveNow();
            var status = $"整理完成：新增 {added} 项，创建 {created} 个分类盒";
            if (cleared > 0)
            {
                status += $"；清除 {cleared} 项已失效映射";
            }
            if (left > 0)
            {
                // Deleted category boxes stay deleted; a box with a collect rule takes them.
                status += $"；{left} 项的分类盒已删除，留在桌面（可给文件收纳盒设置收集规则）";
            }
            foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
            {
                box.SetOperationStatus(status);
            }
            // Hiding the original icons is a separate setting, so the result says where it is
            // while that setting is off.
            var hint = _state.CleanDesktopEnabled
                ? string.Empty
                : "桌面上的原图标仍会显示；在设置的“桌面方案”页开启“隐藏 Windows 桌面图标”后可只显示文件收纳盒。";
            _trayIcon.ShowBalloonTip(
                6000,
                "桌面归类完成",
                $"新增 {added} 项，创建 {created} 个分类盒"
                + (cleared > 0 ? $"，清除 {cleared} 项已失效映射" : string.Empty)
                + $"。{hint}",
                TrayTipKind.Info);
        }
        catch (Exception ex)
        {
            foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
            {
                box.SetOperationStatus("整理未完成");
            }
            _trayIcon.ShowBalloonTip(
                3500,
                "桌面归类未完成",
                ex.Message,
                TrayTipKind.Warning);
        }
        finally
        {
            _isOrganizingDesktop = false;
            if (_state.CleanDesktopEnabled)
            {
                _mappingWatcher.RequestSweep();
            }
        }
    }

    // This PC, the Recycle Bin, Downloads and the desktop folder are places, so they live in
    // the folder box: the desktop-folder category box, or a box that collects folders.
    private (FileBoxWindow Window, FileBoxState Tab)? FolderBoxTarget()
    {
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
        {
            if (box.Tabs.FirstOrDefault(tab => tab.DesktopCategory == DesktopGroupCategory.Folders) is { } catTab)
            {
                return (box, catTab);
            }
        }
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)))
        {
            if (box.Tabs.FirstOrDefault(tab => tab.CollectFolders) is { } collectTab)
            {
                return (box, collectTab);
            }
        }
        return null;
    }

    private void MoveSystemPlacesToFolderBox()
    {
        if (FolderBoxTarget() is not { } target)
        {
            return;
        }
        foreach (var box in _windows.OfType<FileBoxWindow>().Where(box => !IsSecondaryWindow(box)).ToList())
        {
            box.MoveSystemPlacesToTab(target.Window, target.Tab);
        }
    }

    private FileBoxState CreateCategorizedFileBox(DesktopGroupCategory category)
    {
        var index = category switch
        {
            DesktopGroupCategory.Applications => 0,
            DesktopGroupCategory.Folders => 1,
            DesktopGroupCategory.Files => 2,
            _ => 0
        };
        var state = new FileBoxState
        {
            Title = GetCategoryTitle(category),
            DesktopCategory = category,
            Placement = new WindowPlacement
            {
                Left = 432 + (index * 390),
                Top = 92,
                Width = 366,
                Height = 306
            }
        };
        UseSharedLook(state.Appearance);
        return state;
    }

    private static string GetCategoryTitle(DesktopGroupCategory category) => category switch
    {
        DesktopGroupCategory.Applications => "软件与快捷入口",
        DesktopGroupCategory.Folders => "桌面文件夹",
        DesktopGroupCategory.Files => "桌面文件",
        _ => WidgetTitleRules.DefaultFileBoxTitle
    };

    private void ScheduleSave()
    {
        if (_isExiting)
        {
            return;
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async void SaveDeferred()
    {
        _saveTimer.Stop();
        CaptureAll();
        Task<Exception?> save;
        try
        {
            save = _store.SaveDeferred(_state);
        }
        catch (InvalidDataException exception)
        {
            _deferredSave = null;
            ReportSaveFailure(exception);
            return;
        }
        if (ReferenceEquals(_deferredSave, save))
        {
            return;
        }
        _deferredSave = save;
        var error = await save;
        if (!ReferenceEquals(_deferredSave, save))
        {
            return;
        }
        _deferredSave = null;
        if (error is null)
        {
            _saveFailureShown = false;
        }
        else
        {
            ReportSaveFailure(error);
        }
        UpdateLegacyRootNotice(allowAutoShow: false);
    }

    private void SaveNow() => _ = TrySaveNow();

    private bool TrySaveNow()
    {
        _saveTimer.Stop();
        _deferredSave = null;
        CaptureAll();
        var saved = false;
        try
        {
            _store.Save(_state);
            _saveFailureShown = false;
            saved = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ReportSaveFailure(exception);
        }
        UpdateLegacyRootNotice(allowAutoShow: false);
        return saved;
    }

    private void ReportSaveFailure(Exception exception)
    {
        StartupLog.Write($"保存失败：{exception.Message}");
        if (_saveFailureShown)
        {
            return;
        }
        _saveFailureShown = true;
        var message = _store.RequiresReloadBeforeSaving
            ? "原设置暂时无法读取。可用“立即备份”单独保存本次修改。文件可访问后可重启。"
            : "设置暂时无法保存，稍后修改时会再次尝试。";
        _trayIcon.ShowBalloonTip(5000, "冰蓝桌面", message, TrayTipKind.Warning);
    }

    private void CaptureAll()
    {
        foreach (var window in _windows)
        {
            Capture(window);
        }
    }

    private bool TryOpenTrayForApplication(nint monitorHandle, IReadOnlySet<uint>? focusedAttentionProcessIds = null)
    {
        if (_exitRequested || _isExiting)
        {
            return false;
        }

        try
        {
            return _topBar.TryOpenTrayForApplication(monitorHandle, focusedAttentionProcessIds);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"冰蓝托盘入口自动唤起失败：{exception}");
            return false;
        }
    }

    private async Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)> LoadHiddenTrayIconsAsync(
        nint panel, TraySnapshot snapshot, bool manualRetry, CancellationToken cancellationToken)
    {
        if (_exitRequested || _isExiting || _closingTrayOverflow is not null) return (null, true);
        var pid = snapshot.ExplorerProcessId;
        var unmatched = snapshot.HiddenIconKeys();
        var probe = _hiddenTrayProbe;
        if (probe is null || probe.IsCompleted || _hiddenTrayProbePid != pid)
        {
            _hiddenTrayProbePid = pid;
            probe = _hiddenTrayProbe = Task.Run(() =>
                (pid, TrayOverflowController.HasOverflowChevron(pid), TaskbarFullHideWindows.ReadExplorerStart(pid)));
        }
        try
        {
            var observed = await probe.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
            if (observed.Pid != pid || TrayReader.ReadExplorerProcessId() != pid) return (null, true);
            if (_exitRequested || _isExiting || _closingTrayOverflow is not null
                || DockNativeMethods.GetForegroundWindow() != panel) return (null, true);
            var explorer = new TrayExplorerInstance(pid, observed.Start);
            if (_syncedTrayExplorer is { } syncedExplorer && (syncedExplorer.ProcessId != explorer.ProcessId
                || (syncedExplorer.StartedUtcTicks.HasValue && explorer.StartedUtcTicks.HasValue
                    && syncedExplorer.StartedUtcTicks != explorer.StartedUtcTicks)))
            {
                _syncedTrayRegisteredKeys.Clear();
            }
            var hasNewUnmatched = TrayOverflowBootstrapRules.HasNewUnmatchedRegisteredIcons(unmatched, _syncedTrayRegisteredKeys)
                || (manualRetry && unmatched.Length > 0);
            var decision = TrayOverflowBootstrapRules.Decide(explorer, snapshot.HasReadableOverflow,
                observed.HasChevron, manualRetry, snapshot.HasOverflowReadError,
                taskbarHidden: _taskbarFullHide.IsActive, hasNewUnmatchedRegisteredIcons: hasNewUnmatched);
            if (decision == TrayOverflowBootstrapDecision.Skip) return default;
            if (decision == TrayOverflowBootstrapDecision.OfferRetry) return (null, true);
            var controller = _trayOverflow ??= new TrayOverflowController();
            if (controller.IsStopping || controller.IsBootstrapping || controller.IsInvoking) return (null, true);
            var (nativeOverflowClosed, noChevron) = await controller.BootstrapAsync(panel, pid,
                () =>
                {
                    _syncedTrayExplorer = explorer;
                    foreach (var key in unmatched) _syncedTrayRegisteredKeys.Add(key);
                }, cancellationToken);
            if (cancellationToken.IsCancellationRequested) return default;
            _syncedTrayExplorer = explorer;
            foreach (var key in unmatched) _syncedTrayRegisteredKeys.Add(key);

            var fresh = await TrayReader.ReadSnapshotAsync().WaitAsync(TrayReader.OperationTimeout, cancellationToken);
            var sameExplorer = fresh?.ExplorerProcessId == pid;
            var overflowReady = fresh?.HasReadableOverflow == true || noChevron;
            var needsRetry = TrayOverflowBootstrapRules.NeedsRetry(nativeOverflowClosed, sameExplorer, overflowReady);
            if (!needsRetry && fresh is { HasUnresolvedOverflowArtwork: true })
                _syncedTrayRegisteredKeys.UnionWith(fresh.MissingArtworkKeys());
            return (fresh?.Entries, needsRetry);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return default; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"隐藏托盘图标读取失败：{exception}");
            return (null, true);
        }
    }

    internal Task<string> CloseTrayOverflowAsync()
    {
        if (_closingTrayOverflow is { } pending) return pending;
        if (_trayOverflow is not { } controller) return Task.FromResult("closed");
        return _closingTrayOverflow = CloseControllerAsync(controller);
    }

    private async Task<string> CloseControllerAsync(TrayOverflowController controller)
    {
        // Install the shared task before cleanup can finish synchronously.
        await Task.Yield();
        try
        {
            var result = await controller.CloseAsync();
            if (result == "closed")
            {
                controller.Dispose();
                if (ReferenceEquals(_trayOverflow, controller)) _trayOverflow = null;
            }
            return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Debug.WriteLine($"系统托盘清理失败：{exception}");
            return "failed";
        }
        finally
        {
            _closingTrayOverflow = null;
        }
    }

    /// <summary>A newer start asked this instance to make way; same path as the tray's Exit.</summary>
    internal void RequestExit() => Exit();

    /// <summary>A second launch asked this running instance to surface its settings window.</summary>
    internal void RequestOpenSettings()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }
        OpenSettings();
    }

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

    private TrayIconHost BuildTrayIcon(bool interactiveQa)
    {
        _trayBaseText = interactiveQa ? "冰蓝桌面（测试预览）" : "冰蓝桌面";
        var trayIcon = new TrayIconHost(_trayBaseText);
        _legacyRootNoticeMenuItem = trayIcon.AddItem("原桌面卡片未显示…", OpenLegacyRootNoticeFromTray);
        _legacyRootNoticeMenuItem.Visible = false;
        _elevatedModeMenuItem = trayIcon.AddItem("当前为管理员模式 · 切回普通权限…", () => OpenSettings("General"));
        _elevatedModeMenuItem.Visible = _isHostUnexpectedlyElevated;
        _launcherMenuItem = trayIcon.AddItem("打开冰蓝总览卡", () => RunWhenDesktopReady(ToggleLauncherPanel));
        _launcherMenuItem.Visible = _state.LauncherEnabled && !IsManualGameMode;
        _peekMenuItem = trayIcon.AddItem("临时浮起文件收纳盒", () => RunWhenDesktopReady(TogglePeekFileBoxes));
        _peekMenuItem.Visible = !IsManualGameMode;
        trayIcon.AddItem("一键整理桌面", () => RunWhenDesktopReady(async () => await OrganizeDesktopAsync()));
        trayIcon.AddSeparator();
        _toggleDesktopMenuItem = trayIcon.AddItem("隐藏桌面组件", () => RunWhenDesktopReady(ToggleDesktop));
        _gameModeMenuItem = trayIcon.AddItem("免打扰（游戏模式）",
            () => SelectGameModeFromTray(GameModeStatus.Off));
        trayIcon.AddSeparator();
        trayIcon.AddItem("显示桌面信息", () => RunWhenDesktopReady(AddInformation));
        trayIcon.AddItem("新建待办便签", () => RunWhenDesktopReady(AddTodo));
        trayIcon.AddItem("新建普通便签", () => RunWhenDesktopReady(AddNote));
        trayIcon.AddItem("新建文件收纳盒", () => RunWhenDesktopReady(() => AddFileBox()));
        trayIcon.AddItem("框选新建文件收纳盒…", () => RunWhenDesktopReady(StartMarqueeFileBox));
        trayIcon.AddSeparator();
        _updateMenuItem = trayIcon.AddItem(string.Empty, () => OpenSettings("About"));
        _updateMenuItem.Visible = false;
        trayIcon.AddItem("冰蓝桌面设置…", () => OpenSettings());
        trayIcon.AddItem("立即备份", Backup);
        trayIcon.AddItem("打开数据目录", OpenDataDirectory);
        trayIcon.AddSeparator();
        trayIcon.AddItem("退出", Exit);

        trayIcon.Activated += (_, _) => OpenSettings();
        trayIcon.SessionEndingResolved += OnSessionEndingResolved;
        // Only the update notice acts on a click; other notices are plain information.
        trayIcon.BalloonTipClicked += (_, _) => _balloonClicked?.Invoke();
        trayIcon.BalloonTipClosed += (_, _) => _balloonClicked = null;
        return trayIcon;
    }

    // A rough bound over all monitors; Start then moves any card that lands between or off
    // monitors onto the nearest work area.
    private static void SanitizePlacement(WindowPlacement placement) =>
        SanitizePlacement(placement, MonitorCatalog.GetAll());

    internal static void SanitizePlacement(
        WindowPlacement placement,
        IReadOnlyList<MonitorSnapshot> monitors)
    {
        if (monitors.Count == 0)
        {
            var area = new Rect(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
            if (!double.IsFinite(placement.Width)) placement.Width = 320d;
            if (!double.IsFinite(placement.Height)) placement.Height = 240d;
            if (!double.IsFinite(placement.Left)) placement.Left = area.Left;
            if (!double.IsFinite(placement.Top)) placement.Top = area.Top;
            placement.Width = Math.Clamp(placement.Width, 226, Math.Max(226, area.Width));
            placement.Height = Math.Clamp(placement.Height, 72, Math.Max(72, area.Height));
            placement.Left = Math.Clamp(placement.Left, area.Left - placement.Width + 80, area.Right - 80);
            placement.Top = Math.Clamp(placement.Top, area.Top, area.Bottom - 60);
            return;
        }

        var primary = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        var primaryScale = primary.Dpi > 0 ? primary.Dpi / 96d : 1d;
        var minLeft = double.PositiveInfinity;
        var minTop = double.PositiveInfinity;
        var maxRight = double.NegativeInfinity;
        var maxBottom = double.NegativeInfinity;
        var maxMonitorWidth = 226d;
        var maxMonitorHeight = 72d;

        foreach (var monitor in monitors)
        {
            var scale = monitor.Dpi > 0 ? monitor.Dpi / 96d : primaryScale;
            var work = monitor.WorkingArea.HasArea ? monitor.WorkingArea : monitor.Bounds;
            var bounds = monitor.Bounds.HasArea ? monitor.Bounds : work;
            // Encompass both the monitor's own DPI coordinate space and the primary-DPI
            // projection so mixed-DPI secondary monitors and negative offsets stay uncropped.
            minLeft = Math.Min(minLeft, Math.Min(bounds.Left / scale, bounds.Left / primaryScale));
            minTop = Math.Min(minTop, Math.Min(bounds.Top / scale, bounds.Top / primaryScale));
            maxRight = Math.Max(maxRight, Math.Max(bounds.Right / scale, bounds.Right / primaryScale));
            maxBottom = Math.Max(maxBottom, Math.Max(bounds.Bottom / scale, bounds.Bottom / primaryScale));
            maxMonitorWidth = Math.Max(maxMonitorWidth, work.Width / scale);
            maxMonitorHeight = Math.Max(maxMonitorHeight, work.Height / scale);
        }

        if (!double.IsFinite(placement.Width)) placement.Width = 320d;
        if (!double.IsFinite(placement.Height)) placement.Height = 240d;
        if (!double.IsFinite(placement.Left)) placement.Left = primary.WorkingArea.Left / primaryScale;
        if (!double.IsFinite(placement.Top)) placement.Top = primary.WorkingArea.Top / primaryScale;

        var totalWidth = Math.Max(maxMonitorWidth, maxRight - minLeft);
        var totalHeight = Math.Max(maxMonitorHeight, maxBottom - minTop);
        placement.Width = Math.Clamp(placement.Width, 226d, Math.Max(226d, totalWidth));
        placement.Height = Math.Clamp(placement.Height, 72d, Math.Max(72d, totalHeight));
        placement.Left = Math.Clamp(placement.Left, minLeft - placement.Width + 80d, maxRight - 80d);
        placement.Top = Math.Clamp(placement.Top, minTop, maxBottom - 60d);
    }

    /// <summary>
    /// The top bar's view of the app: shared facts and actions only, so the bar itself
    /// stays a dumb surface and tests can fake every input.
    /// </summary>
    private sealed class TopBarEnvironment(WidgetCoordinator owner) : ITopBarEnvironment
    {
        private volatile bool _weatherInFlight;
        private bool _peripheralSourceStarted;
        private PeripheralBatteryService? _peripheralBattery;
        private Task? _peripheralRefresh;
        private CancellationTokenSource? _peripheralCancellation;
        private int _peripheralSourceGeneration;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private SmtcMediaService? _mediaService;
        // Kept while paused (e.g. game mode) so cards keep their last reading instead of flashing unconfigured.
        private PeripheralBatterySnapshot? _peripheralLastSnapshot;

        public bool Use24HourClock => owner.InformationState().Use24HourClock;

        public bool ShowDate => owner.InformationState().ShowDate;

        public bool ShowLunarDate => owner.InformationState().ShowLunarDate;

        public WeatherSnapshot? ReadWeather()
        {
            var information = owner.InformationState();
            return information.HasWeatherLocation
                ? owner._weatherService.GetLastSnapshot(
                    information.WeatherCity,
                    information.WeatherLatitude!.Value,
                    information.WeatherLongitude!.Value)
                : null;
        }

        public void RefreshWeatherIfDue()
        {
            var information = owner.InformationState();
            if (!information.HasWeatherLocation || _weatherInFlight)
            {
                return;
            }

            var city = information.WeatherCity;
            var latitude = information.WeatherLatitude!.Value;
            var longitude = information.WeatherLongitude!.Value;
            var now = DateTimeOffset.Now;
            if (!owner._weatherService.IsAutomaticRefreshDue(
                    now,
                    city,
                    latitude,
                    longitude))
            {
                return;
            }

            _weatherInFlight = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await owner._weatherService.RefreshAsync(city, latitude, longitude);
                }
                finally
                {
                    _weatherInFlight = false;
                }
            });
        }

        public PeripheralBatterySnapshot ReadPeripheralBattery()
        {
            UpdatePeripheralBatterySource();
            return _peripheralBattery?.GetSnapshot()
                ?? _peripheralLastSnapshot
                ?? PeripheralBatterySnapshot.Empty;
        }

        public void RefreshPeripheralBatteryIfDue() => RefreshPeripheralBattery(force: false);

        public void ForceRefreshPeripheralBattery() => RefreshPeripheralBattery(force: true);

        public bool TryForceRefreshPeripheralBattery() => RefreshPeripheralBattery(force: true);

        public void UpdatePeripheralBatterySource()
        {
            var settings = owner._state.TopBar;
            var active = !owner._isExiting && !owner._sessionEndedHandled && !owner.IsManualGameMode
                && ((owner._topBar.HasWindow
                        && TopBarRules.IsModuleOn(settings.Modules, TopBarModuleKind.PeripheralBattery))
                    || owner.HasActivePeripheralBatteryCard());
            if (!active)
            {
                StopPeripheralBatteryCore();
                return;
            }

            owner.StartPeripheralBatteryMonitoring();

            // Peripheral battery reads only what Windows itself reports (Bluetooth and HID
            // battery properties); vendor 2.4 GHz receivers are out of scope.
            if (_peripheralSourceStarted && _peripheralBattery is not null)
            {
                return;
            }

            StopPeripheralBatteryCore(stopMonitoring: false);
            _peripheralLastSnapshot = null;
            _peripheralSourceStarted = true;
            var reader = new WindowsPeripheralBatteryReader();
            _peripheralBattery = PeripheralBatteryService.Create(reader.ReadSnapshotAsync);
        }

        public void StopPeripheralBattery()
        {
            if (owner._isExiting || owner._sessionEndedHandled)
            {
                StopPeripheralBatteryCore();
                return;
            }

            UpdatePeripheralBatterySource();
        }

        private void StopPeripheralBatteryCore(bool stopMonitoring = true)
        {
            if (stopMonitoring)
            {
                owner.StopPeripheralBatteryMonitoring();
            }

            if (!_peripheralSourceStarted
                && _peripheralBattery is null
                && _peripheralCancellation is null
                && _peripheralRefresh is null)
            {
                return;
            }

            _peripheralSourceGeneration++;
            _peripheralSourceStarted = false;
            _peripheralBattery = null;
            _peripheralRefresh = null;
            try
            {
                _peripheralCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            _peripheralCancellation = null;
        }

        public SmtcMediaSnapshot ReadMediaSnapshot()
        {
            UpdateMediaService();
            return _mediaService?.CurrentSnapshot ?? SmtcMediaSnapshot.Empty;
        }

        public bool SendMediaCommand(SmtcCommand command) =>
            _mediaService?.SendCommand(command) == true;

        public void UpdateMediaService()
        {
            var settings = owner._state.TopBar;
            var active = !owner._isExiting
                && !owner._sessionEndedHandled
                && !owner.IsManualGameMode
                && ((owner._topBar.HasWindow && TopBarRules.IsModuleOn(settings.Modules, TopBarModuleKind.Lyrics))
                    || (owner._state.Dock.ShowMusicWidget && owner._dock.HasWindows));
            if (!active)
            {
                if (_mediaService is not null)
                {
                    StopMediaService();
                }
                return;
            }

            if (_mediaService is null)
            {
                var service = new SmtcMediaService();
                service.Changed += OnMediaServiceChanged;
                _mediaService = service;
            }

            _mediaService.EnsureStarted();
        }

        public void StopMediaService()
        {
            var service = _mediaService;
            _mediaService = null;
            if (service is null)
            {
                return;
            }

            service.Changed -= OnMediaServiceChanged;
            service.Dispose();
        }

        private void OnMediaServiceChanged()
        {
            if (owner._isExiting || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = _dispatcher.BeginInvoke(
                DispatcherPriority.Background,
                () =>
                {
                    if (!owner._isExiting)
                    {
                        owner._topBar.RefreshLyrics();
                        owner._dock.RefreshMusicWidgets();
                    }
                });
        }

        private bool RefreshPeripheralBattery(bool force)
        {
            UpdatePeripheralBatterySource();
            if (_peripheralBattery is not { } service)
            {
                return false;
            }
            if (_peripheralRefresh is { IsCompleted: false })
            {
                return true;
            }
            if (!force && !service.IsAutomaticRefreshDue())
            {
                return false;
            }

            var generation = _peripheralSourceGeneration;
            var cancellation = new CancellationTokenSource();
            _peripheralCancellation = cancellation;
            _peripheralRefresh = RunPeripheralRefreshAsync(service, force, generation, cancellation);
            return true;
        }

        private async Task RunPeripheralRefreshAsync(
            PeripheralBatteryService service, bool force, int generation, CancellationTokenSource cancellation)
        {
            using (cancellation)
            {
                try
                {
                    await service.RefreshAsync(force, cancellation.Token);
                    if (!cancellation.IsCancellationRequested
                        && generation == _peripheralSourceGeneration
                        && ReferenceEquals(_peripheralBattery, service))
                    {
                        _peripheralLastSnapshot = service.GetSnapshot();
                        owner._topBar.RefreshPeripheralBattery();
                        owner.RefreshPeripheralBatteryCards();
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    // The selected source changed or the top bar shut down.
                }
                finally
                {
                    if (ReferenceEquals(_peripheralCancellation, cancellation))
                    {
                        _peripheralCancellation = null;
                    }
                }
            }
        }

        public int CountIncompleteTodos() =>
            TopBarModuleRules.CountIncompleteTodosToday(owner._state.TodoWidgets);

        public TopBarTodoList? ReadTodoList() =>
            owner._state.TodoWidgets.FirstOrDefault() is { } todo
                ? new TopBarTodoList(
                    todo.Title,
                    todo.Items
                        .Where(item => !string.IsNullOrWhiteSpace(item.Text))
                        .Where(item => TodoService.BelongsToTodayList(item, DateTime.Today, todo.CarryOverIncomplete))
                        .ToList(),
                    todo.CarryOverIncomplete)
                : null;

        public void TodoItemToggled()
        {
            foreach (var todo in owner._windows.OfType<TodoWidgetWindow>())
            {
                todo.RefreshCollapsedSummary();
            }
            owner.ScheduleSave();
        }

        public bool IsLauncherEnabled => owner._state.LauncherEnabled;

        public bool IsEverythingSearchEnabled => owner._state.LauncherPreferences.UseEverything;

        public async Task<LauncherPanelSnapshot?> ReadSearchSnapshotAsync() =>
            await owner.ReadLauncherSnapshotAsync();

        public void OpenSearchEntry(LauncherPanelEntry entry) =>
            owner.OpenLauncherTarget(entry, locate: false);

        public void ToggleLauncherPanel() => owner.ToggleLauncherPanel();

        public void OpenTopBarSettings() => owner.OpenSettings("TopBar");

        public void OpenAppMenuSettings()
        {
            owner.OpenSettings("TopBar");
            owner._settingsWindow?.ShowAppMenuSettings();
        }

        public void OpenAppSettings() => owner.OpenSettings();

        public void OpenTopBarSettings(TopBarModuleKind? focusModule) => owner.OpenTopBarSettings(focusModule);

        public void TopBarStateChanged()
        {
            owner.ApplyTopBar();
            owner._settingsWindow?.RefreshTopBarSettings();
            owner.ScheduleSave();
        }

        public Task<(TrayPanelEntry[]? Entries, bool NeedsRetry)> LoadHiddenTrayIconsAsync(
            nint panel, TraySnapshot snapshot, bool manualRetry, CancellationToken cancellationToken) =>
            owner.LoadHiddenTrayIconsAsync(panel, snapshot, manualRetry, cancellationToken);

        public bool IsTaskbarFullHideActive => owner._taskbarFullHide.IsActive;

        public void RevealNativeTaskbarTemporarily(nint monitorHandle)
        {
            if (owner._exitRequested || owner._isExiting || !owner._taskbarFullHide.IsActive) return;
            _ = owner._taskbarFullHide.RevealTemporarilyForSwitchAsync(monitorHandle);
        }

        public async Task<NativeTrayOverflowOpenResult> OpenAnchoredTrayOverflowAsync(TrayOverflowAnchor anchor)
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null)
                return NativeTrayOverflowOpenResult.Busy;
            try
            {
                if (owner._trayOverflow is { IsStopping: true }
                    && await owner.CloseTrayOverflowAsync() != "closed")
                {
                    return NativeTrayOverflowOpenResult.FallbackToPanel;
                }
                if (owner._exitRequested || owner._isExiting) return NativeTrayOverflowOpenResult.Busy;
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsOpening || controller.IsBootstrapping || controller.HasPendingClaim)
                {
                    return NativeTrayOverflowOpenResult.Busy;
                }
                if (TrayOverflowController.IsVisible)
                {
                    var closed = controller.OwnsPanel
                        ? await controller.CloseOwnedPanelAsync()
                        : await controller.CloseVisiblePanelAsync();
                    return closed ? NativeTrayOverflowOpenResult.Closed : NativeTrayOverflowOpenResult.Busy;
                }

                var result = await controller.OpenAnchoredAsync(anchor);
                if (owner._exitRequested || owner._isExiting) return NativeTrayOverflowOpenResult.Busy;
                return result switch
                {
                    "opened" or "already-open" => NativeTrayOverflowOpenResult.Opened,
                    "busy" or "pending" => NativeTrayOverflowOpenResult.Busy,
                    "no-chevron" or "search-timeout" => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackWithoutHiddenSync
                        : ReportFailureAndFail(),
                    "elevated-foreground" => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackToPanel
                        : ReportElevatedAndFail(),
                    _ => TopBarWindow.CanShowTrayPanel
                        ? NativeTrayOverflowOpenResult.FallbackToPanel
                        : ReportFailureAndFail()
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"重定位系统托盘入口失败，回退冰蓝面板：{exception}");
                return TopBarWindow.CanShowTrayPanel
                    ? NativeTrayOverflowOpenResult.FallbackToPanel
                    : ReportFailureAndFail();
            }

            NativeTrayOverflowOpenResult ReportElevatedAndFail()
            {
                ReportElevatedForeground();
                return NativeTrayOverflowOpenResult.Failed;
            }

            NativeTrayOverflowOpenResult ReportFailureAndFail()
            {
                ReportShellFailure();
                return NativeTrayOverflowOpenResult.Failed;
            }
        }

        public async Task<bool> CloseNativeTrayOverflowIfOpenAsync()
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null) return false;
            if (!TrayOverflowController.IsVisible) return true;
            try
            {
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsStopping || controller.IsOpening || controller.IsBootstrapping || controller.HasPendingClaim) return false;
                return controller.OwnsPanel
                    ? await controller.CloseOwnedPanelAsync()
                    : await controller.CloseVisiblePanelAsync();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"收起系统托盘面板失败：{exception}");
                return false;
            }
        }

        public async void OpenTrayOverflow()
        {
            if (owner._exitRequested || owner._isExiting || owner._closingTrayOverflow is not null) return;
            try
            {
                if (owner._trayOverflow is { IsStopping: true }
                    && await owner.CloseTrayOverflowAsync() != "closed")
                {
                    ReportShellFailure();
                    return;
                }
                if (owner._exitRequested || owner._isExiting) return;
                var controller = owner._trayOverflow ??= new TrayOverflowController();
                if (controller.IsBootstrapping)
                {
                    ReportShellFailure();
                    return;
                }
                if (controller.IsOpening || controller.HasPendingClaim) return;
                // A second click closes the panel this button opened, like the native chevron.
                if (controller.OwnsPanel && TrayOverflowController.IsVisible)
                {
                    if (!await controller.CloseOwnedPanelAsync() && TrayOverflowController.IsVisible
                        && !owner._exitRequested && !owner._isExiting) ReportShellFailure();
                    return;
                }
                var result = await controller.OpenAsync();
                if (owner._exitRequested || owner._isExiting) return;
                if (result == "elevated-foreground") ReportElevatedForeground();
                else if (result is not ("opened" or "already-open" or "busy" or "pending")) ReportShellFailure();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Debug.WriteLine($"系统托盘入口不可用：{exception}");
                if (!owner._isExiting) ReportShellFailure();
            }
        }

        public async void CloseTrayOverflow()
        {
            if (owner._isExiting) return;
            var result = await owner.CloseTrayOverflowAsync();
            if (result != "closed" && !owner._isExiting && !owner._exitRequested)
                owner._trayIcon.ShowBalloonTip(4000, "系统托盘尚未关闭",
                    "可点击其他窗口收起面板，或稍后重试退出冰蓝桌面。", TrayTipKind.Info);
        }

        public async void OpenQuickSettings(TopBarModuleKind kind)
        {
            var uri = kind switch
            {
                TopBarModuleKind.Network => "ms-settings:network-status",
                TopBarModuleKind.Battery => "ms-settings:batterysaver",
                _ => "ms-settings:sound"
            };
            if (!await ShellSurfaceService.OpenQuickSettingsAsync(uri))
            {
                ReportShellFailure();
            }
        }

        public void OpenSystemSettings(string settingsUri)
        {
            if (!ShellSurfaceService.OpenSystemSettings(settingsUri))
            {
                ReportShellFailure();
            }
        }

        public async void OpenShutdownDialog()
        {
            if (!await ShellSurfaceService.OpenShutdownDialogAsync() && !owner._isExiting && !owner._exitRequested)
            {
                ReportShellFailure();
            }
        }

        public DateTimeOffset? ReadScheduledShutdownUtc() =>
            owner._scheduledShutdown.GetTargetUtc();

        public Task<ScheduledShutdownResult> ScheduleShutdownAsync(int minutes) =>
            owner._scheduledShutdown.ScheduleAsync(minutes);

        public Task<ScheduledShutdownResult> CancelScheduledShutdownAsync() =>
            owner._scheduledShutdown.CancelAsync();

        public PowerCapabilities ReadPowerCapabilities() =>
            owner._powerActions.ReadCapabilities();

        public Task<PowerActionResult> RunPowerActionAsync(PowerAction action) =>
            owner._powerActions.RunActionAsync(action);

        public IReadOnlySet<uint> ReadActiveAttentionProcessIds()
        {
            var pids = owner._topBar.CollectAttentionProcessIds();
            pids.UnionWith(owner._dock.CollectAttentionProcessIds());
            return pids;
        }

        private readonly SemaphoreSlim _audioWriteGate = new(1, 1);
        private readonly SemaphoreSlim _powerWriteGate = new(1, 1);
        private readonly SemaphoreSlim _brightnessWriteGate = new(1, 1);
        private long _audioWriteTicket;
        private long _brightnessWriteTicket;

        private async Task<bool> RunSerializedAsync(SemaphoreSlim gate, Func<bool> work)
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(work).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        }

        public Task<TopBarAudioSnapshot> ReadAudioSnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadAudioSnapshot);

        public async Task<bool> SetMasterVolumeAsync(int percent)
        {
            var ticket = Interlocked.Increment(ref _audioWriteTicket);
            await _audioWriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Skip superseded slider drags so rapid motion never leaves Windows at an older value.
                if (ticket != Interlocked.Read(ref _audioWriteTicket))
                {
                    return true;
                }
                return await Task.Run(() => TopBarSystemInfo.SetMasterVolume(percent)).ConfigureAwait(false);
            }
            finally
            {
                _audioWriteGate.Release();
            }
        }

        public async Task<bool> SetMasterMuteAsync(bool muted)
        {
            // Advance the ticket so any queued earlier volume drag is skipped and cannot unmute after this mute.
            Interlocked.Increment(ref _audioWriteTicket);
            return await RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetMasterMute(muted)).ConfigureAwait(false);
        }

        public async Task<bool> SetDefaultOutputDeviceAsync(string deviceId)
        {
            Interlocked.Increment(ref _audioWriteTicket);
            return await RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetDefaultOutputDevice(deviceId)).ConfigureAwait(false);
        }

        public Task<bool?> ReadMicrophoneMutedAsync() =>
            Task.Run(AudioEndpointVolumeInterop.ReadMicrophoneMuted);

        public Task<bool> SetMicrophoneMutedAsync(bool muted) =>
            RunSerializedAsync(_audioWriteGate, () => AudioEndpointVolumeInterop.SetMicrophoneMuted(muted));

        public Task<bool> SetDefaultInputDeviceAsync(string deviceId) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetDefaultInputDevice(deviceId));

        public Task<bool> SetAudioSessionVolumeAsync(string? deviceId, uint processId, int percent) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetAudioSessionVolume(deviceId, processId, percent));

        public Task<bool> SetAudioSessionMuteAsync(string? deviceId, uint processId, bool muted) =>
            RunSerializedAsync(_audioWriteGate, () => TopBarSystemInfo.SetAudioSessionMute(deviceId, processId, muted));

        public Task<TopBarBatterySnapshot> ReadBatterySnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadBatterySnapshot);

        public Task<bool> SetPowerModeAsync(TopBarPowerMode mode) =>
            RunSerializedAsync(_powerWriteGate, () => TopBarSystemInfo.SetPowerMode(mode));

        public async Task<bool> SetBuiltInBrightnessAsync(int percent)
        {
            var ticket = Interlocked.Increment(ref _brightnessWriteTicket);
            await _brightnessWriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ticket != Interlocked.Read(ref _brightnessWriteTicket))
                {
                    return true;
                }
                return await Task.Run(() => TopBarSystemInfo.SetBuiltInBrightness(percent)).ConfigureAwait(false);
            }
            finally
            {
                _brightnessWriteGate.Release();
            }
        }

        public Task<TopBarNetworkSnapshot> ReadNetworkSnapshotAsync() =>
            Task.Run(TopBarSystemInfo.ReadNetworkSnapshot);

        public Task<bool> ConnectSavedWifiAsync(Guid interfaceGuid, string profileName) =>
            Task.Run(() => TopBarSystemInfo.ConnectSavedWifi(interfaceGuid, profileName));

        public Task<bool> DisconnectWifiAsync(Guid interfaceGuid) =>
            Task.Run(() => TopBarSystemInfo.DisconnectWifi(interfaceGuid));

        public Task<bool> TriggerWifiScanAsync(Guid interfaceGuid) =>
            Task.Run(() => TopBarSystemInfo.TriggerWifiScan(interfaceGuid));

        public void OpenInputMethod()
        {
            if (!ShellSurfaceService.OpenInputMethodSettings())
            {
                ReportShellFailure();
            }
        }

        public IReadOnlyList<TopBarInputMethodOption> ReadInputMethodOptions() =>
            TopBarSystemInfo.ReadInputMethodOptions();

        public bool ActivateInputMethod(TopBarInputMethodOption option, nint foregroundWindow) =>
            TopBarSystemInfo.ActivateInputMethod(option, foregroundWindow);

        private void ReportShellFailure() => owner._trayIcon.ShowBalloonTip(
            4000, "系统入口暂不可用", "可将鼠标移到屏幕底边或角落唤出 Windows 任务栏。", TrayTipKind.Info);

        private void ReportElevatedForeground() => owner._trayIcon.ShowBalloonTip(
            4000, "当前前台是管理员程序", "Windows 不允许普通程序向它发送快捷键，请先切换到其他窗口再试。", TrayTipKind.Info);

        public void OpenTaskManagerPerformance()
        {
            int? launchedPid = null;
            try
            {
                using var started = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe")
                {
                    UseShellExecute = true
                });
                launchedPid = started?.Id;
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
                or InvalidOperationException)
            {
                return;
            }

            // Task Manager rebuilds its window while starting and drops in-flight UIA
            // reads, so each attempt re-reads and the loop gives up quietly.
            _ = Task.Run(async () =>
            {
                for (var attempt = 0; attempt < 30; attempt++)
                {
                    await Task.Delay(300);
                    try
                    {
                        var manager = FindTaskManagerWindow(launchedPid);
                        var page = FindTaskManagerPerformanceTab(manager);
                        if (page is null)
                        {
                            continue;
                        }
                        // The side navigation is a list: selection first, invoke second.
                        if (page.GetCurrentPattern(
                                System.Windows.Automation.SelectionItemPattern.Pattern)
                            is System.Windows.Automation.SelectionItemPattern selection)
                        {
                            selection.Select();
                            return;
                        }
                        if (page.GetCurrentPattern(
                                System.Windows.Automation.InvokePattern.Pattern)
                            is System.Windows.Automation.InvokePattern invoke)
                        {
                            invoke.Invoke();
                            return;
                        }
                    }
                    catch (Exception exception)
                        when (exception is System.Windows.Automation.ElementNotAvailableException
                            or System.Windows.Automation.ElementNotEnabledException
                            or InvalidOperationException
                            or System.Runtime.InteropServices.COMException)
                    {
                        // Window rebuilt mid-read or elevated UIA denied; try again quietly.
                    }
                }
            });
        }

        private static System.Windows.Automation.AutomationElement? FindTaskManagerWindow(int? launchedPid)
        {
            var root = System.Windows.Automation.AutomationElement.RootElement;
            if (launchedPid is { } pid)
            {
                var byPid = root.FindFirst(
                    System.Windows.Automation.TreeScope.Children,
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.ProcessIdProperty,
                        pid));
                if (byPid is not null)
                {
                    return byPid;
                }
            }
            var byClass = root.FindFirst(
                System.Windows.Automation.TreeScope.Children,
                new System.Windows.Automation.PropertyCondition(
                    System.Windows.Automation.AutomationElement.ClassNameProperty,
                    "TaskManagerWindow"));
            if (byClass is not null)
            {
                return byClass;
            }
            return root.FindFirst(
                System.Windows.Automation.TreeScope.Children,
                new System.Windows.Automation.OrCondition(
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "任务管理器"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "Task Manager")));
        }

        private static System.Windows.Automation.AutomationElement? FindTaskManagerPerformanceTab(
            System.Windows.Automation.AutomationElement? manager)
        {
            if (manager is null)
            {
                return null;
            }
            // Prefer locale-neutral AutomationIds on Windows 11 Task Manager, falling back to
            // localized labels when older builds expose only the visible name.
            return manager.FindFirst(
                System.Windows.Automation.TreeScope.Descendants,
                new System.Windows.Automation.OrCondition(
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "Performance"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "PerformancePage"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.AutomationIdProperty,
                        "NavigationViewItem_Performance"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "性能"),
                    new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty,
                        "Performance")));
        }

        public void OpenComponentSettings(DesktopComponentKind kind) => owner.OpenSettings(kind);

        public bool ActivateWindow(nint handle, uint processId, nint monitorHandle)
        {
            if (handle == 0 && processId == 0)
            {
                return false;
            }

            if (processId == 0 && handle != 0 && DockNativeMethods.IsWindow(handle))
            {
                DockNativeMethods.GetWindowThreadProcessId(handle, out processId);
            }

            // A visible top-level window can be raised directly (with async restore retries);
            // hidden message windows or non-top-level ghosts delegate to the owning instance.
            if (handle != 0
                && DockNativeMethods.IsWindow(handle)
                && DockNativeMethods.IsWindowVisible(handle)
                && !NativeMethods.IsWindowCloaked(handle)
                && WindowCatalog.ShouldInclude(handle, DockNativeMethods.GetShellWindow()))
            {
                _ = ActivateHandleOrProcessAsync(handle, processId, monitorHandle);
                return true;
            }

            if (processId == 0)
            {
                return false;
            }

            _ = ActivateProcessAttentionAsync(handle, processId, monitorHandle);
            return true;
        }

        private async Task ActivateHandleOrProcessAsync(nint handle, uint processId, nint monitorHandle)
        {
            var restore = DockNativeMethods.IsIconic(handle);
            var result = await WindowCommandService.FocusAsync(
                new TrackedWindow(handle, processId, "窗口", null, null, false, restore),
                restore);
            if (result.Succeeded)
            {
                return;
            }

            if (result.NoLiveWindows && processId != 0)
            {
                await ActivateProcessAttentionAsync(handle, processId, monitorHandle);
                return;
            }

            if (!owner._isExiting && !string.IsNullOrWhiteSpace(result.Message))
            {
                owner._trayIcon.ShowBalloonTip(3000, "顶端信息条", result.Message, TrayTipKind.Info);
            }
        }

        private async Task ActivateProcessAttentionAsync(nint attentionWindow, uint processId, nint monitorHandle)
        {
            var (running, instancePids, rootExecutablePath) = await Task.Run(() =>
            {
                var captured = new WindowCatalog().Capture();
                var (pids, rootExe) = WindowCommandService.ResolveInstanceInfo(processId);
                return (captured, pids, rootExe);
            });

            var instanceWindows = running
                .Where(window => window.ProcessId == processId || instancePids.Contains(window.ProcessId))
                .ToArray();
            if (instanceWindows.Length > 0)
            {
                var group = WindowGrouping.Group(instanceWindows)[0];
                var exactWindow = instanceWindows.Any(window =>
                    window.Handle == attentionWindow && window.ProcessId == processId) ? attentionWindow : 0;
                var focusResult = await WindowCommandService.FocusAttentionAsync(instanceWindows, exactWindow, group.DisplayName);
                if (!focusResult.NoLiveWindows)
                {
                    if (!focusResult.Succeeded && !owner._isExiting && !string.IsNullOrWhiteSpace(focusResult.Message))
                    {
                        owner._trayIcon.ShowBalloonTip(3000, group.DisplayName, focusResult.Message, TrayTipKind.Info);
                    }
                    return;
                }
            }

            // With no catalog window left to resolve, an attention window that is itself a
            // live interactive top-level surface (such as a tool-window system dialog) is
            // raised directly before the owning app is revealed or launched.
            if (WindowActivationRules.ShouldActivateAttentionWindowDirectly(ReadAttentionWindowFacts(attentionWindow)))
            {
                var restore = DockNativeMethods.IsIconic(attentionWindow);
                var directResult = await WindowCommandService.FocusAsync(
                    new TrackedWindow(attentionWindow, processId, "窗口", null, null, false, restore),
                    restore,
                    flashOnFailure: false);
                if (directResult.Succeeded
                    || !directResult.NoLiveWindows
                    || directResult.BlockedByElevation != WindowElevationStatus.Normal)
                {
                    return;
                }
            }

            var executablePath = rootExecutablePath;
            if (string.IsNullOrWhiteSpace(executablePath)
                || DockAppResolver.IsFrameHost(executablePath)
                || DockAppResolver.IsPackagedPath(executablePath))
            {
                return;
            }

            var pinned = owner._state.Dock.PinnedApps.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.ExecutablePath)
                    && (DockPinRules.MatchesExecutablePath(candidate, executablePath)
                        || DockQuitRules.MatchesExecutableOrVersionSibling(candidate.ExecutablePath, executablePath)))
                ?? new DockPinnedApp
                {
                    DisplayName = DockAppResolver.GetFileDescription(executablePath)
                        ?? Path.GetFileNameWithoutExtension(executablePath),
                    ExecutablePath = executablePath
                };
            var result = await WindowCommandService.RevealOrLaunchAsync(pinned, preferredProcessId: processId);
            if (!result.Succeeded && !owner._isExiting)
            {
                if (result.OpenTrayRecommended)
                {
                    var attentionPids = new HashSet<uint>(instancePids);
                    if (processId != 0) attentionPids.Add(processId);
                    if (!owner._isExiting && owner.TryOpenTrayForApplication(monitorHandle, attentionPids))
                    {
                        return;
                    }
                }
                if (!string.IsNullOrWhiteSpace(result.Message))
                {
                    owner._trayIcon.ShowBalloonTip(3000, pinned.DisplayName, result.Message, TrayTipKind.Info);
                }
            }
        }

        private static AttentionWindowFacts ReadAttentionWindowFacts(nint handle)
        {
            if (handle == 0 || !DockNativeMethods.IsWindow(handle))
            {
                return default;
            }

            var isVisible = DockNativeMethods.IsWindowVisible(handle);
            var isCloaked = isVisible && NativeMethods.IsWindowCloaked(handle);
            DockNativeMethods.GetWindowThreadProcessId(handle, out var windowProcessId);
            var extendedStyle = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);
            var isMinimized = DockNativeMethods.IsIconic(handle);
            var isDisabled = !DockNativeMethods.IsWindowEnabled(handle);
            var width = 0;
            var height = 0;
            var hasTitle = true;
            if (!isMinimized)
            {
                if (DockNativeMethods.GetWindowRect(handle, out var rect))
                {
                    width = rect.Right - rect.Left;
                    height = rect.Bottom - rect.Top;
                }

                if (isDisabled)
                {
                    hasTitle = DockNativeMethods.GetWindowTextLengthW(handle) > 0;
                }
            }

            return new AttentionWindowFacts(
                Exists: true,
                IsVisible: isVisible,
                IsCloaked: isCloaked,
                IsTopLevel: !NativeMethods.IsChildWindow(handle)
                    && DockNativeMethods.GetAncestor(handle, DockNativeMethods.GaRoot) == handle,
                IsShellWindow: handle == DockNativeMethods.GetShellWindow(),
                IsOwnProcess: windowProcessId == (uint)Environment.ProcessId,
                IsNoActivate: (extendedStyle & DockNativeMethods.WsExNoActivate) != 0,
                IsMinimized: isMinimized,
                IsLayeredClickThrough: (extendedStyle & NativeMethods.WsExLayered) != 0
                    && (extendedStyle & NativeMethods.WsExTransparent) != 0,
                IsDisabled: isDisabled,
                HasTitle: hasTitle,
                Width: width,
                Height: height);
        }

        public void ExitApp() => owner.Exit();
    }
}
