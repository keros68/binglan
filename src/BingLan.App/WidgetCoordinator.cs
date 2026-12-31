using System.IO;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.Taskbar;
using BingLan.App.TopBar;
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
    private TrayOverflowAttempt? _trayOverflowAttempt;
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
    private TaskbarFullHideFailureKind? _fullHideFailure;
    private int _fullHideTransientFailures;
    private readonly Core.Taskbar.TaskbarGuardRecovery _fullHideGuardRecovery = new();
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
    private bool IsGameModeActive => FullScreenAvoidanceRules.IsActive(GameMode);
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
        bool showOnboarding = false,
        string? confirmedRestore = null)
    {
        _showOnboarding = showOnboarding;
        _interactiveQa = interactiveQa;
        _isHostUnexpectedlyElevated = EvaluateHostUnexpectedlyElevated();
        _launchArguments = interactiveQa ? ["--interactive-qa"] : [];
        _startup = new StartupRegistration(
            Microsoft.Win32.Registry.CurrentUser,
            Environment.ProcessPath ?? string.Empty,
            canModify: dataDirectory is null && Environment.ProcessPath is not null);
        _store = new LocalStateStore(dataDirectory, preloadBackupInBackground: true);
        // The message-only HWND initializes WPF on the dispatcher. Only hotkey registration needs the settings.
        var loadingState = Task.Run(() => _store.Load(confirmedRestore));
        try
        {
            _hotkeys = new GlobalHotkeyHost();
            _state = loadingState.GetAwaiter().GetResult();
        }
        catch
        {
            if (_hotkeys is null)
            {
                // A pending restore must finish before startup releases the single-instance gate.
                loadingState.GetAwaiter().GetResult();
            }
            else
            {
                _hotkeys.Dispose();
            }
            throw;
        }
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
        _desktopSurfaceWatcher = new DesktopSurfaceWatcher(CollectDesktopHandles);
        _desktopIconsWatcher = new DesktopIconsVisibilityWatcher(dispatcher: Dispatcher.CurrentDispatcher);
        _desktopIconsWatcher.VisibilityMaybeChanged += () => _ = SyncTopBarDesktopIconsSuppressionAsync();
        _hotkeys.HotkeyPressed += OnGlobalHotkeyPressed;
        _peek = new DesktopPeekController(ReturnPeekedFileBoxes, ReturnSingleFileBoxToDesktop);
        _edgeDock = new FileBoxEdgeDockController(_peek, _windows, ScheduleSave, GetFileBoxOwnerDeviceName);
        var isInstalled = _startup.CanModify && AppUninstaller.Find(Environment.ProcessPath) is not null;
        _updater = new AppUpdater(
            _state.Updates, AppVersion, ScheduleSave, TrySaveAndLaunch, ExitAfterSaveAsync,
            isInstalled, canAutoCheck: dataDirectory is null);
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
        _dock.Applied += OnDockApplied;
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
        _taskbarFullHide.Restored += OnTaskbarFullHideRestored;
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
            UpdateTaskbarHelpers();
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
        _dock.SamplingDemandChanged += UpdateSamplingMode;
        _topBar.SamplingDemandChanged += UpdateSamplingMode;
        _topBar.ShellRecovered += _desktopSurfaceWatcher.ScheduleCheck;
        _topBar.ShellRecovered += _desktopIconsWatcher.Rebind;
        _topBar.ShellRecovered += RetryInitialTaskbarRecovery;
        _topBar.AvailabilityChanged += SyncTaskbarWithTray;
        _dock.Applied += SyncTaskbarWithDock;
        _dock.ShellRecovered += RetryInitialTaskbarRecovery;
        _dock.ResolvePanelForeground = current => ResolveLauncherForeground(_topBar.ResolveTrayPanelForeground(current));
        _topBar.ExplorerNotified += _cornerReveal.ScheduleZOrderCheck;
        _topBar.ReadScreenPreferences = ReadScreenSurfacePreferences;
        _topBar.ShouldDeferTrayClose = () => ShouldDeferTrayClose(_dock.HasTrayEntry);
        _dock.ShouldDeferTrayClose = () => ShouldDeferTrayClose(HasTopBarTray);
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
        InitializePowerMonitoring();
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

    private DateTime _lastFailureNotice;

    // Started within this long after Windows started counts as starting at logon.
    private static readonly TimeSpan LogonWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan EarlyLogonWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LogonSettleDelay = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan ExplorerWaitLimit = TimeSpan.FromSeconds(30);

    private void OnDockApplied()
    {
        UpdateSamplingMode();
    }

    private void UpdateSamplingMode()
    {
        if (_isExiting || _exitRequested) return;
        var displaySuspended = IsDisplaySuspended;
        var saving = _powerMonitor?.EnergySaving == true;
        var hasPerformanceCard = false;
        var hasVisiblePerformanceCard = false;
        var coveredMonitor = _fullScreenWatcher.OpaqueFullScreenMonitorHandle;
        foreach (var card in _windows)
        {
            if (card is not InformationWidgetWindow window) continue;
            var suspended = displaySuspended || _desktopHidden || window.IsOccludedByExpandedBox;
            if (window.ComponentKind == DesktopComponentKind.AudioVisualizer)
            {
                window.SetAudioSpectrumSuspended(suspended || ShouldSuspendAudioSpectrum(window));
                continue;
            }
            // Do not resolve each card's monitor when no opaque full-screen window covers one.
            suspended |= coveredMonitor != 0 && window.IsVisible && window.WindowHandle != 0
                && DockNativeMethods.MonitorFromWindow(window.WindowHandle, DockNativeMethods.MonitorDefaultToNearest) == coveredMonitor;
            window.SetRuntimeSuspended(suspended);
            // Settings and the tray retain hidden windows for reuse. Unlike an occluded
            // card, an explicitly hidden one needs no baseline at all.
            if (!_desktopHidden && window.IsVisible && window.ComponentKind is null or DesktopComponentKind.Performance)
            {
                hasPerformanceCard = true;
                hasVisiblePerformanceCard |= !suspended;
            }
        }
        if (displaySuspended)
        {
            _performanceSampler.Stop();
            return;
        }
        var hasTopBarPerformance = _topBar.HasWindow
            && !IsManualGameMode
            && TopBarRules.IsModuleOn(_state.TopBar.Modules, TopBarModuleKind.Performance);
        var hasDockPerformance = _dock.HasWindows
            && !IsManualGameMode
            && BingLan.Core.Dock.DockWidgetRules.NeedsPerformance(_state.Dock);
        if (hasPerformanceCard || hasTopBarPerformance || hasDockPerformance)
        {
            var hasVisibleConsumer = hasVisiblePerformanceCard
                || (hasTopBarPerformance && _topBar.HasVisibleWindow)
                || (hasDockPerformance && _dock.HasVisiblePerformance);
            _performanceSampler.SetMode(PerformanceSamplingRules.ResolveMode(
                IsGameModeActive, !hasVisibleConsumer, saving && !_dock.HasOpenPerformanceDetails));
            if (!_performanceSampler.IsRunning) _performanceSampler.Start();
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
        if (_sessionLocked || _powerMonitor is { DisplayOff: true } or { EnergySaving: true })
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
        window.ResolveBottomAnchor = _dock.GetSpectrumAnchor;
        _dock.DockPlacementChanged += window.OnDockPlacementChanged;
        _dock.Applied += window.OnDockPlacementChanged;
        window.Closed += (_, _) =>
        {
            _dock.DockPlacementChanged -= window.OnDockPlacementChanged;
            _dock.Applied -= window.OnDockPlacementChanged;
        };
        window.DragCompleted += _ => window.OnDockPlacementChanged();
        window.SourceInitialized += (_, _) =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        window.DragCompleted += _ =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
        window.LocationChanged += (_, _) =>
            window.SetAudioSpectrumSuspended(ShouldSuspendAudioSpectrum(window));
    }

    private bool _sessionLocked;

    private void ShowHiddenCards()
    {
        using (WindowScreenRecovery.DeferShowRecovery())
        {
            foreach (var window in _windowsHiddenFromTray.Where(_windows.Contains)
                         .Where(window => window is not FileBoxWindow { IsUnclaimedDesktop: true }))
            {
                if (!IsSecondaryWindow(window) && CanPresentRootWidgets)
                    window.Show();
            }
            _windowsHiddenFromTray.Clear();
            // This also shows secondary cards created while the desktop was hidden.
            SyncMultiScreenRuntime();
        }
    }

    private void ToggleDesktop()
    {
        _desktopToggleVersion++;
        if (_desktopHidden)
        {
            _desktopHidden = false;
            WindowScreenRecovery.ArrangeCards(ShowHiddenCards, () =>
            {
                if (!WindowScreenRecovery.IsLayoutTransitioning())
                {
                    ApplyDisplayRecovery();
                    ApplyCardReservedEdges(WindowScreenRecovery.CurrentLayout());
                }
            });
            if (WindowScreenRecovery.IsLayoutTransitioning())
            {
                WindowScreenRecovery.NotifyLayoutChangedIfNeeded();
            }
            else if (!_isApplyingDesktopExperience)
            {
                CaptureAll();
                ScheduleSave();
            }
        }
        else
        {
            _windowsHiddenFromTray.Clear();
            foreach (var window in _windows.Where(window => window.IsVisible).ToList())
            {
                Capture(window);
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

    /// <summary>A second launch asked this running instance to surface its settings window.</summary>
    internal void RequestOpenSettings()
    {
        if (_isExiting || _exitRequested || _sessionEndedHandled)
        {
            return;
        }
        OpenSettings();
    }
}
