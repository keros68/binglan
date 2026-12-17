using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    internal Func<MonitorSnapshot, int?>? ResolveBottomAnchor { get; set; }
    internal bool FollowsBottomDock { get; private set; }
    private bool _dockAlignmentQueued;

    protected void SetFollowBottomDock(bool enabled)
    {
        if (!enabled && !FollowsBottomDock) return;
        FollowsBottomDock = enabled;
        // Turning off the option also needs one pass to restore the manual position.
        QueueDockAlignment();
    }

    internal void OnDockPlacementChanged()
    {
        if (FollowsBottomDock) QueueDockAlignment();
    }

    private void QueueDockAlignment()
    {
        if (_dockAlignmentQueued || !IsVisible || _isClosing || IsDraggingOrResizing) return;
        _dockAlignmentQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _dockAlignmentQueued = false;
            if (!_isClosing && IsVisible && !IsDraggingOrResizing && !WindowScreenRecovery.IsLayoutTransitioning())
            {
                ApplyReservedEdges(WindowScreenRecovery.ReservedEdgeTarget);
            }
        });
    }

    // Resizing in settings changes the size at the user's corner, even while a
    // reserved edge holds the visible window somewhere else.
    internal BingLan.Core.Dock.PixelRect? DisplacedFrom(string layout) =>
        IsVisible && WindowState == WindowState.Normal && _displacedLayout == layout ? _displacedFrom : null;

    internal void ApplyReservedEdges(
        Func<BingLan.Core.Dock.PixelRect, BingLan.Core.Dock.PixelRect?> targetFor,
        string? layout = null,
        BingLan.Core.Dock.PixelRect? editedBounds = null)
    {
        if (FollowsBottomDock && IsDraggingOrResizing) return;
        if (!KeepDragOutOfReservedEdges)
        {
            _displacedFrom = null;
            return;
        }

        // A work area can change without moving the window, so centre again here.
        ApplyHorizontalCentering();
        layout ??= WindowScreenRecovery.CurrentLayout();
        if (_displacedFrom is not null && _displacedLayout != layout)
        {
            // Pixel spots of another arrangement mean nothing here.
            _displacedFrom = null;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !IsVisible || WindowState != WindowState.Normal
            || !DockNativeMethods.GetWindowRect(handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        var wanted = editedBounds ?? _displacedFrom ?? current;
        var standardTarget = targetFor.Target is null && targetFor.Method == ReservedEdgeTargetMethod;
        BingLan.Core.Dock.PixelRect? resolvedTarget;
        if (standardTarget && FollowsBottomDock)
        {
            resolvedTarget = WindowScreenRecovery.ReservedEdgeTarget(wanted, ResolveBottomAnchor);
        }
        else if (standardTarget && PreferClampHeightAtBottomEdge)
        {
            resolvedTarget = WindowScreenRecovery.ReservedEdgeTargetClampingBottom(
                wanted,
                MinHeight > 0d ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY) : 1,
                IsWidgetLocked);
        }
        else
        {
            resolvedTarget = targetFor(wanted);
        }
        if (resolvedTarget is not { } target)
        {
            return;
        }

        if (target != current)
        {
            _isApplyingReservedEdges = true;
            try
            {
                var sizeChanged = target.Width != current.Width || target.Height != current.Height;
                var flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate
                    | (sizeChanged ? 0u : NativeMethods.SwpNoSize);
                NativeMethods.SetWindowPos(
                    handle,
                    0,
                    target.Left,
                    target.Top,
                    sizeChanged ? target.Width : 0,
                    sizeChanged ? target.Height : 0,
                    flags);
            }
            finally
            {
                _isApplyingReservedEdges = false;
            }
        }
        _displacedFrom = target == wanted ? null : wanted;
        _displacedTo = target;
        _displacedLayout = _displacedFrom is null ? null : layout;
    }

    // Moves arrive while Windows is still positioning the window, so centre afterwards.
    private void QueueHorizontalCentering()
    {
        if (!_keepHorizontallyCentered || _centeringQueued || _drag is not null)
        {
            return;
        }
        _centeringQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _centeringQueued = false;
            ApplyHorizontalCentering();
        });
    }

    private void ApplyHorizontalCentering()
    {
        if (!_keepHorizontallyCentered || _isClosing || _drag is not null
            || _source is null || _source.IsDisposed || WindowState != WindowState.Normal
            || !DockNativeMethods.GetWindowRect(_source.Handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea || MonitorAt(MonitorCatalog.GetAll(), current) is not { } monitor)
        {
            return;
        }

        var target = SnapRules.CenterHorizontally(current, monitor.WorkingArea);
        if (target != current)
        {
            // The horizontal setting changes the manual X, not the saved Y behind the Dock alignment.
            // SetWindowPos synchronously raises LocationChanged, which normally commits both axes.
            if (FollowsBottomDock && _displacedFrom is { } manual && current == _displacedTo
                && _displacedLayout == WindowScreenRecovery.CurrentLayout())
            {
                _isApplyingReservedEdges = true;
                try
                {
                    if (NativeMethods.SetWindowPos(_source.Handle, 0, target.Left, target.Top, 0, 0,
                        NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate))
                    {
                        _displacedFrom = manual with { Left = target.Left, Right = target.Right };
                        _displacedTo = target;
                    }
                }
                finally { _isApplyingReservedEdges = false; }
                return;
            }
            NativeMethods.SetWindowPos(_source.Handle, 0, target.Left, target.Top, 0, 0,
                NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        }
    }

    // The monitor under the middle of the bounds, or the primary one.
    private static MonitorSnapshot? MonitorAt(
        IReadOnlyList<MonitorSnapshot> monitors, BingLan.Core.Dock.PixelRect bounds)
    {
        var centerX = (bounds.Left + bounds.Right) / 2;
        var centerY = (bounds.Top + bounds.Bottom) / 2;
        return monitors.FirstOrDefault(candidate =>
                candidate.Bounds.ContainsPoint(centerX, centerY))
            ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary);
    }

    private void EnsureTaskbarSafeBounds(bool preferClampHeight = false, bool keepTopFixedOnBottom = false)
    {
        if (!KeepDragOutOfReservedEdges ||
            _source is null ||
            _source.IsDisposed ||
            _isApplyingTaskbarSafeBounds ||
            WindowState != WindowState.Normal)
        {
            return;
        }

        _isApplyingTaskbarSafeBounds = true;
        try
        {
            if (preferClampHeight || PreferClampHeightAtBottomEdge)
            {
                var minHeightPx = MinHeight > 0d
                    ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY)
                    : 1;
                TaskbarEdgeGuard.EnsureWindowBoundsClampingBottom(
                    _source.Handle,
                    minHeightPx,
                    keepTopFixed: keepTopFixedOnBottom || IsWidgetLocked);
            }
            else
            {
                TaskbarEdgeGuard.EnsureWindowBounds(_source.Handle);
            }
        }
        finally
        {
            _isApplyingTaskbarSafeBounds = false;
        }
    }

    /// <summary>
    /// Keeps the card fully inside the work area after the app itself grew it —
    /// switching a card's view or unfolding a folded card extends the window to the
    /// right and bottom, and a card parked near a screen edge would hang past it.
    /// Only moves the card; unlike <see cref="WindowScreenRecovery.EnsureOnScreen"/>
    /// it does not accept a partly visible card. Callers dispatch this after layout,
    /// when the native rectangle reflects the new size.
    /// </summary>
    internal void EnsureFullyOnScreen()
    {
        if (!IsLoaded ||
            _source is null ||
            _source.IsDisposed ||
            WindowState != WindowState.Normal ||
            !DockNativeMethods.GetWindowRect(_source.Handle, out var native))
        {
            return;
        }

        var current = new BingLan.Core.Dock.PixelRect(native.Left, native.Top, native.Right, native.Bottom);
        if (!current.HasArea)
        {
            return;
        }

        var centerX = (current.Left + current.Right) / 2;
        var centerY = (current.Top + current.Bottom) / 2;
        BingLan.Core.Dock.PixelRect work;
        if (MonitorIdentityResolver.ResolveOverrideForTests is { } overrideResolver)
        {
            var overrideMonitors = overrideResolver();
            if (overrideMonitors.Count == 0)
            {
                return;
            }

            var monitor = overrideMonitors.FirstOrDefault(candidate =>
                    candidate.Bounds.ContainsPoint(centerX, centerY))
                ?? overrideMonitors.FirstOrDefault(candidate => candidate.IsPrimary)
                ?? overrideMonitors[0];
            work = monitor.WorkingArea;
        }
        else
        {
            var monitors = MonitorCatalog.GetAll();
            if (monitors.Count == 0)
            {
                return;
            }

            var monitor = monitors.FirstOrDefault(candidate =>
                    candidate.Bounds.ContainsPoint(centerX, centerY))
                ?? monitors.FirstOrDefault(candidate => candidate.IsPrimary)
                ?? monitors[0];
            work = PreferClampHeightAtBottomEdge
                ? TaskbarEdgeGuard.AvoidNativeTaskbar(monitor.WorkingArea, monitor.Bounds)
                : monitor.WorkingArea;
        }
        var minHeightPx = MinHeight > 0d
            ? (int)Math.Ceiling(MinHeight * VisualTreeHelper.GetDpi(this).DpiScaleY)
            : 1;
        var fitted = BingLan.Core.Dock.PlacementResolver.FitExpandedWithinWorkArea(
            current,
            work,
            minHeightPx,
            anchorTop: PreferClampHeightAtBottomEdge,
            isLocked: IsWidgetLocked);
        if (fitted == current)
        {
            return;
        }

        var sizeChanged = fitted.Width != current.Width || fitted.Height != current.Height;
        var flags = NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate
            | (sizeChanged ? 0u : NativeMethods.SwpNoSize);
        NativeMethods.SetWindowPos(
            _source.Handle,
            0,
            fitted.Left,
            fitted.Top,
            sizeChanged ? fitted.Width : 0,
            sizeChanged ? fitted.Height : 0,
            flags);
    }
}
