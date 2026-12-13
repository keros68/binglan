using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace BingLan.App.Windows;

public sealed partial class TopBarWindow
{
    // ---------------------------------------------------------------- 日历信息栏
    private TextBlock? _clockFlyoutTime;

    /// <summary>
    /// The calendar flyout under the clock module: the current time, today's date and a
    /// read-only month view. The system's calendar panel only anchors to the taskbar, so
    /// the bar shows its own month the same way it shows the to-do list.
    /// </summary>
    private void ToggleClockFlyout(Button button)
    {
        if (_clockFlyout?.IsOpen == true)
        {
            CloseClockFlyout();
            return;
        }

        CloseFlyoutsBeforeOpening();

        _clockMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var highContrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        var look = ResolveSystemFlyoutLook(highContrast);
        var flyoutPalette = look.Palette;
        var inkBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Foreground);
        var card = new FlyoutCard(look)
        {
            Background = highContrast ? SystemColors.WindowBrush : FrozenBrush(flyoutPalette.Background),
            BorderBrush = highContrast ? SystemColors.WindowTextBrush : FrozenBrush(flyoutPalette.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 12, 16, 14),
            Child = BuildClockCard(inkBrush)
        };
        var onRight = ReferenceEquals(button.Parent, RightModules);
        var flyout = new Popup
        {
            PlacementTarget = button,
            Placement = InwardPlacement,
            HorizontalOffset = onRight ? -156 : -6,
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
            if (ReferenceEquals(_clockFlyout, flyout))
            {
                _clockFlyout = null;
                _clockFlyoutTime = null;
            }
            if (flyout.Parent is Panel parent)
            {
                parent.Children.Remove(flyout);
            }
            UpdateForegroundTimerInterval();
        };
        (button.Parent as Panel ?? RightModules).Children.Add(flyout);
        _clockFlyout = flyout;
        flyout.IsOpen = true;
        OnFlyoutOpened();
    }

    private FrameworkElement BuildClockCard(Brush inkBrush)
    {
        var panel = new StackPanel { Width = 268 };
        var now = DateTime.Now;
        _clockFlyoutTime = new TextBlock
        {
            Text = TimeOnlyText(now),
            Foreground = inkBrush,
            FontSize = 30
        };
        panel.Children.Add(_clockFlyoutTime);
        var lunarToday = LunarDayText.FullDate(now);
        var dateLine = $"{now.Year}年{now.Month}月{now.Day}日 星期{"日一二三四五六"[(int)now.DayOfWeek]}";
        if (!string.IsNullOrEmpty(lunarToday))
        {
            dateLine += $" · {lunarToday}";
        }
        panel.Children.Add(new TextBlock
        {
            Text = dateLine,
            Foreground = inkBrush,
            Opacity = 0.82,
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 10)
        });
        panel.Children.Add(BuildMonthView(inkBrush));
        return panel;
    }

    private FrameworkElement BuildMonthView(Brush inkBrush)
    {
        var panel = new StackPanel();

        // Month title row with previous/next navigation.
        var title = new TextBlock
        {
            Text = MonthTitle(_clockMonth),
            Foreground = inkBrush,
            FontSize = 13,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previous = CreateMonthNavButton("‹", "上一月", -1, inkBrush);
        var next = CreateMonthNavButton("›", "下一月", 1, inkBrush);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(previous, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        header.Children.Add(previous);
        header.Children.Add(next);
        header.Children.Add(title);
        panel.Children.Add(header);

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
            var headerCell = new TextBlock
            {
                Text = weekdayNames[column],
                Foreground = inkBrush,
                Opacity = 0.65,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(headerCell, 0);
            Grid.SetColumn(headerCell, column);
            grid.Children.Add(headerCell);
        }

        var daysInMonth = DateTime.DaysInMonth(_clockMonth.Year, _clockMonth.Month);
        var leading = WeeklyCalendarRules.LeadingDaysForMonth(_clockMonth, weekStartsOnSunday: false);
        for (var day = 1; day <= daysInMonth; day++)
        {
            var index = leading + day - 1;
            var row = index / 7 + 1;
            var column = index % 7;
            var date = new DateTime(_clockMonth.Year, _clockMonth.Month, day);
            var isToday = date == DateTime.Today;
            var cellInk = isToday ? Brushes.White : inkBrush;
            var lunar = LunarDayText.For(date);
            var dayContent = new StackPanel
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            dayContent.Children.Add(new TextBlock
            {
                Text = day.ToString(),
                Foreground = cellInk,
                Opacity = isToday ? 1.0 : 0.9,
                FontSize = 12.5,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
            if (!string.IsNullOrEmpty(lunar))
            {
                dayContent.Children.Add(new TextBlock
                {
                    Text = lunar,
                    Foreground = cellInk,
                    Opacity = isToday ? 0.92 : (lunar.EndsWith('月') ? 0.8 : 0.62),
                    FontSize = 9.5,
                    Margin = new Thickness(0, -1, 0, 0),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                });
            }
            FrameworkElement cell = isToday
                ? new Border
                {
                    Background = TodayBrush,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(1),
                    Child = dayContent
                }
                : dayContent;
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        panel.Children.Add(grid);
        return panel;
    }

    private static SolidColorBrush CreateTodayBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(216, 37, 116, 200));
        brush.Freeze();
        return brush;
    }

    private Button CreateMonthNavButton(string glyph, string automationName, int months, Brush inkBrush)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                Foreground = inkBrush,
                FontSize = 16
            },
            Style = (Style)Resources["ModuleButton"],
            MinWidth = 28,
            Padding = new Thickness(4, 0, 4, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => ShiftMonth(months, inkBrush);
        return button;
    }

    private void ShiftMonth(int months, Brush inkBrush)
    {
        _clockMonth = _clockMonth.AddMonths(months);
        if (_clockFlyout?.Child is Border card)
        {
            card.Child = BuildClockCard(inkBrush);
        }
    }

    private static string MonthTitle(DateTime month) =>
        month.Year + "年" + month.Month + "月";

    private void CloseClockFlyout()
    {
        _clockFlyout?.SetCurrentValue(Popup.IsOpenProperty, false);
        _clockFlyout = null;
        _clockFlyoutTime = null;
        UpdateForegroundTimerInterval();
    }

    /// <summary>The open calendar flyout, for tests; popups sit outside the visual tree.</summary>
    internal Popup? ClockFlyout => _clockFlyout;
}
