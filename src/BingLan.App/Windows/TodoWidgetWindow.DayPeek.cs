using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class TodoWidgetWindow
{
    private System.Windows.Controls.ContentPresenter? FindPeekRowContainer(DependencyObject source) =>
        FindRowContainer(source, WeekPeekList);

    private static System.Windows.Controls.ContentPresenter? FindRowContainer(
        DependencyObject? source,
        System.Windows.Controls.ItemsControl list)
    {
        var current = source;
        while (current is not null)
        {
            if (current is System.Windows.Controls.ContentPresenter element
                && list.ItemContainerGenerator.IndexFromContainer(element) >= 0)
            {
                return element;
            }
            if (ReferenceEquals(current, list))
            {
                return null;
            }
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : System.Windows.LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static System.Windows.Controls.Border? PeekRowVisual(System.Windows.DependencyObject container)
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(container);
        for (var index = 0; index < count; index++)
        {
            if (System.Windows.Media.VisualTreeHelper.GetChild(container, index) is System.Windows.Controls.Border border)
            {
                return border;
            }
        }
        return null;
    }

    private void PeekDwellTimer_Tick(object? sender, EventArgs e)
    {
        _peekDwellTimer?.Stop();
        if (_peekDragPhase != PeekDragPhase.Idle
            || ActiveDragList is not { } dragList
            || Mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }
        // Re-validate at fire time: the cursor may have left the window or the
        // row may have moved under it since the countdown started.
        var hovered = _peekDwellSource ?? (Mouse.DirectlyOver as System.Windows.DependencyObject)
            ?? _peekDwellSource;
        if (hovered is null
            || FindRowContainer(hovered, dragList) is not { } container
            || container.Visibility != Visibility.Visible
            || HitsInteractiveChild(hovered, container)
            || container.DataContext is not TodoItemState item)
        {
            return;
        }
        if (ReferenceEquals(dragList, WeekPeekList))
        {
            if (_peekCell is null || !_peekCell.Items.Contains(item))
            {
                return;
            }
            _peekDragCell = _peekCell;
        }
        else
        {
            if (!_items.Contains(item) || !TodoService.BelongsToTodayList(item, DateTime.Today, State.CarryOverIncomplete))
            {
                return;
            }
            _peekDragCell = null;
        }
        _peekDragList = dragList;
        _peekDragItem = item;
        _peekDragContainer = container;
        _peekDragRow = PeekRowVisual(container);
        _peekArmPoint = _peekDwellAnchor;
        _peekPressPoint = _peekArmPoint;
        ArmPeekDrag();
    }

    private void ArmPeekDrag()
    {
        if (_peekDragContainer is null || _peekDragList is null || _peekDragItem is null)
        {
            return;
        }
        _peekDragPhase = PeekDragPhase.HoverArmed;
        // Target matching must read untransformed slot geometry: the dragged
        // row follows the cursor 1:1, so any hit test over live (transformed)
        // positions would keep hitting the dragged row's own band. Snapshot
        // the pristine layout before the first shift is applied.
        var count = _peekDragList.Items.Count;
        _peekSlotTops = new double[count];
        _peekSlotHeights = new double[count];
        for (var index = 0; index < count; index++)
        {
            if (_peekDragList.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container
                && container.Visibility == Visibility.Visible)
            {
                _peekSlotTops[index] = container.TranslatePoint(new System.Windows.Point(0, 0), _peekDragList).Y;
                _peekSlotHeights[index] = container.ActualHeight;
            }
        }
        // Z-order and drag transforms live on the generated container (a direct
        // child of the list panel); the lift visuals live on the template Border.
        System.Windows.Controls.Panel.SetZIndex(_peekDragContainer, 100);
        _peekDragContainer.RenderTransform = new System.Windows.Media.TranslateTransform(
            0, ReferenceEquals(_peekDragList, TodoList) ? -1.5 : 0);
        if (_peekDragRow is not null)
        {
            if (ReferenceEquals(_peekDragList, WeekPeekList))
            {
                _peekDragRow.Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                _peekDragRow.Padding = new System.Windows.Thickness(6.5);
            }
            _peekDragRow.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb(0xFF, 0x7F, 0xA8, 0xD9));
            _peekDragRow.BorderThickness = new System.Windows.Thickness(1.5);
            _peekDragRow.Cursor = System.Windows.Input.Cursors.SizeAll;
            _peekDragRow.ForceCursor = true;
        }
        _peekFromIndex = _peekDragCell is not null
            ? _peekDragCell.Items.IndexOf(_peekDragItem)
            : _todayItems.IndexOf(_peekDragItem);
        _peekTargetIndex = _peekFromIndex;
        ApplyPeekShifts();
    }

    private void PeekDragContainer_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            SettlePeekDrag();
        }
    }

    private void DoPeekDragMove(System.Windows.Point posInList)
    {
        var deltaY = posInList.Y - _peekPressPoint.Y;
        if (Math.Abs(deltaY) > SystemParameters.MinimumVerticalDragDistance)
        {
            _peekEverDragged = true;
        }
        if (_peekDragContainer?.RenderTransform is System.Windows.Media.TranslateTransform translate)
        {
            translate.Y = deltaY;
        }
        var target = PeekTargetIndexForDragOffset();
        if (target >= 0 && target != _peekTargetIndex)
        {
            _peekTargetIndex = target;
            ApplyPeekShifts();
        }
    }

    // Nearest-slot-center match against the pristine snapshot, with the
    // dragged row's own slot as the baseline candidate: the swap fires only
    // when the dragged row's visual center crosses the midpoint towards a
    // neighbour. Staying at the origin therefore never reorders (zero
    // side-effect on release), the decision is monotonic in the follow
    // offset (no transform feedback), and jumping over several rows in one
    // move lands on the nearest crossed slot.
    private int PeekTargetIndexForDragOffset()
    {
        if (_peekSlotTops is null || _peekSlotHeights is null
            || _peekFromIndex < 0
            || _peekFromIndex >= _peekSlotTops.Length
            || _peekDragContainer?.RenderTransform is not System.Windows.Media.TranslateTransform translate)
        {
            return -1;
        }
        var draggedCenter = _peekSlotTops[_peekFromIndex] + translate.Y + (_peekSlotHeights[_peekFromIndex] / 2);
        var best = _peekFromIndex;
        var bestDistance = Math.Abs(draggedCenter - (_peekSlotTops[_peekFromIndex] + (_peekSlotHeights[_peekFromIndex] / 2)));
        for (var index = 0; index < _peekSlotTops.Length; index++)
        {
            if (index == _peekFromIndex || _peekSlotHeights[index] <= 0)
            {
                continue;
            }
            var distance = Math.Abs(draggedCenter - (_peekSlotTops[index] + (_peekSlotHeights[index] / 2)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }
        return best;
    }

    private void ApplyPeekShifts()
    {
        if (_peekDragContainer is null || _peekDragList is null)
        {
            return;
        }
        // Index-range shift, recomputed from scratch each call (idempotent):
        // rows between the origin and the current target move over by one row
        // height. Never read container positions here — TranslatePoint would
        // include the transforms applied by the previous call and oscillate.
        // Note: In TodoList, the ContentPresenter container wraps the child Border's
        // Margin="2,2,6,3", so _peekSlotHeights[_peekFromIndex] / ActualHeight already
        // includes the 5px vertical row spacing.
        var baseHeight = _peekSlotHeights is not null
            && _peekFromIndex >= 0
            && _peekFromIndex < _peekSlotHeights.Length
            && _peekSlotHeights[_peekFromIndex] > 0
            ? _peekSlotHeights[_peekFromIndex]
            : _peekDragContainer.ActualHeight;
        var rowHeight = ReferenceEquals(_peekDragList, WeekPeekList)
            ? _peekDragContainer.ActualHeight + 4
            : baseHeight;
        for (var index = 0; index < _peekDragList.Items.Count; index++)
        {
            if (_peekDragList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container
                || container.Visibility != Visibility.Visible
                || container.ActualHeight <= 0)
            {
                continue;
            }
            double shift;
            if (index == _peekFromIndex)
            {
                // The dragged row's transform carries the cursor-follow offset —
                // never touch it here.
                continue;
            }
            else if (_peekFromIndex < _peekTargetIndex)
            {
                shift = index > _peekFromIndex && index <= _peekTargetIndex ? -rowHeight : 0;
            }
            else
            {
                shift = index >= _peekTargetIndex && index < _peekFromIndex ? rowHeight : 0;
            }
            if (container.RenderTransform is System.Windows.Media.TranslateTransform existing)
            {
                existing.Y = shift;
            }
            else
            {
                container.RenderTransform = new System.Windows.Media.TranslateTransform { Y = shift };
            }
        }
    }

    private void SettlePeekDrag()
    {
        // Idle before releasing: releasing raises LostMouseCapture, whose
        // handler must not re-enter settle.
        _peekDragPhase = PeekDragPhase.Idle;
        var dragList = _peekDragList;
        var dragCell = _peekDragCell;
        var dragItem = _peekDragItem;
        var dragContainer = _peekDragContainer;
        var fromIndex = _peekFromIndex;
        var targetIndex = _peekTargetIndex;
        var everDragged = _peekEverDragged;
        var clickPointInContainer = _peekContainerClickPoint;

        ResetPeekDragVisual();
        if (dragContainer is not null)
        {
            dragContainer.LostMouseCapture -= PeekDragContainer_LostMouseCapture;
            dragContainer.ReleaseMouseCapture();
        }
        ClearPeekDragFields();

        if (dragList is null || dragItem is null)
        {
            return;
        }

        if (ReferenceEquals(dragList, WeekPeekList) && dragCell is not null)
        {
            var finalIndex = Math.Clamp(targetIndex, 0, Math.Max(0, dragCell.Items.Count - 1));
            var current = dragCell.Items.IndexOf(dragItem);
            if (finalIndex != fromIndex && current >= 0 && current != finalIndex)
            {
                dragCell.Items.Move(current, finalIndex);
                var nonCellItems = State.Items
                    .Where(x => x.Date != dragCell.Date)
                    .OrderBy(x => x.Order)
                    .ToList();
                nonCellItems.AddRange(dragCell.Items);
                for (var i = 0; i < nonCellItems.Count; i++)
                {
                    nonCellItems[i].Order = i;
                }
                State.Items = nonCellItems;
                if (TodoService.PlaceEventsFirst(State, dragCell.Date))
                {
                    ResortCell(dragCell);
                }
                ReloadItems();
                ApplyCompletedVisibility();
                CaptureState();
                NotifyStateChanged();
            }
            return;
        }

        if (ReferenceEquals(dragList, TodoList))
        {
            var clampedTarget = Math.Clamp(targetIndex, 0, Math.Max(0, _todayItems.Count - 1));
            var targetAnchor = clampedTarget < _todayItems.Count ? _todayItems[clampedTarget] : null;
            var finalIndex = targetAnchor is not null ? _items.IndexOf(targetAnchor) : -1;
            var current = _items.IndexOf(dragItem);
            if (clampedTarget != fromIndex && current >= 0 && finalIndex >= 0 && current != finalIndex)
            {
                CaptureState();
                _items.Move(current, finalIndex);
                for (var i = 0; i < _items.Count; i++)
                {
                    _items[i].Order = i;
                }
                State.Items = _items.ToList();
                if (dragItem.Date is { } itemDate)
                {
                    if (TodoService.PlaceEventsFirst(State, itemDate))
                    {
                        ReloadItems();
                    }
                    if (_cellsByDate.TryGetValue(itemDate, out var cell))
                    {
                        ResortCell(cell);
                    }
                }
                ApplyCompletedVisibility();
                CaptureState();
                NotifyStateChanged();
            }
            else if (!everDragged && dragContainer is not null)
            {
                if (FindVisualChild<System.Windows.Controls.TextBox>(dragContainer) is { } editor)
                {
                    editor.Focus();
                    var pointInEditor = dragContainer.TranslatePoint(clickPointInContainer, editor);
                    var caretIndex = editor.GetCharacterIndexFromPoint(pointInEditor, snapToText: true);
                    if (caretIndex >= 0)
                    {
                        editor.CaretIndex = caretIndex;
                    }
                }
            }
        }
    }

    private void CancelPeekDrag()
    {
        // Idle before releasing so the LostMouseCapture handler stays quiet.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        _peekDragPhase = PeekDragPhase.Idle;
        ResetPeekDragVisual();
        if (_peekDragContainer is not null)
        {
            _peekDragContainer.LostMouseCapture -= PeekDragContainer_LostMouseCapture;
            _peekDragContainer.ReleaseMouseCapture();
        }
        ClearPeekDragFields();
    }

    private void ClearPeekDragFields()
    {
        _peekDragPhase = PeekDragPhase.Idle;
        _peekDragList = null;
        _peekDragCell = null;
        _peekDragItem = null;
        _peekDragContainer = null;
        _peekDragRow = null;
        _peekSlotTops = null;
        _peekSlotHeights = null;
        _peekEverDragged = false;
    }

    private void ResetPeekDragVisual()
    {
        foreach (var list in new[] { WeekPeekList, TodoList })
        {
            if (list is null)
            {
                continue;
            }
            for (var index = 0; index < list.Items.Count; index++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                {
                    container.RenderTransform = System.Windows.Media.Transform.Identity;
                    System.Windows.Controls.Panel.SetZIndex(container, 0);
                }
            }
        }
        if (_peekDragRow is not null)
        {
            if (ReferenceEquals(_peekDragList, WeekPeekList))
            {
                _peekDragRow.Background = System.Windows.Media.Brushes.Transparent;
                _peekDragRow.BorderBrush = System.Windows.Media.Brushes.Transparent;
                _peekDragRow.BorderThickness = new System.Windows.Thickness(0);
                _peekDragRow.Cursor = null;
            }
            else
            {
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BackgroundProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BorderBrushProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.BorderThicknessProperty);
                _peekDragRow.ClearValue(System.Windows.Controls.Border.PaddingProperty);
                _peekDragRow.ClearValue(FrameworkElement.CursorProperty);
            }
            _peekDragRow.ClearValue(FrameworkElement.ForceCursorProperty);
        }
    }

    // The cell lists every entry of the day in a small scroll area; the "+N" chip counts
    // the entries that are not fully in view, so it matches what the cell really shows
    // at the card's size and font scale.
    private void WeekCellScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer { DataContext: WeekCellView cell, Content: ItemsControl list } viewer)
        {
            return;
        }

        // Row chrome around the text: padding 2+2, border 1+1, bottom margin 2.
        const double RowChrome = 8;
        cell.IsCompact = viewer.ViewportHeight < (double)FindResource("TodoFont.CellTwoLines") + RowChrome;

        var hidden = 0;
        foreach (var item in list.Items)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement row
                || row.ActualHeight <= 0)
            {
                continue;
            }
            var top = row.TranslatePoint(new System.Windows.Point(0, 0), viewer).Y;
            if (top < -0.5 || top + row.ActualHeight > viewer.ViewportHeight + 0.5)
            {
                hidden++;
            }
        }
        cell.SetHiddenCount(hidden);
    }

    private void WeekOverflow_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is WeekCellView cell)
        {
            OpenDayPeek(cell, sender as FrameworkElement);
            e.Handled = true;
        }
    }

    private void OpenDayPeek(WeekCellView cell, FrameworkElement? cellElement)
    {
        // Re-opening (day navigation included) regenerates the row containers:
        // any armed lift, pending dwell, or inline edit is stale by definition.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        if (_editingItem is not null)
        {
            EndPeekTextEdit(_editingTextBox, revert: false);
        }
        _peekCell = cell;
        WeekPeekTitle.Text = cell.Date.ToString("M月d日") + " · " +
            WeekdayName(cell.Date);
        WeekPeekList.ItemsSource = cell.Items;
        WeekPeekInput.Clear();
        MoveToast.Visibility = Visibility.Collapsed;
        WeekPeekOverlay.Visibility = Visibility.Visible;
        WeekPeekPanel.UpdateLayout();
        UpdateDayPeekBounds(cellElement);
    }

    private void DayPeek_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateDayPeekBounds();

    private void UpdateDayPeekBounds(FrameworkElement? cellElement = null)
    {
        if (_peekCell is null || WeekPeekOverlay.Visibility != Visibility.Visible
            || WeekHost.ActualWidth <= 0 || WeekHost.ActualHeight <= 0)
        {
            return;
        }
        // Bound the whole panel so its header and input retain space while the list scrolls.
        WeekPeekPanel.MaxHeight = WeekHost.ActualHeight;
        cellElement ??= FindCellElement(_peekCell);
        if (cellElement is not null && WeekHost.IsAncestorOf(cellElement))
        {
            var panelWidth = WeekPeekPanel.ActualWidth > 0 ? WeekPeekPanel.ActualWidth : WeekPeekPanel.Width;
            var panelHeight = WeekPeekPanel.ActualHeight > 0 ? WeekPeekPanel.ActualHeight : 140;
            var rect = cellElement.TransformToAncestor(WeekHost)
                .TransformBounds(new Rect(0, 0, cellElement.ActualWidth, cellElement.ActualHeight));
            var left = rect.Right + 6;
            if (left + panelWidth > WeekHost.ActualWidth)
            {
                left = rect.Left - panelWidth - 6;
            }
            left = Math.Clamp(left, 0, Math.Max(0, WeekHost.ActualWidth - panelWidth));
            var top = Math.Clamp(rect.Top, 0, Math.Max(0, WeekHost.ActualHeight - panelHeight));
            Canvas.SetLeft(WeekPeekPanel, left);
            Canvas.SetTop(WeekPeekPanel, top);
        }
    }

    private void CloseDayPeek()
    {
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase != PeekDragPhase.Idle)
        {
            CancelPeekDrag();
        }
        if (_editingItem is not null)
        {
            EndPeekTextEdit(_editingTextBox, revert: false);
        }
        WeekPeekOverlay.Visibility = Visibility.Collapsed;
        WeekPeekList.ItemsSource = null;
        _peekCell = null;
    }

    private void WeekPeekOverlay_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // With mouse capture active (Dragging) WPF suppresses leave events for
        // other elements, so this only fires while merely hovering — drop the
        // dwell lift when the cursor exits the popup.
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
    }

    private void WeekPeekOverlay_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        // Scrolling moves the rows under a stationary cursor: the dwell anchor
        // and the lift's slot snapshot both go stale. Drop the lift and let
        // the scroll proceed. During a drag the snapshot must not go stale at
        // all, so scrolling is suppressed until release.
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        else if (_peekDragPhase == PeekDragPhase.Dragging)
        {
            e.Handled = true;
        }
        else
        {
            // Idle with a pending dwell: scrolling moved the rows under a
            // stationary cursor, so the running countdown no longer applies
            // to the row now under it — kill it; the next mouse move re-seeds
            // a fresh dwell for that row.
            _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        }
    }

    private void WeekPeekPrevDay_Click(object sender, RoutedEventArgs e) => NavigatePeekDay(-1);

    private void WeekPeekNextDay_Click(object sender, RoutedEventArgs e) => NavigatePeekDay(1);

    private void NavigatePeekDay(int offset)
    {
        if (_peekCell is null)
        {
            return;
        }
        var target = _peekCell.Date.AddDays(offset);
        if (_cellsByDate.TryGetValue(target, out var adjacent))
        {
            SelectCell(adjacent);
            OpenDayPeek(adjacent, FindCellElement(adjacent));
        }
    }

    private void WeekPeekPanel_Click(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void WeekPeekClose_Click(object sender, RoutedEventArgs e) => CloseDayPeek();

    private void WeekPeekInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Enter && _peekCell is not null)
        {
            var text = WeekPeekInput.Text.Trim();
            if (text.Length > 0)
            {
                AddWeeklyItem(_peekCell, text);
            }
            WeekPeekInput.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseDayPeek();
            e.Handled = true;
        }
    }

    private void MoveItemToDate(TodoItemState item, DateTime target, bool isUndo = false, int? restoreOrder = null)
    {
        if (item.Date is not { } from)
        {
            return;
        }
        var previousDayIndex = Math.Max(0, State.Items
            .Where(x => x.Date == from)
            .OrderBy(x => x.Order)
            .ToList()
            .IndexOf(item));
        if (!TodoService.MoveToDate(State, item.Id, target, isUndo ? restoreOrder : null))
        {
            return;
        }
        if (_cellsByDate.TryGetValue(from, out var oldCell))
        {
            oldCell.Items.Remove(item);
            ResortCell(oldCell);
        }
        if (_cellsByDate.TryGetValue(target, out var newCell))
        {
            newCell.Items.Add(item);
            ResortCell(newCell);
        }
        ReloadItems();
        CaptureState();
        NotifyStateChanged();
        if (!isUndo)
        {
            ShowMoveToast($"已移到 {target:M月d日}（{WeekdayName(target)}）", item, from, previousDayIndex);
        }
    }

    private void PeekText_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Double-click on a peek row's text unlocks in-place editing for that entry.
        if (e.ClickCount == 2
            && sender is System.Windows.Controls.TextBox { IsReadOnly: true, DataContext: TodoItemState item } editor)
        {
            if (_editingItem is not null && !ReferenceEquals(_editingItem, item))
            {
                EndPeekTextEdit(_editingTextBox, revert: false);
            }
            _editingItem = item;
            _editingOriginalText = item.Text;
            _editingTextBox = editor;
            editor.IsReadOnly = false;
            editor.Focusable = true;
            editor.Cursor = System.Windows.Input.Cursors.IBeam;
            editor.Focus();
            editor.SelectAll();
            e.Handled = true;
        }
    }

    private void PeekText_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndPeekTextEdit(sender, revert: true);
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            EndPeekTextEdit(sender, revert: false);
            Keyboard.ClearFocus();
        }
    }

    private void PeekText_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_editingTextBox is not null && !ReferenceEquals(sender, _editingTextBox))
        {
            return;
        }
        EndPeekTextEdit(sender, revert: false);
    }

    private void PeekText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded
            || sender is not System.Windows.Controls.TextBox { IsReadOnly: false, IsKeyboardFocusWithin: true })
        {
            return;
        }
        RefreshSummary();
        NotifyStateChanged();
    }

    private void EndPeekTextEdit(object? sender, bool revert = false)
    {
        if (sender is System.Windows.Controls.TextBox senderBox
            && _editingTextBox is not null
            && !ReferenceEquals(senderBox, _editingTextBox))
        {
            senderBox.IsReadOnly = true;
            senderBox.Focusable = false;
            senderBox.Cursor = System.Windows.Input.Cursors.Arrow;
            return;
        }

        var targetEditor = sender as System.Windows.Controls.TextBox ?? _editingTextBox;
        var item = _editingItem;
        var originalText = _editingOriginalText;
        _editingItem = null;
        _editingOriginalText = null;
        _editingTextBox = null;

        if (revert && item is not null && originalText is not null)
        {
            item.Text = originalText;
            if (targetEditor is not null)
            {
                targetEditor.Text = originalText;
            }
        }

        if (targetEditor is not null)
        {
            targetEditor.IsReadOnly = true;
            targetEditor.Focusable = false;
            targetEditor.Cursor = System.Windows.Input.Cursors.Arrow;
        }

        if (!revert && item is not null && item.Text != originalText)
        {
            RefreshSummary();
            CaptureState();
            NotifyStateChanged();
        }
        SchedulePruneBlankItems();
    }
}
