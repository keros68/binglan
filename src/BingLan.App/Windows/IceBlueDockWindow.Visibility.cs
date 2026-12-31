using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Point = System.Windows.Point;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void UpdateForForeground() => UpdateForForegroundWindow(DockNativeMethods.GetForegroundWindow());

    private void UpdateForForegroundWindow(nint activeWindow)
    {
        UiDiagnostics.Hit(UiActivity.ForegroundCheck);
        if (_appBar?.Monitor is not { } monitor || _closing)
        {
            return;
        }

        using var measurement = UiDiagnostics.Measure("Dock 前台判定");
        SyncBackdropForegroundBounds(activeWindow);

        if (_attention.Count > 0)
        {
            if (activeWindow != 0
                && !NativeMethods.IsIconic(activeWindow)
                && _attention.Cleared(activeWindow, EffectiveAttentionProcessId(activeWindow)))
            {
                _lastSignature = string.Empty;
                RefreshWindows();
            }
        }

        var edge = CurrentEdge;
        var bounds = _appBar.Bounds;
        // Explorer can briefly take focus while invoking a tray icon. For local
        // shell surfaces, only yield for a real overlap with this dock.
        var isSystemSurface = ShellSurfaceNativeMethods.TryGetSystemMenu(activeWindow, out var surfaceKind, out var surfaceBounds);
        var temporaryTaskbarReveal = IsTemporaryTaskbarRevealActive?.Invoke() == true
            && (edge == DockEdge.Bottom || TaskbarCoversDock());
        // Hover-expanding the native taskbar does not necessarily give Explorer focus.
        // Use the same live overlap check while smart-hiding, even over the desktop.
        var visibleTaskbarOverlap = UsesSmartHide && !temporaryTaskbarReveal
            && !ShellSurfaceService.IsShellMenuInteractionActive
            && !ShellSurfaceService.IsSilentTrayBootstrapActive
            && TaskbarEdgeGuard.AutoHiddenTaskbarOverlaps(monitor, bounds);
        var shouldYield = temporaryTaskbarReveal
            || visibleTaskbarOverlap
            || (!ShellSurfaceService.IsShellMenuInteractionActive
                && isSystemSurface
                && DockVacateRules.ShouldYieldToSystemSurface(
                    surfaceKind,
                    surfaceBounds,
                    monitor.Bounds,
                    bounds,
                    ShellSurfaceService.IsSilentTrayBootstrapActive)
                && (surfaceKind != SystemSurfaceKind.Taskbar || TaskbarCoversDock()));
        if (YieldToSystemMenu(shouldYield)) return;
        var useLastApplication = isSystemSurface && surfaceKind is SystemSurfaceKind.Taskbar or SystemSurfaceKind.TaskbarPopup;
        var candidateForeground = useLastApplication && NativeMethods.IsWindowVisible(_lastApplicationForeground)
            && !NativeMethods.IsWindowCloaked(_lastApplicationForeground) ? _lastApplicationForeground
            : isSystemSurface ? 0 : activeWindow;
        var foreground = ForegroundWindowRect(candidateForeground, out var foregroundBounds, out var foregroundWindow);
        if (!isSystemSurface && activeWindow != 0)
        {
            _lastApplicationForeground = foreground ? foregroundWindow : 0;
        }
        var hasBacking = TransientForegroundResolver.TryResolveBackingWindow(foregroundWindow, _handle, out var backing);
        var fullScreen = foreground && DockVacateRules.CoversMonitor(foregroundBounds, monitor.Bounds);
        var foregroundZoomed = foreground && foregroundWindow != 0 && DockNativeMethods.IsZoomed(foregroundWindow);
        // A maximized window on the dock's monitor both vacates the reservation and,
        // below, hides the dock at once — the row collapses while Windows re-fills
        // the maximized window over the freed strip, as one motion.
        var maximizedOnDockMonitor = foregroundZoomed
            && DockNativeMethods.MonitorFromWindow(
                foregroundWindow,
                DockNativeMethods.MonitorDefaultToNearest) == monitor.MonitorHandle;
        var backingMaximizedOnDockMonitor = hasBacking
            && backing.IsZoomed
            && backing.MonitorHandle == monitor.MonitorHandle;
        var backingOverlapsDock = hasBacking && backing.Bounds.Intersects(bounds);
        // A maximized window filling the monitor (for example while the taskbar auto-hides),
        // an ordinary resizable desktop window with standard chrome, or a tool/overlay window
        // is still working space rather than a true full-screen app.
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
                if (fullScreen && !foregroundZoomed)
                {
                    var style = (long)NativeMethods.GetWindowLongPtr(foregroundWindow, NativeMethods.GwlStyle);
                    var className = new StringBuilder(64);
                    DockNativeMethods.GetClassNameW(foregroundWindow, className, className.Capacity);
                    var isApplicationFrame = string.Equals(
                        className.ToString(),
                        "ApplicationFrameWindow",
                        StringComparison.Ordinal);
                    hasStandardChrome = !isApplicationFrame
                        && (style & WsCaption) == WsCaption
                        && (style & NativeMethods.WsThickFrame) != 0;
                }
            }
        }
        var directTrueFullScreen = DockVacateRules.IsTrueFullScreen(
            fullScreen && !foregroundOwnProcess,
            foregroundZoomed,
            hasStandardChrome,
            isToolOrOverlay,
            isTopmost);
        var backingFullScreen = !directTrueFullScreen
            && !foregroundOwnProcess
            && foregroundWindow != 0
            && FullScreenWatcher.IsTrueFullScreenContext(foregroundWindow, monitor.MonitorHandle);
        var foregroundMonitor = foregroundWindow != 0
            ? DockNativeMethods.MonitorFromWindow(foregroundWindow, DockNativeMethods.MonitorDefaultToNearest)
            : 0;
        var unobstructedMonitorFullScreen = !directTrueFullScreen
            && !backingFullScreen
            && foregroundMonitor != monitor.MonitorHandle
            && FullScreenWatcher.HasUnobstructedFullScreenOnMonitor(monitor.MonitorHandle);
        var trueFullScreen = DockVacateRules.IsEffectiveFullScreen(
            directTrueFullScreen,
            backingFullScreen || unobstructedMonitorFullScreen);
        _trueFullScreenForeground = trueFullScreen;
        if (trueFullScreen || _suppressedBySystemMenu)
        {
            _windowPreview.Close();
        }
        var effectiveMaximizedOnDockMonitor = maximizedOnDockMonitor || backingMaximizedOnDockMonitor;
        var checkedMonitorForMaximized = !effectiveMaximizedOnDockMonitor
            && _state.ReleaseForBackgroundMaximizedWindow
            && DockVacateRules.CanReleaseForMaximized(CurrentVisibilityMode, _state.ReleaseWhenMaximized);
        var monitorOverlaps = false;
        var monitorMaximized = false;
        if (checkedMonitorForMaximized)
        {
            TransientForegroundResolver.TryFindCoveringWindowOnMonitor(
                monitor.MonitorHandle, bounds, _handle, out monitorOverlaps, out monitorMaximized, out _);
        }
        var shouldVacate = DockVacateRules.ShouldReleaseForMaximized(
            CurrentVisibilityMode,
            _state.ReleaseWhenMaximized,
            effectiveMaximizedOnDockMonitor,
            _state.ReleaseForBackgroundMaximizedWindow,
            monitorMaximized);
        if (shouldVacate != _vacatedForMaximized)
        {
            _vacatedForMaximized = shouldVacate;
            ApplyState();
        }

        if (UsesSmartHide
            && CurrentVisibilityMode == DockVisibilityMode.ReserveWorkArea
            && !_vacatedForMaximized
            && DateTimeOffset.UtcNow - _lastReservationAttempt >= ReservationRetryInterval)
        {
            ApplyState();
        }

        if (!UsesSmartHide)
        {
            var reservedYield = DockVacateRules.ShouldReservedDockYield(
                trueFullScreen,
                fullScreen,
                foregroundOwnProcess,
                isToolOrOverlay,
                foreground ? foregroundBounds : default,
                bounds,
                monitor.Bounds,
                edge);
            if (reservedYield)
            {
                _windowPreview.Close();
                StopMagnification(animateReturn: false);
            }
            _appBar.SetFullScreenDetected(reservedYield);
            ReleaseSystemMenuYield(reservedYield);
            return;
        }

        // Nothing can reveal the dock over a truly full-screen app, so check less often.
        _foregroundTimer.Interval = trueFullScreen ? FullScreenCheckInterval : SmartHideCheckInterval;

        var cursorAvailable = DockNativeMethods.GetCursorPos(out var cursor);
        var revealDepth = Math.Max(2, (int)Math.Round(2 * monitor.Dpi / 96d));
        // Only a bar occupying the dock's own edge suppresses edge reveal; a bottom
        // Windows taskbar never blocks a left or right dock from revealing.
        var edgeFree = MonitorCatalog.TryGetWorkingArea(monitor.MonitorHandle) is not { } liveWorkArea
            || DockRevealRules.IsEdgeFree(liveWorkArea, monitor.Bounds, edge);
        var edgeReveal = DockRevealRules.EdgeReveal(_state.RevealMode, edgeFree);
        var handleAllowed = DockRevealRules.UsesHandle(_state.RevealMode);
        if (handleAllowed != _handleAllowed)
        {
            _handleAllowed = handleAllowed;
            SyncHandle();
        }

        var now = DateTimeOffset.UtcNow;
        var handleRect = _handleWindow is null ? default : _handleWindow.CurrentRect;
        var pointerOverHandle = cursorAvailable && _handleWindow is { IsVisible: true, IsDragActive: false }
            && handleRect.ContainsPoint(cursor.X, cursor.Y);
        _pointerOverHandle = pointerOverHandle;
        var pointerOverStrip = cursorAvailable && IsVisible && !_suppressedBySystemMenu
            && bounds.ContainsPoint(cursor.X, cursor.Y);
        _handleRevealUntil = DockAutoHideState.UpdateHandleRevealDeadline(
            _handleRevealUntil,
            now,
            revealedFromHandle: pointerOverHandle,
            pointerOverStrip: pointerOverStrip,
            clearRequested: trueFullScreen || (_handleWindow?.IsDragActive ?? false));
        var directOverlaps = foreground && foregroundBounds.Intersects(bounds);
        var (effectiveOverlaps, effectiveOverlapMaximized) = DockVacateRules.ResolveEffectiveSmartHideOverlap(
            directOverlaps,
            maximizedOnDockMonitor,
            backingOverlapsDock,
            backingMaximizedOnDockMonitor);
        if (!checkedMonitorForMaximized && !_state.AutoHideAlways && !(effectiveOverlaps && effectiveOverlapMaximized))
        {
            TransientForegroundResolver.TryFindCoveringWindowOnMonitor(
                monitor.MonitorHandle, bounds, _handle, out monitorOverlaps, out monitorMaximized, out _);
        }
        effectiveOverlaps |= monitorOverlaps;
        effectiveOverlapMaximized |= monitorMaximized;
        var pointerOverPreview = cursorAvailable && _windowPreview.ContainsScreenPoint(cursor.X, cursor.Y);
        var pointerOverDock = pointerOverStrip || pointerOverHandle || pointerOverPreview;
        var input = new DockAutoHideInput(
            // This input is only built while smart-hiding, where a maximized window on
            // this monitor is guaranteed to take over the strip the moment the
            // reservation releases — count it as overlap before its animated resize
            // has covered the pixels, or the collapse would lag the maximize click.
            WindowOverlapsDock: DockAutoHideState.TreatAsOverlapping(
                _state.AutoHideAlways,
                effectiveOverlaps || effectiveOverlapMaximized),
            ForegroundIsFullScreen: trueFullScreen,
            PointerInRevealZone: cursorAvailable && edgeReveal != DockEdgeReveal.None
                && DockRevealRules.IsInRevealZone(
                    cursor.X,
                    cursor.Y,
                    // Over an occupied edge only the last pixels count: treat the dock as
                    // flush with the screen edge so the zone shrinks to the thin strip.
                    edgeReveal == DockEdgeReveal.EdgeStrip
                        ? DockRevealRules.FlushEdgeBounds(bounds, monitor.Bounds, edge)
                        : bounds,
                    monitor.Bounds,
                    revealDepth,
                    edge),
            PointerOverDock: pointerOverDock,
            InteractionActive: _menuOpen || _trayPanel is not null || _folderStackLoading > 0 || _hintOpen || _dragging || _externalDragActive
                || _windowPreview.IsActive || ShellSurfaceService.IsShellMenuInteractionActive
                || now < _attentionRevealUntil || now < _handleRevealUntil,
            OverlapIsMaximizedWindow: effectiveOverlapMaximized);
        if (_trueFullScreenForeground && _morph.IsCollapsing)
        {
            // Nothing may animate over a truly full-screen app: land the pending
            // collapse immediately instead of letting the flight finish.
            CompleteSmartHideImmediately();
        }

        if (_autoHide.Update(input, now))
        {
            if (_autoHide.IsShown)
            {
                Point? anchor = null;
                if (Motion == MotionLevel.Standard && (pointerOverHandle || input.PointerInRevealZone))
                {
                    var (x, y) = DockMorphMotion.RevealAnchor(bounds, edge, monitor.Dpi / 96d, cursor.X, cursor.Y);
                    anchor = new Point(x, y);
                }
                RevealDockAt(anchor);
            }
            else
            {
                if (_openMenu is { } menu)
                {
                    menu.IsOpen = false;
                }
                _hiddenBySmartHide = true;
                if (_suppressedBySystemMenu)
                {
                    CompleteSmartHideImmediately();
                }
                else
                {
                    BeginSmartHide();
                }
            }
        }

        ReleaseSystemMenuYield();
        SyncHandle();
    }

    private bool YieldToSystemMenu(bool active)
    {
        if (active)
        {
            CloseActionHint();
            _windowPreview.Close();
            _yieldReleaseTimer.Stop();
            if (_suppressedBySystemMenu)
            {
                return true;
            }
            _suppressedBySystemMenu = true;
            _foregroundTimer.Interval = SmartHideCheckInterval;
            if (IsVisible)
            {
                if (MorphEnabled && !_morph.IsCollapsing)
                {
                    // Fade out in place; OnCollapseMorphCompleted hides the window.
                    _morph.BeginYield(BottomEdgeCentre(_appBar?.Bounds ?? default), Motion);
                    _yieldHideTimer.Interval = DockMorphMotion.YieldDuration(Motion) + TimeSpan.FromMilliseconds(80);
                    _yieldHideTimer.Start();
                }
                else
                {
                    CompleteSmartHideImmediately();
                }
            }
            _handleWindow?.SetVisible(false);
            return true;
        }
        if (!_suppressedBySystemMenu)
        {
            return false;
        }
        var now = Environment.TickCount64;
        var releaseTimedOut = _yieldReleaseTimer.IsEnabled && now >= _yieldReleaseDeadline;
        if (releaseTimedOut || !TaskbarCoversDock())
        {
            _yieldReleaseTimer.Stop();
            // Recompute overlap, fullscreen and reservation before restoring visibility.
            return false;
        }
        if (!_yieldReleaseTimer.IsEnabled)
        {
            _yieldReleaseDeadline = now + (long)YieldReleaseLimit.TotalMilliseconds;
            _yieldReleaseTimer.Start();
        }
        return true;
    }

    private void CheckYieldRelease()
    {
        if (_closing || !_suppressedBySystemMenu || _appBar?.Monitor is null)
        {
            _yieldReleaseTimer.Stop();
            return;
        }
        UpdateForForeground();
    }

    private void ReleaseSystemMenuYield(bool reservedWindowCoversDock = false)
    {
        if (!_suppressedBySystemMenu)
        {
            return;
        }

        _yieldHideTimer.Stop();
        if (reservedWindowCoversDock)
        {
            // A fullscreen window can take over as a native menu closes. Keep the
            // dock hidden until its reserved strip is available again.
            if (IsVisible) CompleteSmartHideImmediately();
            return;
        }
        _suppressedBySystemMenu = false;
        if (!UsesSmartHide || _autoHide.IsShown) ShowDock();
    }

    // An auto-hidden taskbar still sliding back down overlaps the dock's strip; a
    // taskbar that is always shown sits beside it and never delays the return.
    private bool TaskbarCoversDock() =>
        _appBar is { Monitor: { } monitor } appBar
        && TaskbarEdgeGuard.IsVisibleTaskbarOverlapping(monitor, appBar.Bounds, ignoreCollapsedStrip: true);

    /// <summary>
    /// Presses that arrive right after the Dock slid in from hiding were aimed at whatever was
    /// under the pointer before; they do nothing, and neither does their release.
    /// </summary>
    private void OnRevealGuardPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Foreground notifications can still be in flight on the first press after Alt+Tab.
        if (DockVacateRules.IgnoresPressAfterReveal(_revealedAt, Environment.TickCount64)
            || (_appBar?.Monitor is { } monitor
                && FullScreenWatcher.IsGameLikeFullScreen(DockNativeMethods.GetForegroundWindow(), monitor.MonitorHandle)))
        {
            _swallowingRevealPress = true;
            e.Handled = true;
            Services.RuntimeDiagnostics.RecordDetail("Dock.Input", "ignored during reveal or full-screen game");
        }
    }

    private void OnRevealGuardPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_swallowingRevealPress)
        {
            _swallowingRevealPress = Mouse.LeftButton == MouseButtonState.Pressed
                || Mouse.RightButton == MouseButtonState.Pressed
                || Mouse.MiddleButton == MouseButtonState.Pressed;
            e.Handled = true;
        }
    }

    private void ShowDock() => RevealDockAt(null);

    private void RevealDockAt(Point? anchor)
    {
        if (_closing || _suppressedBySystemMenu)
        {
            return;
        }

        var expanding = _hiddenBySmartHide || !IsVisible || _morph.IsCollapsing;
        if (_hiddenBySmartHide || !IsVisible)
        {
            _revealedAt = Environment.TickCount64;
        }
        _hiddenBySmartHide = false;
        if (_morph.IsCollapsing)
        {
            // The reveal interrupted a collapse flight: undo the placement the flight
            // had taken and grow back from wherever the shrink had reached. Replacing
            // the animation cancels the deferred hide.
            _appBar?.SetFloatingOverride(null);
            var placement = _appBar?.Bounds ?? default;
            if (MorphEnabled) _morph.BeginExpand(anchor ?? MorphCentre(placement), Motion);
            else _morph.Snap();
        }
        if (!IsVisible)
        {
            _appBar?.SetFloatingOverride(null);
            if (MorphEnabled && !_morph.IsCollapsing)
            {
                var placement = _appBar?.Bounds ?? default;
                _morph.BeginReappear(anchor ?? BottomEdgeCentre(placement), Motion);
            }
            Show();
        }
        if (expanding)
        {
            UpdateBackdropSampling(immediate: true);
        }
        if (_refreshPending)
        {
            _refreshPending = false;
            RefreshWindows();
        }
        SyncHandle();
    }

    // True when the morph may run at all: the system "show animations" switch and the
    // style's motion level both gate it, exactly like the hover zoom.
    private bool MorphEnabled => SystemParameters.ClientAreaAnimation && Motion != MotionLevel.Off;

    // The smart-hide transition: instead of vanishing, the row shrinks into the
    // handle. A full-screen foreground, a missing handle or disabled animation keep
    // the instant hide. While the flight runs the window keeps its (possibly
    // widened) placement; the completion restores the strip placement and hides.
    private void BeginSmartHide()
    {
        Services.RuntimeDiagnostics.RecordDetail(
            "Dock.Hide",
            $"begin morph={MorphEnabled} trueFullScreen={_trueFullScreenForeground} handleAllowed={_handleAllowed}");
        CloseActionHint();
        _windowPreview.Close();
        StopMagnification(animateReturn: false);
        if (!MorphEnabled
            || _trueFullScreenForeground
            || _handleWindow is not { IsDragActive: false } handle)
        {
            _morph.Snap();
            HideFromApp();
            SyncHandle();
            return;
        }

        var handleRect = handle.CurrentRect;
        PixelRect placement;
        if (!_handleAllowed)
        {
            // No handle to land in: the row shrinks in place at the strip.
            placement = _appBar?.Bounds ?? default;
        }
        else
        {
            // From the strip: widen the window over the whole travel path first, or
            // the shrinking row would clip at the strip's edge far from the handle.
            placement = DockMorphMotion.TravelBounds(_appBar?.Bounds ?? default, handleRect);
            _appBar?.SetFloatingOverride(placement);
        }

        _morph.BeginCollapse(MorphCentre(placement), Motion);
    }

    private void CompleteSmartHideImmediately()
    {
        _morph.Snap();
        _handleRevealUntil = DateTimeOffset.MinValue;
        _pointerOverHandle = false;
        _appBar?.SetFloatingOverride(null);
        HideFromApp();
        SyncHandle();
    }

    private void OnCollapseMorphCompleted()
    {
        if (_closing)
        {
            return;
        }

        // The row has fully disappeared into the handle: hide the window, restore the
        // strip placement on it while hidden, and let the handle bounce once to land it.
        // Restoring first would reset the surface and move the window while still shown.
        HideFromApp();
        _handleRevealUntil = DateTimeOffset.MinValue;
        _pointerOverHandle = false;
        _appBar?.SetFloatingOverride(null);
        if (!_trueFullScreenForeground && _handleAllowed && !_suppressedBySystemMenu)
        {
            _handleWindow?.Pulse();
        }
        SyncHandle();
    }

    // The point a morph converges on, in the surface's own DIP coordinates for the
    // given placement: the handle's centre while the row travels, the surface's own
    // centre when Reduced shrinks in place or there is no handle to land in. The point may lie outside the surface —
    // a ScaleTransform centred there pulls the shrinking row toward it.
    private Point MorphCentre(PixelRect placement)
    {
        var scale = _appBar?.Monitor is { } monitor ? monitor.Dpi / 96d : 1d;
        if (_handleWindow is { } handle && _handleAllowed && DockMorphMotion.IsTravelEnabled(Motion))
        {
            var handleRect = handle.CurrentRect;
            var (x, y) = DockMorphMotion.ToElementPoint(
                (handleRect.Left + handleRect.Right) / 2,
                (handleRect.Top + handleRect.Bottom) / 2,
                placement,
                scale);
            return new Point(x, y);
        }

        return new Point(placement.Width / 2d / scale, placement.Height / 2d / scale);
    }

    // The anchor a reappear/yield grows from: the middle of the screen-facing edge so
    // the dock emerges inward from its resting edge (upward, rightward, or leftward).
    private Point BottomEdgeCentre(PixelRect placement)
    {
        var scale = _appBar?.Monitor is { } monitor ? monitor.Dpi / 96d : 1d;
        var (x, y) = DockEdgeRules.StripAnchorPointDip(placement, CurrentEdge, scale);
        return new Point(x, y);
    }

    // The handle stands in for the dock while it is smart-hidden: it appears then and
    // disappears with the dock — including while nothing may show over a true
    // full-screen app, and stays away when the user reveals the dock from the edge
    // alone. While the dock is expanded beside it the handle stays visible
    // as the row's end cap, so the pointer has somewhere to rest, and a drag in
    // progress can never lose the window to a visibility change.
    private void SyncHandle()
    {
        if (_handleWindow is null || _closing)
        {
            return;
        }

        _handleWindow.SetVisible(
            !_trueFullScreenForeground && !_suppressedBySystemMenu
            && (((_hiddenBySmartHide || _pointerOverHandle) && _handleAllowed) || _handleWindow.IsDragActive));
    }

    private void CreateHandleWindow()
    {
        _handleWindow = new DockHandleWindow();
        _handleWindow.SetFrostedGlass(_state.FrostedGlass);
        _handleWindow.DragStarted += () =>
        {
            _handleRevealUntil = DateTimeOffset.MinValue;
            if (_morph.IsCollapsing)
            {
                // Dragging the handle mid-collapse: finish instantly — a row still
                // flying into a handle the user is moving would fight the drag.
                CompleteSmartHideImmediately();
            }
        };
        _handleWindow.Clicked += () =>
        {
            if (_closing || _trueFullScreenForeground || _suppressedBySystemMenu)
            {
                return;
            }

            _handleRevealUntil = DateTimeOffset.UtcNow + DockAutoHideState.HandleRevealGrace;
            UpdateForForeground();
        };
        _handleWindow.DragEnded += () =>
        {
            if (_appBar?.Monitor is not { } monitor)
            {
                return;
            }

            // The drag may end anywhere; keep the handle inside the work area and
            // remember the spot in monitor-relative DIPs so it survives restarts.
            var workArea = MonitorCatalog.GetLiveWorkingArea(monitor);
            var rect = DockHandleGeometry.ClampToWorkArea(_handleWindow.CurrentRect, workArea);
            _handleWindow.MoveTo(rect);
            var scale = monitor.Dpi / 96d;
            var left = (rect.Left - monitor.Bounds.Left) / scale;
            var top = (rect.Top - monitor.Bounds.Top) / scale;
            if (ScreenSelection is { } selection)
            {
                var preferences = GetOrCreateScreenPreferences?.Invoke()
                    ?? selection.Preferences ?? new ScreenSurfacePreferences();
                preferences.DockHiddenHandleLeftDip = left;
                preferences.DockHiddenHandleTopDip = top;
                ScreenSelection = selection with { Preferences = preferences };
            }
            else
            {
                _state.HiddenHandleLeftDip = left;
                _state.HiddenHandleTopDip = top;
            }
            DockStateChanged?.Invoke();
        };
        _handleWindow.FileDragEntered += () =>
        {
            if (!_closing)
            {
                UpdateForForeground();
            }
        };
        _handleWindow.ExternalDrop += OnDropOnSurface;
        _handleWindow.ShellRecovered += () => ShellRecovered?.Invoke();
        // Create the HWND now so the handle is already positioned when it first shows.
        _ = new WindowInteropHelper(_handleWindow).EnsureHandle();
    }

    private void UpdateHandleBounds()
    {
        if (_handleWindow is null || _appBar?.Monitor is not { } monitor)
        {
            return;
        }

        var scale = monitor.Dpi / 96d;
        var size = DockHandleGeometry.HandleSizePixels(scale);
        var workArea = MonitorCatalog.GetLiveWorkingArea(monitor);
        var edgeGapPixels = Math.Max(0, (int)Math.Round(_state.BottomGapDip * scale));
        PixelRect handleRect;
        var savedLeft = ScreenSelection?.Preferences?.DockHiddenHandleLeftDip ?? _state.HiddenHandleLeftDip;
        var savedTop = ScreenSelection?.Preferences?.DockHiddenHandleTopDip ?? _state.HiddenHandleTopDip;
        if (savedLeft is { } left && savedTop is { } top)
        {
            handleRect = DockHandleGeometry.ClampToWorkArea(
                new PixelRect(
                    monitor.Bounds.Left + (int)Math.Round(left * scale),
                    monitor.Bounds.Top + (int)Math.Round(top * scale),
                    monitor.Bounds.Left + (int)Math.Round(left * scale) + size,
                    monitor.Bounds.Top + (int)Math.Round(top * scale) + size),
                workArea);
        }
        else
        {
            handleRect = DockHandleGeometry.Default(
                workArea,
                size,
                DockHandleGeometry.HandleMarginPixels(scale),
                edgeGapPixels,
                CurrentEdge);
        }

        if (!_handleWindow.IsDragActive)
        {
            _handleWindow.MoveTo(handleRect);
        }
    }

    private bool ForegroundWindowRect(nint currentForeground, out PixelRect bounds, out nint window)
    {
        bounds = default;
        window = ResolvePanelForeground?.Invoke(currentForeground) ?? currentForeground;
        if (window == 0 || window == _handle || window == (_openMenu?.PopupHandle ?? 0) || NativeMethods.IsIconic(window))
        {
            return false;
        }

        var className = new StringBuilder(64);
        DockNativeMethods.GetClassNameW(window, className, className.Capacity);
        var foregroundClass = className.ToString();
        if (DesktopSurfaceWatcher.IsDesktopViewWindow(window, foregroundClass))
        {
            window = 0;
            return false;
        }

        if (ShellSurfaceWindows.IsShellSurface(foregroundClass))
        {
            return false;
        }

        if (DockNativeMethods.DwmGetWindowAttribute(
                window,
                DockNativeMethods.DwmwaExtendedFrameBounds,
                out DockNativeMethods.NativeRect rectangle,
                System.Runtime.InteropServices.Marshal.SizeOf<DockNativeMethods.NativeRect>()) != 0
            && !DockNativeMethods.GetWindowRect(window, out rectangle))
        {
            return false;
        }

        bounds = new PixelRect(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
        return bounds.HasArea;
    }
}
