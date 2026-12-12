using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Taskbar;

namespace BingLan.App.Services;

/// <summary>
/// Reports whether the foreground window covers its whole monitor (a game, video or
/// presentation), checked on a slow timer so the desktop can pause non-essential work.
/// </summary>
internal sealed class FullScreenWatcher : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);
    private const long SharedMonitorScanCacheMs = 150;
    private static readonly object SharedScanLock = new();
    private static long s_sharedScanTick;
    private static HashSet<nint> s_sharedVisibleMonitors = [];

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer;
    private readonly HashSet<nint> _visibleFullScreenMonitors = [];
    private BackgroundWinEventPump.WinEventSubscription? _foregroundHook;
    private int _checkQueued;
    private bool _paused;
    private bool _disposed;

    internal FullScreenWatcher()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = CheckInterval };
        _timer.Tick += (_, _) => Check();
    }

    internal bool IsFullScreenInFront { get; private set; }

    /// <summary>
    /// Whether the foreground window is truly full-screen (covers its monitor and is NOT a
    /// maximized ordinary window). Used where maximized windows over an auto-hidden taskbar
    /// should not suspend edge protection.
    /// </summary>
    internal bool IsTrueFullScreenInFront { get; private set; }

    /// <summary>
    /// Whether the foreground window is a full-screen game or video surface (covers its
    /// monitor, not maximized, not a tool/click-through overlay, and without standard
    /// resizable chrome unless explicitly topmost), or a verified game filling the work area.
    /// </summary>
    internal bool IsGameLikeFullScreenInFront { get; private set; }

    /// <summary>
    /// Monitor handle (<c>HMONITOR</c>) currently covered by a full-screen foreground window,
    /// or 0 when no monitor is covered. Populated on the existing single timer with zero extra ticks;
    /// global performance sampling intentionally continues throttling via <see cref="IsFullScreenInFront"/>
    /// to protect frame pacing during full-screen gaming, while per-monitor queries support
    /// display-scoped surfaces.
    /// </summary>
    internal nint FullScreenMonitorHandle { get; private set; }

    internal nint TrueFullScreenMonitorHandle { get; private set; }

    internal nint GameLikeFullScreenMonitorHandle { get; private set; }

    /// <summary>
    /// Whether the foreground window is an opaque true full-screen surface (or a transient dialog
    /// over an underlying game-like full-screen surface). Excludes transparent, click-through,
    /// tool, and translucent layered full-monitor overlays so desktop-layer audio spectrum bars
    /// visible behind overlays are not globally blanked.
    /// </summary>
    internal bool IsOpaqueTrueFullScreenInFront { get; private set; }

    /// <summary>
    /// Monitor handle (<c>HMONITOR</c>) currently covered by an opaque foreground window
    /// spanning the whole monitor (including an opaque maximized window when the taskbar is
    /// hidden, or a true full-screen context). Transparent, click-through, tool, and
    /// translucent layered windows are excluded so desktop-layer cards visible behind them
    /// are not treated as occluded.
    /// </summary>
    internal nint OpaqueFullScreenMonitorHandle { get; private set; }

    internal bool IsFullScreenOnMonitor(nint monitorHandle) =>
        monitorHandle != 0 && FullScreenMonitorHandle == monitorHandle;

    internal bool IsTrueFullScreenOnMonitor(nint monitorHandle) =>
        monitorHandle != 0 && TrueFullScreenMonitorHandle == monitorHandle;

    internal bool IsGameLikeFullScreenOnMonitor(nint monitorHandle) =>
        monitorHandle != 0
        && (GameLikeFullScreenMonitorHandle == monitorHandle || _visibleFullScreenMonitors.Contains(monitorHandle));

    internal IReadOnlySet<nint> VisibleFullScreenMonitors => _visibleFullScreenMonitors;

    internal event Action? Changed;

    internal void Start()
    {
        if (_disposed)
        {
            return;
        }
        _foregroundHook ??= BackgroundWinEventPump.Shared.Subscribe(
            DockNativeMethods.EventSystemForeground,
            DockNativeMethods.EventSystemForeground,
            static e => e.Window != 0 && e.ChildId == 0,
            _ => ScheduleImmediateCheck(),
            flags: DockNativeMethods.WineventOutOfContext);
        Check();
        _timer.Start();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _foregroundHook?.Dispose();
        _foregroundHook = null;
    }

    internal void SetPaused(bool paused)
    {
        if (_disposed || _paused == paused)
        {
            return;
        }
        _paused = paused;
        if (paused)
        {
            _timer.Stop();
        }
        else
        {
            Check(forceScanRefresh: true);
            _timer.Start();
        }
    }

    internal void RefreshNow()
    {
        if (!_disposed && !_paused)
        {
            Check(forceScanRefresh: true);
        }
    }

    private void ScheduleImmediateCheck()
    {
        if (_disposed || _paused || _dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _checkQueued, 1) != 0)
        {
            return;
        }
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            Interlocked.Exchange(ref _checkQueued, 0);
            if (!_disposed && !_paused)
            {
                Check(forceScanRefresh: true);
            }
        });
    }

    private void Check(bool forceScanRefresh = false)
    {
        var foreground = DockNativeMethods.GetForegroundWindow();
        var directFullScreen = TryGetFullScreenMonitor(foreground, out var fullScreenMonitor);
        var directTrueFullScreen = directFullScreen && !DockNativeMethods.IsZoomed(foreground);
        var gameLikeFullScreen = IsTrueFullScreenContext(foreground);
        var trueFullScreen = directTrueFullScreen || gameLikeFullScreen;
        var fullScreen = directFullScreen || gameLikeFullScreen;
        var resolvedMonitor = fullScreenMonitor != 0
            ? fullScreenMonitor
            : (fullScreen && foreground != 0
                ? DockNativeMethods.MonitorFromWindow(foreground, DockNativeMethods.MonitorDefaultToNearest)
                : 0);
        var nextFullScreenMonitor = fullScreen ? resolvedMonitor : 0;
        var nextTrueMonitor = trueFullScreen ? resolvedMonitor : 0;
        var nextGameLikeMonitor = gameLikeFullScreen ? resolvedMonitor : 0;
        var foregroundIsOpaque = directFullScreen && IsOpaqueMonitorOccluder(foreground);
        var (opaqueTrueFullScreen, opaqueMonitorOccluded) =
            DesktopExperienceRules.ResolveForegroundOpaqueFullScreenState(
                directFullScreen,
                directTrueFullScreen,
                gameLikeFullScreen,
                foregroundIsOpaque);
        var nextOpaqueFullScreenMonitor = opaqueMonitorOccluded ? resolvedMonitor : 0;
        var nextVisibleMonitors = CollectVisibleFullScreenMonitors(
            foreground,
            nextGameLikeMonitor,
            forceScanRefresh);
        var visibleMonitorsChanged = !_visibleFullScreenMonitors.SetEquals(nextVisibleMonitors);
        if (fullScreen == IsFullScreenInFront
            && trueFullScreen == IsTrueFullScreenInFront
            && gameLikeFullScreen == IsGameLikeFullScreenInFront
            && opaqueTrueFullScreen == IsOpaqueTrueFullScreenInFront
            && nextFullScreenMonitor == FullScreenMonitorHandle
            && nextTrueMonitor == TrueFullScreenMonitorHandle
            && nextGameLikeMonitor == GameLikeFullScreenMonitorHandle
            && nextOpaqueFullScreenMonitor == OpaqueFullScreenMonitorHandle
            && !visibleMonitorsChanged)
        {
            return;
        }

        IsFullScreenInFront = fullScreen;
        IsTrueFullScreenInFront = trueFullScreen;
        IsGameLikeFullScreenInFront = gameLikeFullScreen;
        IsOpaqueTrueFullScreenInFront = opaqueTrueFullScreen;
        FullScreenMonitorHandle = nextFullScreenMonitor;
        TrueFullScreenMonitorHandle = nextTrueMonitor;
        GameLikeFullScreenMonitorHandle = nextGameLikeMonitor;
        OpaqueFullScreenMonitorHandle = nextOpaqueFullScreenMonitor;
        _visibleFullScreenMonitors.Clear();
        _visibleFullScreenMonitors.UnionWith(nextVisibleMonitors);
        RuntimeDiagnostics.RecordDetail(
            "Fullscreen",
            $"fg={RuntimeDiagnostics.DescribeWindowSafe(foreground)} full={fullScreen} true={trueFullScreen} gameLike={gameLikeFullScreen} visibleMonitors={nextVisibleMonitors.Count}");
        Changed?.Invoke();
    }

    private static HashSet<nint> CollectVisibleFullScreenMonitors(
        nint foreground,
        nint foregroundGameLikeMonitor,
        bool forceRefresh)
    {
        var result = new HashSet<nint>();
        if (foregroundGameLikeMonitor != 0)
        {
            result.Add(foregroundGameLikeMonitor);
        }

        var monitors = MonitorCatalog.GetAll();
        if (monitors.Count == 0 || (monitors.Count == 1 && foregroundGameLikeMonitor != 0))
        {
            UpdateSharedMonitorScanCache(result);
            return result;
        }

        var scanned = GetOrScanVisibleFullScreenMonitors(monitors, foreground, forceRefresh);
        result.UnionWith(scanned);
        return result;
    }

    /// <summary>
    /// Returns true when an unobstructed game-like full-screen surface currently sits at the
    /// top of <paramref name="monitorHandle"/> (shared across Dock, TopBar, edge-docked file
    /// boxes and taskbar edge strips with a short TTL cache so callers do not repeat
    /// <c>EnumWindows</c> on the UI thread).
    /// </summary>
    internal static bool HasUnobstructedFullScreenOnMonitor(nint monitorHandle)
    {
        if (monitorHandle == 0)
        {
            return false;
        }

        var now = Environment.TickCount64;
        lock (SharedScanLock)
        {
            if (s_sharedScanTick != 0 && unchecked(now - s_sharedScanTick) < SharedMonitorScanCacheMs)
            {
                return s_sharedVisibleMonitors.Contains(monitorHandle);
            }
        }

        var monitors = MonitorCatalog.GetAll();
        var foreground = DockNativeMethods.GetForegroundWindow();
        return GetOrScanVisibleFullScreenMonitors(monitors, foreground, forceRefresh: false)
            .Contains(monitorHandle);
    }

    private static void UpdateSharedMonitorScanCache(HashSet<nint> visibleMonitors)
    {
        lock (SharedScanLock)
        {
            s_sharedVisibleMonitors = [.. visibleMonitors];
            s_sharedScanTick = Environment.TickCount64;
        }
    }

    private static HashSet<nint> GetOrScanVisibleFullScreenMonitors(
        IReadOnlyList<MonitorSnapshot> monitors,
        nint foreground,
        bool forceRefresh)
    {
        var now = Environment.TickCount64;
        if (!forceRefresh)
        {
            lock (SharedScanLock)
            {
                if (s_sharedScanTick != 0 && unchecked(now - s_sharedScanTick) < SharedMonitorScanCacheMs)
                {
                    return [.. s_sharedVisibleMonitors];
                }
            }
        }

        var result = new HashSet<nint>();
        if (monitors.Count == 0)
        {
            UpdateSharedMonitorScanCache(result);
            return result;
        }

        // Track remaining undecided monitors in one single top-to-bottom Z-order pass.
        var undecided = new List<MonitorSnapshot>(monitors.Count);
        for (var i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].MonitorHandle != 0 && monitors[i].Bounds.HasArea)
            {
                undecided.Add(monitors[i]);
            }
        }

        var ownPid = (uint)Environment.ProcessId;
        var classBuffer = new StringBuilder(64);
        var visited = 0;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (undecided.Count == 0 || ++visited > 256)
            {
                return false;
            }
            if (hwnd == 0
                || !DockNativeMethods.IsWindowVisible(hwnd)
                || DockNativeMethods.IsIconic(hwnd)
                || NativeMethods.IsWindowCloaked(hwnd))
            {
                return true;
            }

            DockNativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == ownPid)
            {
                return true;
            }

            var exStyle = NativeMethods.GetExStyleOf(hwnd);
            if ((exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0)
            {
                return true;
            }

            classBuffer.Clear();
            DockNativeMethods.GetClassNameW(hwnd, classBuffer, classBuffer.Capacity);
            var className = classBuffer.ToString();
            if (ShellSurfaceWindows.IsShellSurface(className)
                || DesktopSurfaceWatcher.IsDesktopViewWindow(hwnd, className))
            {
                return true;
            }

            if (DockNativeMethods.DwmGetWindowAttribute(
                    hwnd,
                    DockNativeMethods.DwmwaExtendedFrameBounds,
                    out DockNativeMethods.NativeRect nativeBounds,
                    Marshal.SizeOf<DockNativeMethods.NativeRect>()) != 0
                && !DockNativeMethods.GetWindowRect(hwnd, out nativeBounds))
            {
                return true;
            }

            var windowBounds = new PixelRect(nativeBounds.Left, nativeBounds.Top, nativeBounds.Right, nativeBounds.Bottom);
            if (!windowBounds.HasArea)
            {
                return true;
            }

            var isZoomed = DockNativeMethods.IsZoomed(hwnd);
            var isForeground = hwnd == foreground;
            bool? gameLikeChrome = null;
            bool? knownGame = null;
            bool? isTransient = null;

            for (var i = undecided.Count - 1; i >= 0; i--)
            {
                var monitor = undecided[i];
                if (!windowBounds.Intersects(monitor.Bounds))
                {
                    continue;
                }

                if (!isZoomed && DockVacateRules.CoversMonitor(windowBounds, monitor.Bounds))
                {
                    gameLikeChrome ??= IsGameLikeFullScreenChrome(hwnd);
                    if (gameLikeChrome.Value)
                    {
                        result.Add(monitor.MonitorHandle);
                        undecided.RemoveAt(i);
                        continue;
                    }
                }

                if (DockVacateRules.CoversMonitor(windowBounds, monitor.WorkingArea))
                {
                    knownGame ??= DockVacateRules.IsKnownGameExecutable(WindowCatalog.ExecutablePathOf(pid));
                    if (DockVacateRules.IsGameCoveringWorkArea(
                        coversWorkArea: true, isKnownGame: knownGame.Value, isToolOrOverlayWindow: false))
                    {
                        result.Add(monitor.MonitorHandle);
                        undecided.RemoveAt(i);
                        continue;
                    }
                }

                isTransient ??= IsTransientWindow(hwnd, className);
                if (!isTransient.Value
                    && FullScreenAvoidanceRules.IsSignificantMonitorObstruction(
                        windowBounds,
                        monitor.Bounds,
                        isForeground))
                {
                    undecided.RemoveAt(i);
                }
            }

            return undecided.Count > 0;
        }, 0);

        UpdateSharedMonitorScanCache(result);
        return result;
    }

    internal static bool IsGameLikeFullScreen(nint window, nint targetMonitor = 0) =>
        (IsFullScreen(window, targetMonitor, excludeMaximized: true) && IsGameLikeFullScreenChrome(window))
        || IsKnownGameCoveringWorkArea(window, targetMonitor);

    /// <summary>A known game filling its monitor's work area, including maximized or thin-border modes.</summary>
    private static bool IsKnownGameCoveringWorkArea(nint window, nint targetMonitor)
    {
        if (window == 0 || DockNativeMethods.IsIconic(window) || !DockNativeMethods.IsWindowVisible(window)
            || NativeMethods.IsWindowCloaked(window))
        {
            return false;
        }
        var exStyle = NativeMethods.GetExStyleOf(window);
        var isToolOrOverlay = (exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0;
        if (isToolOrOverlay)
        {
            return false;
        }
        DockNativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId)
        {
            return false;
        }
        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var surfaceClass = className.ToString();
        if (ShellSurfaceWindows.IsShellSurface(surfaceClass) || DesktopSurfaceWatcher.IsDesktopViewWindow(window, surfaceClass))
        {
            return false;
        }
        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect bounds,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) != 0
            && !DockNativeMethods.GetWindowRect(window, out bounds))
        {
            return false;
        }
        var monitor = DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest);
        var info = new DockNativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<DockNativeMethods.MonitorInfo>(),
            DeviceName = string.Empty
        };
        return monitor != 0
            && (targetMonitor == 0 || targetMonitor == monitor)
            && DockNativeMethods.GetMonitorInfoW(monitor, ref info)
            && DockVacateRules.CoversMonitor(
                new PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
                new PixelRect(info.WorkArea.Left, info.WorkArea.Top, info.WorkArea.Right, info.WorkArea.Bottom))
            && DockVacateRules.IsGameCoveringWorkArea(
                coversWorkArea: true,
                isKnownGame: DockVacateRules.IsKnownGameExecutable(WindowCatalog.ExecutablePathOf(processId)),
                isToolOrOverlayWindow: isToolOrOverlay);
    }

    /// <summary>
    /// Returns true when <paramref name="foregroundWindow"/> itself is a true full-screen
    /// surface on <paramref name="targetMonitor"/>, OR when it is an owned dialog/popup or
    /// same-process transient window (such as a browser F11 download bubble or Save As dialog)
    /// sitting directly in front of a visible true full-screen window on that monitor.
    /// Switching to an unrelated normal app still returns false.
    /// </summary>
    internal static bool IsTrueFullScreenContext(nint foregroundWindow, nint targetMonitor = 0)
    {
        if (foregroundWindow == 0 || DockNativeMethods.IsIconic(foregroundWindow))
        {
            return false;
        }

        if (IsGameLikeFullScreen(foregroundWindow, targetMonitor))
        {
            return true;
        }

        DockNativeMethods.GetWindowThreadProcessId(foregroundWindow, out var foregroundPid);
        if (foregroundPid == 0 || foregroundPid == (uint)Environment.ProcessId)
        {
            return false;
        }

        var effectiveMonitor = targetMonitor != 0
            ? targetMonitor
            : DockNativeMethods.MonitorFromWindow(foregroundWindow, DockNativeMethods.MonitorDefaultToNearest);

        // 1. Check owner chain (e.g. Save As #32770 or modal popup owned by a full-screen window).
        var visited = new HashSet<nint> { foregroundWindow };
        var owner = NativeMethods.GetWindow(foregroundWindow, NativeMethods.GwOwner);
        for (var hop = 0; hop < 8 && owner != 0 && visited.Add(owner); hop++)
        {
            if (DockNativeMethods.IsWindowVisible(owner)
                && IsGameLikeFullScreen(owner, effectiveMonitor))
            {
                return true;
            }
            owner = NativeMethods.GetWindow(owner, NativeMethods.GwOwner);
        }

        var rootOwner = DockNativeMethods.GetAncestor(foregroundWindow, DockNativeMethods.GaRootOwner);
        if (rootOwner != 0
            && rootOwner != foregroundWindow
            && DockNativeMethods.IsWindowVisible(rootOwner)
            && IsGameLikeFullScreen(rootOwner, effectiveMonitor))
        {
            return true;
        }

        // 2. Check for a visible same-process full-screen window immediately behind a transient
        // popup/bubble (such as Chromium's unowned download bubble in F11 mode). Only transient
        // foreground windows may inherit full-screen status by PID so switching from an F11 browser
        // window to a normal window of the same browser still restores normal Dock/TopBar behavior.
        var fgClass = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(foregroundWindow, fgClass, fgClass.Capacity);
        var fgClassName = fgClass.ToString();
        if (ShellSurfaceWindows.IsShellSurface(fgClassName))
        {
            return false;
        }

        if (!IsTransientWindow(foregroundWindow, fgClassName))
        {
            return false;
        }

        var explorerPid = ReadShellExplorerProcessId();
        if (explorerPid != 0 && foregroundPid == explorerPid)
        {
            return false;
        }

        var cursor = NativeMethods.GetWindow(foregroundWindow, NativeMethods.GwHwndNext);
        var steps = 0;
        var visibleChecked = 0;
        var candidateClass = new StringBuilder(64);
        while (cursor != 0 && steps++ < 256 && visibleChecked < 48)
        {
            if (!DockNativeMethods.IsWindowVisible(cursor)
                || DockNativeMethods.IsIconic(cursor)
                || NativeMethods.IsWindowCloaked(cursor))
            {
                cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
                continue;
            }

            DockNativeMethods.GetWindowThreadProcessId(cursor, out var candidatePid);
            if (candidatePid == 0 || candidatePid == (uint)Environment.ProcessId)
            {
                cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
                continue;
            }

            var exStyle = NativeMethods.GetExStyleOf(cursor);
            if ((exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0)
            {
                cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
                continue;
            }

            candidateClass.Clear();
            DockNativeMethods.GetClassNameW(cursor, candidateClass, candidateClass.Capacity);
            var candidateClassName = candidateClass.ToString();
            if (ShellSurfaceWindows.IsShellSurface(candidateClassName))
            {
                cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
                continue;
            }

            if (effectiveMonitor != 0
                && DockNativeMethods.MonitorFromWindow(cursor, DockNativeMethods.MonitorDefaultToNearest) != effectiveMonitor)
            {
                cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
                continue;
            }

            visibleChecked++;
            if (candidatePid == foregroundPid)
            {
                if (IsGameLikeFullScreen(cursor, effectiveMonitor))
                {
                    return true;
                }
                if (!IsTransientWindow(cursor, candidateClassName))
                {
                    // Another normal window of the same process sits between this popup and any
                    // older full-screen window beneath it; treat it as the boundary so a bubble
                    // over a normal browser window does not inherit an older F11 window's state.
                    break;
                }
            }
            else if (explorerPid == 0 || candidatePid != explorerPid)
            {
                // An unrelated normal application window sits between foregroundWindow and any
                // lower window, so foregroundWindow is not a transient overlay on a full-screen app.
                break;
            }

            cursor = NativeMethods.GetWindow(cursor, NativeMethods.GwHwndNext);
        }

        return false;
    }

    private static bool IsTransientWindow(nint window, string className)
    {
        var style = (long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlStyle);
        var exStyle = NativeMethods.GetExStyleOf(window);
        return DockVacateRules.IsTransientFullScreenChildWindow(
            isZoomed: DockNativeMethods.IsZoomed(window),
            isPopup: (style & NativeMethods.WsPopup) != 0,
            isDialogClass: string.Equals(className, "#32770", StringComparison.Ordinal),
            isToolWindow: (exStyle & NativeMethods.WsExToolWindow) != 0,
            hasStandardResizableFrame: (style & NativeMethods.WsCaption) == NativeMethods.WsCaption
                && (style & NativeMethods.WsThickFrame) != 0,
            isAppWindow: (exStyle & NativeMethods.WsExAppWindow) != 0);
    }

    private static uint ReadShellExplorerProcessId()
    {
        var tray = TaskbarNativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (tray == 0)
        {
            return 0;
        }
        DockNativeMethods.GetWindowThreadProcessId(tray, out var pid);
        return pid;
    }

    private static bool IsGameLikeFullScreenChrome(nint window)
    {
        var style = (long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlStyle);
        var exStyle = NativeMethods.GetExStyleOf(window);
        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var isApplicationFrame = string.Equals(
            className.ToString(),
            "ApplicationFrameWindow",
            StringComparison.Ordinal);
        var hasCaptionAndThickFrame = (style & NativeMethods.WsCaption) == NativeMethods.WsCaption
            && (style & NativeMethods.WsThickFrame) != 0;
        var isToolOrOverlay = (exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0;
        var isTopmost = (exStyle & NativeMethods.WsExTopmost) != 0;
        return TaskbarCornerRules.ShouldSuspendForFullScreen(
            coversMonitor: true,
            foregroundIsZoomed: false,
            hasCaptionAndThickFrame: hasCaptionAndThickFrame,
            isApplicationFrameWindow: isApplicationFrame,
            isToolOrOverlayWindow: isToolOrOverlay,
            isTopmost: isTopmost);
    }

    internal static bool IsFullScreen(nint window, nint targetMonitor = 0, bool excludeMaximized = false) =>
        TryGetFullScreenMonitor(window, out var monitor, targetMonitor, excludeMaximized)
        && (targetMonitor == 0 || targetMonitor == monitor);

    private static bool IsOpaqueMonitorOccluder(nint window)
    {
        if (window == 0)
        {
            return false;
        }

        var isVisible = DockNativeMethods.IsWindowVisible(window);
        var isCloaked = NativeMethods.IsWindowCloaked(window);
        var exStyle = NativeMethods.GetExStyleOf(window);
        var isToolOrTransparent = (exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0;
        var isLayered = (exStyle & NativeMethods.WsExLayered) != 0;
        var hasLayeredAttributes = false;
        var usesColorKey = false;
        var usesAlpha = false;
        byte layeredAlpha = byte.MaxValue;
        if (isLayered && NativeMethods.GetLayeredWindowAttributes(window, out _, out var alpha, out var flags))
        {
            hasLayeredAttributes = true;
            usesColorKey = (flags & NativeMethods.LwaColorKey) != 0;
            usesAlpha = (flags & NativeMethods.LwaAlpha) != 0;
            layeredAlpha = alpha;
        }

        return DesktopExperienceRules.IsOpaqueOccludingWindowStyle(
            isVisible,
            isCloaked,
            isToolOrTransparent,
            isLayered,
            hasLayeredAttributes,
            usesColorKey,
            usesAlpha,
            layeredAlpha);
    }

    private static bool TryGetFullScreenMonitor(
        nint window,
        out nint monitor,
        nint targetMonitor = 0,
        bool excludeMaximized = false)
    {
        monitor = 0;
        if (window == 0 || DockNativeMethods.IsIconic(window)
            || (excludeMaximized && DockNativeMethods.IsZoomed(window)))
        {
            return false;
        }

        DockNativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == (uint)Environment.ProcessId)
        {
            return false;
        }

        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var surfaceClass = className.ToString();
        if (ShellSurfaceWindows.IsShellSurface(surfaceClass) || DesktopSurfaceWatcher.IsDesktopViewWindow(window, surfaceClass))
        {
            return false;
        }

        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect bounds,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) != 0
            && !DockNativeMethods.GetWindowRect(window, out bounds))
        {
            return false;
        }

        monitor = DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest);
        var info = new DockNativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<DockNativeMethods.MonitorInfo>(),
            DeviceName = string.Empty
        };
        return monitor != 0
            && (targetMonitor == 0 || targetMonitor == monitor)
            && DockNativeMethods.GetMonitorInfoW(monitor, ref info)
            && DockVacateRules.CoversMonitor(
                new PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
                new PixelRect(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom));
    }
}
