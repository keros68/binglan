using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using Panel = System.Windows.Controls.Panel;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- 待办信息栏

    /// <summary>
    /// Shows the first to-do card's items under the module. A row click toggles that
    /// item's completion, exactly like the card's checkbox, and the card follows along
    /// because both share the same state object; clicking elsewhere closes the flyout.
    /// </summary>
    private void ToggleTodoFlyout(Button button)
    {
        if (IsCapsule)
        {
            ToggleCapsuleDetails();
            return;
        }
        if (_todoFlyout?.IsOpen == true)
        {
            CloseTodoFlyout(animate: false);
            return;
        }

        CloseFlyoutsBeforeOpening();

        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var list = _environment.ReadTodoList();
        var items = list?.Items ?? [];
        var panel = new StackPanel { MaxWidth = 300 };

        var heading = new DockPanel { MinWidth = 160, Margin = new Thickness(0, 0, 0, 6) };
        AddTodoButtonToHeading(heading, highContrast, look);
        heading.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(list?.Title) ? "待办" : list!.Title,
            Foreground = inkBrush,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(heading);
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "暂无待办",
                Foreground = inkBrush,
                Opacity = 0.7
            });
        }
        else
        {
            foreach (var item in items)
            {
                panel.Children.Add(CreateTodoRow(item, inkBrush));
            }
        }

        var card = new FlyoutCard(look)
        {
            Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(flyoutPalette.Background),
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 10, 14, 12),
            Child = panel
        };
        // The flyout owns its closing: a StaysOpen popup drops cross-process clicks
        // silently and swallows in-thread ones through capture, so the bar closes it
        // from its own poll instead.
        var onRight = ReferenceEquals(button.Parent, RightModules);
        var flyout = new Popup
        {
            PlacementTarget = button,
            Placement = InwardPlacement,
            HorizontalOffset = onRight ? -140 : -6,
            VerticalOffset = InwardFlyoutOffset,
            StaysOpen = true,
            AllowsTransparency = true,
            Child = card
        };
        PopupGlassBackdrop? glass = look.AllowBackdropBlur ? new PopupGlassBackdrop(flyout, card, ToBackdropSpec(look)) : null;
        flyout.Closed += (_, _) =>
        {
            glass?.Dispose();
            glass = null;
            if (ReferenceEquals(_todoFlyout, flyout))
            {
                _todoFlyout = null;
            }
            if (flyout.Parent is Panel parent)
            {
                parent.Children.Remove(flyout);
            }
            UpdateForegroundTimerInterval();
        };
        // A popup outside the visual tree never hears outside clicks at all, so it
        // lives in the module panel; it takes no layout space while closed.
        (button.Parent as Panel ?? LeftModules).Children.Add(flyout);
        _todoFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private void AddTodoButtonToHeading(DockPanel heading, bool highContrast, SystemFlyoutLook look)
    {
        var plus = new TextBlock
        {
            Text = "+", FontSize = 19,
            Foreground = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(look.Palette.Foreground)
        };
        if (IsCapsule) plus.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
        var add = CreateFlyoutIconButton(highContrast, look.Palette, plus, 26, "新增待办");
        add.ToolTip = "新增待办";
        add.Margin = new Thickness(8, 0, 0, 0);
        add.Click += (_, _) =>
        {
            CloseTodoFlyout(animate: false);
            var dialog = new TextPromptDialog("新增待办", "输入今天要做的事。", string.Empty)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            if (dialog.ShowDialog() == true && dialog.Value.Trim() is { Length: > 0 } text)
            {
                _environment.AddTodayTodo(text);
            }
        };
        DockPanel.SetDock(add, System.Windows.Controls.Dock.Right);
        heading.Children.Add(add);
    }

    private FrameworkElement CreateTodoRow(TodoItemState item, Brush? inkBrush = null)
    {
        var foreground = inkBrush ?? FrozenBrush(_palette.Flyout.Foreground);
        var glyph = new TextBlock
        {
            Width = 18,
            Foreground = foreground,
            Opacity = 0.7
        };
        if (IsCapsule) glyph.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassMutedBrush");
        if (item.Kind == TodoItemKind.Event)
        {
            // Events are not checkable: a dot and the optional time, and no click action.
            glyph.Text = "•";
            glyph.Width = item.Time is null ? 18 : double.NaN;
            if (item.Time is { } time)
            {
                glyph.Text = $"•  {time:HH:mm}  ";
            }
            var eventRow = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 3),
                DataContext = item
            };
            eventRow.Children.Add(glyph);
            var eventText = new TextBlock
            {
                Text = item.Text,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 270,
                Foreground = foreground
            };
            if (IsCapsule) eventText.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
            eventRow.Children.Add(eventText);
            return eventRow;
        }

        var glyphStyle = new Style(typeof(TextBlock));
        glyphStyle.Setters.Add(new Setter(TextBlock.TextProperty, item.Kind == TodoItemKind.Countdown ? "•" : "○"));
        glyphStyle.Triggers.Add(TodoCompletedTrigger(
            new Setter(TextBlock.TextProperty, "✓"),
            new Setter(TextBlock.OpacityProperty, 0.9)));
        glyph.Style = glyphStyle;

        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 270,
            Foreground = foreground
        };
        if (IsCapsule) text.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassInkBrush");
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TodoItemState.Text)));
        var textStyle = new Style(typeof(TextBlock));
        textStyle.Triggers.Add(TodoCompletedTrigger(
            new Setter(TextBlock.TextDecorationsProperty, TextDecorations.Strikethrough),
            new Setter(TextBlock.OpacityProperty, 0.55)));
        text.Style = textStyle;

        var content = new StackPanel();
        content.Children.Add(text);
        var deadline = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = foreground, Opacity = 0.7, FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0)
        };
        if (IsCapsule) deadline.SetResourceReference(TextBlock.ForegroundProperty, "FloatingGlassMutedBrush");
        deadline.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(TodoItemState.CountdownLabel)));
        deadline.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TodoItemState.DeadlineDescription)));
        var deadlineStyle = new Style(typeof(TextBlock));
        deadlineStyle.Triggers.Add(new DataTrigger
        {
            Binding = new System.Windows.Data.Binding(nameof(TodoItemState.CountdownLabel)), Value = null,
            Setters = { new Setter(VisibilityProperty, Visibility.Collapsed) }
        });
        deadline.Style = deadlineStyle;
        content.Children.Add(deadline);
        var row = new Grid
        {
            Width = 270,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = item.Kind == TodoItemKind.Todo ? Cursors.Hand : Cursors.Arrow,
            DataContext = item
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(glyph);
        Grid.SetColumn(content, 1);
        row.Children.Add(content);
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (item.Kind != TodoItemKind.Todo) return;
            // One behaviour, like the card's checkbox: the row toggles completion.
            item.IsCompleted = !item.IsCompleted;
            TodoService.StampCompletion(item);
            _environment.TodoItemToggled();
            var carryOver = _environment.ReadTodoList()?.CarryOverIncomplete == true;
            if (!TodoService.BelongsToTodayList(item, DateTime.Today, carryOver))
            {
                row.Visibility = Visibility.Collapsed;
            }
            RenderModules();
        };
        return row;
    }

    private static DataTrigger TodoCompletedTrigger(params Setter[] setters)
    {
        var trigger = new DataTrigger
        {
            Binding = new System.Windows.Data.Binding(nameof(TodoItemState.IsCompleted)),
            Value = true
        };
        foreach (var setter in setters)
        {
            trigger.Setters.Add(setter);
        }
        return trigger;
    }
}
