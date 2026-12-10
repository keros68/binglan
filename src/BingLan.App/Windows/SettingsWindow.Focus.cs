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
                Text = CountLine(reminder),
                Margin = new Thickness(0, 6, 0, 0),
                Opacity = 0.55,
                TextWrapping = TextWrapping.Wrap
            };
            if (TryFindResource("CaptionStyle") is Style captionStyle)
            {
                countLabel.Style = captionStyle;
                countLabel.Opacity = 0.55;
            }

            // Cross-day belongs to the reminder it is on, not to the whole list: 喝水 can run on a
            // weekly cycle while 起身活动 still settles every night.
            var crossBox = new CheckBox
            {
                Content = "跨天累计",
                IsChecked = reminder.CrossDay,
                Tag = $"crossday:{reminder.Id}",
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "打开后这条提醒的计数和排程跨过零点，按周期天数结算；关掉则每天零点结算"
            };
            AutomationProperties.SetName(crossBox, $"跨天累计（{reminder.Name}）");
            crossBox.Checked += FocusReminderCrossDay_Changed;
            crossBox.Unchecked += FocusReminderCrossDay_Changed;

            var daysBox = new TextBox
            {
                // The shared field style carries 9,4 of padding and the row is only a few digits
                // wide, so the box keeps one box more width than the interval field and trims its
                // inner padding — otherwise a two-digit cycle looked cut off.
                Width = 64,
                MinWidth = 64,
                Padding = new Thickness(4, 4, 4, 4),
                Margin = new Thickness(6, 0, 0, 0),
                Text = reminder.CycleDays.ToString(CultureInfo.InvariantCulture),
                Tag = $"cycledays:{reminder.Id}",
                VerticalContentAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                ToolTip = $"跨天时按几天一个周期结算（{FocusAssistantRules.MinReminderCycleDays}–{FocusAssistantRules.MaxReminderCycleDays}）"
            };
            AutomationProperties.SetName(daysBox, $"周期天数（{reminder.Name}）");
            daysBox.TextChanged += FocusReminderText_Changed;
            daysBox.LostFocus += (_, _) =>
            {
                // A half-typed or emptied field falls back to what is actually stored, so the row
                // never shows a blank cycle length that no longer matches the reminder.
                if (_loadingComponentEditor)
                {
                    return;
                }
                var stored = focus.Reminders.Find(item =>
                    string.Equals(item.Id, reminder.Id, StringComparison.Ordinal));
                if (stored is not null)
                {
                    daysBox.Text = stored.CycleDays.ToString(CultureInfo.InvariantCulture);
                }
            };

            var daysHost = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                // Nothing to set while the switch is off, so the field dims instead of disappearing —
                // the row keeps its height and the switch never jumps.
                IsEnabled = reminder.CrossDay,
                Opacity = reminder.CrossDay ? 1d : 0.45d
            };
            daysHost.Children.Add(new TextBlock
            {
                Text = "周期",
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.7
            });
            daysHost.Children.Add(daysBox);
            daysHost.Children.Add(new TextBlock
            {
                Text = "天",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                Opacity = 0.7
            });

            var crossRow = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                Margin = new Thickness(0, 8, 0, 0)
            };
            crossRow.Children.Add(crossBox);
            crossRow.Children.Add(daysHost);

            boxes.Children.Add(nameBox);
            boxes.Children.Add(intervalStack);
            boxes.Children.Add(loopStack);
            boxes.Children.Add(remove);

            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            row.Children.Add(boxes);
            row.Children.Add(countLabel);
            row.Children.Add(crossRow);
            FocusReminderList.Children.Add(row);
        }

        FocusReminderAddButton.IsEnabled = focus.Reminders.Count < FocusAssistantRules.MaxReminders;
    }

    /// <summary>
    /// One reminder row's status line: its firings and check-ins for the current period, prefixed
    /// with the day of the cycle when this reminder spans several days.
    /// </summary>
    private static string CountLine(FocusReminder reminder)
    {
        var counts = reminder.RepeatTimes > 0
            ? $"提醒 {reminder.FiredToday}/{reminder.RepeatTimes} 次 · 打卡 {reminder.TodayCount} 次"
            : $"打卡 {reminder.TodayCount} 次 · 循环填 0 表示不限";
        var cycleLength = FocusAssistantRules.ReminderCycleLength(reminder);
        return cycleLength > FocusAssistantRules.MinReminderCycleDays
            ? $"第 {Math.Clamp(reminder.CycleDayIndex, 1, cycleLength)}/{cycleLength} 天 · 本周期{counts}"
            : $"今日{counts}";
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
        else if (field == "cycledays")
        {
            if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var days))
            {
                return;
            }
            reminder.CycleDays = Math.Clamp(
                days,
                FocusAssistantRules.MinReminderCycleDays,
                FocusAssistantRules.MaxReminderCycleDays);
            FocusAssistantRules.Normalize(focus);
            _maintenance.SaveFocusAssistant();
            ComponentSettingsStatusText.Text = $"“{reminder.Name}”的周期是 {reminder.CycleDays} 天";
            return;
        }
        else if (field == "repeat")
        {
            if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var times))
            {
                return;
            }
            reminder.RepeatTimes = Math.Clamp(times, 0, FocusAssistantRules.MaxRepeatTimes);
            if (FocusAssistantRules.IsReminderExhausted(reminder))
            {
                reminder.NextAt = null;
            }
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
                    var value when value.StartsWith("cycledays:", StringComparison.Ordinal) => $"周期天数（{reminder.Name}）",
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

    /// <summary>
    /// Flips cross-day for one reminder only. Turning it on hands the cycle-length field over ready
    /// to be typed over; turning it off settles that reminder nightly like every other day-only one.
    /// </summary>
    private void FocusReminderCrossDay_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingComponentEditor
            || _selectedComponentEntry?.Kind != DesktopComponentKind.FocusAssistant
            || sender is not CheckBox { Tag: string tag } box)
        {
            return;
        }
        var separator = tag.IndexOf(':');
        if (separator <= 0)
        {
            return;
        }
        var focus = _maintenance.FocusAssistant();
        var reminder = focus.Reminders.Find(item =>
            string.Equals(item.Id, tag[(separator + 1)..], StringComparison.Ordinal));
        if (reminder is null)
        {
            return;
        }

        var on = box.IsChecked == true;
        reminder.CrossDay = on;
        FocusAssistantRules.Normalize(focus);
        _maintenance.SaveFocusAssistant();

        // The days field next to the switch follows it in place: no rebuild, so the click keeps focus.
        var rowPanel = box.Parent as Panel;
        if (rowPanel is not null)
        {
            foreach (var sibling in rowPanel.Children.OfType<StackPanel>())
            {
                sibling.IsEnabled = on;
                sibling.Opacity = on ? 1d : 0.45d;
            }
        }
        if (on
            && rowPanel?.Children.OfType<StackPanel>()
                .SelectMany(panel => panel.Children.OfType<TextBox>())
                .FirstOrDefault() is { } daysEditor)
        {
            var stored = reminder.CycleDays.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(daysEditor.Text, stored, StringComparison.Ordinal))
            {
                daysEditor.Text = stored;
            }
            daysEditor.Focus();
            daysEditor.SelectAll();
        }

        ComponentSettingsStatusText.Text = on
            ? $"“{reminder.Name}”按 {FocusAssistantRules.ReminderCycleLength(reminder)} 天一个周期累计，周期结束才结算"
            : $"“{reminder.Name}”每天零点结算，第二天等你点「开始」";
    }

    private void FocusQuietHours_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryEditFocusAlert(out var focus))
        {
            return;
        }
        focus.QuietHoursEnabled = FocusQuietHoursCheckBox.IsChecked == true;
        var now = DateTimeOffset.Now;
        foreach (var reminder in focus.Reminders.Where(item => !item.Paused && !FocusAssistantRules.IsReminderExhausted(item)))
        {
            FocusAssistantRules.ScheduleNext(focus, reminder, now);
        }
        SaveFocusAlertEdit(focus.QuietHoursEnabled
            ? "已开启静默时间：22:00–08:00 不提醒，到点的那次停在「待开始」"
            : "已关闭静默时间：按间隔一直提醒");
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
        FocusAssistantRules.RemoveReminder(focus, id);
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
