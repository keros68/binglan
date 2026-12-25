using System.Windows;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.TopBar;

namespace BingLan.App.TopBar;

/// <summary>
/// Places a strip at the top or bottom of a monitor and optionally reserves the
/// work area through the documented AppBar API, mirroring what the dock's bottom
/// controller does. Registration is released on dispose and replayed after Explorer
/// recreates the taskbar.
/// </summary>
internal sealed class TopBarAppBarController : AppBarController
{
    private int? _bottomDockTop;
    private double _heightDip;
    private double? _compactWidthDip;
    private bool _reserveFallbackLatched;
    private bool _setPositionApplied;

    internal TopBarAppBarController(Window window, double heightDip)
        : base(window, DockEdge.Top, "BingLan.TopBar.AppBar", "无法取得顶端信息条窗口消息源。")
    {
        _heightDip = heightDip;
    }

    internal event Action? ReservationFallbackTriggered;

    internal Func<MonitorSnapshot, int?>? ResolveBottomDockTop { get; set; }

    internal void SetFullScreenDetected(bool detected)
    {
        if (_disposed || _fullScreenDetected == detected)
        {
            return;
        }

        _fullScreenDetected = detected;
        UpdateWindowLayer();
    }

    internal void Apply(MonitorSnapshot monitor, bool reserveWorkArea, double heightDip,
        double? compactWidthDip = null, DockEdge edge = DockEdge.Top)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var monitorChanged = _monitor is not null
            && AppBarReservationState.HasMonitorTargetChanged(
                _monitor.DeviceName,
                _monitor.Bounds,
                _monitor.Dpi,
                monitor.DeviceName,
                monitor.Bounds,
                monitor.Dpi);
        if (_monitor?.Bounds != monitor.Bounds || _monitor?.WorkingArea != monitor.WorkingArea)
        {
            TaskbarEdgeGuard.InvalidateNativeTaskbarLayout(monitor.Bounds);
        }
        var targetChanged = monitorChanged || _edge != edge;
        var clampedHeightDip = Math.Max(1d, heightDip);
        var heightChanged = Math.Abs(_heightDip - clampedHeightDip) > 0.01d;
        _monitor = monitor;
        _edge = edge;
        _reserveWorkArea = reserveWorkArea;
        _heightDip = clampedHeightDip;
        _compactWidthDip = compactWidthDip;

        if (!reserveWorkArea || targetChanged || heightChanged)
        {
            _consecutiveReserveFailures = 0;
            _transientRecovering = false;
            _reserveFallbackLatched = false;
            _reserveRetryTimer.Stop();
            _reservedStrip = default;
            _setPositionApplied = false;
        }
        if (_shellProbePending)
        {
            return;
        }

        Dispatch(_reservation.Apply(reserveWorkArea && !NativeTopTaskbarBlocksReservation(monitor)
            && !_reserveFallbackLatched, targetChanged));
        Position();
    }

    internal bool TryRecoverReservation()
    {
        if (_disposed || _positioning || _shellProbePending || _transientRecovering || _monitor is null)
            return false;
        if (HasLiveReservation()) return true;

        // Re-resolve the screen and check the edge through the same path as a
        // settings change. A stale gap can still belong to another AppBar.
        _reserveFallbackLatched = false;
        _workAreaCheck.Reset();
        NotifyEnvironmentChanged();
        return HasLiveReservation();
    }

    private bool HasLiveReservation() =>
        IsReserved && _setPositionApplied && !_transientRecovering && _monitor is { } monitor
        && MonitorCatalog.TryGetAreas(monitor.MonitorHandle) is { } live && live.Bounds == monitor.Bounds
        && TopBarReserveRules.IsWorkAreaReserved(live.WorkingArea, _reservedStrip, _edge);

    internal bool RefreshBottomDockOffset()
    {
        if (_edge == DockEdge.Bottom && !_reservation.IsRegistered && _monitor is { } monitor
            && ResolveBottomDockTop?.Invoke(monitor) != _bottomDockTop)
        {
            var previousBounds = Bounds;
            Position();
            return previousBounds != Bounds;
        }
        return false;
    }

    // A reserved bar behaves like the taskbar: above normal windows, below a full-screen
    // app. A smart-hide bar stays topmost only while visible; once hidden it drops out of
    // the topmost band so it never lingers over maximized applications.
    private protected override bool StaysBelowWindows =>
        (_reservation.IsRegistered && _fullScreenDetected)
        || (!_reservation.IsRegistered && !_window.IsVisible);

    private protected override DispatcherPriority ExplorerRecoveryPriority => DispatcherPriority.Background;

    private protected override bool IsReserveSuspended => _reserveFallbackLatched;

    private protected override bool WantsReservationAfterRestart =>
        _reserveWorkArea && !(_monitor is { } monitor && NativeTopTaskbarBlocksReservation(monitor));

    // ABM_NEW registers the bar but reserves nothing; the shell only learns the rectangle
    // from the next ABM_SETPOS, so the first Position after every registration must send
    // one even when the rect matches what a previous registration used.
    private protected override void OnRegistered() => _setPositionApplied = false;

    private protected override void OnTaskbarCreated()
    {
        _reserveFallbackLatched = false;
        _reservedStrip = default;
        _setPositionApplied = false;
    }

    private protected override void OnDisplayChanged() => _reserveFallbackLatched = false;

    private protected override void Position()
    {
        if (_monitor is null || _positioning || _shellProbePending)
        {
            return;
        }

        _positioning = true;
        try
        {
            // The native taskbar may move to or away from the top edge after Apply.
            // Yield the reservation while a native top taskbar is present, while keeping
            // _reserveWorkArea intact so the reservation restores once it leaves.
            var nativeTopTaskbar = NativeTopTaskbarBlocksReservation(_monitor);
            if (nativeTopTaskbar)
            {
                if (_reservation.IsRegistered)
                {
                    Dispatch(_reservation.Release());
                }
            }
            else if (_reserveWorkArea && !_reservation.IsRegistered && !_reserveFallbackLatched)
            {
                Dispatch(_reservation.Apply(true));
            }
            var scale = _monitor.Dpi / 96d;
            var thicknessPixels = Math.Max(1, (int)Math.Round(_heightDip * scale));
            // The reservation is one pixel shorter than the bar: a maximized window
            // tucks its top edge under the bar's last row, so the two meet without a
            // visible seam.
            var reservePixels = Math.Max(1, thicknessPixels - 1);
            var nativeSafeArea = TaskbarEdgeGuard.AvoidNativeTaskbar(_monitor.Bounds, _monitor.Bounds);
            _bottomDockTop = _edge == DockEdge.Bottom ? ResolveBottomDockTop?.Invoke(_monitor) : null;
            var hostArea = _edge == DockEdge.Bottom
                ? TopBarReserveRules.ResolveBottomHostArea(nativeSafeArea, _bottomDockTop)
                : TopBarReserveRules.ResolveUnreservedHostArea(_monitor.Bounds, nativeSafeArea);

            PixelRect strip;
            if (_reservation.IsRegistered && TryReserveStrip(_monitor, reservePixels) is { } reserved)
            {
                _consecutiveReserveFailures = 0;
                _transientRecovering = false;
                _reserveRetryTimer.Stop();
                strip = reserved;
            }
            else if (_reserveWorkArea
                && !nativeTopTaskbar
                && !_reserveFallbackLatched
                && TryScheduleReserveRetry())
            {
                strip = AppBarReservationState.IsValidStrip(_reservedStrip, _monitor.Bounds, reservePixels, _edge)
                    ? _reservedStrip
                    : DockGeometry.Calculate(hostArea, _edge, Math.Min(reservePixels, hostArea.Height));
            }
            else
            {
                var fellBackFromReserve = _reserveWorkArea && !nativeTopTaskbar
                    && (_reservation.IsRegistered || _transientRecovering);
                _consecutiveReserveFailures = 0;
                _transientRecovering = false;
                _reserveRetryTimer.Stop();
                _reservedStrip = default;
                _setPositionApplied = false;
                if (_reservation.IsRegistered)
                {
                    Dispatch(_reservation.Release());
                }
                if (fellBackFromReserve)
                {
                    _reserveFallbackLatched = true;
                    StartupLog.Write("信息条未能确认工作区预留，已临时切换为智能隐藏");
                    _window.Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        () => ReservationFallbackTriggered?.Invoke());
                }

                strip = DockGeometry.Calculate(
                    hostArea,
                    _edge,
                    Math.Min(reservePixels, hostArea.Height));
                if (_compactWidthDip is { } compactWidth)
                {
                    var width = Math.Clamp((int)Math.Round(compactWidth * scale), 1, hostArea.Width);
                    var top = Math.Min(hostArea.Top + (int)Math.Round(6d * scale),
                        Math.Max(hostArea.Top, hostArea.Bottom - thicknessPixels));
                    var left = hostArea.Left + (hostArea.Width - width) / 2;
                    strip = new PixelRect(left, top, left + width, Math.Min(top + thicknessPixels, hostArea.Bottom));
                }
            }

            Bounds = strip;
            var windowRect = _edge == DockEdge.Bottom
                ? strip with { Top = Math.Max(strip.Bottom - thicknessPixels, _monitor.Bounds.Top) }
                : strip with { Bottom = Math.Min(strip.Top + thicknessPixels, _monitor.Bounds.Bottom) };
            if (!DockNativeMethods.GetWindowRect(_handle, out var actualRect)
                || ToPixel(actualRect) != windowRect)
            {
                DockNativeMethods.MoveWindow(
                    _handle,
                    windowRect.Left,
                    windowRect.Top,
                    windowRect.Width,
                    windowRect.Height,
                    true);
            }
            UpdateWindowLayer();
        }
        finally
        {
            _positioning = false;
        }
    }

    private PixelRect? TryReserveStrip(MonitorSnapshot monitor, int reservePixels)
    {
        var reserveArea = _edge == DockEdge.Bottom
            ? TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.Bounds, monitor.Bounds)
            : monitor.Bounds;
        var requestedThickness = Math.Min(reservePixels, reserveArea.Height);
        var requested = DockGeometry.Calculate(reserveArea, _edge, requestedThickness);
        if (!TryQueryStrip(requested, out var data))
        {
            return null;
        }

        var queried = ToPixel(data.Rectangle);
        if (_edge == DockEdge.Bottom)
        {
            queried = queried with { Bottom = Math.Min(queried.Bottom, reserveArea.Bottom) };
        }
        var adjusted = DockEdgeRules.AdjustQueriedAppBarStrip(queried, _edge, requestedThickness);
        bool IsValid(PixelRect strip) => AppBarReservationState.IsValidStrip(strip, monitor.Bounds, requestedThickness, _edge)
            && (_edge == DockEdge.Bottom ? strip.Bottom <= reserveArea.Bottom
                : TopBarReserveRules.IsStripAnchoredAtTop(strip, monitor.Bounds));
        if (!IsValid(adjusted))
        {
            return null;
        }

        // ABN_POSCHANGED arrives for every bar's move, and every ABM_SETPOS rebroadcasts
        // a work-area change system-wide. Skip redundant SETPOS when the strip is unchanged
        // and the live work area already reflects it, but resubmit once if another app or
        // display transition reset the work area.
        var liveWorkArea = MonitorCatalog.GetLiveWorkingArea(monitor);
        var (workAreaEdge, stripInnerEdge) = DockEdgeRules.WorkAreaEdgesForCheck(liveWorkArea, adjusted, _edge);
        if (!_setPositionApplied
            || adjusted != _reservedStrip
            || _workAreaCheck.NeedsResubmit(workAreaEdge, stripInnerEdge))
        {
            data.Rectangle = ToNative(adjusted);
            if (!SendAppBarMessage(DockNativeMethods.AbmSetPos, ref data))
            {
                _setPositionApplied = false;
                return null;
            }

            var actual = ToPixel(data.Rectangle);
            if (!IsValid(actual))
            {
                _setPositionApplied = false;
                return null;
            }

            liveWorkArea = MonitorCatalog.GetLiveWorkingArea(monitor);
            if (!TopBarReserveRules.IsWorkAreaReserved(liveWorkArea, actual, _edge))
            {
                _setPositionApplied = false;
                return null;
            }

            _setPositionApplied = true;
            _reservedStrip = actual;
            RaiseExplorerNotified();
        }
        else if (!TopBarReserveRules.IsWorkAreaReserved(liveWorkArea, _reservedStrip, _edge))
        {
            return null;
        }

        return IsValid(_reservedStrip) ? _reservedStrip : null;
    }

    private bool NativeTopTaskbarBlocksReservation(MonitorSnapshot monitor) =>
        _edge == DockEdge.Top && TaskbarEdgeGuard.GetNativeTaskbarLayout(monitor.Bounds)?.Edge == DockEdge.Top;
}
