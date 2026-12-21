using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private async void FileTile_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_tileDragStart is not { } start
            || e.LeftButton != MouseButtonState.Pressed
            || sender is not Button { DataContext: FileTile tile } button)
        {
            return;
        }

        var offset = e.GetPosition(this) - start;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var draggedTiles = tile.IsSelected
            ? _items
                .Where(item => item.IsSelected)
                .Append(tile)
                .Distinct()
                .ToList()
            : new List<FileTile> { tile };

        _tileDragStart = null;
        _singleClickFileTiles.Remove(button);
        // 外部目标只可复制或创建链接。盒内移动原文件需要在拖放结束后单独确认。
        await DragTilesAsync(draggedTiles, data => DragDrop.DoDragDrop(button, data, DragDropEffects.Copy | DragDropEffects.Link));
    }

    internal async Task DragTilesAsync(IReadOnlyList<FileTile> draggedTiles, Action<DataObject> drag)
    {
        var externalPaths = draggedTiles
            .Where(item => !item.IsShellEntry && !item.IsMissing)
            .Select(item => item.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var data = new System.Windows.DataObject();
        // Folder box tiles are not mappings; dragging them out carries only the files.
        if (!IsFolderView)
        {
            data.SetData(
                InternalBoxDragFormat,
                new InternalBoxDragPayload(State.Id, draggedTiles.Select(item => item.Mapping.Id).ToArray()));
        }
        if (externalPaths.Length > 0)
        {
            data.SetData(System.Windows.DataFormats.FileDrop, externalPaths);
        }
        var systemPlaces = draggedTiles
            .Where(item => item.IsShellEntry)
            .Select(item => item.Path)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (systemPlaces.Length > 0)
        {
            // 此电脑、回收站没有文件路径；单独带上位置，拖到 Dock 上即可固定。
            data.SetData(BingLan.App.Dock.DockShortcuts.SystemPlaceDragFormat, systemPlaces);
        }

        _isTileOrFileDragActive = true;
        RefreshAutoCollapseTimer();
        NotifyOverlapLayoutChanged();
        DragOutStarted?.Invoke();
        _draggedDesktopFiles = IsUnclaimedDesktop && externalPaths.Length == draggedTiles.Count
            ? externalPaths : null;
        FolderDrop? move;
        try
        {
            drag(data);
            move = _pendingFolderMove;
        }
        finally
        {
            ClearDropIndicators();
            _draggedDesktopFiles = null;
            _pendingFolderMove = null;
            _isTileOrFileDragActive = false;
            if (!IsActive)
            {
                ClearTransientTileHighlightOnDeactivate();
            }
            RefreshAutoCollapseTimer();
            RefreshHoverRevealState();
            NotifyOverlapLayoutChanged();
            DragOutEnded?.Invoke();
        }
        if (move is not null)
        {
            await MoveDesktopFilesAsync(move);
        }
    }

    private void FileTile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { DataContext: FileTile tile } button)
        {
            return;
        }
        _tileDragStart = e.GetPosition(this);

        if (e.ClickCount == 1)
        {
            _singleClickFileTiles.Add(button);
            // A plain press only highlights the tile; opening stays on the double click.
            HandleTilePointerSelect(tile, Keyboard.Modifiers);
        }
        else
        {
            _singleClickFileTiles.Remove(button);
        }
    }

    // Right-clicking a tile inside a multi-selection opens the batch menu; right-clicking
    // any other tile falls back to the regular single-item menu without changing selection.
    private void FileTile_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { DataContext: FileTile tile } button)
        {
            return;
        }

        var selected = SelectedTiles();
        var useBatch = selected.Count > 1 && _selectedIds.Contains(tile.Mapping.Id);
        var menu = (System.Windows.Controls.ContextMenu)FindResource(
            useBatch ? "FileTileBatchContextMenu" : "FileTileContextMenu");
        if (!ReferenceEquals(button.ContextMenu, menu))
        {
            button.ContextMenu = menu;
        }
    }

    // A press that does not land on a tile — empty space, the header, the footer — clears
    // the selection, like clicking empty space in Explorer. The window drag gesture starts
    // from the same press and is unaffected.
    private void FileBoxWindow_BackgroundPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsInsideFileTileButton(e.OriginalSource as DependencyObject))
        {
            ClearSelection();
            ClearTileFocus();
        }
    }

    private static bool IsInsideFileTileButton(DependencyObject? source)
    {
        var node = source;
        while (node is not null)
        {
            if (node is Button { DataContext: FileTile })
            {
                return true;
            }
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private bool ShouldPreserveTileSelectionOnDeactivate() =>
        HasOpenContextMenu()
        || _modalDialogDepth > 0
        || IsTitleEditing
        || _isTileOrFileDragActive
        || _externalDragOver
        || IsDraggingOrResizing;

    private void ClearTransientTileHighlightOnDeactivate()
    {
        if (ShouldPreserveTileSelectionOnDeactivate())
        {
            return;
        }

        ClearSelection();
        ClearTileFocus();
    }

    private void ClearTileFocus()
    {
        if (Keyboard.FocusedElement is DependencyObject keyboardFocused
            && ReferenceEquals(Window.GetWindow(keyboardFocused), this)
            && IsInsideFileTileButton(keyboardFocused))
        {
            Keyboard.ClearFocus();
        }
        if (FocusManager.GetFocusedElement(this) is DependencyObject logicalFocused
            && IsInsideFileTileButton(logicalFocused))
        {
            FocusManager.SetFocusedElement(this, null);
        }
    }

    /// <summary>
    /// Applies the selection semantics of a pointer press: a plain press selects one item,
    /// Ctrl toggles one item, Shift selects the range from the anchor. Split from the mouse
    /// handler so tests can drive it without synthesizing modifier keys.
    /// </summary>
    internal void HandleTilePointerSelect(FileTile tile, ModifierKeys modifiers)
    {
        var id = tile.Mapping.Id;
        if ((modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (!_selectedIds.Remove(id))
            {
                _selectedIds.Add(id);
            }
            _selectionAnchor = id;
        }
        else if ((modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            _selectedIds.Clear();
            _selectedIds.Add(id);
            if (_selectionAnchor is { } anchor)
            {
                var anchorIndex = -1;
                for (var index = 0; index < _items.Count; index++)
                {
                    if (_items[index].Mapping.Id == anchor)
                    {
                        anchorIndex = index;
                        break;
                    }
                }

                var targetIndex = _items.IndexOf(tile);
                if (anchorIndex >= 0 && targetIndex >= 0)
                {
                    for (var index = Math.Min(anchorIndex, targetIndex);
                         index <= Math.Max(anchorIndex, targetIndex);
                         index++)
                    {
                        _selectedIds.Add(_items[index].Mapping.Id);
                    }
                }
            }
            // The anchor stays where it was so the next Shift press can extend or shrink
            // the range; without an anchor the pressed item becomes the whole selection.
        }
        else
        {
            _selectedIds.Clear();
            _selectedIds.Add(id);
            _selectionAnchor = id;
        }
        SyncSelectionVisuals();
        UpdateSelectionSourceStatus();
    }

    /// <summary>The selected tiles in display order; ids of removed tiles never appear.</summary>
    internal IReadOnlyList<FileTile> SelectedTiles() =>
        _items.Where(tile => _selectedIds.Contains(tile.Mapping.Id)).ToList();

    internal void ClearSelection()
    {
        if (_selectedIds.Count == 0 && _selectionAnchor is null)
        {
            return;
        }
        _selectedIds.Clear();
        _selectionAnchor = null;
        SyncSelectionVisuals();
        UpdateSelectionSourceStatus();
    }

    /// <summary>Drops selection ids that no longer match a live tile, e.g. after sweeping.</summary>
    private void PruneSelection()
    {
        if (_selectedIds.Count == 0 && _selectionAnchor is null)
        {
            return;
        }
        var liveIds = _items.Select(tile => tile.Mapping.Id).ToHashSet();
        _selectedIds.IntersectWith(liveIds);
        if (_selectionAnchor is { } anchor && !liveIds.Contains(anchor))
        {
            _selectionAnchor = null;
        }
        UpdateSelectionSourceStatus();
    }

    private void UpdateSelectionSourceStatus()
    {
        if (StatusText is null)
        {
            return;
        }

        var selected = SelectedTiles();
        if (selected.Count == 1)
        {
            var tile = selected[0];
            // 图标下的名称会被截断；单击选中后在状态行给出全名，来源排在后面，空间不足时先被截掉。
            var text = !tile.IsMissing && !string.IsNullOrEmpty(tile.SourceLabel)
                ? $"{tile.Name} · 来源：{tile.SourceLabel}"
                : tile.Name;
            StatusText.Text = text;
            StatusText.ToolTip = tile.Path;
            _lastSelectionStatusText = text;
            return;
        }
        if (selected.Count > 1)
        {
            var text = $"已选中 {selected.Count} 项";
            StatusText.Text = text;
            StatusText.ToolTip = null;
            _lastSelectionStatusText = text;
            return;
        }
        if (_lastSelectionStatusText is not null && StatusText.Text == _lastSelectionStatusText)
        {
            StatusText.Text = string.Empty;
            StatusText.ToolTip = null;
        }
        _lastSelectionStatusText = null;
    }

    private void SyncSelectionVisuals()
    {
        foreach (var tile in _items)
        {
            tile.IsSelected = _selectedIds.Contains(tile.Mapping.Id);
        }
    }
}
