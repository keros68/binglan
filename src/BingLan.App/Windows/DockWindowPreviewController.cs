using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using Point = System.Windows.Point;
using Window = System.Windows.Window;

namespace BingLan.App.Windows;

/// <summary>
/// Coordinates hover timing, zero-delay adjacent icon switching, dynamic bridge hit-testing,
/// tooltip suppression, and single-host preview lifetime for one Dock window.
/// </summary>
internal sealed class DockWindowPreviewController : IDisposable
{
    private static readonly TimeSpan WatchInterval = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan LeaveGrace = TimeSpan.FromMilliseconds(DockPreviewRules.LeaveGraceDelayMs);

    private readonly Window _ownerDock;
    private readonly Func<UIElement, bool> _isEnabled;
    private readonly Func<UIElement, DockItem?> _resolveItem;
    private readonly Func<DockItem, string> _resolveDisplayName;
    private readonly Func<DockEdge> _edge;
    private readonly Func<PixelRect> _dockStripBounds;
    private readonly Func<int> _magnificationOverflowPx;
    private readonly Func<PixelRect> _workArea;
    private readonly Func<double> _dpiScale;
    private readonly Func<bool> _isDarkSurface;
    private readonly Func<bool> _isFrostedGlass;
    private readonly Action<TrackedWindow, UIElement?> _activateWindow;
    private readonly Func<TrackedWindow, UIElement?, bool> _closeWindow;

    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _watchTimer;

    private DockWindowPreviewWindow? _window;
    private UIElement? _pendingAnchor;
    private UIElement? _activeAnchor;
    private UIElement? _toolTipSuppressed;
    private bool _toolTipWasEnabled;
    private (nint Handle, uint ProcessId)[] _activeHandles = [];
    private DateTimeOffset _lastPointerInside;
    private int _watchTick;
    private int _fastRefreshTicks;
    private bool _watchingInput;
    private bool _switchOnly;
    private bool _fileDrag;
    private readonly DockDragHoverState _fileDragHover = new();
    private bool _disposed;

    internal DockWindowPreviewController(
        Window ownerDock,
        Func<UIElement, bool> isEnabled,
        Func<UIElement, DockItem?> resolveItem,
        Func<DockItem, string> resolveDisplayName,
        Func<DockEdge> edge,
        Func<PixelRect> dockStripBounds,
        Func<int> magnificationOverflowPx,
        Func<PixelRect> workArea,
        Func<double> dpiScale,
        Func<bool> isDarkSurface,
        Func<bool> isFrostedGlass,
        Action<TrackedWindow, UIElement?> activateWindow,
        Func<TrackedWindow, UIElement?, bool> closeWindow)
    {
        _ownerDock = ownerDock;
        _isEnabled = isEnabled;
        _resolveItem = resolveItem;
        _resolveDisplayName = resolveDisplayName;
        _edge = edge;
        _dockStripBounds = dockStripBounds;
        _magnificationOverflowPx = magnificationOverflowPx;
        _workArea = workArea;
        _dpiScale = dpiScale;
        _isDarkSurface = isDarkSurface;
        _isFrostedGlass = isFrostedGlass;
        _activateWindow = activateWindow;
        _closeWindow = closeWindow;

        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input, ownerDock.Dispatcher);
        _hoverTimer.Tick += (_, _) => ShowPendingAnchor();
        _hoverTimer.Stop();

        _watchTimer = new DispatcherTimer(WatchInterval, DispatcherPriority.Background, (_, _) => OnWatchTick(), ownerDock.Dispatcher);
        _watchTimer.Stop();
    }

    internal bool IsOpen => _window is { IsShowing: true };

    internal bool IsActive => IsOpen || _pendingAnchor is not null;
    internal bool IsFileDrag => _fileDrag && IsOpen;

    internal bool ShowForFileDrag(UIElement anchor)
    {
        if (_disposed || !_ownerDock.IsVisible || !_isEnabled(anchor)) return false;
        if (_fileDrag && ReferenceEquals(_activeAnchor, anchor) && IsOpen) return true;
        if (_resolveItem(anchor)?.Group is not { } group
            || group.Windows.Where(WindowCommandService.IsLiveFocusWindow).Take(2).Count() < 2)
        {
            return false;
        }
        Close();
        _fileDrag = true;
        _pendingAnchor = anchor;
        ShowPendingAnchor(explicitRequest: true);
        return IsFileDrag;
    }

    internal void EndFileDrag(UIElement? keepAnchor = null)
    {
        if (_fileDrag && (keepAnchor is null || !ReferenceEquals(keepAnchor, _activeAnchor))) Close();
    }

    internal PixelRect PreviewBoundsPx => _window?.CurrentBoundsPx ?? default;

    internal bool ContainsScreenPoint(int x, int y)
    {
        if (!IsOpen)
        {
            return false;
        }

        var previewPx = PreviewBoundsPx;
        if (!previewPx.HasArea)
        {
            return false;
        }

        return DockPreviewRules.IsPointerInsidePreviewZone(
            x,
            y,
            _edge(),
            _dockStripBounds(),
            previewPx);
    }

    internal void Hover(UIElement anchor)
    {
        if (_fileDrag || _disposed || !_ownerDock.IsVisible || !_isEnabled(anchor))
        {
            return;
        }

        var item = _resolveItem(anchor);
        if (item?.Group?.Windows.Count is not > 0)
        {
            return;
        }

        // Re-entering the same anchor while its preview is already open must not rebuild.
        if (ReferenceEquals(_activeAnchor, anchor) && IsOpen)
        {
            _pendingAnchor = null;
            _hoverTimer.Stop();
            _lastPointerInside = DateTimeOffset.UtcNow;
            return;
        }

        if (ReferenceEquals(_pendingAnchor, anchor) && _hoverTimer.IsEnabled)
        {
            return;
        }

        SuppressToolTip(anchor);
        _pendingAnchor = anchor;
        _hoverTimer.Stop();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(DockPreviewRules.ResolveHoverDelayMs(IsOpen));
        _hoverTimer.Start();
    }

    internal bool Toggle(UIElement anchor)
    {
        var dismiss = ReferenceEquals(_activeAnchor, anchor) && IsOpen;
        Close();
        if (dismiss) return true;
        _pendingAnchor = anchor;
        ShowPendingAnchor(explicitRequest: true);
        return IsOpen;
    }

    internal void HoverNonPreviewAnchor()
    {
        if (_disposed)
        {
            return;
        }

        _pendingAnchor = null;
        _hoverTimer.Stop();
        if (!IsOpen)
        {
            RestoreToolTip();
        }
    }

    internal void Refresh()
    {
        if (_disposed || !IsOpen || _window is { IsMovingWindow: true })
        {
            return;
        }

        if (!_ownerDock.IsVisible || _activeAnchor is null || !_activeAnchor.IsVisible || !_isEnabled(_activeAnchor))
        {
            Close();
            return;
        }

        var item = _resolveItem(_activeAnchor);
        if (item?.Group?.Windows.Count is not > 0)
        {
            Close();
            return;
        }

        var liveWindows = LiveWindows(item.Group, _switchOnly && !_fileDrag);
        if (!DockPreviewRules.ShouldKeepPreviewOpenAfterClose(liveWindows.Length))
        {
            Close();
            return;
        }

        var nextHandles = liveWindows.Select(window => (window.Handle, window.ProcessId)).ToArray();
        if (!nextHandles.SequenceEqual(_activeHandles))
        {
            if (_window is { HasActivePointerPress: true })
            {
                _fastRefreshTicks = Math.Max(_fastRefreshTicks, 2);
                return;
            }
            PresentAnchor(_activeAnchor, item, liveWindows);
        }
    }

    internal void Close()
    {
        _hoverTimer.Stop();
        _watchTimer.Stop();
        _pendingAnchor = null;
        _activeAnchor = null;
        _activeHandles = [];
        _switchOnly = false;
        _fileDrag = false;
        _fileDragHover.Clear();
        _fastRefreshTicks = 0;
        DetachInputHook();
        _window?.HidePreview();
        RestoreToolTip();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Close();
        _window?.DestroyPreview();
        _window = null;
    }

    private void ShowPendingAnchor(bool explicitRequest = false)
    {
        _hoverTimer.Stop();
        var anchor = _pendingAnchor;
        _pendingAnchor = null;
        if (_disposed || anchor is null || !_isEnabled(anchor) || !_ownerDock.IsVisible || !anchor.IsVisible)
        {
            if (!IsOpen)
            {
                RestoreToolTip();
            }
            return;
        }

        if (!explicitRequest && !IsPointerOverAnchor(anchor))
        {
            if (!IsOpen)
            {
                RestoreToolTip();
            }
            return;
        }

        var item = _resolveItem(anchor);
        if (item?.Group?.Windows.Count is not > 0)
        {
            if (!IsOpen)
            {
                RestoreToolTip();
            }
            return;
        }

        var liveWindows = LiveWindows(item.Group, explicitRequest && !_fileDrag);
        if (!DockPreviewRules.ShouldKeepPreviewOpenAfterClose(liveWindows.Length))
        {
            Close();
            return;
        }

        _switchOnly = explicitRequest;
        PresentAnchor(anchor, item, liveWindows);
    }

    // Recent windows are freshly validated before applying the six-window limit in ResolvePreviewItem.
    private static TrackedWindow[] LiveWindows(WindowGroup group, bool recent) =>
        recent && group.Windows is TrackedWindow[] selected
            ? selected
            : group.Windows.Where(WindowCommandService.IsLiveFocusWindow).ToArray();

    private void PresentAnchor(UIElement anchor, DockItem item, TrackedWindow[] liveWindows)
    {
        var dockStripPx = _dockStripBounds();
        if (!dockStripPx.HasArea)
        {
            Close();
            return;
        }

        var dpiScale = _dpiScale();
        var workAreaPx = _workArea();
        if (!workAreaPx.HasArea)
        {
            workAreaPx = dockStripPx;
        }

        Point anchorScreenCenter;
        try
        {
            anchorScreenCenter = anchor.PointToScreen(
                new Point(anchor.RenderSize.Width * 0.5d, anchor.RenderSize.Height * 0.5d));
        }
        catch (InvalidOperationException)
        {
            Close();
            return;
        }

        _window ??= new DockWindowPreviewWindow(
            _ownerDock,
            OnWindowSelected,
            OnWindowCloseRequested,
            Close);

        SuppressToolTip(anchor);
        _activeAnchor = anchor;
        _activeHandles = liveWindows.Select(window => (window.Handle, window.ProcessId)).ToArray();
        _lastPointerInside = DateTimeOffset.UtcNow;
        _watchTick = 0;

        _window.ShowPreview(
            item,
            _resolveDisplayName(item),
            liveWindows,
            _edge(),
            dockStripPx,
            _magnificationOverflowPx(),
            (int)Math.Round(anchorScreenCenter.X),
            (int)Math.Round(anchorScreenCenter.Y),
            workAreaPx,
            dpiScale,
            _isDarkSurface(),
            _isFrostedGlass(),
            allowClose: !_switchOnly);

        if (_window.IsShowing)
        {
            AttachInputHook();
            if (!_watchTimer.IsEnabled)
            {
                _watchTimer.Start();
            }
        }
        else
        {
            Close();
        }
    }

    private void OnWindowSelected(TrackedWindow window)
    {
        if (_fileDrag) return;
        var anchor = _activeAnchor;
        Close();
        _activateWindow(window, anchor);
    }

    private void OnWindowCloseRequested(TrackedWindow window)
    {
        if (_disposed || !IsOpen || _switchOnly)
        {
            return;
        }

        _lastPointerInside = DateTimeOffset.UtcNow;
        var anchor = _activeAnchor;
        if (_closeWindow(window, anchor))
        {
            _fastRefreshTicks = DockPreviewRules.FastRefreshTicksAfterClose;
            Refresh();
        }
    }

    private void OnWatchTick()
    {
        if (_window is { IsMovingWindow: true }) return;
        if (_disposed || !IsOpen)
        {
            _watchTimer.Stop();
            return;
        }

        if (!_ownerDock.IsVisible || _activeAnchor is null || !_activeAnchor.IsVisible || !_isEnabled(_activeAnchor))
        {
            Close();
            return;
        }

        if (_fileDrag)
        {
            if (!ShellSurfaceNativeMethods.IsAnyMouseButtonPressed())
            {
                Close();
                return;
            }
            var target = _window?.FileDragTarget();
            var key = target is null ? null : $"{target.Handle}:{target.ProcessId}";
            if (_fileDragHover.Hover(key, target is not null, DateTimeOffset.UtcNow)
                && target is not null)
            {
                // Keep the OLE drag alive. The destination application receives the drop.
                WindowCommandService.RaiseForDrag(target);
                Close();
                return;
            }
        }

        if (IsPointerInActiveZone())
        {
            _lastPointerInside = DateTimeOffset.UtcNow;
        }
        else if (DateTimeOffset.UtcNow - _lastPointerInside >= LeaveGrace)
        {
            Close();
            return;
        }

        if (_fastRefreshTicks > 0)
        {
            _fastRefreshTicks--;
            Refresh();
        }
        else if ((++_watchTick % 8) == 0)
        {
            Refresh();
        }
    }

    private bool IsPointerInActiveZone()
    {
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return true;
        }

        var dockStripPx = _dockStripBounds();
        var previewPx = PreviewBoundsPx;
        if (DockPreviewRules.IsPointerInsidePreviewZone(cursor.X, cursor.Y, _edge(), dockStripPx, previewPx))
        {
            return true;
        }

        // Also include the full Dock window rect (e.g. magnification headroom) so moving
        // inside a magnified icon never counts as leaving.
        var ownerHandle = new WindowInteropHelper(_ownerDock).Handle;
        if (ownerHandle != 0 && DockNativeMethods.GetWindowRect(ownerHandle, out var ownerRect))
        {
            var ownerPx = new PixelRect(ownerRect.Left, ownerRect.Top, ownerRect.Right, ownerRect.Bottom);
            if (DockPreviewRules.ContainsPoint(ownerPx, cursor.X, cursor.Y))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPointerOverAnchor(UIElement anchor)
    {
        if (!anchor.IsVisible)
        {
            return false;
        }
        if (anchor.IsMouseOver)
        {
            return true;
        }
        if (!DockNativeMethods.GetCursorPos(out var cursor))
        {
            return false;
        }

        try
        {
            var topLeft = anchor.PointToScreen(new Point(0, 0));
            var bottomRight = anchor.PointToScreen(new Point(anchor.RenderSize.Width, anchor.RenderSize.Height));
            var rect = new PixelRect(
                (int)Math.Floor(Math.Min(topLeft.X, bottomRight.X)),
                (int)Math.Floor(Math.Min(topLeft.Y, bottomRight.Y)),
                (int)Math.Ceiling(Math.Max(topLeft.X, bottomRight.X)),
                (int)Math.Ceiling(Math.Max(topLeft.Y, bottomRight.Y)));
            return DockPreviewRules.ContainsPoint(rect, cursor.X, cursor.Y);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void SuppressToolTip(UIElement anchor)
    {
        if (ReferenceEquals(_toolTipSuppressed, anchor))
        {
            return;
        }

        RestoreToolTip();
        _toolTipSuppressed = anchor;
        _toolTipWasEnabled = ToolTipService.GetIsEnabled(anchor);
        ToolTipService.SetIsEnabled(anchor, false);
    }

    private void RestoreToolTip()
    {
        if (_toolTipSuppressed is null)
        {
            return;
        }

        ToolTipService.SetIsEnabled(_toolTipSuppressed, _toolTipWasEnabled);
        _toolTipSuppressed = null;
        _toolTipWasEnabled = false;
    }

    private void AttachInputHook()
    {
        if (_watchingInput)
        {
            return;
        }

        InputManager.Current.PreProcessInput += OnPreProcessInput;
        _watchingInput = true;
    }

    private void DetachInputHook()
    {
        if (!_watchingInput)
        {
            return;
        }

        InputManager.Current.PreProcessInput -= OnPreProcessInput;
        _watchingInput = false;
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (IsOpen && e.StagingItem.Input is KeyEventArgs { Key: Key.Escape, IsDown: true })
        {
            Close();
        }
    }
}
