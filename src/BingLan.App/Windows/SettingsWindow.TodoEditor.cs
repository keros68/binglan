using System.Windows;
using System.Windows.Controls;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void LoadTodoSettings(TodoWidgetWindow? todo)
    {
        TodoSettingsPanel.Visibility = todo is null ? Visibility.Collapsed : Visibility.Visible;
        if (todo is null)
        {
            return;
        }

        _loadingTodoWeekCount = true;
        try
        {
            var weeks = Math.Clamp(todo.State.WeeklyWeekCount, 1, 5);
            TodoWeekCountPicker.SelectedIndex = weeks - 1;
            TodoWeekStartPicker.SelectedIndex = todo.State.WeekStartsOnSunday ? 1 : 0;
            TodoCarryOverCheckBox.IsChecked = todo.State.CarryOverIncomplete;
            TodoDefaultReminderSoundCheckBox.IsChecked = todo.State.DefaultReminderSound;
        }
        finally
        {
            _loadingTodoWeekCount = false;
        }
    }

    private void TodoWeekCount_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || TodoWeekCountPicker.SelectedIndex < 0
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        todo.SetWeeklyWeekCount(TodoWeekCountPicker.SelectedIndex + 1);
        ComponentSettingsStatusText.Text = $"已应用“{todo.State.Title}”的周历周数";
    }

    private void TodoWeekStart_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || TodoWeekStartPicker.SelectedIndex < 0
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        todo.SetWeekStartsOnSunday(TodoWeekStartPicker.SelectedIndex == 1);
        ComponentSettingsStatusText.Text = $"已应用“{todo.State.Title}”的每周起始日";
    }

    private void TodoCarryOver_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        var enabled = TodoCarryOverCheckBox.IsChecked == true;
        todo.SetCarryOverIncomplete(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{todo.State.Title}”已开启未完成待办跨天保留"
            : $"“{todo.State.Title}”已恢复仅显示当天待办";
    }

    private void TodoDefaultReminderSound_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingTodoWeekCount
            || _selectedComponentEntry?.Window is not TodoWidgetWindow todo)
        {
            return;
        }

        var enabled = TodoDefaultReminderSoundCheckBox.IsChecked == true;
        todo.SetDefaultReminderSound(enabled);
        ComponentSettingsStatusText.Text = enabled
            ? $"“{todo.State.Title}”新开待办提醒时将默认附带提示音"
            : $"“{todo.State.Title}”新开待办提醒时将默认静音";
    }
}
