using System.Windows;
using System.Windows.Input;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Button = System.Windows.Controls.Button;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (!_pressDrag.HasPress)
        {
            return;
        }
        var position = e.GetPosition(this);
        if (_pressDrag.TryStart(
                sender,
                position.X,
                position.Y,
                e.LeftButton == MouseButtonState.Pressed,
                SystemParameters.MinimumHorizontalDragDistance,
                SystemParameters.MinimumVerticalDragDistance) is not { } dragged)
        {
            return;
        }

        _dragging = true;
        try
        {
            var data = dragged.Pinned is { } pinned
                ? new DataObject(PinDragFormat, DockPinRules.IdentityKey(pinned))
                : new DataObject(RunningDragFormat, dragged.Key);
            if (dragged.IsPinned && dragged.IsInRunningSection)
            {
                data.SetData(RunningPinDragFormat, true);
            }
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        finally
        {
            _dragging = false;
        }
    }

    private void OnSurfaceDragOver(object sender, DragEventArgs e)
    {
        ClearDragTargetVisual();
        ClearPinDragIndicator();
        _dragHover.Clear();

        if (e.Data.GetDataPresent(PinDragFormat) || e.Data.GetDataPresent(RunningDragFormat))
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Move) != 0 && CanPlacePinDrag(e.Data, null)
                ? DragDropEffects.Move
                : DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) || DockShortcuts.HasShellItemDrop(e.Data))
        {
            _externalDragActive = true;
            if (!_dragHoverTimer.IsEnabled)
            {
                _dragHoverTimer.Start();
            }
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0
                ? DragDropEffects.Link
                : DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnItemDragOver(DockButtonParts parts, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(PinDragFormat) || e.Data.GetDataPresent(RunningDragFormat))
        {
            ClearDragTargetVisual();
            _dragHover.Clear();
            var canMove = (e.AllowedEffects & DragDropEffects.Move) != 0 && CanPlacePinDrag(e.Data, parts.Button.Item);
            e.Effects = canMove ? DragDropEffects.Move : DragDropEffects.None;
            if (canMove && parts.Button.Item is DockItem { IsInRunningSection: false })
            {
                var pos = e.GetPosition(parts.Button);
                var afterHalf = IsVertical
                    ? pos.Y >= parts.Button.ActualHeight * 0.5d
                    : pos.X >= parts.Button.ActualWidth * 0.5d;
                SetPinDragIndicator(parts, afterHalf);
            }
            else
            {
                ClearPinDragIndicator();
            }
            e.Handled = true;
            return;
        }

        ClearPinDragIndicator();

        if (parts.Button.Item is not DockItem current
            || e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] { Length: > 0 } files)
        {
            OnSurfaceDragOver(parts.Button, e);
            return;
        }

        _externalDragActive = true;
        if (!_dragHoverTimer.IsEnabled)
        {
            _dragHoverTimer.Start();
        }

        var inspection = InspectDragPathsAsync(files);
        // Accept a quick copy-only drop while the first disk read is pending. The
        // drop awaits the real classification before opening files or pinning paths.
        var opensWithApp = inspection.IsCompletedSuccessfully
            ? DockFileDropRules.Decide(current, inspection.Result) == DockFileDropAction.OpenWithApp
            : files.Length > 0 && DockFileDropRules.CanOpenFiles(current);
        if (opensWithApp)
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0
                ? DragDropEffects.Copy
                : e.AllowedEffects & DragDropEffects.Link;
            SetDragTargetVisual(parts, opensWithApp: true);
        }
        else
        {
            e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0
                ? DragDropEffects.Link
                : DragDropEffects.None;
            SetDragTargetVisual(parts, opensWithApp: false);
        }

        TryHoverRaise(current);
        e.Handled = true;
    }

    private void OnSurfaceDragLeave(object sender, DragEventArgs e)
    {
        if (!IsCursorInsideDockOrDragPreview())
        {
            EndExternalDrag();
        }
        else if (_externalDragActive && !_windowPreview.IsFileDrag)
        {
            // OLE also sends DragLeave on Escape while the mouse button can still be down.
            // Do not let the timer raise a stale target. A new DragOver will rearm it.
            _dragHover.Clear();
            ClearDragTargetVisual();
        }
    }

    private void OnDragHoverTick()
    {
        if (_closing
            || !IsVisible
            || !ShellSurfaceNativeMethods.IsAnyMouseButtonPressed()
            || !IsCursorInsideDockOrDragPreview())
        {
            EndExternalDrag();
            return;
        }

        if (IsCursorInsideDockWindow() && _hoveredDragParts?.Button.Item is DockItem item)
        {
            TryHoverRaise(item);
        }
    }

    private void TryHoverRaise(DockItem item)
    {
        if (_dragHover.Hover(item.Key, item.Group is not null, DateTimeOffset.UtcNow)
            && item.Group is { } group)
        {
            if (group.Windows.Count > 1 && _hoveredDragParts is { } parts
                && _windowPreview.ShowForFileDrag(parts.Button))
            {
                return;
            }
            WindowCommandService.RaiseForDrag(group);
        }
    }

    private Task<IReadOnlyList<DroppedPathInfo>> InspectDragPathsAsync(string[] paths)
    {
        if (_cachedDragInfoTask is not null && _cachedDragPaths is not null
            && _cachedDragPaths.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return _cachedDragInfoTask;
        }

        _cachedDragPaths = paths.ToArray();
        _cachedDragInfoTask = DockShortcuts.InspectDroppedPathsAsync(_cachedDragPaths);
        return _cachedDragInfoTask;
    }

    private void SetDragTargetVisual(DockButtonParts parts, bool opensWithApp)
    {
        if (ReferenceEquals(_hoveredDragParts, parts) && _hoveredDragOpensWithApp == opensWithApp)
        {
            return;
        }

        _windowPreview.EndFileDrag(keepAnchor: parts.Button);
        ClearDragTargetVisual();
        _hoveredDragParts = parts;
        _hoveredDragOpensWithApp = opensWithApp;
        if (!opensWithApp)
        {
            return;
        }

        Zoom(parts.IconScale, DesktopStyleRules.HoverZoom(Motion, SystemParameters.ClientAreaAnimation));
        parts.Button.SetResourceReference(Button.BackgroundProperty, "WidgetTileHoverBrush");
        parts.Button.SetResourceReference(Button.BorderBrushProperty, "DockActiveDotBrush");
    }

    private void ClearDragTargetVisual()
    {
        if (_hoveredDragParts is null)
        {
            return;
        }

        if (_hoveredDragOpensWithApp)
        {
            Zoom(_hoveredDragParts.IconScale, 1);
            _hoveredDragParts.Button.ClearValue(Button.BackgroundProperty);
            _hoveredDragParts.Button.ClearValue(Button.BorderBrushProperty);
        }
        _hoveredDragParts = null;
        _hoveredDragOpensWithApp = false;
    }

    private void SetPinDragIndicator(DockButtonParts parts, bool afterHalf)
    {
        if (ReferenceEquals(_pinDragIndicatorParts, parts) && _pinDragIndicatorAfter == afterHalf)
        {
            return;
        }

        ClearPinDragIndicator();
        _pinDragIndicatorParts = parts;
        _pinDragIndicatorAfter = afterHalf;
        // Total edge thickness stays 2px (same as default 1+1) so the indicator never shifts layout.
        parts.Button.BorderThickness = IsVertical
            ? (afterHalf ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0))
            : (afterHalf ? new Thickness(0, 0, 2, 0) : new Thickness(2, 0, 0, 0));
        parts.Button.SetResourceReference(Button.BorderBrushProperty, "DockActiveDotBrush");
    }

    private void ClearPinDragIndicator()
    {
        if (_pinDragIndicatorParts is null)
        {
            return;
        }

        _pinDragIndicatorParts.Button.ClearValue(Button.BorderThicknessProperty);
        _pinDragIndicatorParts.Button.ClearValue(Button.BorderBrushProperty);
        _pinDragIndicatorParts = null;
        _pinDragIndicatorAfter = false;
    }

    private void EndExternalDrag()
    {
        _windowPreview.EndFileDrag();
        _externalDragActive = false;
        _dragHoverTimer.Stop();
        _dragHover.Clear();
        ClearDragTargetVisual();
        ClearPinDragIndicator();
        _cachedDragPaths = null;
        _cachedDragInfoTask = null;
    }

    private bool IsCursorInsideDockWindow()
    {
        if (_handle == 0 || !IsVisible)
        {
            return false;
        }

        return DockNativeMethods.GetCursorPos(out var cursor)
            && DockNativeMethods.GetWindowRect(_handle, out var rect)
            && rect.ContainsPoint(cursor.X, cursor.Y);
    }

    private bool IsCursorInsideDockOrDragPreview() => IsCursorInsideDockWindow()
        || (_windowPreview.IsFileDrag && DockNativeMethods.GetCursorPos(out var cursor)
            && _windowPreview.ContainsScreenPoint(cursor.X, cursor.Y));

    private async Task OpenFilesWithItemAsync(DockItem item, IReadOnlyList<DroppedPathInfo> paths) =>
        Report(await WindowCommandService.OpenFilesAsync(item, DisplayNameOf(item), paths));

    private async void OnItemDrop(DockButtonParts parts, DockItem target, DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Handled = true;
            var inspection = InspectDragPathsAsync(files);
            EndExternalDrag();
            var infos = await inspection;
            if (_closing)
            {
                return;
            }
            if (DockFileDropRules.Decide(target, infos) == DockFileDropAction.OpenWithApp)
            {
                await OpenFilesWithItemAsync(target, infos);
            }
            else
            {
                await PinFilesAsync(files);
            }
            return;
        }

        var pos = e.GetPosition(parts.Button);
        var pointerAxis = IsVertical ? pos.Y : pos.X;
        var itemLength = IsVertical ? parts.Button.ActualHeight : parts.Button.ActualWidth;
        EndExternalDrag();
        DropPin(e, target, pointerAxis, itemLength);
    }

    private void PickAppToPin()
    {
        AppPickerDialog.Open(null, _state.PinnedApps, PinApps);
    }

    private void PinApps(IEnumerable<DockPinnedApp> apps)
    {
        if (apps.Count(app => DockPinRules.Pin(_state, app)) > 0)
        {
            PinsChanged();
        }
    }

    // Programs, folders and files dropped on the dock are pinned, as are shortcuts to
    // them; only their paths are recorded.
    private async Task PinFilesAsync(IEnumerable<string> paths)
    {
        var apps = await DockShortcuts.CreatePinsAsync(paths);
        if (_closing)
        {
            return;
        }

        var pinned = 0;
        foreach (var app in apps)
        {
            if (DockPinRules.Pin(_state, app))
            {
                pinned++;
            }
        }
        if (pinned > 0)
        {
            PinsChanged();
        }
        else
        {
            CommandFailed?.Invoke("可固定应用、文件和文件夹，或指向它们的快捷方式");
        }
    }

    private void DropPin(DragEventArgs e, DockItem target, double pointerAxis, double itemLength)
    {
        if (!CanPlacePinDrag(e.Data, target))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (target.Pinned is { } at && e.Data.GetData(RunningDragFormat) is string runningKey)
        {
            e.Handled = true;
            var index = DockEdgeRules.ComputePinInsertIndex(
                DockPinRules.IndexOf(_state, DockPinRules.IdentityKey(at)),
                pointerAxis,
                itemLength,
                _state.PinnedApps.Count);
            PinRunning(runningKey, index);
            return;
        }

        if (e.Data.GetData(PinDragFormat) is not string key)
        {
            // Files dropped on an icon are pinned like files dropped beside it.
            OnDropOnSurface(this, e);
            return;
        }

        e.Handled = true;
        var sourceIndex = DockPinRules.IndexOf(_state, key);
        var targetIndex = target is { IsInRunningSection: false, Pinned: { } pinned }
            ? DockEdgeRules.ComputePinMoveIndex(
                sourceIndex,
                DockPinRules.IndexOf(_state, DockPinRules.IdentityKey(pinned)),
                pointerAxis,
                itemLength,
                _state.PinnedApps.Count)
            : _state.PinnedApps.Count - 1;
        if (DockPinRules.Move(_state, key, targetIndex))
        {
            PinsChanged();
        }
    }

    private void OnDropOnSurface(object sender, DragEventArgs e)
    {
        EndExternalDrag();
        if (_closing || e.Handled)
        {
            return;
        }
        if (!CanPlacePinDrag(e.Data, null))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Handled = true;
            _ = PinFilesAsync(files);
            return;
        }

        if (e.Data is System.Runtime.InteropServices.ComTypes.IDataObject shellData
            && DockShortcuts.HasShellItemDrop(e.Data))
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            if ((e.AllowedEffects & DragDropEffects.Link) != 0)
            {
                var locations = DockShortcuts.ReadSystemPlacePins(shellData);
                if (locations.Count > 0)
                {
                    e.Effects = DragDropEffects.Link;
                    PinApps(locations);
                }
            }
            return;
        }

        if (e.Data.GetData(PinDragFormat) is string key
            && DockPinRules.Move(_state, key, _state.PinnedApps.Count - 1))
        {
            PinsChanged();
        }
    }

    private static bool CanPlacePinDrag(System.Windows.IDataObject data, DockItem? target) =>
        target is { IsInRunningSection: false, Pinned: not null }
        || (!data.GetDataPresent(RunningDragFormat) && !data.GetDataPresent(RunningPinDragFormat));

    // A running app dragged among the pinned apps is pinned where it was dropped.
    private void PinRunning(string key, int index)
    {
        if (_items.FirstOrDefault(item => item.Key == key && !item.IsPinned) is { } item
            && DockAppResolver.CreatePin(item, DisplayNameOf(item)) is { } pin
            && DockPinRules.Pin(_state, pin, Math.Clamp(index, 0, _state.PinnedApps.Count)))
        {
            PinsChanged();
        }
    }

    private void ChangeIcon(DockItem item, DockPinnedApp pinned, DockIconStore iconStore)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"为“{DisplayNameOf(item)}”选择图标",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.ico;*.bmp)|*.png;*.jpg;*.jpeg;*.ico;*.bmp"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        if (iconStore.SaveFromFile(dialog.FileName) is { } iconFile)
        {
            SetIcon(item, pinned, iconStore, iconFile);
        }
        else
        {
            CommandFailed?.Invoke("无法读取这张图片，请选择 PNG、JPG、ICO 或 BMP 文件");
        }
    }

    private void SetIcon(DockItem item, DockPinnedApp pinned, DockIconStore iconStore, string? iconFile)
    {
        var previous = pinned.IconFile;
        if (string.Equals(previous, iconFile, StringComparison.Ordinal))
        {
            return;
        }
        pinned.IconFile = iconFile;
        iconStore.Delete(previous);
        PinsChanged();
    }

    private void PinsChanged()
    {
        if (SharedItemsChanged is { } refreshShared)
        {
            refreshShared();
        }
        else
        {
            RefreshSharedItems();
        }
        DockStateChanged?.Invoke();
    }
}
