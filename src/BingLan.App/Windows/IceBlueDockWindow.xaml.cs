using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

/// <summary>
/// Floating ice-blue dock: pinned and running apps with launch, focus, minimise,
/// pin, reorder and smart hide. It never activates itself, so clicks can still tell
/// which app window was in the foreground.
/// </summary>
public partial class IceBlueDockWindow : Window
{
    private const string PinDragFormat = "BingLan.DockPin";
    private const string RunningPinDragFormat = "BingLan.DockRunningPin";
    private const string RunningDragFormat = "BingLan.DockRunning";
    private const double CommandGlyphCanvasSize = 24;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private const long WsCaption = 0x00C00000L;
    private static readonly TimeSpan SmartHideCheckInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan FullScreenCheckInterval = TimeSpan.FromMilliseconds(500);
    /// <summary>How much the dock animates; part of the desktop style.</summary>
    internal static MotionLevel Motion { get; set; } = MotionLevel.Standard;
    private static readonly TimeSpan ReservationRetryInterval = TimeSpan.FromSeconds(30);
    private readonly DockState _state;
    private readonly DockRuntime _runtime;
    private readonly WindowEventWatcher _watcher;
    private readonly MaximizeStateWatcher _maximizeWatcher;
    private readonly DispatcherTimer _foregroundTimer;
    // After a system surface closes, waits for the taskbar to slide away before the
    // dock comes back, mirroring the order in which they swapped when it opened.
    private readonly DispatcherTimer _yieldReleaseTimer;
    // Ends the yield fade even when its completion is never raised (no frames rendered).
    private readonly DispatcherTimer _yieldHideTimer;
    private long _yieldReleaseDeadline;
    private static readonly TimeSpan YieldReleaseCheckInterval = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan YieldReleaseLimit = TimeSpan.FromMilliseconds(600);
    private DockAutoHideState _autoHide = new();
    private readonly Dictionary<string, (DockVisualPinState Source, DockAppVisual Visual)> _visuals =
        new(StringComparer.OrdinalIgnoreCase);
    private DockAppBarController? _appBar;
    private IReadOnlyList<DockItem> _items = [];
    private IReadOnlyList<string> _runningOrder = [];
    private readonly List<DockButtonParts> _itemButtons = [];
    private readonly Dictionary<string, DateTimeOffset> _lastBounce = [];
    private bool _bounceRequested;
    private string _lastSignature = string.Empty;
    private string _lastStructureKey = string.Empty;
    private (bool Start, bool Launcher, bool Desktop, bool TaskView, bool Recent, bool QuickSettings, bool ControlCenter, bool Clock) _renderedCommandButtons;
    private RecentDockWindows? _recentWindows;
    private Button? _recentButton;
    private bool _renderedControlCenterOnLeft;
    private string _renderedInfoWidgets = string.Empty;
    private int _infoWidgetLimit = int.MaxValue;

    /// <summary>Which one-cell information widgets the row shows; a change rebuilds the row.</summary>
    private string InfoWidgetKey => ControlCenterServices is null
        ? string.Empty
        : $"{_state.ShowWeatherWidget}|{DockWidgetRules.ClockDisplayMode(_state)}|{_state.ShowClockSeconds}|{_state.ShowCpuWidget}{_state.ShowNetSpeedWidget}|{InfoWidgetCount}";
    private nint _handle;
    private bool _closing;
    private CancellationTokenSource? _quickLinkWatchCts;
    internal bool IsClosingOrClosed => _closing;
    private bool _isChangingVisibilityByApp;
    private bool _refreshRunning;
    private bool _refreshQueued;
    private int _sharedItemsVersion;
    private bool _menuOpen;
    private bool _hintOpen;
    private bool _revealPending;
    private int _revealPendingGeneration;
    private string? _revealPendingItemKey;
    private string? _revealPendingKey;
    private bool _suppressedBySystemMenu;
    private bool _hiddenBySmartHide;
    private bool _refreshPending;
    private bool _reservationFailureReported;
    private bool _vacatedForMaximized;
    private DockHandleWindow? _handleWindow;
    private bool _handleAllowed = true;
    private bool _pointerOverHandle;
    private DateTimeOffset _handleRevealUntil = DateTimeOffset.MinValue;
    private readonly DockMorphAnimator _morph;
    private readonly DockGlassSurface _glass;
    private bool _trueFullScreenForeground;
    private nint _lastApplicationForeground;
    private readonly Dictionary<uint, nint> _lastMinimizedByPid = [];
    private int _invokeGeneration;
    private CancellationTokenSource? _invokeCts;
    private NonActivatingPopupMenu? _openMenu;
    private NonActivatingHintPopup? _openHint;
    private readonly DockWindowPreviewController _windowPreview;
    private DateTimeOffset _lastReservationAttempt;
    private readonly DockAttention _attention = new();
    private readonly DockToggleCooldown _toggleCooldown;
    private readonly DockLaunchCooldown _launchCooldown;
    // The icon size the row is built with: the chosen size, shrunk while auto-fitting.
    private double _effectiveIconSize = DockState.DefaultIconSize;
    private bool _dockOverflowing;
    private uint _shellHookMessage;
    private DateTimeOffset _attentionRevealUntil;
    private static readonly TimeSpan AttentionReveal = TimeSpan.FromSeconds(4);
    private const int HshellWindowDestroyed = 2;
    private const int HshellWindowActivated = 4;
    private const int HshellRudeAppActivated = 0x8004;
    private const int HshellFlash = 0x8006;
    private bool _dragging;
    private readonly DockPressDragTracker<DockItem> _pressDrag = new();
    private readonly DockDragHoverState _dragHover = new();
    private readonly DispatcherTimer _dragHoverTimer;
    private DockButtonParts? _hoveredDragParts;
    private bool _hoveredDragOpensWithApp;
    private DockButtonParts? _pinDragIndicatorParts;
    private bool _pinDragIndicatorAfter;
    private bool _externalDragActive;
    private string[]? _cachedDragPaths;
    private Task<IReadOnlyList<DroppedPathInfo>>? _cachedDragInfoTask;

    // Pre-allocated hover magnification slots (rebuilt only when dock items change) so
    // pointer movement allocates nothing; timer stops immediately on MouseLeave/hide.
    /// <summary>
    /// Steps once per rendered frame so the magnification eases in sync with the display
    /// instead of drifting against a free-running timer.
    /// </summary>
    private sealed class RenderFrameTicker(Action step)
    {
        public bool IsEnabled { get; private set; }
        public TimeSpan LastFrame { get; private set; } = TimeSpan.MinValue;

        public void Start()
        {
            if (IsEnabled) return;
            IsEnabled = true;
            LastFrame = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnRendering;
        }

        public void Stop()
        {
            if (!IsEnabled) return;
            IsEnabled = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            // Rendering can fire more than once for a frame; step only on a new frame time.
            if (e is System.Windows.Media.RenderingEventArgs args)
            {
                if (args.RenderingTime == LastFrame) return;
                LastFrame = args.RenderingTime;
            }
            step();
        }
    }

    private sealed class MagnificationSlot(Button button, ScaleTransform scale, TranslateTransform translate)
    {
        public Button Button { get; } = button;
        public ScaleTransform Scale { get; } = scale;
        public TranslateTransform Translate { get; } = translate;
        public double CurrentScale = 1d;
        public double TargetScale = 1d;
        public double CurrentLiftX;
        public double TargetLiftX;
        public double CurrentLiftY;
        public double TargetLiftY;
    }

    private readonly List<MagnificationSlot> _magSlots = [];
    private readonly RenderFrameTicker _magTimer;
    private readonly DockFrameDiagnostics _hoverFrames;
    private readonly System.Diagnostics.Stopwatch _magClock = new();
    private long _magLastTicks;
    private (double CursorAxis, double MaxScale)? _magPendingTarget;
    private double _topOverflowDip;
    private bool _magReturnAnimating;
    private bool _magRegionExpanded;
    private bool _hasAppliedHitRegion;
    private PixelRect? _appliedHitRegion;
    private int _magReturnGeneration;

    private static readonly TimeSpan BackdropSampleInterval = TimeSpan.FromMilliseconds(1500);
    private readonly DesktopStyleState _style;
    private readonly DispatcherTimer _backdropTimer;
    private int _backdropSampleInFlight;
    private int _backdropUnchangedStreak;
    private bool _sessionLocked;
    private ColorContrastRules.SrgbColor? _sampledBackdrop;
    private bool? _lastAdaptiveDarkInk;
    private DockAdaptiveColors? _appliedAdaptiveColors;

    internal IceBlueDockWindow(DockState state, DesktopStyleState? style = null, DockRuntime? runtime = null)
    {
        _state = state;
        _runtime = runtime ?? new DockRuntime();
        _toggleCooldown = _runtime.ToggleCooldown;
        _launchCooldown = _runtime.LaunchCooldown;
        _style = style ?? new DesktopStyleState();
        InitializeComponent();
        PreviewMouseDown += OnRevealGuardPreviewMouseDown;
        PreviewMouseUp += OnRevealGuardPreviewMouseUp;
        _windowPreview = new DockWindowPreviewController(
            this,
            anchor => (anchor == _recentButton ? _state.ShowRecentWindowsButton : _state.HoverWindowPreview)
                && !_closing && !_sessionLocked && !_trueFullScreenForeground
                && !_suppressedBySystemMenu && !_dragging && !_menuOpen,
            ResolvePreviewItem,
            DisplayNameOf,
            () => CurrentEdge,
            () => _appBar?.Bounds ?? default,
            CurrentMagnificationOverflowPx,
            CurrentMonitorWorkArea,
            CurrentMonitorDpiScale,
            IsPreviewDarkSurface,
            () => _state.FrostedGlass,
            (window, anchor) => _ = FocusWindowFromMenuAsync(window, window.Title, anchor),
            CloseWindowFromPreview);
        _morph = new DockMorphAnimator(DockSurface);
        _glass = new DockGlassSurface(
            this,
            DockSurface,
            "DockSurfaceBrush",
            "DockSurfaceBorderBrush",
            fullTintOpacity: !_state.FollowCardLook);
        _glass.SetFrostedGlass(_state.FrostedGlass);
        _morph.StateChanged += () =>
        {
            _glass.TrackAnimation(_morph.ActiveKind != DockMorphKind.None);
            SyncMagnificationHitRegion();
        };
        _morph.CollapseCompleted += OnCollapseMorphCompleted;
        _watcher = new WindowEventWatcher(Dispatcher);
        _watcher.SnapshotInvalidated += RefreshWindows;
        _watcher.ActivityObserved += _runtime.NotifyActivity;
        _runtime.BackgroundPinsChanged += RefreshWindows;
        // Start, a tray panel or the taskbar taking the foreground is answered at once
        // instead of on the next poll, so the dock steps aside while the taskbar slides in.
        _watcher.ForegroundChanged += () =>
        {
            if (!_closing)
            {
                OnForegroundChangedForBackdrop();
                UpdateForForeground();
            }
        };
        _watcher.WindowMinimized += handle =>
        {
            if (!_closing && handle != 0)
            {
                RecordMinimizedWindow(handle);
            }
        };
        // The poll cannot catch the maximize click itself; the accessibility event
        // can, so the reservation release and the collapse start on the same beat as
        // the window's own maximize animation.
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
            (_, _) => UpdateForForeground(),
            Dispatcher);
        _foregroundTimer.Stop();
        _yieldReleaseTimer = new DispatcherTimer(
            YieldReleaseCheckInterval,
            DispatcherPriority.Input,
            (_, _) => CheckYieldRelease(),
            Dispatcher);
        _yieldReleaseTimer.Stop();
        _yieldHideTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher);
        _yieldHideTimer.Tick += (_, _) =>
        {
            _yieldHideTimer.Stop();
            if (!_closing && _suppressedBySystemMenu && IsVisible) CompleteSmartHideImmediately();
        };
        _dragHoverTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(100),
            DispatcherPriority.Input,
            (_, _) => OnDragHoverTick(),
            Dispatcher);
        _dragHoverTimer.Stop();
        _backdropTimer = new DispatcherTimer(
            BackdropSampleInterval,
            DispatcherPriority.Background,
            (_, _) => ScheduleBackdropSample(),
            Dispatcher);
        _backdropTimer.Stop();
        IsVisibleChanged += (_, _) =>
        {
            UpdateBackdropSampling(immediate: IsVisible);
            if (!_closing && _clockTime is not null && _state.ShowClockSeconds)
            {
                if (IsVisible) UpdateClockTexts(DateTime.Now);
                ArmClockTimer();
            }
            if (!IsVisible)
            {
                _windowPreview.Close();
            }
        };
        AccessibilityThemeManager.HighContrastChanged += OnHighContrastChanged;
        _magTimer = new RenderFrameTicker(StepMagnification);
        _hoverFrames = new DockFrameDiagnostics(ReadHoverScale);
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => SyncMagnificationHitRegion();
        Closing += OnClosing;
        DockSurface.DragOver += OnSurfaceDragOver;
        DockSurface.DragLeave += OnSurfaceDragLeave;
        DockSurface.Drop += OnDropOnSurface;
        DockSurface.PreviewMouseMove += OnDockSurfacePreviewMouseMove;
        DockSurface.MouseLeave += OnDockSurfaceMouseLeave;
        // When the dock overflows, the wheel scrolls along the active layout axis.
        ItemScroller.PreviewMouseWheel += (sender, e) =>
        {
            if (IsVertical)
            {
                if (ItemScroller.ScrollableHeight <= 0)
                {
                    return;
                }
                ItemScroller.ScrollToVerticalOffset(
                    ItemScroller.VerticalOffset - Math.Sign(e.Delta) * ItemCellStep());
                e.Handled = true;
                return;
            }
            if (ItemScroller.ScrollableWidth <= 0)
            {
                return;
            }
            ItemScroller.ScrollToHorizontalOffset(
                ItemScroller.HorizontalOffset - Math.Sign(e.Delta) * ItemCellStep());
            e.Handled = true;
        };
    }

    private DockEdge CurrentEdge => DockEdgeRules.Normalize(ScreenSelection?.Preferences?.DockEdge ?? _state.Edge);
    private DockVisibilityMode CurrentVisibilityMode => ScreenSelection?.Preferences?.DockVisibilityMode ?? _state.VisibilityMode;
    private nint WindowMonitor => ScreenSelection is { Preferences.DockOnlyThisScreen: true } screen
        ? screen.Monitor.MonitorHandle : 0;

    private bool IsOnDockMonitor(nint window) => WindowMonitor == 0
        || DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest) == WindowMonitor;

    internal string? DescribeLayout(nint monitor) =>
        _appBar?.Monitor?.MonitorHandle == monitor ? _appBar.DescribeLayout() : null;

    internal int? GetBottomDockTopForMonitor(MonitorSnapshot monitor, bool forSpectrum)
    {
        if (_closing || CurrentEdge != DockEdge.Bottom || _appBar is not { Bounds.HasArea: true } bar
            || bar.Monitor?.MonitorHandle != monitor.MonitorHandle)
        {
            return null;
        }
        // The spectrum follows the resting surface, not transparent magnification headroom,
        // the handle or the temporary window spanning a collapse animation.
        if (forSpectrum) return IsVisible ? bar.Bounds.Top : monitor.WorkingArea.Bottom;
        return bar.Bounds.Top - (int)Math.Round(_topOverflowDip * monitor.Dpi / 96d);
    }
    private bool IsVertical => DockEdgeRules.IsVertical(CurrentEdge);

    private static PlacementMode InwardMenuPlacement(DockEdge edge) => DockEdgeRules.Normalize(edge) switch
    {
        DockEdge.Left => PlacementMode.Right,
        DockEdge.Right => PlacementMode.Left,
        _ => PlacementMode.Top
    };

    private void ApplyToolTipPlacement(FrameworkElement element)
    {
        var edge = CurrentEdge;
        ToolTipService.SetPlacement(element, InwardMenuPlacement(edge));
        ToolTipService.SetHorizontalOffset(element, edge switch
        {
            DockEdge.Left => 6d,
            DockEdge.Right => -6d,
            _ => 0d
        });
        ToolTipService.SetVerticalOffset(element, edge == DockEdge.Bottom ? -6d : 0d);
    }

    private double ItemCellStep() => DockLayoutMetrics.ItemCell(_effectiveIconSize);

    internal event Action? DockStateChanged;
    internal event Action? SharedItemsChanged;

    internal SurfaceMonitorSelection? ScreenSelection { get; set; }
    internal Func<ScreenSurfacePreferences?>? GetOrCreateScreenPreferences { get; init; }

    internal event Action? SettingsRequested;
    internal event Action? AppSettingsRequested;
    internal event Action? LauncherRequested;
    internal bool IsInteractiveQa { get; init; }
    internal bool LauncherEnabled { get; set; } = true;

    internal Func<IReadOnlyList<(Guid Id, string Title)>>? ReadFileBoxes { get; init; }
    internal Func<Guid, string, Task<string>>? SendToFileBox { get; init; }
    internal Func<nint, nint>? ResolvePanelForeground { get; init; }
    internal Func<MonitorSnapshot, int?>? ResolveTopBarReservedBottomPx { get; init; }
    internal Func<nint, bool>? TryOpenTrayForApplication { get; init; }
    internal Func<nint, IReadOnlySet<uint>?, bool>? TryOpenTrayWithAttention { get; init; }
    internal Func<bool>? CanRevealHiddenTaskbar { get; init; }
    internal Func<bool>? IsTemporaryTaskbarRevealActive { get; init; }
    internal Func<nint, Task<bool>>? TryRevealHiddenTaskbarAsync { get; init; }
    internal ElevatedWindowHelperClient? ElevatedHelper { get; init; }
    internal bool LastCommandFailureShownInline { get; private set; }

    internal bool HasAttention => _attention.Count > 0;

    internal IReadOnlyCollection<uint> ActiveAttentionProcessIds()
    {
        var pids = new HashSet<uint>();
        foreach (var handle in _attention.MarkedWindows)
        {
            NativeMethods.GetWindowThreadProcessId(handle, out var pid);
            if (pid != 0) pids.Add(pid);
        }
        return pids;
    }

    internal event Action? HideRequested;

    internal event Action? ShellRecovered;

    internal event Action? ExplorerNotified;

    internal event Action? ShowDesktopTriggered;

    internal event Action<string>? CommandFailed;

    internal IEnumerable<nint> ActiveDesktopHandles()
    {
        if (_closing || _trueFullScreenForeground || _appBar is { IsFullScreenDetected: true } || _suppressedBySystemMenu)
        {
            yield break;
        }
        if (IsVisible && !_hiddenBySmartHide && _handle != 0)
        {
            yield return _handle;
        }
        if (_handleWindow is { IsVisible: true, WindowHandle: var handle } && handle != 0)
        {
            yield return handle;
        }
    }

    internal void EnsureAboveDesktop()
    {
        if (_closing || _trueFullScreenForeground || _appBar is { IsFullScreenDetected: true } || _suppressedBySystemMenu)
        {
            return;
        }
        if (_appBar?.Monitor is { } monitor
            && (Taskbar.TaskbarCornerReveal.IsTaskbarExpandedOnMonitor(monitor.Bounds) || TaskbarCoversDock()))
        {
            return;
        }
        if (IsVisible && !_hiddenBySmartHide && _handle != 0)
        {
            if (NativeMethods.IsIconic(_handle) || !NativeMethods.IsWindowVisible(_handle))
            {
                NativeMethods.ShowWindow(_handle, NativeMethods.SwShowNoActivate);
            }
            _appBar?.EnsureLayer();
        }
        _handleWindow?.EnsureAboveDesktop();
    }

    private void HideFromApp()
    {
        CloseActionHint();
        _windowPreview.Close();
        StopMagnification(animateReturn: false);
        _isChangingVisibilityByApp = true;
        try
        {
            Hide();
        }
        finally
        {
            _isChangingVisibilityByApp = false;
        }
    }

    /// <summary>Re-reads monitor and visibility settings from the dock state.</summary>
    internal void ApplyState()
    {
        if (_appBar is null || _closing)
        {
            return;
        }

        using var _ = UiDiagnostics.Measure("Dock 状态应用");

        var monitor = ScreenSelection is { } selection
            ? MonitorCatalog.GetAll().FirstOrDefault(candidate =>
                candidate.MonitorHandle == selection.Monitor.MonitorHandle
                && string.Equals(candidate.DeviceName, selection.Monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
            : SurfaceMonitorTargetResolver.Resolve(_state.MonitorKey);
        if (monitor is null)
        {
            Close();
            return;
        }

        _watcher.WatchWindowMoves(WindowMonitor != 0);
        var edge = CurrentEdge;
        if (!_state.ShowRecentWindowsButton) _recentWindows = null;
        if (!_state.HoverWindowPreview || !_state.ShowRecentWindowsButton && _recentButton is not null)
        {
            _windowPreview.Close();
        }
        _glass.SetFrostedGlass(_state.FrostedGlass);
        _glass.SetFullTintOpacity(!_state.FollowCardLook);
        _handleWindow?.SetFrostedGlass(_state.FrostedGlass);
        // A window maximized on the dock's monitor may take over the reserved strip;
        // while it does, the dock follows smart-hide rules instead of holding the space.
        var reserveWorkArea = CurrentVisibilityMode == DockVisibilityMode.ReserveWorkArea
            && !_vacatedForMaximized;
        _lastReservationAttempt = DateTimeOffset.UtcNow;
        UpdateEffectiveIconSize(monitor, _items);
        var thicknessDip = DockLayoutMetrics.Thickness(_state.IconSize, _state.InnerPaddingDip);
        var overflowDip = DockMagnificationRules.RequiredTopOverflowDip(
            _state.HoverMagnification,
            _state.HoverMagnificationScale,
            _effectiveIconSize,
            Motion,
            SystemParameters.ClientAreaAnimation);
        var previousOverflowDip = _topOverflowDip;
        ApplyOverflowLayout(thicknessDip, overflowDip);
        // Apply content switches before sizing the window, including while smart hide
        // postpones the asynchronous window snapshot refresh.
        ApplyItemsCore(_items, applyState: false);
        if (DockMagnificationRules.ShouldResetSlotsOnOverflowChange(previousOverflowDip, overflowDip))
        {
            StopMagnification(animateReturn: false);
        }
        var topBarBottomPx = DockEdgeRules.IsVertical(edge)
            ? ResolveTopBarReservedBottomPx?.Invoke(monitor)
            : null;
        _appBar.Apply(
            monitor,
            reserveWorkArea,
            ContentLengthDip(),
            thicknessDip,
            _state.BottomGapDip,
            _state.FlushWithMaximizedWindows,
            overflowDip,
            edge,
            topBarBottomPx);
        SyncMagnificationHitRegion();
        RefreshAdaptiveAppearance();
        if (!reserveWorkArea || _appBar.IsReserved)
        {
            _reservationFailureReported = false;
        }
        else if (!_reservationFailureReported)
        {
            _reservationFailureReported = true;
            var edgeName = edge switch
            {
                DockEdge.Left => "左侧",
                DockEdge.Right => "右侧",
                _ => "底部"
            };
            CommandFailed?.Invoke($"无法保留屏幕{edgeName}空间，Dock 暂时按智能隐藏显示，稍后自动重试。");
        }
        if (!UsesSmartHide)
        {
            _autoHide = new DockAutoHideState();
            _handleRevealUntil = DateTimeOffset.MinValue;
            _pointerOverHandle = false;
            if (_morph.IsCollapsing)
            {
                // A flight whose completion would hide the dock must not outlive the
                // switch to a mode that keeps the dock shown.
                CompleteSmartHideImmediately();
            }
            _appBar.SetFloatingOverride(null);
            ShowDock();
        }
        _foregroundTimer.Interval = UsesSmartHide ? SmartHideCheckInterval : FullScreenCheckInterval;
        _foregroundTimer.Start();
        UpdateHandleBounds();
    }

    // A reserved dock whose AppBar registration failed would float over windows, so it
    // falls back to smart hide until the reservation succeeds (without blinking during
    // Explorer restart recovery).
    private bool UsesSmartHide =>
        CurrentVisibilityMode == DockVisibilityMode.SmartHide
        || (_appBar is not { IsReserved: true } && _appBar is not { IsRecovering: true });

    internal void RefreshWindows()
    {
        if (_closing || _handle == 0)
        {
            return;
        }

        if (_hiddenBySmartHide)
        {
            _refreshPending = true;
            return;
        }

        if (_refreshRunning)
        {
            _refreshQueued = true;
            return;
        }

        _ = RefreshWindowsLoopAsync();
    }

    internal void RefreshSharedItems()
    {
        _sharedItemsVersion++;
        RefreshWindows();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        var style = (long)NativeMethods.GetWindowLongPtr(_handle, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLongPtr(
            _handle,
            NativeMethods.GwlExStyle,
            (nint)(style | NativeMethods.WsExToolWindow | DockNativeMethods.WsExNoActivate));
        // The dock draws its own rounded outline; a second rounded corner from Windows
        // shows as a faint square corner outside it.
        var cornerPreference = NativeMethods.DwmWindowCornerDoNotRound;
        NativeMethods.DwmSetWindowAttribute(
            _handle,
            NativeMethods.DwmwaWindowCornerPreference,
            ref cornerPreference,
            sizeof(int));
        HwndSource.FromHwnd(_handle)?.AddHook(PreventActivation);
        // Windows tells shell hook windows when an app flashes for attention, so the dock
        // can mark it even while the taskbar stays hidden.
        _shellHookMessage = DockNativeMethods.RegisterWindowMessageW("SHELLHOOK");
        if (DockNativeMethods.RegisterShellHookWindow(_handle))
        {
            HwndSource.FromHwnd(_handle)?.AddHook(OnShellHook);
        }

        _appBar = new DockAppBarController(this);
        _appBar.EnvironmentChanged += ApplyState;
        _appBar.ExplorerNotified += () => ExplorerNotified?.Invoke();
        _appBar.FullScreenAppNotified += () =>
        {
            if (!_closing)
            {
                UpdateForForeground();
            }
        };
        _appBar.ExplorerRestarted += () =>
        {
            ApplyState();
            RefreshWindows();
        };
        CreateHandleWindow();
        _watcher.Start();
        _maximizeWatcher.Start();
        ApplyState();
        RefreshWindows();
    }

    private nint PreventActivation(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (!_closing && message == TaskbarNativeMethods.WmPowerBroadcast
            && wParam == TaskbarNativeMethods.PbtApmResumeAutomatic)
            _appBar?.OnResume();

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
                     && (System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.WindowPos>(lParam).Flags
                         & NativeMethods.SwpHideWindow) != 0)
            {
                RecoverFromShell(minimized: false);
            }
        }
        return 0;
    }

    private void RecoverFromShell(bool minimized)
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.Send,
            new Action(() =>
            {
                if (_closing || _handle == 0 || !IsVisible || _hiddenBySmartHide || _suppressedBySystemMenu)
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

        var changed = (int)wParam switch
        {
            HshellFlash => MarkFlashed(lParam),
            HshellWindowActivated or HshellRudeAppActivated => ClearActivatedAttention(lParam),
            HshellWindowDestroyed => _attention.Closed(lParam),
            _ => false
        };
        if ((int)wParam == HshellFlash && !changed)
        {
            // Already marked: the buttons are current, so bounce now (unless hidden under full-screen).
            if (!_trueFullScreenForeground)
            {
                BounceFlashedItems();
            }
        }
        if (changed)
        {
            if ((int)wParam == HshellFlash && RuntimeDiagnostics.IsDetailedRecordingEnabled)
                RuntimeDiagnostics.RecordDetail("Dock.Attention", $"event=flash taskbarOverDock={TaskbarCoversDock()}");
            if ((int)wParam == HshellFlash
                && DockVacateRules.ShouldRevealOnAttention(
                    UsesSmartHide,
                    _state.RevealOnAttention,
                    _trueFullScreenForeground,
                    _closing))
            {
                // A hidden dock shows itself briefly so the mark is seen.
                _attentionRevealUntil = DateTimeOffset.UtcNow + AttentionReveal;
                ShowDock();
            }
            RefreshAttentionBadges();
        }
        return 0;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _closing = true;
        CancelQuickLinkWatch();
        ResetWidgets();
        PerformanceSampler = null;
        InvalidatePendingInvocations();
        if (_openMenu is { } menu)
        {
            menu.IsOpen = false;
            _openMenu = null;
        }
        CloseActionHint();
        _windowPreview.Dispose();
        EndExternalDrag();
        _glass.Dispose();
        _morph.Snap();
        if (_handle != 0)
        {
            DockNativeMethods.DeregisterShellHookWindow(_handle);
        }
        _foregroundTimer.Stop();
        _yieldReleaseTimer.Stop();
        _yieldHideTimer.Stop();
        _backdropTimer.Stop();
        AccessibilityThemeManager.HighContrastChanged -= OnHighContrastChanged;
        _hoverFrames?.Finish(completed: false);
        _magTimer.Stop();
        _magClock.Stop();
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        _runtime.BackgroundPinsChanged -= RefreshWindows;
        _watcher.Dispose();
        _maximizeWatcher.Dispose();
        _appBar?.Dispose();
        _appBar = null;
        _handleWindow?.Close();
        _handleWindow = null;
    }

    private async Task RefreshWindowsLoopAsync()
    {
        _refreshRunning = true;
        try
        {
            do
            {
                UiDiagnostics.Hit(UiActivity.DockRefresh);
                _refreshQueued = false;
                var sharedItemsVersion = _sharedItemsVersion;
                var monitor = WindowMonitor;
                var pinList = _state.PinnedApps;
                var pinned = pinList.ToArray();
                var hidden = _state.HiddenApps.ToArray();
                var snapshot = await _runtime.CaptureAsync();
                if (_closing) return;
                if (sharedItemsVersion != _sharedItemsVersion || monitor != WindowMonitor
                    || !ReferenceEquals(pinList, _state.PinnedApps))
                {
                    _refreshQueued = true;
                    continue;
                }
                IReadOnlyList<DockItem> items;
                IReadOnlyList<DockItem> allItems;
                var showRunningPinsSeparately = _state.ShowRunningPinsSeparately;
                using (UiDiagnostics.Measure("Dock 窗口分组"))
                {
                    // Shared icons and uninstall checks need every running app, including windows
                    // on other displays. Only windows with a screen belong in the filtered row.
                    allItems = DockItemComposer.Compose(
                        pinned,
                        WindowGrouping.Group(snapshot),
                        hidden,
                        _runtime.GetBackgroundPins(pinned),
                        _runtime.RunningTrayExecutables,
                        _runningOrder,
                        showRunningPinsSeparately);
                    items = monitor == 0 ? allItems : DockItemComposer.Compose(
                        pinned, WindowGrouping.Group(snapshot, monitor), hidden,
                        previousRunningOrder: _runningOrder, showRunningPinsSeparately: showRunningPinsSeparately);
                    _attention.RemoveRange(_attention.MarkedWindows
                        .Where(handle => !DockNativeMethods.IsWindow(handle) || !IsAttentionOnDockMonitor(handle, items))
                        .ToArray());
                }
                foreach (var stale in _visuals.Keys.Except(items.Select(item => item.Key)).ToArray())
                {
                    _visuals.Remove(stale);
                }
                _runtime.RetainVisuals(allItems.Select(item => item.Key));
                var missing = items.Select(item => (Item: item, Source: DockVisualPinState.Of(item)))
                    .Where(entry => !_visuals.TryGetValue(entry.Item.Key, out var cached) || cached.Source != entry.Source)
                    .ToArray();
                if (missing.Length > 0)
                {
                    var resolved = await Task.WhenAll(missing.Select(async entry =>
                        (entry.Item.Key, entry.Source, Visual: await _runtime.ResolveVisualAsync(entry.Item))));
                    if (sharedItemsVersion != _sharedItemsVersion
                        || monitor != WindowMonitor
                        || !ReferenceEquals(pinList, _state.PinnedApps)
                        || showRunningPinsSeparately != _state.ShowRunningPinsSeparately)
                    {
                        _refreshQueued = true;
                        continue;
                    }
                    foreach (var (key, source, visual) in resolved)
                    {
                        _visuals[key] = (source, visual);
                    }
                    _lastSignature = string.Empty;
                }

                if (_closing)
                {
                    return;
                }
                _runningOrder = items.Where(item => item.IsInRunningSection).Select(item => item.RunningOrderKey).ToArray();
                ApplyItems(items);
                BounceFlashedItems();
                ScheduleUninstalledPinCheck(allItems);
            }
            while (_refreshQueued);
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine($"Dock 刷新失败：{exception}");
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    private static readonly SolidColorBrush UnreadPillBrush = CreateUnreadPillBrush();

    private static readonly SolidColorBrush AttentionBrush = CreateAttentionBrush();

    private DockItem? ResolvePreviewItem(UIElement anchor)
    {
        if (anchor == _recentButton && _recentWindows is not null)
        {
            var windows = _recentWindows.Select(_items, WindowCommandService.IsLiveFocusWindow);
            return new DockItem("recent", "最近窗口", null, new WindowGroup("recent", "最近窗口", windows));
        }
        return _itemButtons.FirstOrDefault(parts => ReferenceEquals(parts.Button, anchor))?.Button.Item;
    }

    private int CurrentMagnificationOverflowPx() =>
        _topOverflowDip > 0d
            ? Math.Max(0, (int)Math.Round(_topOverflowDip * CurrentMonitorDpiScale()))
            : 0;

    private double CurrentMonitorDpiScale()
    {
        if (_appBar?.Monitor is { Dpi: > 0 } monitor)
        {
            return monitor.Dpi / 96d;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        return dpi.DpiScaleX > 0.1d ? dpi.DpiScaleX : 1d;
    }

    private PixelRect CurrentMonitorWorkArea()
    {
        if (_appBar?.Monitor is not { } monitor)
        {
            return default;
        }
        var live = MonitorCatalog.GetLiveWorkingArea(monitor);
        return live.HasArea ? live : monitor.WorkingArea;
    }

    private bool IsPreviewDarkSurface()
    {
        if (_lastAdaptiveDarkInk is { } darkInk)
        {
            return !darkInk;
        }
        if (TryFindResource("DockSurfaceBrush") is SolidColorBrush brush)
        {
            var color = brush.Color;
            var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255d;
            return luminance < 0.5d;
        }
        return false;
    }

    private async void LaunchNewInstance(DockItem item, string name)
    {
        var pin = item.Pinned ?? DockAppResolver.CreatePin(item, name);
        if (IsCurrentAppLaunchTarget(pin))
        {
            OpenAppSettingsFromDock();
            return;
        }
        Report(pin is not null
            ? await WindowCommandService.LaunchAsync(pin)
            : new WindowCommandResult(false, $"{name} 不支持从 Dock 启动新实例"));
    }

    private bool IsCurrentAppLaunchTarget(DockPinnedApp? target) =>
        SingleInstanceActivationRules.IsCurrentExecutableLaunchTarget(
            target,
            Environment.ProcessPath,
            IsInteractiveQa,
            App.CurrentHasPreviewMarker);

    private void OpenAppSettingsFromDock()
    {
        if (AppSettingsRequested is not null)
        {
            AppSettingsRequested.Invoke();
        }
        else
        {
            SettingsRequested?.Invoke();
        }
    }

    private async Task QuitItemFromMenuAsync(DockItem item, string name)
    {
        var result = await WindowCommandService.QuitAsync(item, name, _items);
        Report(result);
        if (!_closing)
        {
            RefreshWindows();
        }
    }

    private double ContentLengthDip()
    {
        return DockLayoutMetrics.ContentLengthForItems(
                   _items.Count + LeadingButtonCount + TrailingButtonCount + (_dockOverflowing ? 1 : 0),
                   _effectiveIconSize)
               + (DividerCount(_items) * DockLayoutMetrics.DividerDip);
    }

    private (bool Start, bool Launcher, bool Desktop, bool TaskView, bool Recent, bool QuickSettings, bool ControlCenter, bool Clock) VisibleCommands =>
        (_state.ShowStartMenuButton, LauncherEnabled && _state.ShowLauncherButton && LauncherRequested is not null,
            _state.ShowDesktopButton, _state.ShowTaskViewButton, _state.ShowRecentWindowsButton, _state.ShowQuickSettingsButton,
            _state.ShowControlCenterButton && ControlCenterServices is not null,
            DockWidgetRules.ClockDisplayMode(_state) == DockClockDisplayMode.TimeAndDate
                && ControlCenterServices is not null);

    private int LeadingButtonCount
    {
        get
        {
            var (start, launcher, desktop, taskView, recent, quickSettings, controlCenter, _) = VisibleCommands;
            return (start ? 1 : 0) + (launcher ? 1 : 0) + (desktop ? 1 : 0) + (taskView ? 1 : 0)
                + (recent ? 1 : 0)
                + (quickSettings ? 1 : 0) + (controlCenter && _state.ControlCenterOnLeft ? 1 : 0);
        }
    }

    /// <summary>
    /// Cells taken at the trailing end of the row by information widgets, time and date,
    /// and the control center button.
    /// </summary>
    private int TrailingButtonCount
    {
        get
        {
            var commands = VisibleCommands;
            return DockWidgetRules.TrailingCells(IsVertical, commands.Clock,
                commands.ControlCenter && !_state.ControlCenterOnLeft, InfoWidgetCount);
        }
    }

    private int DividerCount(IReadOnlyList<DockItem> items) =>
        (LeadingButtonCount > 0 && items.Count > 0 ? 1 : 0)
        + (TrailingButtonCount > 0 && items.Count > 0 ? 1 : 0)
        + (HasRunningDivider(items) ? 1 : 0);

    private static bool HasRunningDivider(IReadOnlyList<DockItem> items) =>
        items.Count > 1 && !items[0].IsInRunningSection && items[^1].IsInRunningSection;

    private void UpdateEffectiveIconSize(MonitorSnapshot monitor, IReadOnlyList<DockItem> items)
    {
        var edge = CurrentEdge;
        var nativeSafe = TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds);
        var safeArea = DockEdgeRules.IsVertical(edge)
            ? DockEdgeRules.ComputeSafeVerticalBounds(
                monitor.Bounds,
                monitor.WorkingArea,
                nativeSafe,
                ResolveTopBarReservedBottomPx?.Invoke(monitor))
            : nativeSafe;
        var availableDip = DockEdgeRules.AvailableExtentPixels(safeArea, edge)
            * 96d / monitor.Dpi * DockLayoutMetrics.MaxExtentFraction;
        _infoWidgetLimit = int.MaxValue;
        if (_state.SegmentGroups && InfoWidgetCount is > 0 and var requested)
        {
            // Do not change preferences. A wider screen or fewer open apps bring the widgets back.
            var fixedCells = items.Count + LeadingButtonCount + TrailingButtonCount - requested;
            var floor = _state.AutoIconSize ? Math.Min(_state.IconSize, DockLayoutMetrics.MinIconDip) : _state.IconSize;
            _infoWidgetLimit = DockSegmentRules.VisibleWidgets(requested, fixedCells, floor,
                DividerCount(items) * DockLayoutMetrics.DividerDip, availableDip);
        }
        var cellCount = items.Count + LeadingButtonCount + TrailingButtonCount;
        var dividersDip = DividerCount(items) * DockLayoutMetrics.DividerDip;
        var preferred = _state.AutoIconSize
            ? DockLayoutMetrics.FitIconSize(cellCount, dividersDip, availableDip, _state.IconSize)
            : _state.IconSize;
        // Even at the effective icon size not everything fits: keep the overflow button and
        // scroll along the dock axis instead of hiding apps for good.
        _dockOverflowing = DockLayoutMetrics.ContentLengthForItems(cellCount, preferred) + dividersDip
            > availableDip;
        if (_effectiveIconSize != preferred)
        {
            _effectiveIconSize = preferred;
            _lastSignature = string.Empty;
            _lastStructureKey = string.Empty;
        }
    }

    internal void RefreshForegroundState()
    {
        if (!_closing)
        {
            UpdateForForeground();
        }
    }

    private long _revealedAt;
    private bool _swallowingRevealPress;
}
