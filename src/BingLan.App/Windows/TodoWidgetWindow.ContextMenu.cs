using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

public partial class TodoWidgetWindow
{
    private void TodoText_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBox { ContextMenu: { } menu } editor)
        {
            ConfigureTodoItemContextMenu(menu, editor);
        }
    }

    private void PeekRow_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A right-click menu is a different intent: kill any pending dwell
        // countdown and drop an active lift.
        _peekDwellTimer?.Stop();
        _peekDwellSource = null;
        if (_peekDragPhase == PeekDragPhase.HoverArmed)
        {
            CancelPeekDrag();
        }
        if (sender is FrameworkElement row
            && row.ContextMenu is { } menu
            && e.Source is not System.Windows.Controls.TextBox)
        {
            ConfigureTodoItemContextMenu(menu, row);
        }
    }

    private void TodoItemContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.ContextMenu menu)
        {
            ConfigureTodoItemContextMenu(menu, menu.PlacementTarget as FrameworkElement);
        }
    }

    private void TodoItemContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ContextMenu menu)
        {
            return;
        }

        // Defer cleanup past any click event raised immediately after IsOpen = false so
        // menu handlers still observe the active target, while clearing references once idle.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (menu.IsOpen)
            {
                return;
            }
            foreach (var element in menu.Items)
            {
                if (element is System.Windows.Controls.MenuItem { Tag: "MoveToDate" } moveTo)
                {
                    moveTo.Items.Clear();
                }
                else if (element is System.Windows.Controls.MenuItem { Tag: "TodoTextEditing" } editing)
                {
                    foreach (var subItem in editing.Items.OfType<System.Windows.Controls.MenuItem>())
                    {
                        subItem.CommandTarget = null;
                    }
                }
            }
        });
    }

    private void ConfigureTodoItemContextMenu(System.Windows.Controls.ContextMenu menu, FrameworkElement? target)
    {
        var item = target?.DataContext as TodoItemState ?? menu.DataContext as TodoItemState;
        var editor = target as System.Windows.Controls.TextBox;
        var isListTarget = target is not null && IsDescendantOf(target, TodoList);
        var showMoveTo = !isListTarget && item?.Date is not null;

        foreach (var entry in menu.Items)
        {
            switch (entry)
            {
                case System.Windows.Controls.MenuItem { Tag: "MoveToDate" } moveTo:
                    moveTo.Items.Clear();
                    if (showMoveTo && item?.Date is { } ownDate)
                    {
                        foreach (var (offset, label) in new[] { (1, "明天"), (2, "后天"), (3, "大后天") })
                        {
                            var destination = ownDate.AddDays(offset);
                            var subItem = new System.Windows.Controls.MenuItem
                            {
                                Header = $"{label}（{destination:M月d日} {WeekdayName(destination)}）"
                            };
                            var captured = item;
                            subItem.Click += (_, _) => MoveItemToDate(captured, destination);
                            moveTo.Items.Add(subItem);
                        }
                        moveTo.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        moveTo.Visibility = Visibility.Collapsed;
                    }
                    break;
                case Separator { Tag: "MoveToDateSeparator" } moveSeparator:
                    moveSeparator.Visibility = showMoveTo ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case FrameworkElement { Tag: "ListOnly" } listOnly:
                    listOnly.Visibility = isListTarget ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case Separator { Tag: "TodoTextEditingSeparator" } editSeparator:
                    editSeparator.Visibility = editor is not null ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case System.Windows.Controls.MenuItem { Tag: "TodoTextEditing" } editing:
                    editing.Visibility = editor is not null ? Visibility.Visible : Visibility.Collapsed;
                    foreach (var subItem in editing.Items.OfType<System.Windows.Controls.MenuItem>())
                    {
                        subItem.CommandTarget = editor;
                    }
                    break;
            }
        }
    }

    private static bool IsDescendantOf(DependencyObject? element, DependencyObject ancestor)
    {
        var current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }
}
