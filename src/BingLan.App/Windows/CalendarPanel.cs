using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.Core.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace BingLan.App.Windows;

/// <summary>
/// The calendar behind the top bar's clock and the Dock's date and time: the current time,
/// today's date and a read-only month with lunar days. The host supplies the popup around it.
/// </summary>
internal sealed class CalendarPanel : StackPanel
{
    private static readonly SolidColorBrush TodayBrush = CreateTodayBrush();

    private readonly Brush _ink;
    private readonly Style _navigationStyle;
    private readonly Func<DateTime, string> _timeText;
    private DateTime _month;
    private DateTime _today;
    private TextBlock? _time;

    internal CalendarPanel(Brush ink, Style navigationStyle, Func<DateTime, string> timeText)
    {
        _ink = ink;
        _navigationStyle = navigationStyle;
        _timeText = timeText;
        Width = 268;
        var now = DateTime.Now;
        _month = new DateTime(now.Year, now.Month, 1);
        Build(now);
    }

    /// <summary>Refreshes the time, and the whole panel once the date has changed.</summary>
    internal void Update(DateTime now)
    {
        if (now.Date != _today)
        {
            if (_month.Year == _today.Year && _month.Month == _today.Month)
            {
                _month = new DateTime(now.Year, now.Month, 1);
            }
            Build(now);
            return;
        }
        _time!.Text = _timeText(now);
    }

    private void Build(DateTime now)
    {
        _today = now.Date;
        Children.Clear();
        _time = new TextBlock { Text = _timeText(now), Foreground = _ink, FontSize = 30 };
        Children.Add(_time);
        var lunarToday = LunarDayText.FullDate(now);
        var dateLine = $"{now.Year}年{now.Month}月{now.Day}日 星期{"日一二三四五六"[(int)now.DayOfWeek]}";
        if (!string.IsNullOrEmpty(lunarToday))
        {
            dateLine += $" · {lunarToday}";
        }
        Children.Add(new TextBlock
        {
            Text = dateLine,
            Foreground = _ink,
            Opacity = 0.82,
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 10)
        });
        Children.Add(BuildMonthHeader());
        Children.Add(BuildMonthGrid());
    }

    private DockPanel BuildMonthHeader()
    {
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var previous = CreateNavigationButton("‹", "上一月", -1);
        var next = CreateNavigationButton("›", "下一月", 1);
        DockPanel.SetDock(previous, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        header.Children.Add(previous);
        header.Children.Add(next);
        header.Children.Add(new TextBlock
        {
            Text = $"{_month.Year}年{_month.Month}月",
            Foreground = _ink,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return header;
    }

    private Button CreateNavigationButton(string glyph, string name, int months)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = glyph, Foreground = _ink, FontSize = 15 },
            Style = _navigationStyle,
            MinWidth = 28,
            MinHeight = 32,
            Padding = new Thickness(4, 0, 4, 0)
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            _month = _month.AddMonths(months);
            Build(DateTime.Now);
        };
        return button;
    }

    private Grid BuildMonthGrid()
    {
        var grid = new Grid();
        for (var column = 0; column < 7; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        for (var row = 1; row < 7; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        }

        // Monday-first weeks, the calendar convention in Chinese layouts.
        var weekdayNames = WeeklyCalendarRules.WeekdayHeaders(weekStartsOnSunday: false, shortForm: true);
        for (var column = 0; column < 7; column++)
        {
            Place(new TextBlock
            {
                Text = weekdayNames[column],
                Foreground = _ink,
                Opacity = 0.65,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }, 0, column);
        }

        var leading = WeeklyCalendarRules.LeadingDaysForMonth(_month, weekStartsOnSunday: false);
        for (var day = 1; day <= DateTime.DaysInMonth(_month.Year, _month.Month); day++)
        {
            var index = leading + day - 1;
            Place(BuildDay(_month.AddDays(day - 1)), index / 7 + 1, index % 7);
        }
        return grid;

        void Place(UIElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }
    }

    private FrameworkElement BuildDay(DateTime date)
    {
        var isToday = date == _today;
        var ink = isToday ? Brushes.White : _ink;
        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        content.Children.Add(new TextBlock
        {
            Text = date.Day.ToString(),
            Foreground = ink,
            Opacity = isToday ? 1.0 : 0.9,
            FontSize = 13,
            FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var lunar = LunarDayText.For(date);
        if (!string.IsNullOrEmpty(lunar))
        {
            content.Children.Add(new TextBlock
            {
                Text = lunar,
                Foreground = ink,
                Opacity = isToday ? 0.92 : (lunar.EndsWith('月') ? 0.8 : 0.62),
                FontSize = 11,
                Margin = new Thickness(0, -1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
        }
        return isToday
            ? new Border
            {
                Background = TodayBrush,
                CornerRadius = new CornerRadius(8),
                Margin = new Thickness(1),
                Child = content
            }
            : content;
    }

    private static SolidColorBrush CreateTodayBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(216, 37, 116, 200));
        brush.Freeze();
        return brush;
    }
}
