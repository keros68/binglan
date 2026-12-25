using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.TopBar;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using ToolTip = System.Windows.Controls.ToolTip;

namespace BingLan.App.Windows;

/// <summary>
/// What the top bar needs from the rest of the app. The window stays a dumb surface:
/// every fact and action comes from here, so tests can fake all of it.
/// </summary>
internal enum NativeTrayOverflowOpenResult
{
    Opened,
    Closed,
    Busy,
    FallbackToPanel,
    FallbackWithoutHiddenSync,
    Failed
}

internal interface ITopBarEnvironment
{
    bool Use24HourClock { get; }

    bool ShowSeconds => false;

    bool ShowDate => true;

    bool ShowLunarDate => true;

    /// <summary>The cached weather, or null while there is no city or no data yet.</summary>
    WeatherSnapshot? ReadWeather();

    /// <summary>Kicks off a network refresh when the service's own cadence says it is due.</summary>
    void RefreshWeatherIfDue();

    /// <summary>The latest cached peripheral battery snapshot from the host.</summary>
    PeripheralBatterySnapshot ReadPeripheralBattery() => PeripheralBatterySnapshot.Empty;

    /// <summary>Starts a refresh when the peripheral service's cadence says it is due.</summary>
    void RefreshPeripheralBatteryIfDue() { }

    /// <summary>Requests an immediate peripheral refresh.</summary>
    void ForceRefreshPeripheralBattery() { }

    /// <summary>Cancels pending reads when no information bar is running.</summary>
    void StopPeripheralBattery() { }

    /// <summary>Latest local Windows SMTC session snapshot from the shared media service.</summary>
    SmtcMediaSnapshot ReadMediaSnapshot() => SmtcMediaSnapshot.Empty;

    /// <summary>Queues a basic SMTC transport command (play/pause, next, previous) on the native bridge.</summary>
    bool SendMediaCommand(SmtcCommand command) => false;

    /// <summary>Starts or stops the shared SMTC media bridge based on active TopBar state.</summary>
    void UpdateMediaService() { }

    /// <summary>Shuts down the shared SMTC media bridge.</summary>
    void StopMediaService() { }

    int CountIncompleteTodos();

    /// <summary>The first to-do card's live items, for the to-do flyout.</summary>
    TopBarTodoList? ReadTodoList();

    void AddTodayTodo(string text);

    /// <summary>An item was toggled in the flyout; persist at the host's pace.</summary>
    void TodoItemToggled();

    void OpenTopBarSettings();

    void OpenAppMenuSettings() => OpenTopBarSettings();

    /// <summary>Opens the settings window on its home page.</summary>
    void OpenAppSettings() => OpenTopBarSettings();

    void OpenTopBarSettings(TopBarModuleKind? focusModule) => OpenTopBarSettings();

    void TopBarStateChanged() { }

    /// <summary>Opens the system quick-settings flyout (the taskbar tray's panel).</summary>
    void OpenQuickSettings(TopBarModuleKind kind);

    /// <summary>Opens a Windows Settings ms-settings: URI directly without popping up the taskbar.</summary>
    void OpenSystemSettings(string settingsUri) => OpenQuickSettings(TopBarModuleKind.Volume);

    /// <summary>Opens Windows' shutdown/restart selection dialog without confirming an action.</summary>
    void OpenShutdownDialog() { }

    DateTimeOffset? ReadScheduledShutdownUtc() => null;

    Task<ScheduledShutdownResult> ScheduleShutdownAsync(int minutes) =>
        Task.FromResult(new ScheduledShutdownResult(false, "定时关机暂不可用。"));

    Task<ScheduledShutdownResult> CancelScheduledShutdownAsync() =>
        Task.FromResult(new ScheduledShutdownResult(false, "定时关机暂不可用。"));

    PowerCapabilities ReadPowerCapabilities() =>
        new(CanSleep: false, SleepIsModernStandby: false, CanShutdown: true);

    Task<PowerActionResult> RunPowerActionAsync(PowerAction action) =>
        Task.FromResult(new PowerActionResult(action, PowerActionOutcome.Unsupported, 0, "电源操作暂不可用。"));

    IReadOnlySet<uint> ReadActiveAttentionProcessIds() => EmptyAttentionProcessIds;

    private static readonly HashSet<uint> EmptyAttentionProcessIds = [];

    Task<TopBarAudioSnapshot> ReadAudioSnapshotAsync() => Task.FromResult(TopBarAudioSnapshot.Unavailable);

    Task<bool> SetMasterVolumeAsync(int percent) => Task.FromResult(false);

    Task<bool> SetMasterMuteAsync(bool muted) => Task.FromResult(false);

    Task<bool> SetDefaultOutputDeviceAsync(string deviceId) => Task.FromResult(false);

    /// <summary>Whether the default microphone is muted, or null when there is none.</summary>
    Task<bool?> ReadMicrophoneMutedAsync() => Task.FromResult<bool?>(null);

    Task<bool> SetMicrophoneMutedAsync(bool muted) => Task.FromResult(false);

    Task<bool> SetDefaultInputDeviceAsync(string deviceId) => Task.FromResult(false);

    Task<bool> SetAudioSessionVolumeAsync(string? deviceId, uint processId, int percent) => Task.FromResult(false);

    Task<bool> SetAudioSessionMuteAsync(string? deviceId, uint processId, bool muted) => Task.FromResult(false);

    Task<TopBarBatterySnapshot> ReadBatterySnapshotAsync() => Task.FromResult(
        new TopBarBatterySnapshot(-1, TopBarBatteryStatus.Unknown, false, null, false, TopBarPowerMode.Unknown, false, 0));

    Task<bool> SetPowerModeAsync(TopBarPowerMode mode) => Task.FromResult(false);

    Task<bool> SetBuiltInBrightnessAsync(int percent) => Task.FromResult(false);

    Task<TopBarNetworkSnapshot> ReadNetworkSnapshotAsync() => Task.FromResult(TopBarNetworkSnapshot.Disconnected);

    Task<bool> ConnectSavedWifiAsync(Guid interfaceGuid, string profileName) => Task.FromResult(false);

    Task<bool> DisconnectWifiAsync(Guid interfaceGuid) => Task.FromResult(false);

    Task<bool> TriggerWifiScanAsync(Guid interfaceGuid) => Task.FromResult(false);

    void OpenInputMethod();

    IReadOnlyList<TopBarInputMethodOption> ReadInputMethodOptions();

    bool ActivateInputMethod(TopBarInputMethodOption option, nint foregroundWindow);

    Task<(Tray.TrayPanelEntry[]? Entries, bool NeedsRetry)> LoadHiddenTrayIconsAsync(
        nint panel, Tray.TraySnapshot snapshot, bool manualRetry, Func<bool> beginLoading, CancellationToken cancellationToken) =>
        Task.FromResult<(Tray.TrayPanelEntry[]?, bool)>((null, false));

    void OpenTrayOverflow();

    Task<NativeTrayOverflowOpenResult> OpenAnchoredTrayOverflowAsync(Taskbar.TrayOverflowAnchor anchor) =>
        Task.FromResult(NativeTrayOverflowOpenResult.FallbackToPanel);

    Task<bool> CloseNativeTrayOverflowIfOpenAsync() => Task.FromResult(false);

    bool IsTaskbarFullHideActive => false;

    void RevealNativeTaskbarTemporarily(nint monitorHandle) { }

    void CloseTrayOverflow();

    /// <summary>Opens Task Manager and lands on its performance page.</summary>
    void OpenTaskManagerPerformance();

    void OpenComponentSettings(DesktopComponentKind kind);

    /// <summary>Brings one window of an app that asked for attention to the front.</summary>
    bool ActivateWindow(nint handle, uint processId, nint monitorHandle);

    bool IsLauncherEnabled { get; }

    /// <summary>Whether file results may come from the running Everything instance.</summary>
    bool IsEverythingSearchEnabled { get; }

    Task<LauncherPanelSnapshot?> ReadSearchSnapshotAsync() => Task.FromResult<LauncherPanelSnapshot?>(null);

    void OpenSearchEntry(LauncherPanelEntry entry) { }

    void ToggleLauncherPanel();

    void ExitApp();
}

/// <summary>
/// The list the to-do flyout shows: the first card's title and its live items. The
/// items are the card's own state objects, so toggling one in the flyout reaches the
/// card and the persistence through the same objects.
/// </summary>
internal sealed record TopBarTodoList(
    string Title,
    IReadOnlyList<TodoItemState> Items,
    bool CarryOverIncomplete = false);

/// <summary>
/// The full-width strip at the top edge of one monitor. It only shows the app's own data
/// and read-only system status; clicking a module opens the matching settings page, and
/// an attention mark focuses that app. It never takes focus itself.
/// </summary>
public sealed partial class TopBarWindow : Window
{
    private static readonly TimeSpan SmartHideCheckInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan FullScreenCheckInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan BackdropSampleInterval = TimeSpan.FromMilliseconds(1500);
    private const int SystemInfoTickDivisor = 5;
    private const double CapsuleWidth = 176d;
    private double _capsuleCompactWidth = CapsuleWidth;
    private const double CapsuleHeight = 40d;
    private const double CapsuleExpandedWidth = 352d;
    private bool _capsuleExpanded;
    private double _capsuleExpandedHeight;
    private int _capsuleMorphGeneration;
    private TextBlock? _capsuleSummary;
    private TextBlock? _capsuleStatus;
    private TextBlock? _capsuleChevron;
    private TopBarDisplayMode? _appliedDisplayMode;
    private readonly bool _enableExperimentalCapsule;
    private TopBarDisplayMode DisplayMode => _enableExperimentalCapsule && !_state.ShowAtBottom
        ? _state.DisplayMode : TopBarDisplayMode.FullWidth;
    private bool IsCapsule => DisplayMode == TopBarDisplayMode.Capsule;
    private DockEdge BarEdge => _state.ShowAtBottom ? DockEdge.Bottom : DockEdge.Top;
    private PlacementMode InwardPlacement => _state.ShowAtBottom ? PlacementMode.Top : PlacementMode.Bottom;
    private double InwardFlyoutOffset => _state.ShowAtBottom ? -4 : 4;
    private long _lastCountdownMinute = -1;

    private readonly TopBarState _state;
    private readonly DesktopStyleState _style;
    private readonly ITopBarEnvironment _environment;
    private readonly IPerformanceSamplingService _sampler;
    private SurfaceMonitorSelection? _screenTarget;
    private bool _ownsGlobalEvents;
    private double BarHeight => _screenTarget?.Preferences?.TopBarHeight ?? _state.Height;
    private TopBarVisibilityMode VisibilityMode => _screenTarget?.Preferences?.TopBarVisibilityMode ?? _state.VisibilityMode;
    private bool RequestsReservation => !IsCapsule && VisibilityMode == TopBarVisibilityMode.ReserveTopEdge;
    private readonly TopBarReservationRecovery _reservationRecovery = new();
    private readonly StackPanel _attentionPanel = new()
    {
        Orientation = System.Windows.Controls.Orientation.Horizontal
    };
    private DockAutoHideState _autoHide = new();
    private readonly TopBarAttentionQueue _attention = new();
    private int _lastAttentionCapacity = -1;
    private bool _attentionCapacitySyncPending;
    private readonly Dictionary<nint, (string Name, string? ExecutablePath)> _attentionMeta = [];
    private readonly Dictionary<string, ImageSource?> _attentionIcons = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _attentionIconsLoading = new(StringComparer.OrdinalIgnoreCase);
    private readonly WindowCatalog _catalog = new();
    private readonly MaximizeStateWatcher _maximizeWatcher;
    private readonly DispatcherTimer _foregroundTimer;
    private readonly DispatcherTimer _ambientTimer;
    private readonly DispatcherTimer _clockTimer;
    private long _lastModuleMinute = -1;
    private bool _capsuleShowsTime;
    private readonly DispatcherTimer _backdropTimer;
    private int _backdropSampleInFlight;
    private int _backdropUnchangedStreak;
    private nint _lastBackdropForeground;
    private bool _sessionLocked;
    private ColorContrastRules.SrgbColor? _sampledBackdrop;
    private bool _pendingInkChange;
    private bool _hasAppliedAdaptivePalette;
    private bool _appliedAdaptiveHighContrast;
    private bool? _appliedAdaptiveInkShadow;
    private TopBarAdaptivePalette? _appliedAdaptivePalette;
    private TopBarAdaptivePalette _palette = BarAdaptiveInkRules.ResolveTopBarPalette(
        DesktopStyleRules.TopBar(new DesktopStyleState(), new TopBarState()),
        hasAcrylicBackdrop: true,
        sampledBackdrop: null);
    private readonly Dictionary<TopBarModuleKind, FrameworkElement> _modules = [];
    private double _performanceReservedTextWidth;
    private TopBarAppBarController? _appBar;
    private PerformanceSnapshot? _lastSnapshot;
    private TopBarSystemFacts? _facts;
    private Popup? _todoFlyout;
    private Popup? _clockFlyout;
    private Popup? _inputMethodFlyout;
    private long? _flyoutPointerLeftSinceTick;
    private nint _flyoutOpenedForegroundWindow;
    private Popup? _peripheralFlyout;
    private PeripheralBatterySnapshot? _peripheralFlyoutSnapshot;
    private StackPanel? _peripheralRoot;
    private string? _peripheralSignature;
    private MonitorSnapshot? _monitor;
    private TaskbarEdgeGuard.NativeTaskbarLayout? _nativeTaskbar;
    private nint _handle;
    private uint _shellHookMessage;
    private bool _shellHookActive;
    private readonly HashSet<nint> _observedTopWindows = [];
    private readonly DispatcherTimer _nudgeRecheckTimer;
    private bool _observedWindowsSeeded;
    private bool _closing;
    internal bool IsClosingOrClosed => _closing;
    private bool _isChangingVisibilityByApp;
    private bool _trueFullScreenForeground;
    private bool _menuOpen;
    private NonActivatingPopupMenu? _barMenu;
    private int _tick;
    private TextBlock? _inputMethodBadgeText;
    private TextBlock? _inputMethodNameText;
    private InputMethodBadgeState _inputMethodState;
    private nint _lastInputForeground;
    private long _lastInputProfileCheckAt;
    private string? _inputMethodName;
    private string _inputMethodFullName = string.Empty;
    private string _inputMethodToolTip = string.Empty;
    private int _imeReadInFlight;
    private IDisposable? _inputMethodSubscription;
    private nint _inputMethodTargetForeground;

    // ---------------------------------------------------------------- 搜索

    private const string GlyphSearch = "\uE721";
    private const double SearchBoxWidth = TopBarSearchRules.DefaultCenteredEntryWidth;
    private const int SearchHotkeyId = 0x5E41;

    private Button? _searchButton;
    private TopBarSearchWindow? _searchPopup;
    private long _searchPopupOpenedTick;
    private long? _searchPopupPointerLeftSinceTick;
    private nint _searchPopupOpenedForegroundWindow;
    private bool _searchPopupObservedForeground;
    private long? _revealZoneEnteredTick;
    private readonly TopBarCaptionInteraction _captionInteraction = new();
    private (int Left, int Right)? _captionExclusion;
    private PixelRect? _captionWindowRegion;
    private PixelRect? _captionSafeScreenBounds;
    private PixelRect _captionRegionHostBounds;
    private nint _captionForegroundWindow;
    private bool _smartHideOverlappingWindow;
    private int _moduleMask = -1;
    private string _orderSignature = string.Empty;
    private DockGlassSurface? _capsuleGlass;
    private bool _searchHotkeyRegistered;

    private bool IsSearchEntryEnabled =>
        TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Search)
        && (_state.SearchInline == true || _environment.IsLauncherEnabled);

    private const int HshellWindowDestroyed = 2;
    private const int HshellWindowActivated = 4;
    private const int HshellRudeAppActivated = 0x8004;
    private const int HshellFlash = 0x8006;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    internal TopBarWindow(
        TopBarState state,
        DesktopStyleState style,
        ITopBarEnvironment environment,
        IPerformanceSamplingService sampler,
        bool enableExperimentalCapsule = false,
        SurfaceMonitorSelection? screenTarget = null,
        bool ownsGlobalEvents = true)
    {
        _state = state;
        _style = style;
        _environment = environment;
        _sampler = sampler;
        _enableExperimentalCapsule = enableExperimentalCapsule;
        _screenTarget = screenTarget;
        _ownsGlobalEvents = ownsGlobalEvents;
        InitializeComponent();
        PreviewMouseMove += (_, _) =>
        {
            if (DockNativeMethods.GetCursorPos(out var cursor))
            {
                TryYieldToCaptionButtons(cursor.X, cursor.Y);
            }
        };
        PreviewMouseDown += (_, e) =>
        {
            if (_captionExclusion is null) return;
            UpdateForForeground();
            if (!IsVisible)
            {
                e.Handled = true;
                return;
            }
            if (e.ChangedButton == MouseButton.Right || HitTestModule(e.OriginalSource as DependencyObject) is not null)
            {
                _captionInteraction.Engage();
            }
        };
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        _maximizeWatcher = new MaximizeStateWatcher(Dispatcher);
        _maximizeWatcher.TopLevelStateChanged += () =>
        {
            if (!_closing)
            {
                UpdateForForeground();
            }
        };
        _foregroundTimer = new DispatcherTimer(
            FullScreenCheckInterval,
            DispatcherPriority.Background,
            (_, _) => OnForegroundTick(),
            Dispatcher);
        _ambientTimer = new DispatcherTimer(
            TimeSpan.FromSeconds(5),
            DispatcherPriority.Background,
            (_, _) => OnAmbientTick(),
            Dispatcher);
        _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _clockTimer.Tick += (_, _) => OnClockTick();
        _backdropTimer = new DispatcherTimer(
            BackdropSampleInterval,
            DispatcherPriority.Background,
            (_, _) => ScheduleBackdropSample(),
            Dispatcher);
        _backdropTimer.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) CloseTrayPanel();
            if (IsVisible && !_closing) RefreshClock();
            else _clockTimer.Stop();
            OnLyricsWindowVisibilityChanged(IsVisible);
            UpdateBackdropSampling(immediate: IsVisible);
        };
        AccessibilityThemeManager.HighContrastChanged += OnHighContrastChanged;
        _nudgeRecheckTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _nudgeRecheckTimer.Tick += (_, _) =>
        {
            _nudgeRecheckTimer.Stop();
            if (!_closing)
            {
                UpdateForForeground();
            }
        };
        _sampler.Sampled += OnSampled;
        // A network address change is the one system fact with an event source; the
        // others ride the sampling or ambient tick.
        if (_ownsGlobalEvents)
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            SystemEvents.TimeChanged += OnSystemTimeChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        // The centred search box must not sit on top of the side modules when they
        // leave little room: every size change on the bar or either module group
        // re-clamps the box width around the true centre.
        Surface.SizeChanged += (_, _) =>
        {
            UpdateSearchHostWidth();
            ScheduleAttentionCapacitySync();
        };
        LeftModules.SizeChanged += (_, _) =>
        {
            UpdateSearchHostWidth();
            ScheduleAttentionCapacitySync();
        };
        RightModules.SizeChanged += (_, _) =>
        {
            UpdateSearchHostWidth();
            ScheduleAttentionCapacitySync();
        };
        BuildContextMenu();
    }

    /// <summary>
    /// Re-reads the state: which monitor, which display mode, which modules, what look.
    /// Called whenever the settings or the desktop style change.
    /// </summary>
    internal void ApplyState()
    {
        if (_closing)
        {
            return;
        }

        _monitor = ResolveMonitor();
        ApplyLyricAlignment();
        if (_monitor is null)
        {
            Close();
            return;
        }

        var moduleMask = TopBarRules.ModuleOrder.Aggregate(0,
            (mask, kind) =>
            {
                var enabled = kind == TopBarModuleKind.Search
                    ? IsSearchEntryEnabled
                    : TopBarRules.IsModuleOn(_state, kind);
                return mask | (enabled ? 1 << (int)kind : 0);
            });
        Resources["TopBarModuleHeight"] = BarHeight;
        var layoutSignature = TopBarRules.LayoutSignature(_state);
        if (_moduleMask != moduleMask || _appliedDisplayMode != DisplayMode || _orderSignature != layoutSignature)
        {
            BuildModules();
            _moduleMask = moduleMask;
            _orderSignature = layoutSignature;
            _appliedDisplayMode = DisplayMode;
        }
        if (_searchButton is { } searchButton)
        {
            if (TopBarRules.EffectiveSearchPlacement(_state) == TopBarSearchPlacement.CenterBar)
            {
                searchButton.Height = Math.Clamp(BarHeight - 10d, 18d, 30d);
            }
            SetModuleGlassToolTip(
                searchButton,
                string.IsNullOrWhiteSpace(_state.SearchHotkey)
                    ? "搜索应用、文件"
                    : $"搜索应用、文件（{_state.SearchHotkey}）");
        }
        var wasReserved = _appBar?.IsReserved == true;
        _nativeTaskbar = TaskbarEdgeGuard.GetNativeTaskbarLayout(_monitor.Bounds);
        // The top edge is taken (a taskbar moved to the top on Windows 10): behave as
        // smart-hide instead of fighting over the space. A bar that already holds the
        // edge keeps it — its own reservation is not a foreign occupier.
        if (!RequestsReservation) _reservationRecovery.Reset();
        var reserve = _state.ShowAtBottom ? RequestsReservation : TopBarReserveRules.ShouldReserve(
            RequestsReservation,
            _appBar is { IsReserved: true, Edge: DockEdge.Top },
            _monitor.Bounds,
            MonitorCatalog.GetLiveWorkingArea(_monitor),
            nativeTopEdgeOccupied: _nativeTaskbar?.Edge == DockEdge.Top);
        if (reserve || wasReserved)
        {
            _autoHide = new DockAutoHideState();
            _smartHideOverlappingWindow = false;
            _revealZoneEnteredTick = null;
            _captionInteraction.Reset();
            _captionExclusion = null;
            ApplyCaptionWindowRegion(null);
            ClearBackdropSample();
        }
        RefreshPopupAppearance();
        ApplySurface(retryFailedAcrylic: true);
        var previousBounds = _appBar?.Bounds;
        _appBar?.Apply(_monitor, reserve,
            IsCapsule ? (_capsuleExpanded ? _capsuleExpandedHeight : CapsuleHeight) : BarHeight,
            IsCapsule ? (_capsuleExpanded ? CapsuleExpandedWidth : _capsuleCompactWidth) : null, BarEdge);
        if (previousBounds is { } before && _appBar is { } afterBar && before != afterBar.Bounds)
        {
            CloseFlyoutsBeforeOpening();
            CloseTrayPanel();
        }
        // While a flyout is open the fast interval keeps its outside-click watch
        // prompt even in reserve mode.
        UpdateForegroundTimerInterval();
        _foregroundTimer.Start();
        _ambientTimer.Start();
        ArmClockTimer();
        SyncSearchHotkey();
        RenderModules();
        RefreshSystemFacts();
        UpdateBackdropSampling(immediate: true);
        if (!reserve && _appBar is not null)
        {
            UpdateForForeground();
        }
    }

    internal void ApplyScreenTarget(SurfaceMonitorSelection target)
    {
        _screenTarget = target;
        ApplyState();
    }

    internal int? GetReservedBottomForMonitor(MonitorSnapshot monitor) =>
        !_closing && _appBar is { IsReserved: true, Edge: DockEdge.Top } bar
            && bar.Monitor?.MonitorHandle == monitor.MonitorHandle
            && bar.Bounds.Bottom > monitor.Bounds.Top
            && TopBarReserveRules.IsWorkAreaReserved(MonitorCatalog.GetLiveWorkingArea(monitor), bar.Bounds)
            ? bar.Bounds.Bottom
            : null;

    private MonitorSnapshot? ResolveMonitor() => _screenTarget is { } target
        ? MonitorCatalog.GetAll().FirstOrDefault(monitor => monitor.MonitorHandle == target.Monitor.MonitorHandle
            && string.Equals(monitor.DeviceName, target.Monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
        : SurfaceMonitorTargetResolver.Resolve(_state.MonitorKey);

    private void OnEnvironmentChanged()
    {
        _lastRequestedAcrylicTint = null;
        if (EnvironmentChanged is { } changed) changed();
        else ApplyState();
    }

    internal void SetGlobalEventOwner(bool enabled)
    {
        if (_ownsGlobalEvents == enabled) return;
        _ownsGlobalEvents = enabled;
        if (enabled)
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
            SystemEvents.TimeChanged += OnSystemTimeChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            RegisterShellHook();
            SubscribeInputMethodChanges();
            RefreshSystemFacts();
        }
        else
        {
            UnregisterSearchHotkey();
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            SystemEvents.TimeChanged -= OnSystemTimeChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _inputMethodSubscription?.Dispose();
            _inputMethodSubscription = null;
            if (_shellHookActive && _handle != 0)
            {
                DockNativeMethods.DeregisterShellHookWindow(_handle);
                HwndSource.FromHwnd(_handle)?.RemoveHook(OnShellHook);
                _shellHookActive = false;
            }
        }
    }

    private void RegisterShellHook()
    {
        if (_handle == 0 || _shellHookActive || !_ownsGlobalEvents || _closing) return;
        _shellHookMessage = DockNativeMethods.RegisterWindowMessageW("SHELLHOOK");
        if (DockNativeMethods.RegisterShellHookWindow(_handle))
        {
            _shellHookActive = true;
            HwndSource.FromHwnd(_handle)?.AddHook(OnShellHook);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        var style = (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLongPtr(
            _handle,
            NativeMethods.GwlExStyle,
            (nint)(style | NativeMethods.WsExToolWindow | DockNativeMethods.WsExNoActivate));
        var cornerPreference = NativeMethods.DwmWindowCornerDoNotRound;
        NativeMethods.DwmSetWindowAttribute(
            _handle,
            NativeMethods.DwmwaWindowCornerPreference,
            ref cornerPreference,
            sizeof(int));
        HwndSource.FromHwnd(_handle)?.AddHook(PreventActivation);
        HwndSource.FromHwnd(_handle)?.AddHook(OnHotkeyMessage);
        HwndSource.FromHwnd(_handle)?.AddHook(OnCompositionMessage);

        RegisterShellHook();

        _appBar = new TopBarAppBarController(this, BarHeight) { ResolveBottomDockTop = ResolveBottomDockTop };
        _appBar.EnvironmentChanged += OnEnvironmentChanged;
        _appBar.ExplorerNotified += () => ExplorerNotified?.Invoke();
        _appBar.ExplorerRestarted += OnExplorerRestarted;
        _appBar.ReservationFallbackTriggered += () =>
        {
            if (_closing || !RequestsReservation) return;
            _reservationRecovery.Schedule(Environment.TickCount64);
            UpdateForForeground();
        };
        SubscribeInputMethodChanges();
        _maximizeWatcher.Start();
        ApplyState();
    }

    internal event Action? ShellRecovered;

    internal event Action? ExplorerNotified;

    internal event Action? EnvironmentChanged;

    internal Func<MonitorSnapshot, int?>? ResolveBottomDockTop { get; init; }

    internal event Action<int, nint>? ShellEventReceived;

    internal event Action<TopBarSystemFacts>? SystemFactsChanged;

    internal event Action? InputMethodChanged;

    internal Action? SearchRequested { get; set; }

    private void SubscribeInputMethodChanges()
    {
        _inputMethodSubscription?.Dispose();
        _inputMethodSubscription = _ownsGlobalEvents ? TopBarSystemInfo.SubscribeInputMethodChanges(() =>
            Dispatcher.BeginInvoke(() =>
            {
                if (_closing) return;
                RefreshInputMethod();
                InputMethodChanged?.Invoke();
            })) : null;
    }

    internal void RefreshInputMethod()
    {
        if (_closing || !_modules.ContainsKey(TopBarModuleKind.InputMethod)) return;
        RefreshActiveInputMethodName();
        PollInputMethod(forceProfileRefresh: true);
    }

    internal IEnumerable<nint> ActiveDesktopHandles()
    {
        if (!_closing
            && IsVisible
            && !_trueFullScreenForeground
            && _appBar is not { IsFullScreenDetected: true }
            && _handle != 0)
        {
            yield return _handle;
        }
    }

    internal void SetDesktopShown(bool shown, nint cardSlot, bool topmost)
    {
        if (_closing || !shown)
        {
            return;
        }

        if (IsVisible
            && !_trueFullScreenForeground
            && _appBar is not { IsFullScreenDetected: true }
            && _handle != 0)
        {
            if (NativeMethods.IsIconic(_handle) || !NativeMethods.IsWindowVisible(_handle))
            {
                NativeMethods.ShowWindow(_handle, NativeMethods.SwShowNoActivate);
            }
            _appBar?.EnsureLayer();
        }
    }

    private void HideFromApp()
    {
        _backdropTimer.Stop();
        _isChangingVisibilityByApp = true;
        try
        {
            Hide();
            _appBar?.EnsureLayer();
        }
        finally
        {
            _isChangingVisibilityByApp = false;
        }
    }

    private nint PreventActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == NativeMethods.WmNcHitTest)
        {
            var point = lParam.ToInt64();
            if (TryYieldToCaptionButtons((short)point, (short)(point >> 16)))
            {
                handled = true;
                return NativeMethods.HtTransparent;
            }
        }
        if (message == WmMouseActivate)
        {
            handled = true;
            return MaNoActivate;
        }

        if (!_closing && !_isChangingVisibilityByApp)
        {
            if (message == NativeMethods.WmSize && wParam == NativeMethods.SizeMinimized)
            {
                RecoverFromShell(minimized: true);
            }
            else if (message == NativeMethods.WmShowWindow && wParam == 0)
            {
                RecoverFromShell(minimized: false);
            }
            else if (message == NativeMethods.WmWindowPosChanged
                     && (Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam).Flags
                         & NativeMethods.SwpHideWindow) != 0)
            {
                RecoverFromShell(minimized: false);
            }
        }
        return 0;
    }

    private bool TryYieldToCaptionButtons(int x, int y)
    {
        if (_closing || _isChangingVisibilityByApp || !IsVisible || _captionInteraction.IsEngaged
            || _captionExclusion is not { } span || x < span.Left || x >= span.Right
            || _appBar is not { IsReserved: false } appBar
            || !TopBarRevealRules.IsPointerOverBar(x, y, isVisible: true, appBar.Bounds)
            || !_captionInteraction.Update(true, true, IsMouseCaptureWithin || _menuOpen || _capsuleExpanded
                || HasAnyOpenFlyout || _searchPopup is not null))
        {
            return false;
        }

        // Yield during native hit testing, before WPF routes a button press to a module.
        // Windows can already have queued a press for this HWND; PreviewMouseDown still
        // consumes that last race instead of invoking a module or replaying input.
        _revealZoneEnteredTick = null;
        _autoHide.Update(new DockAutoHideInput(true, false, false, false, false, true), DateTimeOffset.UtcNow);
        HideFromApp();
        return true;
    }

    private bool ApplyCaptionWindowRegion(PixelRect? screenBounds)
    {
        if (_handle == 0) return screenBounds is null;
        PixelRect? local = null;
        var margin = new Thickness();
        if (screenBounds is { } safe)
        {
            if (!safe.HasArea || !DockNativeMethods.GetWindowRect(_handle, out var window)) return false;
            local = new PixelRect(safe.Left - window.Left, safe.Top - window.Top,
                safe.Right - window.Left, safe.Bottom - window.Top);
            var dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1d;
            margin = new Thickness(Math.Max(0, safe.Left - window.Left) / dpi, 0,
                Math.Max(0, window.Right - safe.Right) / dpi, 0);
        }
        if (_captionWindowRegion == local && Surface.Margin == margin)
        {
            _captionSafeScreenBounds = screenBounds;
            _captionRegionHostBounds = _appBar?.Bounds ?? default;
            return true;
        }
        if (!NativeMethods.ApplyWindowRegion(_handle, local)) return false;
        _captionWindowRegion = local;
        _captionSafeScreenBounds = screenBounds;
        _captionRegionHostBounds = _appBar?.Bounds ?? default;
        Surface.Margin = margin;
        // Lay out complete controls in the safe area before showing the HWND. Keep this
        // layout during a pointer interaction so a button cannot move between down/up.
        Surface.UpdateLayout();
        UpdateSearchHostWidth();
        return true;
    }

    private void RecoverFromShell(bool minimized)
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            new Action(() =>
            {
                if (_closing || _handle == 0 || !IsVisible)
                {
                    return;
                }
                if (minimized ? !NativeMethods.IsIconic(_handle) : NativeMethods.IsWindowVisible(_handle))
                {
                    return;
                }
                NativeMethods.ShowWindow(_handle, NativeMethods.SwShowNoActivate);
                _appBar?.EnsureLayer();
                ShellRecovered?.Invoke();
            }));
    }

    private nint OnShellHook(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (_shellHookMessage == 0 || (uint)message != _shellHookMessage)
        {
            return 0;
        }

        var shellEvent = (int)wParam;
        HandleShellEvent(shellEvent, lParam);
        ShellEventReceived?.Invoke(shellEvent, lParam);
        return 0;
    }

    internal void HandleShellEvent(int shellEvent, nint window)
    {
        if (_closing) return;
        var changed = shellEvent switch
        {
            HshellFlash => MarkFlashed(window),
            HshellWindowActivated or HshellRudeAppActivated => ClearActivatedAttention(window),
            HshellWindowDestroyed => _attention.Closed(window),
            _ => false
        };
        if (shellEvent == HshellWindowDestroyed && window != 0)
        {
            _observedTopWindows.Remove(window);
        }
        else if (shellEvent is HshellWindowActivated or HshellRudeAppActivated)
        {
            // React immediately when a new or overlapping window activates instead of waiting
            // for the 500 ms foreground poll.
            Dispatcher.BeginInvoke(UpdateForForeground, DispatcherPriority.Input);
        }
        if (changed)
        {
            RefreshAttention();
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        SetGlobalEventOwner(false);
        if (_barMenu is { } barMenu)
        {
            barMenu.IsOpen = false;
            _barMenu = null;
        }
        _environment.CloseTrayOverflow();
        UnregisterSearchHotkey();
        CloseAllOpenFlyouts(animateTodo: false);

        if (_searchPopup is { } searchPopup)
        {
            _searchPopup = null;
            searchPopup.RequestClose();
        }
        _foregroundTimer.Stop();
        CleanupLyricsModule();
        _ambientTimer.Stop();
        _clockTimer.Stop();
        _backdropTimer.Stop();
        _nudgeRecheckTimer.Stop();
        _maximizeWatcher.Dispose();
        AccessibilityThemeManager.HighContrastChanged -= OnHighContrastChanged;
        _sampler.Sampled -= OnSampled;
        _appBar?.Dispose();
        _appBar = null;
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        TopBarSystemInfo.ForgetActiveAdapter();
        RefreshSystemFacts();
    }

    private void OnSystemTimeChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            ArmClockTimer();
            if (IsLoaded && IsVisible) RenderModules();
        });

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing) return;
            ArmClockTimer();
            RefreshSystemFacts();
            _environment.RefreshWeatherIfDue();
            if (IsVisible && _peripheralRoot is not null)
            {
                _environment.RefreshPeripheralBatteryIfDue();
            }
            if (IsLoaded && IsVisible) RenderModules();
        });
    }

    private bool ShowsSeconds => _environment.ShowSeconds
        && (_capsuleShowsTime || _modules.ContainsKey(TopBarModuleKind.Clock));

    private void ArmClockTimer()
    {
        if (_closing || _sessionLocked || !IsVisible) return;
        _clockTimer.Interval = ClockLayoutRules.NextTickDelay(DateTime.Now, ShowsSeconds);
        _clockTimer.Start();
    }

    private void OnClockTick()
    {
        if (_closing || _sessionLocked || !IsVisible) return;
        var now = DateTime.Now;
        if (!_sampler.IsRunning && now.Ticks / TimeSpan.TicksPerMinute != _lastModuleMinute)
        {
            RenderModules();
        }
        else if (ShowsSeconds)
        {
            RenderClock(now);
        }
        ArmClockTimer();
    }

    private void OnAmbientTick()
    {
        if (_closing || _sessionLocked || !IsLoaded)
        {
            return;
        }

        if (IsVisible && _peripheralRoot is not null)
        {
            _environment.RefreshPeripheralBatteryIfDue();
        }
        if (_sampler.IsRunning)
        {
            return;
        }

        // The owner can be smart-hidden while a peer remains visible on another screen.
        if (_ownsGlobalEvents)
        {
            RefreshSystemFacts();
            _environment.RefreshWeatherIfDue();
        }
        if (IsVisible) RenderModules();
    }

    private void OnSampled(PerformanceSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        if (_sessionLocked)
        {
            return;
        }
        // System facts are read off the UI thread: network enumeration and the volume COM
        // call are not free. The tick counter keeps them on their slower cadence.
        TopBarSystemFacts? facts = null;
        var factsVersion = Volatile.Read(ref _systemFactsVersion);
        var needsBattery = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Battery);
        var needsVolume = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Volume);
        var needsNetwork = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Network);
        if (_ownsGlobalEvents
            && (needsBattery || needsVolume || needsNetwork)
            && Interlocked.Increment(ref _tick) % SystemInfoTickDivisor == 0)
        {
            facts = ReadSystemFacts(needsBattery, needsVolume, needsNetwork);
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (_closing || _sessionLocked) return;
            if (_ownsGlobalEvents)
            {
                if (facts is not null && factsVersion == Volatile.Read(ref _systemFactsVersion))
                {
                    ApplySharedSystemFacts(facts);
                    SystemFactsChanged?.Invoke(facts);
                }
                _environment.RefreshWeatherIfDue();
            }
            // A smart-hidden bar is not on screen; its projection waits until it shows.
            if (!IsLoaded || !IsVisible || _closing)
            {
                return;
            }
            RenderModules();
        });
    }

    // A read only fills the modules that were on when it started. Changing the modules starts a
    // new version, so a read begun under the old switches cannot overwrite a newer result.
    private int _systemFactsVersion;

    private static TopBarSystemFacts ReadSystemFacts(bool readBattery, bool readVolume, bool readNetwork) => new(
        readBattery ? TopBarSystemInfo.ReadBattery() : (-1, TopBarBatteryStatus.Unknown),
        readVolume ? TopBarSystemInfo.ReadVolume() : null,
        readNetwork ? TopBarSystemInfo.ReadNetwork() : new TopBarNetworkStatus(false, false, string.Empty, null, null, string.Empty));

    private void RefreshSystemFacts()
    {
        if (_closing || _sessionLocked || !_ownsGlobalEvents)
        {
            return;
        }

        var readBattery = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Battery);
        var readVolume = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Volume);
        var readNetwork = TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Network);
        if (!readBattery && !readVolume && !readNetwork)
        {
            return;
        }

        // The reads leave the UI thread: enumerating interfaces and the volume COM call
        // are not free, and ApplyState can run on every display or settings change.
        var version = Interlocked.Increment(ref _systemFactsVersion);
        Task.Run(() =>
        {
            if (_closing || _sessionLocked || !_ownsGlobalEvents)
            {
                return;
            }

            var facts = ReadSystemFacts(readBattery, readVolume, readNetwork);
            Dispatcher.BeginInvoke(() =>
            {
                if (_closing || !_ownsGlobalEvents || version != Volatile.Read(ref _systemFactsVersion))
                {
                    return;
                }
                ApplySharedSystemFacts(facts);
                SystemFactsChanged?.Invoke(facts);
            });
        });
    }

    // The input method leaves the background facts cadence: its TSF name read needs the
    // UI thread (STA), so the whole module rides the fast focus tick.
    internal void ApplySharedSystemFacts(TopBarSystemFacts facts)
    {
        if (_closing) return;
        _facts = facts;
        if (IsLoaded && IsVisible) RenderSystemModules();
    }

    internal sealed record TopBarSystemFacts(
        (int Percent, TopBarBatteryStatus Status) Battery,
        (int Percent, bool Muted)? Volume,
        TopBarNetworkStatus Network);

    // ---------------------------------------------------------------- modules

    // Windows' own status-bar glyph font: Segoe Fluent Icons on Windows 11, with the
    // older Segoe MDL2 Assets as the fallback for the same codepoints.
    private static readonly System.Windows.Media.FontFamily StatusIconFont =
        new("Segoe Fluent Icons, Segoe MDL2 Assets");

    // Marks the glyph TextBlock inside a module's content so the value text can be
    // told apart when reading a module's state back.
    private const string IconTag = "topbar-icon";

    private const string GlyphCheckMark = "\uE73E";
    private const string GlyphLocation = "\uE707";
    private const string GlyphDiagnostic = "\uE9D9";
    private const string GlyphWifi = "\uE701";
    private const string GlyphWifi1 = "\uE872";
    private const string GlyphWifi2 = "\uE873";
    private const string GlyphWifi3 = "\uE874";
    private const string GlyphEthernet = "\uE839";
    private const string GlyphWifiOff = TopBarModuleRules.NetworkOfflineGlyph;
    private const string GlyphVolume = "\uE767";
    private const string GlyphVolume0 = "\uE992";
    private const string GlyphVolumeMuted = "\uE74F";
    private const string GlyphVolume1 = "\uE993";
    private const string GlyphVolume2 = "\uE994";
    private const string GlyphVolume3 = "\uE995";
    private const string GlyphBatteryUnknown = "\uE996";
    private const string GlyphPower = "\uE7E8";

    // Battery0..Battery10 sit at E850..E859 plus E83F; the charging variants follow the
    // same order from E85A, with BatteryCharging10 at EA93.
    private static string BatteryGlyph(int percent, bool charging)
    {
        var level = Math.Clamp(percent / 10, 0, 10);
        if (level == 10)
        {
            return charging ? "\uEA93" : "\uE83F";
        }
        return Convert.ToChar((charging ? 0xE85A : 0xE850) + level).ToString();
    }

    private void BuildModules()
    {
        if (_attentionPanel.Parent is Panel attentionParent)
        {
            attentionParent.Children.Remove(_attentionPanel);
        }
        LeftModules.Children.Clear();
        RightModules.Children.Clear();
        _peripheralRoot = null;
        _peripheralSignature = null;
        CenterHost.Children.Clear();
        _modules.Clear();
        _performanceReservedTextWidth = 0d;
        _searchButton = null;
        CloseTodoFlyout(animate: false);
        CloseClockFlyout();
        CloseInputMethodFlyout();
        CloseSystemFlyouts();
        ClosePeripheralBatteryFlyout();
        CleanupLyricsModule();

        CapsuleHeader.Children.Clear();
        CapsuleHeader.Visibility = IsCapsule ? Visibility.Visible : Visibility.Collapsed;
        ModuleHeader.Visibility = IsCapsule ? Visibility.Collapsed : Visibility.Visible;
        _capsuleSummary = null;
        _capsuleShowsTime = false;
        _capsuleStatus = null;
        _capsuleChevron = null;

        if (TopBarRules.EffectiveSearchPlacement(_state) == TopBarSearchPlacement.CenterBar)
        {
            AddSearchModule();
        }

        CenterHost.HorizontalAlignment = HorizontalAlignment.Center;
        Surface.Padding = new Thickness(0);
        if (IsCapsule)
        {
            _environment.CloseTrayOverflow();
            CenterHost.Visibility = Visibility.Collapsed;
            CapsuleHeader.Height = CapsuleHeight - 2;
            var content = new Grid { Margin = new Thickness(6, 0, 6, 0) };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            var markGlyph = new TextBlock
            {
                Text = "\uE73E", FontFamily = StatusIconFont, FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            markGlyph.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
            var mark = new Border
            {
                Width = 23, Height = 23, CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Center, Child = markGlyph
            };
            mark.SetResourceReference(Border.BackgroundProperty, "FloatingGlassSelectedBrush");
            content.Children.Add(mark);
            var text = CreateValueText();
            text.FontSize = 12;
            text.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
            _capsuleSummary = text;
            Grid.SetColumn(text, 1);
            content.Children.Add(text);
            _capsuleChevron = new TextBlock
            {
                Text = "\uE70D", FontFamily = StatusIconFont, FontSize = 9,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            _capsuleChevron.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassMutedBrush");
            Grid.SetColumn(_capsuleChevron, 2);
            content.Children.Add(_capsuleChevron);
            var summary = new Button
            {
                Style = (Style)Resources["ModuleButton"],
                Content = content,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinHeight = CapsuleHeight - 2
            };
            SetModuleGlassToolTip(summary, "今日待办，点击查看列表");
            AutomationProperties.SetName(summary, "今日待办概要，点击查看列表");
            summary.Click += (_, _) => ToggleTodoFlyout(summary);
            CapsuleHeader.Children.Add(summary);
            _modules[TopBarModuleKind.TodoSummary] = summary;
            RenderModules();
            return;
        }
        CenterHost.Visibility = Visibility.Visible;

        if (TrayOverflowController.IsSupported && !_state.Modules.TrayOverflow)
        {
            _environment.CloseTrayOverflow();
        }

        var (left, right) = TopBarRules.ArrangeOrder(_state);
        foreach (var kind in left) AddOrderedModule(kind, LeftModules);
        foreach (var kind in right) AddOrderedModule(kind, RightModules);
        ApplyInkShadow(InkShadow);

        RefreshAttention();
    }

    private void AddOrderedModule(TopBarModuleKind kind, StackPanel panel)
    {
        switch (kind)
        {
            case TopBarModuleKind.AppMenu:
                if (TopBarRules.ShowsAppMenuButton(_state))
                {
                    AddAppMenuButton(panel);
                }
                break;
            case TopBarModuleKind.TodoSummary:
                // The to-do module shows its own flyout instead of opening settings.
                AddTodoModule(panel);
                break;
            case TopBarModuleKind.Weather:
                // The weather is a glance with hover details; it does nothing on click.
                AddModule(TopBarModuleKind.Weather, panel, "天气", null, GlyphLocation);
                break;
            case TopBarModuleKind.Performance:
                AddModule(TopBarModuleKind.Performance, panel, "性能",
                    _environment.OpenTaskManagerPerformance, GlyphDiagnostic);
                break;
            case TopBarModuleKind.Battery:
                AddModule(TopBarModuleKind.Battery, panel, "电量", () =>
                {
                    if (_modules.TryGetValue(TopBarModuleKind.Battery, out var batteryEl)
                        && batteryEl is Button batteryBtn)
                    {
                        ToggleBatteryFlyout(batteryBtn);
                    }
                }, GlyphBatteryUnknown);
                break;
            case TopBarModuleKind.PeripheralBattery:
                // 点击显示外设电量明细。
                AddModule(TopBarModuleKind.PeripheralBattery, panel, "外设电量", () =>
                {
                    if (_modules.TryGetValue(TopBarModuleKind.PeripheralBattery, out var element)
                        && element is Button button)
                    {
                        TogglePeripheralBatteryFlyout(button);
                    }
                }, GlyphBatteryUnknown);
                // 每台设备各一个图标（各画各的电量格），不用通用模块的单图标结构：
                // 把按钮内容换成专属容器，由 RenderPeripheralModule 按设备集填充。
                if (_modules.TryGetValue(TopBarModuleKind.PeripheralBattery, out var peripheralElement)
                    && peripheralElement is Button peripheralButton)
                {
                    _peripheralRoot = new StackPanel
                    {
                        Orientation = System.Windows.Controls.Orientation.Horizontal,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    peripheralButton.Content = _peripheralRoot;
                    _peripheralSignature = null;
                }
                break;
            case TopBarModuleKind.Network:
                AddModule(TopBarModuleKind.Network, panel, "网络", () =>
                {
                    if (_modules.TryGetValue(TopBarModuleKind.Network, out var networkEl)
                        && networkEl is Button networkBtn)
                    {
                        ToggleNetworkFlyout(networkBtn);
                    }
                }, GlyphWifiOff);
                break;
            case TopBarModuleKind.Volume:
                AddModule(TopBarModuleKind.Volume, panel, "音量", () =>
                {
                    if (_modules.TryGetValue(TopBarModuleKind.Volume, out var volumeEl)
                        && volumeEl is Button volumeBtn)
                    {
                        ToggleVolumeFlyout(volumeBtn);
                    }
                }, GlyphVolume);
                if (_modules.TryGetValue(TopBarModuleKind.Volume, out var volumeControl)
                    && volumeControl is Button volumeButton)
                {
                    AttachVolumeQuickWheel(volumeButton);
                }
                break;
            case TopBarModuleKind.TrayOverflow:
                if (TrayOverflowController.IsSupported)
                {
                    AddTrayPanelModule(panel);
                }
                break;
            case TopBarModuleKind.Search:
                if (IsSearchEntryEnabled && TopBarRules.EffectiveSearchPlacement(_state) == TopBarSearchPlacement.SideIcon)
                {
                    AddSideSearchModule(panel);
                }
                break;
            case TopBarModuleKind.InputMethod:
                AddModule(TopBarModuleKind.InputMethod, panel, "输入法", () =>
                {
                    if (_modules.TryGetValue(TopBarModuleKind.InputMethod, out var element)
                        && element is Button button)
                    {
                        ToggleInputMethodFlyout(button);
                    }
                });
                StyleInputMethodModule();
                break;
            case TopBarModuleKind.Attention:
                if (TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Attention))
                {
                    panel.Children.Add(_attentionPanel);
                }
                break;
            case TopBarModuleKind.Clock:
                AddClockModule(panel);
                break;
            case TopBarModuleKind.Power:
                AddPowerModule(panel);
                break;
            case TopBarModuleKind.Lyrics:
                AddLyricsModule(panel);
                break;
        }
    }

    private void AddPowerModule(StackPanel panel)
    {
        if (!TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Power))
        {
            return;
        }

        var icon = new TextBlock
        {
            FontFamily = StatusIconFont,
            FontSize = 14,
            Text = GlyphPower,
            Tag = IconTag,
            Opacity = 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 1)
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = icon,
            Focusable = true
        };
        AutomationProperties.SetName(button, "电源模块，点击打开电源菜单");
        var toolTip = CreateGlassToolTip();
        AttachHoverToolTip(button, toolTip);
        button.ToolTip = toolTip;
        SetModuleGlassToolTip(button, "电源（睡眠、重启、关机）");
        button.Click += (_, _) => TogglePowerFlyout(button);
        _modules[TopBarModuleKind.Power] = button;
        panel.Children.Add(button);
    }

    private void AddModule(TopBarModuleKind kind, StackPanel panel, string label, Action? click, string? glyph = null)
    {
        if (!TopBarRules.IsModuleOn(_state.Modules, kind))
        {
            return;
        }

        var text = CreateValueText();
        if (kind == TopBarModuleKind.Weather)
        {
            // Online geocoding can return a long display name; the bar shows the city
            // part only (RenderWeather trims it) and the tooltip carries the rest.
            text.MaxWidth = 240;
        }
        else if (kind == TopBarModuleKind.Performance)
        {
            var perfStyle = TopBarRules.EffectivePerformanceStyle(_state);
            text.MaxWidth = perfStyle switch
            {
                TopBarPerformanceStyle.CpuOnly => 96,
                TopBarPerformanceStyle.Compact => 200,
                _ => 360
            };
            // Tabular numerals prevent per-digit micro-jitter while keeping the module tightly
            // sized to its current readout (no empty trailing tail). Worst-case width headroom
            // is reserved only in UpdateSearchHostWidth so the centered search box stays put.
            System.Windows.Documents.Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
            _performanceReservedTextWidth = perfStyle switch
            {
                TopBarPerformanceStyle.CpuOnly => Math.Min(96d, MeasureTextWidth("CPU 888%")),
                TopBarPerformanceStyle.Compact => Math.Min(200d, MeasureTextWidth("CPU 888%  ↓8888.8 MB/s")),
                _ => Math.Min(360d, MeasureTextWidth("CPU 888%  内存 888%  ↑8888.8 MB/s ↓8888.8 MB/s"))
            };
        }

        FrameworkElement content = glyph is null ? text : CreateIconContent(glyph, text);
        if (click is null)
        {
            // A display-only module keeps the same padding and tooltip, but no button:
            // UIA would otherwise announce a control that does nothing.
            text.VerticalAlignment = VerticalAlignment.Center;
            var block = new Border
            {
                Padding = new Thickness(8, 0, 8, 0),
                Child = content
            };
            block.SetResourceReference(MinHeightProperty, "TopBarModuleHeight");
            System.Windows.Automation.AutomationProperties.SetName(block, $"{label}模块");
            if (kind == TopBarModuleKind.Weather)
            {
                // ToolTips never open on their own in this no-activate window, so the
                // hover details open manually after a rest delay, like the to-do flyout.
                // The panel uses the bar's own glass and white text: the system tooltip
                // style renders dark-on-dark on a dark desktop.
                var toolTip = CreateGlassToolTip();
                AttachHoverToolTip(block, toolTip);
                block.ToolTip = toolTip;
            }
            _modules[kind] = block;
            panel.Children.Add(block);
            return;
        }

        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = content,
            Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{label}模块");
        if (kind is TopBarModuleKind.Battery or TopBarModuleKind.Volume or TopBarModuleKind.Network
            or TopBarModuleKind.Performance or TopBarModuleKind.TrayOverflow)
        {
            var toolTip = CreateGlassToolTip();
            AttachHoverToolTip(button, toolTip);
            button.ToolTip = toolTip;
        }
        button.Click += (_, _) => click();
        _modules[kind] = button;
        panel.Children.Add(button);
    }

    /// <summary>The bar's value text, bound to the adaptive ink brush so contrast flips
    /// automatically over light surfaces or bright wallpapers without losing ClearType.</summary>
    private static TextBlock CreateValueText()
    {
        var text = new TextBlock
        {
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
        return text;
    }

    /// <summary>Measures one line of text in the bar's own typeface, in DIU.</summary>
    private double MeasureTextWidth(string value)
    {
        var measured = new FormattedText(
            value,
            System.Globalization.CultureInfo.CurrentCulture,
            System.Windows.FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
            FontSize,
            Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return measured.Width;
    }

    /// <summary>A status glyph from Windows' icon font followed by the value text.</summary>
    private static StackPanel CreateIconContent(string glyph, TextBlock value)
    {
        var icon = new TextBlock
        {
            FontFamily = StatusIconFont,
            FontSize = 14,
            Text = glyph,
            Tag = IconTag,
            Opacity = 0.92,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 1)
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TopBarInkBrush");
        return new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, value }
        };
    }

    private void UpdateForegroundTimerInterval()
    {
        if (_appBar is null || _closing)
        {
            return;
        }
        _foregroundTimer.Interval = _appBar.IsReserved
            && _todoFlyout is null
            && _clockFlyout is null
            && _inputMethodFlyout is null
            && _searchPopup is null
            && _peripheralFlyout is null
            && !HasAnySystemFlyoutRef
            ? FullScreenCheckInterval
            : SmartHideCheckInterval;
    }

    /// <summary>The open input-method picker flyout, for tests; popups sit outside the visual tree.</summary>
    internal Popup? InputMethodFlyout => _inputMethodFlyout;

    private ToolTip CreateGlassToolTip()
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.Background)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.BorderBrush)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.BorderThickness)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding(nameof(System.Windows.Controls.Control.Padding)) { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        borderFactory.SetValue(Border.SnapsToDevicePixelsProperty, true);
        borderFactory.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        var toolTip = new ToolTip
        {
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 7),
            StaysOpen = true,
            HasDropShadow = false,
            Template = new ControlTemplate(typeof(ToolTip)) { VisualTree = borderFactory }
        };
        ApplyToolTipStyle(toolTip);
        return toolTip;
    }

    private void ApplyToolTipStyle(ToolTip toolTip)
    {
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var flyout = ResolveSystemFlyoutLook(highContrast).Palette;
        toolTip.Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(flyout.Background);
        toolTip.Foreground = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyout.Foreground);
        toolTip.BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyout.Border);
    }

    private TextBlock? ModuleText(TopBarModuleKind kind) =>
        IsCapsule && kind == TopBarModuleKind.TodoSummary ? _capsuleSummary :
        _modules.TryGetValue(kind, out var module) ? module switch
        {
            Button button => ValueTextOf(button.Content),
            Border border => ValueTextOf(border.Child),
            _ => null
        } : null;

    /// <summary>The module's status glyph, when its content carries one.</summary>
    private TextBlock? ModuleIcon(TopBarModuleKind kind) =>
        _modules.TryGetValue(kind, out var module) ? module switch
        {
            Button button => IconOf(button.Content),
            Border border => IconOf(border.Child),
            _ => null
        } : null;

    private static TextBlock? ValueTextOf(object? content) => content switch
    {
        TextBlock text => text,
        StackPanel panel => panel.Children.OfType<TextBlock>()
            .FirstOrDefault(text => text.Tag is not IconTag),
        _ => null
    };

    private static TextBlock? IconOf(object? content) => content switch
    {
        StackPanel panel => panel.Children.OfType<TextBlock>()
            .FirstOrDefault(text => text.Tag is IconTag),
        _ => null
    };

    private void AddTodoModule(StackPanel panel)
    {
        if (!TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.TodoSummary))
        {
            return;
        }

        var text = CreateValueText();
        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = CreateIconContent(GlyphCheckMark, text),
            Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "待办模块");
        button.Click += (_, _) => ToggleTodoFlyout(button);
        _modules[TopBarModuleKind.TodoSummary] = button;
        panel.Children.Add(button);
    }

    private void AddClockModule(StackPanel panel)
    {
        if (!TopBarRules.IsModuleOn(_state.Modules, TopBarModuleKind.Clock))
        {
            return;
        }

        var text = CreateValueText();
        var button = new Button
        {
            Style = (Style)Resources["BarModuleButton"],
            Content = text,
            Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(button, "时间日期模块");
        button.Click += (_, _) => ToggleClockFlyout(button);
        _modules[TopBarModuleKind.Clock] = button;
        panel.Children.Add(button);
    }

    /// <summary>
    /// Opens a tool tip manually after the pointer rests on the host for a moment and
    /// closes it when the pointer leaves. WPF's own tool tips never open in this
    /// no-activate window, so the bar drives the same rest-then-show behaviour itself.
    /// </summary>
    private void AttachHoverToolTip(FrameworkElement host, ToolTip toolTip)
    {
        var openTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        openTimer.Tick += (_, _) =>
        {
            openTimer.Stop();
            if (_closing || !host.IsLoaded || !IsVisible || HasAnyOpenFlyout
                || toolTip.Content is null
                || (toolTip.Content is TextBlock tb && string.IsNullOrWhiteSpace(tb.Text)))
            {
                toolTip.IsOpen = false;
                return;
            }
            ApplyToolTipStyle(toolTip);
            toolTip.PlacementTarget = host;
            toolTip.Placement = InwardPlacement;
            toolTip.VerticalOffset = InwardFlyoutOffset;
            toolTip.IsOpen = true;
        };
        host.MouseEnter += (_, _) =>
        {
            if (!_closing && host.IsLoaded && IsVisible)
            {
                openTimer.Start();
            }
        };
        host.MouseLeave += (_, _) =>
        {
            openTimer.Stop();
            toolTip.IsOpen = false;
        };
        host.PreviewMouseDown += (_, _) =>
        {
            openTimer.Stop();
            toolTip.IsOpen = false;
        };
        host.Unloaded += (_, _) =>
        {
            openTimer.Stop();
            toolTip.IsOpen = false;
        };
    }

    private void SetModuleGlassToolTip(FrameworkElement element, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (element.ToolTip is not ToolTip toolTip)
        {
            toolTip = CreateGlassToolTip();
            AttachHoverToolTip(element, toolTip);
            element.ToolTip = toolTip;
        }

        if (toolTip.Content is TextBlock block)
        {
            block.Text = text;
        }
        else
        {
            toolTip.Content = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320
            };
        }
    }

    private static System.Windows.Media.SolidColorBrush FrozenBrush(string color) =>
        CreateFrozenColorBrush((Color)ColorConverter.ConvertFromString(color));

    private static SolidColorBrush CreateFrozenColorBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal void RefreshTodoSummary() => RenderModules();

    private void RenderModules()
    {
        if (_closing)
        {
            return;
        }

        _tick++;
        var now = DateTime.Now;
        var minute = now.Ticks / TimeSpan.TicksPerMinute;
        _lastModuleMinute = minute;
        if ((_todoFlyout?.IsOpen == true || _capsuleExpanded) && minute != _lastCountdownMinute)
        {
            _lastCountdownMinute = minute;
            // Reuse the shared sampling cadence; no timer is owned by individual rows.
            foreach (var item in _environment.ReadTodoList()?.Items ?? [])
            {
                if (item.DeadlineDate is not null) item.RefreshCountdownLabel();
            }
        }
        if (ModuleText(TopBarModuleKind.TodoSummary) is { } todo)
        {
            if (IsCapsule)
            {
                var todoList = _environment.ReadTodoList();
                var carryOver = todoList?.CarryOverIncomplete == true;
                var items = todoList?.Items ?? [];
                var next = TopBarModuleRules.NextTimedTodoToday(items, now);
                var count = items.Count(item => item.Kind == TodoItemKind.Todo && !item.IsCompleted
                    && !string.IsNullOrWhiteSpace(item.Text) && TodoService.BelongsToTodayList(item, now, carryOver));
                var showTime = next is null && count == 0;
                if (_capsuleShowsTime != showTime)
                {
                    _capsuleShowsTime = showTime;
                    ArmClockTimer();
                }
                if (!showTime)
                    todo.Text = next is not null ? $"{next.DeadlineTime:HH:mm}  {next.Text}" : $"今日待办  {count}";
                if (_capsuleStatus is { } status)
                    status.Text = count > 0 ? $"还有 {count} 项待办" : "待办已完成";
                var compactWidth = next is not null ? 225d : CapsuleWidth;
                if (_capsuleCompactWidth != compactWidth)
                {
                    _capsuleCompactWidth = compactWidth;
                    if (!_capsuleExpanded)
                    {
                        Surface.Width = compactWidth;
                        ApplyCapsuleBounds(compactWidth, CapsuleHeight);
                    }
                }
            }
            else
            {
                todo.Text = _environment.CountIncompleteTodos().ToString();
            }
        }
        RenderClock(now);
        if (ModuleText(TopBarModuleKind.Weather) is { } weather)
        {
            RenderWeather(weather);
        }
        RenderPeripheralModule();
        if (ModuleText(TopBarModuleKind.Performance) is { } performance)
        {
            var perfStyle = TopBarRules.EffectivePerformanceStyle(_state);
            performance.Text = TopBarModuleRules.FormatPerformanceLabel(_lastSnapshot, perfStyle);
            if (_modules.TryGetValue(TopBarModuleKind.Performance, out var perfElement))
            {
                SetModuleGlassToolTip(perfElement, TopBarModuleRules.FormatPerformanceTooltip(_lastSnapshot));
            }
        }

        UpdateInputMethodVisuals();

        // System facts change slowly and some calls are not free, so they refresh on a
        // slower cadence than the clock; the input method also follows focus changes.
        if (_tick % SystemInfoTickDivisor == 0)
        {
            RenderSystemModules();
        }
    }

    private void ApplyIconTextModule(
        TopBarModuleKind kind,
        TextBlock valueText,
        string label,
        string? tooltip)
    {
        valueText.Text = label;
        var showText = !string.IsNullOrEmpty(label);
        valueText.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        if (ModuleIcon(kind) is { } icon)
        {
            icon.Margin = showText
                ? new Thickness(0, 0, 6, 1)
                : new Thickness(0, 0, 0, 1);
        }
        if (_modules.TryGetValue(kind, out var element))
        {
            if (element is Button button)
            {
                button.Padding = showText ? new Thickness(8, 0, 8, 0) : new Thickness(6, 0, 6, 0);
                button.MinWidth = 32;
            }
            if (!string.IsNullOrEmpty(tooltip))
            {
                SetModuleGlassToolTip(element, tooltip);
            }
        }
    }

    internal void RefreshSystemModules()
    {
        if (!_closing) RenderSystemModules();
    }

    private void RenderSystemModules()
    {
        if (_facts is not { } facts)
        {
            return;
        }

        if (ModuleText(TopBarModuleKind.Battery) is { } battery)
        {
            var (percent, status) = facts.Battery;
            var label = TopBarModuleRules.FormatBatteryLabel(percent, TopBarRules.EffectiveBatteryStyle(_state));
            var tooltip = TopBarModuleRules.FormatBatteryTooltip(percent, status);
            if (ScheduledShutdownRules.FormatBatteryTooltipSummary(
                    _environment.ReadScheduledShutdownUtc(),
                    DateTimeOffset.UtcNow) is { } shutdownSummary)
            {
                tooltip = string.IsNullOrWhiteSpace(tooltip)
                    ? shutdownSummary
                    : $"{tooltip}\n{shutdownSummary}";
            }
            ApplyIconTextModule(TopBarModuleKind.Battery, battery, label, tooltip);
            if (ModuleIcon(TopBarModuleKind.Battery) is { } batteryIcon)
            {
                batteryIcon.Text = percent < 0
                    ? GlyphBatteryUnknown
                    : BatteryGlyph(percent, status == TopBarBatteryStatus.Charging);
            }
        }
        if (ModuleText(TopBarModuleKind.Volume) is { } volume)
        {
            var percent = facts.Volume?.Percent;
            var muted = facts.Volume?.Muted == true;
            var label = TopBarModuleRules.FormatVolumeLabel(percent, muted, TopBarRules.EffectiveVolumeStyle(_state));
            var tooltip = TopBarModuleRules.FormatVolumeTooltip(percent, muted);
            ApplyIconTextModule(TopBarModuleKind.Volume, volume, label, tooltip);
            if (ModuleIcon(TopBarModuleKind.Volume) is { } volumeIcon)
            {
                volumeIcon.Text = muted ? GlyphVolumeMuted : percent switch
                {
                    null => GlyphVolume,
                    0 => GlyphVolume0,
                    <= 33 => GlyphVolume1,
                    <= 66 => GlyphVolume2,
                    _ => GlyphVolume3
                };
            }
        }
        if (ModuleText(TopBarModuleKind.Network) is { } network)
        {
            var networkLabel = TopBarModuleRules.FormatNetworkLabel(
                facts.Network,
                _state.ShowWifiName == true,
                _state.NetworkIconOnly == true);
            ApplyIconTextModule(TopBarModuleKind.Network, network, networkLabel, facts.Network.Tooltip);
            if (ModuleIcon(TopBarModuleKind.Network) is { } networkIcon)
            {
                networkIcon.Text = !facts.Network.Connected
                    ? GlyphWifiOff
                    : !facts.Network.IsWireless
                        ? GlyphEthernet
                        : TopBarModuleRules.WifiSignalBars(facts.Network.SignalQuality) switch
                        {
                            1 => GlyphWifi1,
                            2 => GlyphWifi2,
                            3 => GlyphWifi3,
                            _ => GlyphWifi,
                        };
            }
        }
    }

    private void RenderWeather(TextBlock text)
    {
        var snapshot = _environment.ReadWeather();
        text.Text = TopBarModuleRules.FormatWeatherLabel(snapshot, TopBarRules.EffectiveWeatherStyle(_state));
        if (snapshot is not null
            && _modules.TryGetValue(TopBarModuleKind.Weather, out var module)
            && module.ToolTip is ToolTip toolTip)
        {
            toolTip.Content = new TextBlock
            {
                Text = DescribeWeather(snapshot),
                MaxWidth = 320,
                TextWrapping = TextWrapping.Wrap
            };
        }
    }

    private static string DescribeWeather(WeatherSnapshot snapshot)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot.City))
        {
            lines.Add(snapshot.City.Trim());
        }
        if (snapshot.DailyHighCelsius is { } high && snapshot.DailyLowCelsius is { } low)
        {
            lines.Add($"最高 {Math.Round(high):0}° / 最低 {Math.Round(low):0}°");
        }
        if (snapshot.HumidityPercent is { } humidity)
        {
            lines.Add($"湿度 {humidity}%");
        }
        lines.Add(snapshot.UpdatedAt is { } updated
            ? $"更新于 {updated:HH:mm}"
            : "尚无数据");
        if (snapshot.Status is WeatherStatus.Failed or WeatherStatus.CachedFallback
            && !string.IsNullOrEmpty(snapshot.ErrorMessage))
        {
            lines.Add($"刷新失败：{snapshot.ErrorMessage}");
        }
        return string.Join("\n", lines);
    }

    internal void RefreshClock()
    {
        if (!_closing && IsVisible)
        {
            if (IsLoaded) RenderClock(DateTime.Now);
            ArmClockTimer();
        }
    }

    private string TimeOnlyText(DateTime now) => TopBarModuleRules.FormatClock(
        now, _environment.Use24HourClock, showDate: false, showSeconds: _environment.ShowSeconds);

    private void RenderClock(DateTime now)
    {
        if (ModuleText(TopBarModuleKind.Clock) is { } clock)
        {
            clock.Text = TopBarModuleRules.FormatClock(now, _environment.Use24HourClock,
                _environment.ShowDate, _environment.ShowLunarDate, TopBarRules.EffectiveClockStyle(_state),
                _environment.ShowSeconds);
        }
        if (_capsuleShowsTime && _capsuleSummary is { } summary) summary.Text = TimeOnlyText(now);
        _calendar?.Update(now);
    }

    // ---------------------------------------------------------------- appearance

    private const int WmSettingChange = 0x001A;
    private const nint SpiSetDeskWallpaper = 0x0014;

    /// <summary>Whether the requested acrylic backdrop is active.</summary>
    private bool _acrylicBackdrop;
    private uint? _lastRequestedAcrylicTint = 0;
    private uint _appliedAcrylicTint;
    private bool _acrylicRequestFailed;
}
