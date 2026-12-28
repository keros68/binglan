using System.Runtime.InteropServices;
using System.Text;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- visibility

    private (int Session, nint Window, nint Monitor, int Top, int BarBottom, bool Reserved, bool Visible,
        bool Maximized, bool SameScreen, bool Topmost, string Reason)? _lastTopGap;
    private long _nextTopGapTrace;
    private PixelRect _lastBackdropForegroundBounds;
    private bool _hasLastBackdropForegroundBounds;

    private static bool IntersectsBackdropZone(PixelRect barBounds, PixelRect windowBounds, int marginPixels = 48) =>
        barBounds.HasArea
        && windowBounds.HasArea
        && windowBounds.Right > barBounds.Left - marginPixels
        && windowBounds.Left < barBounds.Right + marginPixels
        && windowBounds.Bottom > barBounds.Top - marginPixels
        && windowBounds.Top < barBounds.Bottom + marginPixels;

    private void OnForegroundTick()
    {
        if (_closing || _sessionLocked) return;
        if (_reservationRecovery.TryBeginCheck(Environment.TickCount64)
            && (!RequestsReservation || _appBar?.TryRecoverReservation() == true))
        {
            _reservationRecovery.Reset();
        }
        UpdateForForeground();
    }

    private void UpdateForForeground()
    {
        CloseFlyoutOnOutsideClick();
        if (_appBar?.Monitor is not { } monitor || _closing)
        {
            return;
        }

        var liveTaskbar = TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds);
        if (liveTaskbar?.Edge != _nativeTaskbar?.Edge
            || liveTaskbar?.AutoHidden != _nativeTaskbar?.AutoHidden)
        {
            var autoHide = _autoHide;
            ApplyState();
            // Applying the new shell layout can close this bar when its monitor disconnected.
            if (_closing || _appBar?.Monitor is not { } currentMonitor)
            {
                return;
            }
            monitor = currentMonitor;
            liveTaskbar = _nativeTaskbar;
            _autoHide = autoHide;
        }

        if (_attention.OrderedWindows.Count > 0)
        {
            var activeWindow = DockNativeMethods.GetForegroundWindow();
            if (activeWindow != 0
                && !NativeMethods.IsIconic(activeWindow)
                && NativeMethods.IsWindowVisible(activeWindow)
                && _attention.Cleared(activeWindow, EffectiveAttentionProcessId(activeWindow)))
            {
                RefreshAttention();
            }
        }

        if (_appBar.RefreshBottomDockOffset())
        {
            CloseFlyoutsBeforeOpening();
            CloseTrayPanel();
        }
        var bounds = _appBar.Bounds;
        var taskbarOverlaps = _state.ShowAtBottom && liveTaskbar is { Edge: DockEdge.Bottom, AutoHidden: true }
            && TaskbarEdgeGuard.IsVisibleTaskbarOverlapping(monitor, bounds);
        var foreground = ForegroundWindowRect(out var foregroundBounds, out var foregroundWindow, out var explorerFolder);
        if (foregroundWindow != 0 && foregroundWindow != _lastBackdropForeground)
        {
            _lastBackdropForeground = foregroundWindow;
            var affectsBackdrop = !_hasLastBackdropForegroundBounds
                || IntersectsBackdropZone(bounds, _lastBackdropForegroundBounds)
                || !foreground
                || IntersectsBackdropZone(bounds, foregroundBounds);
            _lastBackdropForegroundBounds = foreground ? foregroundBounds : default;
            _hasLastBackdropForegroundBounds = foreground;
            if (affectsBackdrop && CanSampleBackdrop)
            {
                ResetBackdropSamplingInterval();
            }
        }
        else if (foreground)
        {
            _lastBackdropForegroundBounds = foregroundBounds;
            _hasLastBackdropForegroundBounds = true;
        }
        var hasBacking = TransientForegroundResolver.TryResolveBackingWindow(foregroundWindow, _handle, out var backing);
        // The keyboard layout follows the focused window, and the IME's own
        // Chinese/English toggle changes no window at all, so the module re-reads on
        // every fast tick instead of waiting for the slower system-info cadence.
        if (foregroundWindow != 0 && IsVisible && _modules.ContainsKey(TopBarModuleKind.InputMethod))
        {
            PollInputMethod();
        }

        var fullScreen = foreground && DockVacateRules.CoversMonitor(foregroundBounds, monitor.Bounds);
        var foregroundMonitor = foregroundWindow != 0
            ? DockNativeMethods.MonitorFromWindow(foregroundWindow, DockNativeMethods.MonitorDefaultToNearest)
            : 0;
        var isOnBarMonitor = foregroundMonitor != 0 && foregroundMonitor == monitor.MonitorHandle;
        var maximized = foreground && foregroundWindow != 0 && DockNativeMethods.IsZoomed(foregroundWindow);
        var zoomed = maximized && isOnBarMonitor;
        var foregroundOwnProcess = false;
        var hasStandardChrome = false;
        var isToolOrOverlay = false;
        var isTopmost = false;
        if (foreground && foregroundWindow != 0)
        {
            NativeMethods.GetWindowThreadProcessId(foregroundWindow, out var foregroundPid);
            foregroundOwnProcess = foregroundPid == (uint)Environment.ProcessId;
            if (!foregroundOwnProcess)
            {
                var exStyle = NativeMethods.GetExStyleOf(foregroundWindow);
                isToolOrOverlay = (exStyle & (NativeMethods.WsExToolWindow | NativeMethods.WsExTransparent)) != 0;
                isTopmost = (exStyle & NativeMethods.WsExTopmost) != 0;
                if (fullScreen && !zoomed)
                {
                    var style = (long)NativeMethods.GetWindowLongPtr(foregroundWindow, NativeMethods.GwlStyle);
                    var className = new StringBuilder(64);
                    DockNativeMethods.GetClassNameW(foregroundWindow, className, className.Capacity);
                    var isApplicationFrame = string.Equals(
                        className.ToString(),
                        "ApplicationFrameWindow",
                        StringComparison.Ordinal);
                    hasStandardChrome = !isApplicationFrame
                        && (style & NativeMethods.WsCaption) == NativeMethods.WsCaption
                        && (style & NativeMethods.WsThickFrame) != 0;
                }
            }
        }
        var directTrueFullScreen = DockVacateRules.IsTrueFullScreen(
            fullScreen && !foregroundOwnProcess,
            zoomed,
            hasStandardChrome,
            isToolOrOverlay,
            isTopmost);
        var backingFullScreen = !directTrueFullScreen
            && !foregroundOwnProcess
            && foregroundWindow != 0
            && FullScreenWatcher.IsTrueFullScreenContext(foregroundWindow, monitor.MonitorHandle);
        var unobstructedMonitorFullScreen = !directTrueFullScreen
            && !backingFullScreen
            && foregroundMonitor != monitor.MonitorHandle
            && FullScreenWatcher.HasUnobstructedFullScreenOnMonitor(monitor.MonitorHandle);
        var trueFullScreen = DockVacateRules.IsEffectiveFullScreen(
            directTrueFullScreen,
            backingFullScreen || unobstructedMonitorFullScreen);
        _trueFullScreenForeground = trueFullScreen;

        void TraceLayout(string reason)
        {
            if (!RuntimeDiagnostics.IsDetailedRecordingEnabled || _state.ShowAtBottom || !foreground
                || foregroundOwnProcess || foregroundMonitor == 0 || (!isOnBarMonitor && !_appBar.IsReserved)
                || Environment.TickCount64 < _nextTopGapTrace) return;
            var barTopmost = NativeMethods.IsTopmostWindow(_handle);
            var layout = (RuntimeDiagnostics.DetailedSession, foregroundWindow, foregroundMonitor, foregroundBounds.Top,
                bounds.Bottom, _appBar.IsReserved, IsVisible, maximized, isOnBarMonitor, barTopmost, reason);
            if (layout != _lastTopGap)
            {
                _lastTopGap = layout;
                _nextTopGapTrace = Environment.TickCount64 + 250;
                var areas = MonitorCatalog.TryGetAreas(foregroundMonitor);
                RuntimeDiagnostics.RecordDetail("TopBar.Layout",
                    $"sameScreen={isOnBarMonitor} screenTop={areas?.Bounds.Top} workTop={areas?.WorkingArea.Top} windowTop={foregroundBounds.Top} barBottom={bounds.Bottom} maximized={maximized} reserved={_appBar.IsReserved} visible={IsVisible} explorerFolder={explorerFolder} topmost={barTopmost} reason={reason}");
            }
        }

        if (_appBar.IsReserved)
        {
            _captionInteraction.Reset();
            _captionExclusion = null;
            if (!ApplyCaptionWindowRegion(null))
            {
                HideFromApp();
                return;
            }
            if (!_state.ShowAtBottom && !_observedWindowsSeeded)
            {
                SeedObservedTopWindows();
            }

            var nudgedAsynchronously = false;
            if (!_state.ShowAtBottom && foreground && foregroundWindow != 0)
            {
                nudgedAsynchronously = TryNudgeNewlyOpenedWindow(
                    foregroundWindow,
                    foregroundBounds,
                    bounds,
                    monitor,
                    isOnBarMonitor,
                    maximized,
                    fullScreen);
            }

            var explorerFrame = false;
            bool CoversReservedBar(PixelRect windowBounds, bool maximizedFolderOnMonitor)
            {
                var overlaps = TopBarReserveRules.IsWindowCoveringReservedBar(windowBounds, bounds, BarEdge);
                if (!overlaps || !maximizedFolderOnMonitor || BarEdge != DockEdge.Top || windowBounds.Top <= bounds.Top
                    || MonitorCatalog.TryGetAreas(monitor.MonitorHandle) is not { } areas || areas.Bounds != monitor.Bounds)
                {
                    return overlaps;
                }

                overlaps = TopBarReserveRules.IsWindowCoveringReservedBar(windowBounds, bounds, BarEdge,
                    (areas.WorkingArea, TopBarNativeMethods.GetResizeFrameHeight(monitor.Dpi)));
                explorerFrame |= !overlaps;
                return overlaps;
            }

            // A reserved bar rides above normal windows and yields beneath a full-screen
            // app or any foreground window that still intrudes into the top strip
            // (such as a borderless, elevated, or user-dragged window).
            var foregroundOverlap = !nudgedAsynchronously && foreground
                && CoversReservedBar(foregroundBounds, explorerFolder && zoomed);
            var backingOverlap = !nudgedAsynchronously && hasBacking
                && CoversReservedBar(backing.Bounds, backing.IsExplorerFolder && backing.IsZoomed
                    && backing.MonitorHandle != 0 && backing.MonitorHandle == monitor.MonitorHandle);
            var coveredByForeground = fullScreen || trueFullScreen || taskbarOverlaps || foregroundOverlap || backingOverlap;
            var uncovered = _appBar.IsFullScreenDetected && !coveredByForeground;
            _appBar.SetFullScreenDetected(coveredByForeground);
            // A partially covered bar can still receive clicks on its exposed modules.
            if (trueFullScreen || taskbarOverlaps)
            {
                CloseAllOpenFlyouts(animateTodo: false);
            }
            if (!IsVisible && !coveredByForeground)
            {
                Show();
                _appBar.EnsureLayer();
            }
            else if (uncovered)
            {
                UpdateBackdropSampling(immediate: true);
            }
            TraceLayout(trueFullScreen ? "fullscreen" : fullScreen ? "monitor-cover"
                : taskbarOverlaps ? "taskbar" : foregroundOverlap ? "foreground-overlap"
                : backingOverlap ? "backing-overlap" : explorerFrame ? "explorer-frame" : "reserved");
            return;
        }

        _appBar.SetFullScreenDetected(false);
        TraceLayout(liveTaskbar?.Edge == DockEdge.Top ? "native-top" : "unreserved");
        _foregroundTimer.Interval = trueFullScreen
            ? FullScreenCheckInterval
            : SmartHideCheckInterval;
        DockNativeMethods.GetCursorPos(out var cursor);
        var revealDepth = Math.Max(2, (int)Math.Round(2 * monitor.Dpi / 96d));
        var directOverlaps = foreground && foregroundBounds.Intersects(bounds);
        var backingOverlaps = hasBacking && backing.Bounds.Intersects(bounds);
        var backingZoomed = hasBacking && backing.IsZoomed && backing.MonitorHandle == monitor.MonitorHandle;
        var (overlaps, effectiveZoomed) = DockVacateRules.ResolveEffectiveSmartHideOverlap(
            directOverlaps,
            directOverlaps && zoomed,
            backingOverlaps,
            backingOverlaps && backingZoomed);
        PixelRect monitorCoveringBounds = default;
        if (!(overlaps && effectiveZoomed)
            && TransientForegroundResolver.TryFindCoveringWindowOnMonitor(
                monitor.MonitorHandle,
                bounds,
                _handle,
                out var monitorOverlaps,
                out var monitorMaximized,
                out monitorCoveringBounds,
                requireBarIntersection: true))
        {
            overlaps |= monitorOverlaps;
            effectiveZoomed |= monitorMaximized;
        }
        var revealBounds = IsCapsule ? bounds with
        {
            Top = Math.Max(monitor.Bounds.Top, bounds.Top - (int)Math.Round(6d * monitor.Dpi / 96d))
        } : bounds;
        var captionSourceBounds = foreground && directOverlaps
            ? foregroundBounds
            : hasBacking && backingOverlaps
                ? backing.Bounds
                : monitorCoveringBounds;
        var captionExclusionPx = !_state.ShowAtBottom && !IsCapsule && captionSourceBounds.HasArea
            ? (int)Math.Round(TopBarRevealRules.CaptionButtonsExclusionDip * monitor.Dpi / 96d)
            : 0;
        var excludedCaptionSpan = captionExclusionPx > 0
            ? TopBarRevealRules.ComputeCaptionButtonExclusion(captionSourceBounds, bounds, captionExclusionPx)
            : null;
        var interactionActive = IsMouseCaptureWithin || _menuOpen || _capsuleExpanded
            || HasAnyOpenFlyout || _searchPopup is not null;
        var retainCaptionLayout = IsVisible && (interactionActive || _captionInteraction.IsEngaged)
            && _captionRegionHostBounds == bounds && _captionSafeScreenBounds is not null;
        if (retainCaptionLayout)
        {
            excludedCaptionSpan = _captionExclusion;
        }
        // Opening a bar-owned popup can briefly replace the underlying foreground window.
        var captionOwner = interactionActive || foregroundOwnProcess || foregroundWindow == _handle
            ? _captionForegroundWindow : foregroundWindow;
        if (_captionForegroundWindow != captionOwner || excludedCaptionSpan != _captionExclusion)
        {
            _captionInteraction.Reset();
            _captionForegroundWindow = captionOwner;
        }
        _captionExclusion = excludedCaptionSpan;
        var safeBounds = retainCaptionLayout ? _captionSafeScreenBounds.GetValueOrDefault(bounds)
            : TopBarRevealRules.CaptionSafeBounds(bounds, excludedCaptionSpan);
        if (!ApplyCaptionWindowRegion(safeBounds == bounds ? null : safeBounds))
        {
            HideFromApp();
            return;
        }
        var pointerOverBar = TopBarRevealRules.IsPointerOverBar(
            cursor.X,
            cursor.Y,
            IsVisible,
            safeBounds);
        var inRawRevealZone = TopBarRevealRules.IsInRevealZone(
            cursor.X,
            cursor.Y,
            revealBounds with { Left = safeBounds.Left, Right = safeBounds.Right },
            IsCapsule ? bounds.Top - revealBounds.Top + revealDepth : revealDepth,
            excludedCaptionSpan,
            BarEdge);
        var nowTick = Environment.TickCount64;
        var leftButtonDown = TopBarNativeMethods.IsKeyCurrentlyDown(TopBarNativeMethods.LeftMouseButton);
        var yieldToCaption = false;
        if (excludedCaptionSpan is { } captionSpan)
        {
            yieldToCaption = _captionInteraction.Update(
                TopBarRevealRules.IsPointerOverBar(cursor.X, cursor.Y, isVisible: true, bounds),
                cursor.X >= captionSpan.Left && cursor.X < captionSpan.Right,
                interactionActive);
        }
        else
        {
            _captionInteraction.Reset();
        }
        var pointerInRevealZone = TopBarRevealRules.ShouldTriggerRevealAfterDwell(
            inRawRevealZone && !yieldToCaption,
            overlaps,
            IsVisible,
            ref _revealZoneEnteredTick,
            leftButtonDown,
            nowTick);
        var input = new DockAutoHideInput(
            // Keep a hidden bar out of the way if the dragged window moves off the top strip.
            WindowOverlapsDock: overlaps || (leftButtonDown && !IsVisible),
            ForegroundIsFullScreen: trueFullScreen || taskbarOverlaps,
            PointerInRevealZone: pointerInRevealZone,
            PointerOverDock: pointerOverBar && !yieldToCaption,
            InteractionActive: interactionActive,
            OverlapIsMaximizedWindow: effectiveZoomed || yieldToCaption);
        _autoHide.Update(input, DateTimeOffset.UtcNow);
        var overlappingWhileShown = overlaps && _autoHide.IsShown;
        var overlapStateChanged = overlappingWhileShown != _smartHideOverlappingWindow;
        var visibilityChanged = _autoHide.IsShown != IsVisible;
        if (overlapStateChanged)
        {
            _smartHideOverlappingWindow = overlappingWhileShown;
            if (!overlappingWhileShown)
            {
                // Returning from an overlapping/maximized window back to the desktop wallpaper:
                // drop any stale adaptive-ink state so bright app tabs never leave the bar stuck dark.
                ClearBackdropSample();
            }
        }
        if (visibilityChanged)
        {
            if (_autoHide.IsShown)
            {
                if (!_smartHideOverlappingWindow)
                {
                    ClearBackdropSample();
                }
                ApplySurface();
                Show();
                _appBar.EnsureLayer();
                RenderModules();
                RenderSystemModules();
                UpdateBackdropSampling(immediate: true);
            }
            else
            {
                if (_barMenu is { } openBarMenu)
                {
                    openBarMenu.IsOpen = false;
                }
                CloseAllOpenFlyouts();
                HideFromApp();
                if (overlapStateChanged)
                {
                    ApplySurface();
                }
            }
        }
        else if (overlapStateChanged && IsVisible)
        {
            ApplySurface();
            UpdateBackdropSampling(immediate: true);
        }
    }

    private bool ForegroundWindowRect(out PixelRect bounds, out nint window, out bool explorerFolder)
    {
        bounds = default;
        explorerFolder = false;
        window = DockNativeMethods.GetForegroundWindow();
        if (window == 0 || window == _handle || window == (_barMenu?.PopupHandle ?? 0)
            || IsTrayPanelWindow(window) || NativeMethods.IsIconic(window))
        {
            return false;
        }

        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var name = className.ToString();
        explorerFolder = ShellSurfaceWindows.IsExplorerFolder(name);
        if (ShellSurfaceWindows.IsShellSurface(name))
        {
            return false;
        }

        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect rectangle,
                Marshal.SizeOf<DockNativeMethods.NativeRect>()) != 0
            && !DockNativeMethods.GetWindowRect(window, out rectangle))
        {
            return false;
        }

        bounds = new PixelRect(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
        return true;
    }

    private void SeedObservedTopWindows()
    {
        _observedWindowsSeeded = true;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd != 0 && NativeMethods.IsWindowVisible(hwnd))
            {
                _observedTopWindows.Add(hwnd);
            }
            return true;
        }, 0);
    }

    private bool TryNudgeNewlyOpenedWindow(
        nint window,
        PixelRect visibleBounds,
        PixelRect barBounds,
        MonitorSnapshot monitor,
        bool isOnBarMonitor,
        bool isMaximized,
        bool isFullScreen)
    {
        if (!_observedTopWindows.Add(window))
        {
            return false;
        }

        if (_observedTopWindows.Count > 512)
        {
            _observedTopWindows.RemoveWhere(candidate => !DockNativeMethods.IsWindow(candidate));
        }

        NativeMethods.GetWindowThreadProcessId(window, out var processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId)
        {
            return false;
        }

        if (!DockNativeMethods.GetWindowRect(window, out var nativeRect))
        {
            return false;
        }

        var style = (long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlStyle);
        var exStyle = (long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle);
        var hasCaption = (style & NativeMethods.WsCaption) == NativeMethods.WsCaption;
        var isToolOrPopup = (exStyle & NativeMethods.WsExToolWindow) != 0
            || ((style & NativeMethods.WsPopup) != 0 && !hasCaption);
        var isTopmost = (exStyle & NativeMethods.WsExTopmost) != 0;
        var hasOwner = NativeMethods.GetWindow(window, NativeMethods.GwOwner) != 0;
        var windowRect = new PixelRect(nativeRect.Left, nativeRect.Top, nativeRect.Right, nativeRect.Bottom);
        if (MonitorCatalog.TryGetWorkingArea(monitor.MonitorHandle) is not { } workArea) return false;
        var nudged = TopBarReserveRules.ComputeNudgedWindowRect(
            visibleBounds,
            windowRect,
            barBounds,
            workArea,
            isOnBarMonitor,
            isMaximized,
            isFullScreen,
            isTopmost,
            isToolOrPopup,
            hasOwner,
            hasCaption);
        if (nudged is not { } target)
        {
            return false;
        }

        var flags = NativeMethods.SwpNoZOrder
            | NativeMethods.SwpNoActivate
            | DockNativeMethods.SwpAsyncWindowPos;
        if (target.Width == windowRect.Width && target.Height == windowRect.Height)
        {
            flags |= NativeMethods.SwpNoSize;
        }

        // The app may finish maximizing or switch monitors during its startup.
        if (DockNativeMethods.IsZoomed(window)
            || DockNativeMethods.MonitorFromWindow(window, DockNativeMethods.MonitorDefaultToNearest) != monitor.MonitorHandle
            || !NativeMethods.SetWindowPos(window, 0, target.Left, target.Top, target.Width, target.Height, flags))
        {
            return false;
        }

        RuntimeDiagnostics.RecordDetail("TopBar.Layout", $"action=nudge from={windowRect.Top} to={target.Top}");
        // Re-verify once after the target thread applies the async move; if it ignored or
        // clamped the move back into the bar, Layer 2 yields the bar beneath it.
        _nudgeRecheckTimer.Stop();
        _nudgeRecheckTimer.Start();
        return true;
    }
}
