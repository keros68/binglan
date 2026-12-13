using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// Widget-style time layouts: one large element per tile (a dial, the day number or the time),
/// small secondary text around it, and the ice-blue accent only on the weekday and today.
/// </summary>
internal sealed partial class TimeTileView
{
    private const double Inset = 16d;
    private const string MondayFirst = "一二三四五六日";
    private static readonly Brush OverdueBrush = Frozen(Color.FromRgb(0xFF, 0x8A, 0x65));

    // 1×1: weekday, a large day number and the month with its lunar day.
    private UIElement SmallCalendarPage(DateTime now, string weekday, string lunar)
    {
        var root = Frame();
        root.Children.Add(Top(Accent(weekday)));
        var day = Digits(now.Day.ToString(), 74d, "Jost 细", TextAlignment.Left);
        day.Margin = new Thickness(-2, 2, 0, 0);
        root.Children.Add(Top(day));
        var month = Text(lunar.Length > 0 ? $"{now.Month}月 · {lunar}" : $"{now.Month}月", 12d, secondary: true, TextAlignment.Left, default);
        month.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(Bottom(month));
        return root;
    }

    // 1×1: date on top, a bold time, and how much of the day has passed.
    private UIElement SmallDigital(DateTime now, string hh, string mm, string? period)
    {
        var root = Frame();
        root.Children.Add(Top(Text(Join(period, _showDate ? $"{now.Month}月{now.Day}日 周{ShortWeekdays[(int)now.DayOfWeek]}" : ""), 12d, secondary: true, TextAlignment.Left, default)));
        root.Children.Add(Bottom(DayProgress(now, compact: true)));
        var time = ClockDigits($"{hh}:{mm}", 50d, "Jost 中粗", TextAlignment.Left);
        time.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(time);
        return root;
    }

    // 2×1: the day and time on the left, this week on the right.
    private UIElement StandardWeek(DateTime now, string hh, string mm, string weekday, string lunar, string? period)
    {
        var grid = new Grid { Margin = new Thickness(Inset, Inset, Inset + 2, Inset) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var left = Frame(margin: new Thickness(0));
        left.Children.Add(Top(Accent(weekday)));
        var day = Digits(now.Day.ToString(), 58d, "Jost 细", TextAlignment.Left);
        day.Margin = new Thickness(-2, 0, 0, 0);
        left.Children.Add(Top(day));
        if (lunar.Length > 0)
        {
            left.Children.Add(Bottom(Text(lunar, 11.5d, secondary: true, TextAlignment.Left, default)));
        }
        var time = ClockDigits(Join(period, $"{hh}:{mm}"), 20d, "Jost", TextAlignment.Left);
        if (_showSeconds) time.Margin = new Thickness(0, 0, 8, 0);
        time.VerticalAlignment = VerticalAlignment.Bottom;
        left.Children.Add(Bottom(time));
        grid.Children.Add(left);

        var rule = IceRule(vertical: true);
        rule.Margin = new Thickness(0, 4, 16, 4);
        Grid.SetColumn(rule, 1);
        grid.Children.Add(rule);

        var right = new DockPanel();
        var label = Accent("本周");
        label.FontSize = 11d;
        label.Margin = new Thickness(0, 0, 0, 4);
        right.Children.Add(Top(label));
        var marks = TodoMarks?.Invoke(now.Date, now.Date) ?? TodoCalendarMarks.Empty;
        if (marks.OpenToday > 0 || marks.Overdue > 0)
        {
            var summary = Text($"今天 {marks.OpenToday} 项待办", 12d, secondary: true, TextAlignment.Left, default);
            if (marks.Overdue > 0)
            {
                summary.Inlines.Add(new System.Windows.Documents.Run($" · {marks.Overdue} 项过期") { Foreground = OverdueBrush });
            }
            summary.VerticalAlignment = VerticalAlignment.Bottom;
            right.Children.Add(Bottom(summary));
        }
        var week = CalendarGrid(now, weeks: 1, withLunar: false);
        week.VerticalAlignment = VerticalAlignment.Top;
        week.Height = 56d;
        right.Children.Add(week);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }
    // 2×1: a dial with the time and date beside it.
    private UIElement StandardDial(DateTime now, string hh, string mm, string date, string weekday, string lunar, string? period)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
        row.Children.Add(Dial(now, 140d, numbers: false));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        text.Children.Add(Accent(weekday));
        var time = ClockDigits($"{hh}:{mm}", 40d, "Jost 中粗", TextAlignment.Left);
        if (_showSeconds) time.MaxWidth = Width - 2 * 14d - 140d - 18d;
        time.Margin = new Thickness(0, 4, 0, 0);
        text.Children.Add(time);
        text.Children.Add(Text(Join(period, date), 13d, secondary: true, TextAlignment.Left, new Thickness(0, 6, 0, 0)));
        if (lunar.Length > 0)
        {
            text.Children.Add(Text(lunar, 12d, secondary: true, TextAlignment.Left, default));
        }
        row.Children.Add(text);
        return row;
    }

    // 2×1: a light large time with the date above and the day's progress below.
    private UIElement StandardProgress(DateTime now, string hh, string mm, string date, string weekday, string lunar, string? period)
    {
        var root = Frame();
        var head = new DockPanel();
        head.Children.Add(Accent(weekday));
        var meta = Text(Join(period, lunar.Length > 0 ? $"{date} · {lunar}" : date), 12d, secondary: true, TextAlignment.Right, default);
        meta.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(meta);
        root.Children.Add(Top(head));
        root.Children.Add(Bottom(DayProgress(now, compact: false)));
        var time = ClockDigits($"{hh}:{mm}", 78d, "Jost 极细", TextAlignment.Left);
        time.VerticalAlignment = VerticalAlignment.Bottom;
        time.Margin = new Thickness(-3, 0, 0, 6);
        root.Children.Add(time);
        return root;
    }

    // 2×2: day number, weekday and time over this month laid out as six weeks, so every month
    // fits the same height; each day carries its lunar name.
    private UIElement LargeMonth(DateTime now, string hh, string mm, string weekday, string lunar, string? period)
    {
        var root = Frame(margin: new Thickness(20));
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var day = Digits(now.Day.ToString(), 42d, "Jost 细", TextAlignment.Left);
        head.Children.Add(day);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        names.Children.Add(Accent(weekday));
        if (lunar.Length > 0)
        {
            names.Children.Add(Text(lunar, 11.5d, secondary: true, TextAlignment.Left, default));
        }
        var time = ClockDigits(Join(period, $"{hh}:{mm}"), 24d, "Jost 细", TextAlignment.Right);
        if (_showSeconds) time.MaxWidth = 156d;
        time.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
        head.Children.Add(time);
        head.Children.Add(names);
        root.Children.Add(Top(head));
        root.Children.Add(CalendarGrid(now, weeks: 6, withLunar: _showLunar));
        return root;
    }
    // 2×2: a large dial with the weekday and date under it.
    private UIElement LargeDial(DateTime now, string date, string weekday, string lunar)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(Dial(now, 260d, numbers: true));
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        var label = Accent(weekday);
        label.FontSize = 13d;
        line.Children.Add(label);
        var rest = lunar.Length > 0 ? $"{date} · {lunar}" : date;
        if (rest.Length > 0)
        {
            line.Children.Add(Text(rest, 13d, secondary: true, TextAlignment.Left, new Thickness(8, 0, 0, 0)));
        }
        panel.Children.Add(line);
        return panel;
    }

    private UIElement DialTile(DateTime now, double size, bool numbers)
    {
        var dial = Dial(now, size, numbers);
        dial.HorizontalAlignment = HorizontalAlignment.Center;
        dial.VerticalAlignment = VerticalAlignment.Center;
        return dial;
    }

    /// <summary>An hour and minute dial in the card's text colour on a faint face, with an accent hub.</summary>
    private FrameworkElement Dial(DateTime now, double size, bool numbers)
    {
        var k = size / 136d;
        var c = size / 2d;
        var r = c - 2d;
        var canvas = new Canvas { Width = size, Height = size };
        canvas.Children.Add(Place(new Ellipse
        {
            Width = 2 * r,
            Height = 2 * r,
            Fill = Faded(_primary, 0.08d),
            Stroke = Faded(_primary, 0.22d),
            StrokeThickness = 1d
        }, c - r, c - r));

        for (var i = 0; i < 60; i++)
        {
            var major = i % 5 == 0;
            if (numbers && major)
            {
                continue;
            }
            var angle = i * Math.PI / 30d;
            var outer = r - 4d * k;
            var inner = r - (major ? 11d : 7d) * k;
            canvas.Children.Add(new Line
            {
                X1 = c + outer * Math.Sin(angle),
                Y1 = c - outer * Math.Cos(angle),
                X2 = c + inner * Math.Sin(angle),
                Y2 = c - inner * Math.Cos(angle),
                Stroke = _primary,
                StrokeThickness = major ? 2d * k : 1d * k,
                Opacity = major ? 1d : 0.35d,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        if (numbers)
        {
            var fontSize = 15d * k;
            for (var hour = 1; hour <= 12; hour++)
            {
                var angle = hour * Math.PI / 6d;
                var radius = r - 15d * k;
                var label = Digits(hour.ToString(), fontSize, "Jost 中粗", TextAlignment.Center);
                label.Width = fontSize * 2d;
                canvas.Children.Add(Place(label, c + radius * Math.Sin(angle) - fontSize, c - radius * Math.Cos(angle) - fontSize * 0.68d));
            }
        }

        var hourAngle = ((now.Hour % 12) + now.Minute / 60d) * Math.PI / 6d;
        var minuteAngle = now.Minute * Math.PI / 30d;
        canvas.Children.Add(Hand(c, hourAngle, r * 0.5d, 5d * k));
        canvas.Children.Add(Hand(c, minuteAngle, r * 0.78d, 3.4d * k));
        if (_showSeconds)
        {
            _secondHand = new RotateTransform(now.Second * 6d, c, c);
            var hand = Hand(c, 0, r * 0.88d, 1.4d * k);
            hand.Stroke = _accent;
            hand.RenderTransform = _secondHand;
            canvas.Children.Add(hand);
        }
        canvas.Children.Add(Place(new Ellipse { Width = 9d * k, Height = 9d * k, Fill = _accent }, c - 4.5d * k, c - 4.5d * k));
        return canvas;
    }

    private Line Hand(double centre, double angle, double length, double thickness) => new()
    {
        X1 = centre,
        Y1 = centre,
        X2 = centre + length * Math.Sin(angle),
        Y2 = centre - length * Math.Cos(angle),
        Stroke = _primary,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Effect = _shadow
    };

    /// <summary>
    /// Weeks from Monday: the whole month as six rows, or this week as one. Today is filled with
    /// the accent; weekends and days outside the month are dimmed.
    /// </summary>
    private Grid CalendarGrid(DateTime now, int weeks, bool withLunar)
    {
        var start = weeks == 1
            ? now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7))
            : new DateTime(now.Year, now.Month, 1).AddDays(-(((int)new DateTime(now.Year, now.Month, 1).DayOfWeek + 6) % 7));
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var row = 0; row < weeks; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition());
        }
        for (var column = 0; column < 7; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var head = Text(MondayFirst[column].ToString(), 10d, secondary: true, TextAlignment.Center, new Thickness(0, 0, 0, 3));
            head.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(head, column);
            grid.Children.Add(head);
        }
        var marks = TodoMarks?.Invoke(start, start.AddDays(weeks * 7 - 1)) ?? TodoCalendarMarks.Empty;
        for (var i = 0; i < weeks * 7; i++)
        {
            var day = start.AddDays(i);
            var today = day == now.Date;
            var inMonth = weeks == 1 || day.Month == now.Month;
            var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var number = Digits(day.Day.ToString(), weeks == 1 ? 15d : 13d, "Jost", TextAlignment.Center);
            cell.Children.Add(number);
            TextBlock? lunarText = null;
            if (withLunar)
            {
                lunarText = Text(LunarDayText.For(day), 10d, secondary: true, TextAlignment.Center, new Thickness(0, 1, 0, 0));
                cell.Children.Add(lunarText);
            }
            var content = new Grid();
            content.Children.Add(cell);
            if (marks.HasMark(day, out var overdue))
            {
                // Overdue days use the warm dot; on today's filled cell any dot is white.
                content.Children.Add(new Ellipse
                {
                    Width = 4d,
                    Height = 4d,
                    Fill = today ? Brushes.White : overdue ? OverdueBrush : _accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 1.5d),
                    Effect = today ? null : _shadow
                });
            }
            var badge = new Border
            {
                Margin = new Thickness(1.5d),
                CornerRadius = new CornerRadius(8),
                Child = content
            };
            if (today)
            {
                badge.Background = _accent;
                number.Foreground = Brushes.White;
                number.Effect = null;
                if (lunarText is not null)
                {
                    lunarText.Foreground = Brushes.White;
                    lunarText.Effect = null;
                }
            }
            else if (!inMonth)
            {
                badge.Opacity = 0.35d;
            }
            else if (i % 7 > 4)
            {
                number.Foreground = _secondary;
            }
            Grid.SetRow(badge, 1 + i / 7);
            Grid.SetColumn(badge, i % 7);
            grid.Children.Add(badge);
        }
        return grid;
    }

    /// <summary>A 1-DIP ice-blue line that fades out at both ends.</summary>
    private Border IceRule(bool vertical)
    {
        var faded = _accent is SolidColorBrush { Color: var ink } ? Color.FromArgb(0, ink.R, ink.G, ink.B) : Colors.Transparent;
        var solid = _accent is SolidColorBrush { Color: var full } ? full : Colors.DeepSkyBlue;
        var brush = new LinearGradientBrush(
            new GradientStopCollection { new(faded, 0d), new(solid, 0.5d), new(faded, 1d) },
            new Point(0, 0),
            vertical ? new Point(0, 1) : new Point(1, 0));
        brush.Freeze();
        return vertical
            ? new Border { Width = 1d, Background = brush, Opacity = 0.8d, Effect = _shadow }
            : new Border { Height = 1d, Background = brush, Opacity = 0.8d, Effect = _shadow };
    }
    private FrameworkElement DayProgress(DateTime now, bool compact)
    {
        var share = (now.Hour * 60 + now.Minute) / 1440d;
        var track = new Grid { Height = 5d, VerticalAlignment = VerticalAlignment.Center };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(share, 0.01d), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1d - share, 0.01d), GridUnitType.Star) });
        var rail = new Border { CornerRadius = new CornerRadius(2.5d), Background = Faded(_primary, 0.16d) };
        Grid.SetColumnSpan(rail, 2);
        track.Children.Add(rail);
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5d), Background = _accent });
        var caption = Text($"今天已过 {Math.Round(share * 100)}%", 11d, secondary: true, TextAlignment.Left, default);
        if (compact)
        {
            var stack = new StackPanel();
            stack.Children.Add(track);
            caption.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(caption);
            return stack;
        }
        var row = new DockPanel();
        caption.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(caption, System.Windows.Controls.Dock.Right);
        row.Children.Add(caption);
        row.Children.Add(track);
        return row;
    }

    private TextBlock Accent(string text)
    {
        var block = Text(text, 12d, secondary: false, TextAlignment.Left, default);
        block.Foreground = _accent;
        block.FontWeight = FontWeights.SemiBold;
        return block;
    }

    private static DockPanel Frame(Thickness? margin = null) =>
        new() { Margin = margin ?? new Thickness(Inset), LastChildFill = true };

    private static T Top<T>(T element) where T : UIElement
    {
        DockPanel.SetDock(element, System.Windows.Controls.Dock.Top);
        return element;
    }

    private static T Bottom<T>(T element) where T : UIElement
    {
        DockPanel.SetDock(element, System.Windows.Controls.Dock.Bottom);
        return element;
    }

    private static T Place<T>(T element, double left, double top) where T : UIElement
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        return element;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush Faded(Brush brush, double opacity)
    {
        var copy = brush.CloneCurrentValue();
        copy.Opacity = opacity;
        copy.Freeze();
        return copy;
    }
}
