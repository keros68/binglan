using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.Core.Models;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace BingLan.App.Windows;

public partial class SettingsWindow
{
    private void LoadFocusSettingsSection(DesktopComponentKind kind)
    {
        var visible = kind == DesktopComponentKind.FocusAssistant;
        FocusSettingsSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        FocusExportStatusText.Visibility = Visibility.Collapsed;
        if (!visible)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        FocusAlertSoundCheckBox.IsChecked = focus.AlertSound;
        FocusAlertGlowCheckBox.IsChecked = focus.AlertGlow;
        FocusAlertTopMostCheckBox.IsChecked = focus.AlertTopMost;
        FocusQuietHoursCheckBox.IsChecked = focus.QuietHoursEnabled;
        FocusReminderAutoStartCheckBox.IsChecked = focus.ReminderAutoStart;
        UpdateFocusAlertSwatches(FocusAlertPalette.Normalize(focus.AlertGlowColor));
        FocusCountdownMinutesEditor.Text = (focus.CountdownSeconds / 60d).ToString("0.##", CultureInfo.InvariantCulture);
        FocusMinutesEditor.Text = focus.FocusMinutes.ToString(CultureInfo.InvariantCulture);
        ShortBreakMinutesEditor.Text = focus.ShortBreakMinutes.ToString(CultureInfo.InvariantCulture);
        LongBreakMinutesEditor.Text = focus.LongBreakMinutes.ToString(CultureInfo.InvariantCulture);
        RebuildFocusReminderRows(focus);
    }

    private void HideFocusSettingsSection()
    {
        FocusSettingsSection.Visibility = Visibility.Collapsed;
        FocusExportStatusText.Visibility = Visibility.Collapsed;
    }

    private void FocusSetting_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        var before = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);

        if (double.TryParse(
                FocusCountdownMinutesEditor.Text.Trim(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var countdownMinutes)
            && double.IsFinite(countdownMinutes)
            && countdownMinutes > 0d)
        {
            focus.CountdownSeconds = Math.Clamp(
                (int)Math.Round(Math.Min(countdownMinutes * 60d, FocusAssistantRules.MaxCountdownSeconds)),
                FocusAssistantRules.MinCountdownSeconds,
                FocusAssistantRules.MaxCountdownSeconds);
            if (!focus.CountdownRunning)
            {
                focus.CountdownRemainingSeconds = focus.CountdownSeconds;
            }
        }
        if (int.TryParse(FocusMinutesEditor.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var focusMinutes))
        {
            focus.FocusMinutes = Math.Clamp(focusMinutes, 1, 180);
        }
        if (int.TryParse(ShortBreakMinutesEditor.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var shortBreakMinutes))
        {
            focus.ShortBreakMinutes = Math.Clamp(shortBreakMinutes, 1, 60);
        }
        if (int.TryParse(LongBreakMinutesEditor.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var longBreakMinutes))
        {
            focus.LongBreakMinutes = Math.Clamp(longBreakMinutes, 1, 120);
        }

        FocusAssistantRules.Normalize(focus);
        var after = (focus.CountdownSeconds, focus.FocusMinutes, focus.ShortBreakMinutes,
            focus.LongBreakMinutes);
        if (before == after)
        {
            return;
        }
        if (!focus.PhaseRunning)
        {
            focus.PhaseRemainingSeconds = FocusAssistantRules.PhaseSeconds(focus, focus.Phase);
        }
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“计时”设置";
    }

    private void RebuildFocusReminderRows(FocusAssistantState focus)
    {
        FocusReminderList.Children.Clear();
        foreach (var reminder in focus.Reminders)
        {
            var boxes = new Grid();
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = new TextBox
            {
                Width = 170,
                Text = reminder.Name,
                Tag = $"name:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = FocusAssistantRules.MaxReminderNameLength,
                ToolTip = "提醒的名字"
            };
            AutomationProperties.SetName(nameBox, $"提醒名称（{reminder.Name}）");
            nameBox.TextChanged += FocusReminderText_Changed;

            var everyLabel = new TextBlock
            {
                Text = "每",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalBox = new TextBox
            {
                Width = 60,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.IntervalMinutes.ToString(CultureInfo.InvariantCulture),
                Tag = $"interval:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = $"每几分钟提醒一次（{FocusAssistantRules.MinIntervalMinutes}–{FocusAssistantRules.MaxIntervalMinutes}）"
            };
            AutomationProperties.SetName(intervalBox, $"提醒间隔分钟（{reminder.Name}）");
            intervalBox.TextChanged += FocusReminderText_Changed;
            intervalBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor)
                {
                    return;
                }
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null)
                {
                    intervalBox.Text = stored.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
                }
            };

            var minuteLabel = new TextBlock
            {
                Text = "分钟",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var intervalStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            intervalStack.Children.Add(everyLabel);
            intervalStack.Children.Add(intervalBox);
            intervalStack.Children.Add(minuteLabel);
            Grid.SetColumn(intervalStack, 1);

            var cyclingLabel = new TextBlock
            {
                Text = "循环",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 0, 0),
                Opacity = 0.7
            };

            var repeatBox = new TextBox
            {
                Width = 52,
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.RepeatTimes.ToString(CultureInfo.InvariantCulture),
                Tag = $"repeat:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = "每天提醒几次；0 表示一直循环"
            };
            AutomationProperties.SetName(repeatBox, $"循环次数（{reminder.Name}）");
            repeatBox.TextChanged += FocusReminderText_Changed;
            repeatBox.LostFocus += (_, _) =>
            {
                if (_loadingComponentEditor)
                {
                    return;
                }
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null)
                {
                    repeatBox.Text = stored.RepeatTimes.ToString(CultureInfo.InvariantCulture);
                }
            };

            var timesLabel = new TextBlock
            {
                Text = "次",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Opacity = 0.7
            };

            var loopStack = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            loopStack.Children.Add(cyclingLabel);
            loopStack.Children.Add(repeatBox);
            loopStack.Children.Add(timesLabel);
            Grid.SetColumn(loopStack, 2);

            var remove = new Button
            {
                Content = "删除",
                Margin = new Thickness(16, 0, 0, 0),
                Padding = new Thickness(10, 3, 10, 3),
                Tag = reminder.Id,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = focus.Reminders.Count > 1
            };
            AutomationProperties.SetName(remove, $"删除提醒（{reminder.Name}）");
            remove.Click += FocusReminderRemove_Click;
            Grid.SetColumn(remove, 3);

            var countLabel = new TextBlock
            {
                Text = ReminderCounts(reminder),
                Margin = new Thickness(0, 6, 0, 0),
                Opacity = 0.55,
                TextWrapping = TextWrapping.Wrap
            };
            if (TryFindResource("CaptionStyle") is Style captionStyle)
            {
                countLabel.Style = captionStyle;
                countLabel.Opacity = 0.55;
            }

            boxes.Children.Add(nameBox);
            boxes.Children.Add(intervalStack);
            boxes.Children.Add(loopStack);
            boxes.Children.Add(remove);

            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            row.Children.Add(boxes);
            var cycle = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            var crossDay = new CheckBox
            {
                Content = "跨天累计",
                IsChecked = reminder.CrossDay,
                VerticalAlignment = VerticalAlignment.Center
            };
            var days = new ComboBox
            {
                Margin = new Thickness(12, 0, 0, 0),
                MinWidth = 92,
                IsEnabled = reminder.CrossDay,
                ItemsSource = Enumerable.Range(1, FocusAssistantRules.MaxReminderCycleDays).Select(day => $"{day} 天"),
                SelectedIndex = reminder.CycleDays - 1
            };
            void UpdateCycleNames()
            {
                AutomationProperties.SetName(crossDay, $"跨天累计（{reminder.Name}）");
                AutomationProperties.SetName(days, $"周期天数（{reminder.Name}）");
            }
            UpdateCycleNames();
            nameBox.TextChanged += (_, _) => UpdateCycleNames();
            repeatBox.TextChanged += (_, _) => countLabel.Text = ReminderCounts(reminder);
            void SaveCycle()
            {
                if (_loadingComponentEditor || days.SelectedIndex < 0 || !focus.Reminders.Contains(reminder)) return;
                days.IsEnabled = reminder.CrossDay = crossDay.IsChecked == true;
                reminder.CycleDays = days.SelectedIndex + 1;
                FocusAssistantRules.Normalize(focus);
                countLabel.Text = ReminderCounts(reminder);
                _maintenance.SaveFocusAssistant();
            }
            crossDay.Click += (_, _) => SaveCycle();
            days.SelectionChanged += (_, _) => SaveCycle();
            cycle.Children.Add(crossDay);
            cycle.Children.Add(days);
            row.Children.Add(cycle);
            row.Children.Add(countLabel);
            FocusReminderList.Children.Add(row);
        }

        FocusReminderAddButton.IsEnabled = focus.Reminders.Count < FocusAssistantRules.MaxReminders;
    }

    private static string ReminderCounts(FocusReminder reminder)
    {
        var length = FocusAssistantRules.CycleLength(reminder);
        var period = length > 1 ? $"本周期第 {reminder.CycleDayIndex}/{length} 天" : "今日";
        var limit = reminder.RepeatTimes > 0 ? $"/{reminder.RepeatTimes}" : "";
        return $"{period} · 已用 {reminder.FiredToday}{limit} 次 · 打卡 {reminder.TodayCount} 次";
    }

    private void FocusReminderText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingComponentEditor
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not TextBox { Tag: string tag } box)
        {
            return;
        }

        var separator = tag.IndexOf(':');
        if (separator <= 0)
        {
            return;
        }
        var field = tag[..separator];
        var id = tag[(separator + 1)..];

        var focus = _maintenance.FocusAssistant();
        var reminder = focus.Reminders.Find(item => string.Equals(item.Id, id, StringComparison.Ordinal));
        if (reminder is null)
        {
            return;
        }

        if (field == "name")
        {
            reminder.Name = box.Text;
        }
        else if (field == "repeat")
        {
            if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var times))
            {
                return;
            }
            // A loop smaller than today's count ends today's loop; Normalize clears its due time.
            reminder.RepeatTimes = Math.Clamp(times, 0, FocusAssistantRules.MaxRepeatTimes);
        }
        else if (int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            reminder.IntervalMinutes = Math.Clamp(
                minutes,
                FocusAssistantRules.MinIntervalMinutes,
                FocusAssistantRules.MaxIntervalMinutes);
        }
        else
        {
            return;
        }

        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = "已保存“循环提醒”设置";
        UpdateFocusReminderRowNames(reminder);
    }

    private void UpdateFocusReminderRowNames(FocusReminder reminder)
    {
        foreach (var row in FocusReminderList.Children.OfType<Panel>())
        {
            var boxes = CollectFocusTextBoxes(row).ToList();
            var ownsRow = boxes.Any(box => box.Tag is string tag
                && tag.EndsWith(reminder.Id, StringComparison.Ordinal));
            if (!ownsRow)
            {
                continue;
            }

            foreach (var box in boxes)
            {
                if (box.Tag is not string tag)
                {
                    continue;
                }
                AutomationProperties.SetName(box, tag switch
                {
                    var value when value.StartsWith("interval:", StringComparison.Ordinal) => $"提醒间隔分钟（{reminder.Name}）",
                    var value when value.StartsWith("repeat:", StringComparison.Ordinal) => $"循环次数（{reminder.Name}）",
                    _ => $"提醒名称（{reminder.Name}）"
                });
            }
            return;
        }
    }

    private static IEnumerable<TextBox> CollectFocusTextBoxes(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is TextBox box)
            {
                yield return box;
                continue;
            }
            foreach (var nested in CollectFocusTextBoxes(child))
            {
                yield return nested;
            }
        }
    }

    private void FocusExport_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not Button { Tag: string tag })
        {
            return;
        }

        var kind = tag switch
        {
            "Pomodoro" => FocusUsageKind.Pomodoro,
            "Reminder" => FocusUsageKind.Reminder,
            _ => FocusUsageKind.Countdown
        };
        var focus = _maintenance.FocusAssistant();
        var label = FocusUsageRules.KindLabel(kind);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"导出{label}使用记录",
            Filter = "CSV 表格 (*.csv)|*.csv",
            InitialDirectory = Directory.Exists(desktop) ? desktop : string.Empty,
            FileName = $"计时-{label}记录-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExt = ".csv",
            AddExtension = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, FocusUsageRules.ToCsv(focus, kind), new UTF8Encoding(true));
            var rows = FocusUsageRules.Count(focus, kind);
            FocusExportStatusText.Text = rows == 0
                ? $"已导出 {Path.GetFileName(dialog.FileName)}，目前还没有{label}记录。"
                : $"已导出 {rows} 条{label}记录到 {Path.GetFileName(dialog.FileName)}。";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            FocusExportStatusText.Text = $"导出失败：{exception.Message}";
            FocusExportStatusText.Visibility = Visibility.Visible;
        }
    }

    private bool TryEditFocusAlert(out FocusAssistantState focus)
    {
        focus = null!;
        if (_loadingComponentEditor || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return false;
        }
        focus = _maintenance.FocusAssistant();
        return true;
    }

    private void SaveFocusAlertEdit(string status)
    {
        _maintenance.SaveFocusAssistant();
        ComponentSettingsStatusText.Text = status;
    }

    private void FocusAlertSound_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.AlertSound = FocusAlertSoundCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertSound ? "已开启时间到提示音" : "已关闭时间到提示音");
    }

    private void FocusAlertColor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        if (sender is not FrameworkElement { Tag: string key })
        {
            return;
        }

        focus.AlertGlowColor = FocusAlertPalette.Normalize(key);
        SaveFocusAlertEdit($"闪光颜色：{FocusAlertPalette.Label(focus.AlertGlowColor)}");
        UpdateFocusAlertSwatches(focus.AlertGlowColor);
    }

    private void UpdateFocusAlertSwatches(string key)
    {
        foreach (var (swatchKey, dot) in FocusAlertSwatchDots())
        {
            var selected = swatchKey == key;
            dot.BorderBrush = selected ? FocusAlertColorRow.Foreground : Brushes.Transparent;
            dot.BorderThickness = selected ? new Thickness(2d) : new Thickness(0d);
        }
    }

    private IEnumerable<(string Key, Border Dot)> FocusAlertSwatchDots()
    {
        yield return ("red", FocusSwatchDotRed);
        yield return ("orange", FocusSwatchDotOrange);
        yield return ("yellow", FocusSwatchDotYellow);
        yield return ("green", FocusSwatchDotGreen);
        yield return ("cyan", FocusSwatchDotCyan);
        yield return ("blue", FocusSwatchDotBlue);
        yield return ("purple", FocusSwatchDotPurple);
        yield return ("white", FocusSwatchDotWhite);
    }

    private void FocusAlertGlow_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.AlertGlow = FocusAlertGlowCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertGlow ? "时间到会闪卡片边缘" : "时间到不再闪卡片边缘");
    }

    private void FocusAlertTopMost_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.AlertTopMost = FocusAlertTopMostCheckBox.IsChecked == true;
        SaveFocusAlertEdit(focus.AlertTopMost
            ? "时间到会把卡片临时提到最前（全屏、免打扰及系统专注助手期间自动抑制）"
            : "时间到不改变卡片层级");
    }

    private void FocusQuietHours_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.QuietHoursEnabled = FocusQuietHoursCheckBox.IsChecked == true;
        var now = DateTimeOffset.Now;
        // Running loops restart from now under the new rule; one whose cycle would now end in the
        // quiet window waits for a manual start.
        foreach (var reminder in focus.Reminders.Where(item =>
                     !item.Paused && !item.AwaitingStart && !FocusAssistantRules.IsReminderExhausted(item)))
        {
            FocusAssistantRules.ScheduleNext(focus, reminder, now);
        }
        SaveFocusAlertEdit(focus.QuietHoursEnabled
            ? "已开启静默时间：22:00–08:00 不提醒"
            : "已关闭静默时间：按间隔一直提醒");
    }

    private void FocusReminderAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.ReminderAutoStart = FocusReminderAutoStartCheckBox.IsChecked == true;
        FocusAssistantRules.EnsureSchedules(focus, DateTimeOffset.Now);
        SaveFocusAlertEdit(focus.ReminderAutoStart
            ? "新周期和夜间静默结束后自动开始"
            : "新周期和夜间静默结束后手动开始");
    }

    private void FocusReminderAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }
        var focus = _maintenance.FocusAssistant();
        if (focus.Reminders.Count >= FocusAssistantRules.MaxReminders)
        {
            return;
        }
        FocusAssistantRules.AddReminder(focus, DateTimeOffset.Now);
        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已添加一个循环提醒";
    }

    private void FocusReminderRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id }
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant)
        {
            return;
        }

        var focus = _maintenance.FocusAssistant();
        FocusAssistantRules.RemoveReminder(focus, DateTimeOffset.Now, id);
        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();
        ReloadFocusReminderRows(focus);
        ComponentSettingsStatusText.Text = "已删除该循环提醒";
    }

    private void ReloadFocusReminderRows(FocusAssistantState focus)
    {
        _loadingComponentEditor = true;
        try
        {
            RebuildFocusReminderRows(focus);
        }
        finally
        {
            _loadingComponentEditor = false;
        }
    }
}
