using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    /// <summary>
    /// Starts following the pointer from a press at this screen position, in pixels: the
    /// card moves, or with edges given, those edges follow the pointer and the card resizes.
    /// </summary>
    internal bool BeginDrag(int cursorX, int cursorY, ResizeEdges edges = ResizeEdges.None)
    {
        if (IsWidgetLocked || _source is null || _source.IsDisposed ||
            !DockNativeMethods.GetWindowRect(_source.Handle, out var bounds))
        {
            return false;
        }

        var startBounds = new BingLan.Core.Dock.PixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        LastDragStartBounds = startBounds;
        _drag = new DragState(
            cursorX,
            cursorY,
            startBounds,
            edges);
        return true;
    }

    /// <summary>
    /// Moves the card with the pointer, snapped to nearby cards and the work area and kept
    /// off an auto-hidden taskbar edge. Small jitters before the drag starts are ignored.
    /// </summary>
    internal void DragTo(int cursorX, int cursorY)
    {
        if (_drag is not { } drag || _source is null || _source.IsDisposed)
        {
            return;
        }

        var dx = cursorX - drag.CursorX;
        var dy = cursorY - drag.CursorY;
        if (!drag.Moving)
        {
            if (Math.Abs(dx) < DragStartPixels && Math.Abs(dy) < DragStartPixels)
            {
                return;
            }
            drag.Moving = true;
            if (drag.Edges == ResizeEdges.None)
            {
                EnableDragBitmapCache();
                BeginMoveSession();
            }
        }

        if (drag.Edges != ResizeEdges.None)
        {
            ResizeTo(drag, dx, dy);
            return;
        }

        var proposedLeft = drag.Start.Left + dx;
        var proposedTop = drag.Start.Top + dy;
        var width = drag.Start.Width;
        var height = drag.Start.Height;
        if (DockNativeMethods.GetWindowRect(_source.Handle, out var liveBounds)
            && liveBounds.Right > liveBounds.Left
            && liveBounds.Bottom > liveBounds.Top)
        {
            width = liveBounds.Right - liveBounds.Left;
            height = liveBounds.Bottom - liveBounds.Top;
        }

        var proposed = new BingLan.Core.Dock.PixelRect(
            proposedLeft,
            proposedTop,
            proposedLeft + width,
            proposedTop + height);
        var snapped = Snap(proposed);
        var target = new TaskbarEdgeGuard.PixelRect
        {
            Left = snapped.Left,
            Top = snapped.Top,
            Right = snapped.Right,
            Bottom = snapped.Bottom
        };
        DragPointerBounds = new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom);
        TaskbarEdgeGuard.ConstrainRect(ref target);
        if (KeepDragOutOfReservedEdges && _moveSession is { } moveSession)
        {
            var kept = BingLan.Core.Dock.PlacementResolver.KeepDragOutOfReservedEdges(
                new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom),
                moveSession.Areas);
            target = new TaskbarEdgeGuard.PixelRect
            {
                Left = kept.Left,
                Top = kept.Top,
                Right = kept.Right,
                Bottom = kept.Bottom
            };
        }
        NativeMethods.SetWindowPos(
            _source.Handle,
            0,
            target.Left,
            target.Top,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        OnDragMoved(
            new BingLan.Core.Dock.PixelRect(target.Left, target.Top, target.Right, target.Bottom),
            (Keyboard.Modifiers & ModifierKeys.Alt) != 0);
    }

    // Moves the dragged edges with the pointer, never below the card's minimum size; the
    // opposite edges stay where they are.
    private void ResizeTo(DragState drag, int dx, int dy)
    {
        var scale = VisualTreeHelper.GetDpi(this);
        var minimumWidth = (int)Math.Ceiling(MinWidth * scale.DpiScaleX);
        var minimumHeight = (int)Math.Ceiling(MinHeight * scale.DpiScaleY);
        var start = drag.Start;
        var left = start.Left;
        var top = start.Top;
        var right = start.Right;
        var bottom = start.Bottom;
        if (drag.Edges.HasFlag(ResizeEdges.Left) || drag.Edges.HasFlag(ResizeEdges.Right))
        {
            _savedWidthBelowMin = null;
        }
        if (drag.Edges.HasFlag(ResizeEdges.Top) || drag.Edges.HasFlag(ResizeEdges.Bottom))
        {
            _savedHeightBelowMin = null;
        }
        if (drag.Edges.HasFlag(ResizeEdges.Left))
        {
            left = Math.Min(start.Left + dx, right - minimumWidth);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Right))
        {
            right = Math.Max(start.Right + dx, left + minimumWidth);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Top))
        {
            top = Math.Min(start.Top + dy, bottom - minimumHeight);
        }
        if (drag.Edges.HasFlag(ResizeEdges.Bottom))
        {
            bottom = Math.Max(start.Bottom + dy, top + minimumHeight);
            if (!drag.Edges.HasFlag(ResizeEdges.Top))
            {
                var anchor = new TaskbarEdgeGuard.PixelRect
                {
                    Left = start.Left,
                    Top = start.Top,
                    Right = start.Right,
                    Bottom = start.Bottom
                };
                if (TaskbarEdgeGuard.GetBottomResizeLimit(anchor, includeReservedWorkArea: PreferClampHeightAtBottomEdge) is { } bottomLimit
                    && bottom > bottomLimit)
                {
                    bottom = Math.Max(top + minimumHeight, bottomLimit);
                }
            }
        }
        NativeMethods.SetWindowPos(
            _source!.Handle,
            0,
            left,
            top,
            right - left,
            bottom - top,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    internal void EndDrag(bool committed = false)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        _drag = null;
        Cursor = null;
        var wasMoving = drag.Moving && drag.Edges == ResizeEdges.None;
        var altHeld = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (drag.Moving)
        {
            _moveSession = null;
            TaskbarEdgeGuard.EndMove();
            SnapGuideOverlay.HideGuides();
            SnapGridOverlay.HideGrid();
            EnsureTaskbarSafeBounds(
                preferClampHeight: drag.Edges != ResizeEdges.None,
                keepTopFixedOnBottom: drag.Edges.HasFlag(ResizeEdges.Bottom) && !drag.Edges.HasFlag(ResizeEdges.Top));
        }
        if (_placementChangedDuringDrag)
        {
            _placementChangedDuringDrag = false;
            if (IsLoaded)
            {
                WidgetChanged?.Invoke(this);
            }
        }
        if (drag.Moving && drag.Edges != ResizeEdges.None)
        {
            OnResizeEnded();
        }
        OnDragMoveEnded(wasMoving && committed, altHeld);
        if (committed && drag.Moving && drag.StartLayout.Length > 0
            && WindowScreenRecovery.IsLayoutTransitioning() && drag.StartLayout == WindowScreenRecovery.CurrentLayout())
        {
            PlacementCommittedDuringRecovery?.Invoke(this, drag.StartLayout);
        }
        QueueHorizontalCentering();
        ScheduleDragBitmapCacheRelease();
        OnDragEnded();
        DragPointerBounds = null;
    }

    protected virtual void OnResizeEnded()
    {
    }

    // Moving a transparent window under software rendering redraws it on every step; enabling
    // BitmapCache only during active drags preserves drag smoothness while freeing the duplicate
    // offscreen pixel surface once the card comes to rest.
    private void EnableDragBitmapCache()
    {
        _dragCacheReleaseTimer?.Stop();
        if (!IsBodyCacheInUse && Content is UIElement content && content.CacheMode is null)
        {
            content.CacheMode = new System.Windows.Media.BitmapCache { SnapsToDevicePixels = true };
        }
    }

    private void ScheduleDragBitmapCacheRelease()
    {
        if (IsBodyCacheInUse || Content is not UIElement { CacheMode: not null })
        {
            return;
        }

        if (_dragCacheReleaseTimer is null)
        {
            _dragCacheReleaseTimer = new DispatcherTimer(
                DragBitmapCacheReleaseDelay,
                DispatcherPriority.Background,
                (_, _) =>
                {
                    _dragCacheReleaseTimer?.Stop();
                    if (_drag is null && !IsBodyCacheInUse && Content is UIElement content)
                    {
                        content.CacheMode = null;
                    }
                },
                Dispatcher);
        }

        _dragCacheReleaseTimer.Stop();
        _dragCacheReleaseTimer.Start();
    }

    private void ReleaseDragBitmapCacheImmediately()
    {
        _dragCacheReleaseTimer?.Stop();
        _dragCacheReleaseTimer = null;
        if (!IsBodyCacheInUse && Content is UIElement content)
        {
            content.CacheMode = null;
        }
    }

    // Snaps a proposed position to nearby cards and the work area and shows the matching
    // guides, or to the desktop grid while grid alignment is on. Holding Alt moves freely.
    private BingLan.Core.Dock.PixelRect Snap(BingLan.Core.Dock.PixelRect moving)
    {
        _moveSession ??= CreateMoveSession();
        var session = _moveSession;
        var monitor = MonitorAt(session.Monitors, moving);
        if (_keepHorizontallyCentered && monitor is not null)
        {
            moving = SnapRules.CenterHorizontally(moving, monitor.WorkingArea);
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            SnapGuideOverlay.HideGuides();
            SnapGridOverlay.HideGrid();
            return moving;
        }

        if (monitor is null)
        {
            return moving;
        }

        var scale = monitor.Dpi / 96d;
        if (GridSnapEnabled)
        {
            var cell = (int)Math.Round(DesktopStyleRules.GridCellDip * scale);
            SnapGridOverlay.ShowGrid(monitor, cell);
            var onGrid = SnapRules.SnapToGrid(moving, monitor.WorkingArea.Left, monitor.WorkingArea.Top, cell);
            return _keepHorizontallyCentered
                ? SnapRules.CenterHorizontally(onGrid, monitor.WorkingArea)
                : onGrid;
        }

        var result = SnapRules.Snap(
            moving,
            session.Others,
            monitor.WorkingArea,
            threshold: (int)Math.Round(SnapThresholdDip * scale),
            gap: (int)Math.Round(CardSpacingDip * scale),
            reach: (int)Math.Round(SnapReachDip * scale));
        SnapGuideOverlay.ShowGuides(monitor, result.Guides);
        return result.Bounds;
    }
}
