using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using BingLan.Core.Services;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// Widget-style time layouts: one large element per tile (a dial, the day number or the time),
/// small secondary text around it, and the ice-blue accent only on the weekday and today.
/// Everything redraws once a minute; the dial has no second hand.
/// </summary>
internal sealed partial class TimeTileView
{
    private const double Inset = 16d;
    private const string MondayFirst = "一二三四五六日";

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
        var time = Digits($"{hh}:{mm}", 50d, "Jost 中粗", TextAlignment.Left);
        time.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(time);
        return root;
    }

    // 2×1: the day and time on the left, this month on the right.
    private UIElement StandardMonth(DateTime now, string hh, string mm, string weekday, string lunar, string? period)
    {
        var grid = new Grid { Margin = new Thickness(Inset) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var left = Frame(margin: default);
        left.Children.Add(Top(Accent(weekday)));
        var day = Digits(now.Day.ToString(), 64d, "Jost 细", TextAlignment.Left);
        day.Margin = new Thickness(-2, 0, 0, 0);
        left.Children.Add(Top(day));
        if (lunar.Length > 0)
        {
            left.Children.Add(Bottom(Text(lunar, 11.5d, secondary: true, TextAlignment.Left, default)));
        }
        var time = Digits(Join(period, $"{hh}:{mm}"), 22d, "Jost 中粗", TextAlignment.Left);
        time.VerticalAlignment = VerticalAlignment.Bottom;
        left.Children.Add(Bottom(time));
        grid.Children.Add(left);

        var right = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        var month = Accent($"{now.Month}月");
        month.FontSize = 11d;
        month.Margin = new Thickness(0, 0, 0, 4);
        right.Children.Add(Top(month));
        right.Children.Add(MonthGrid(now, withLunar: false));
        var rule = new Border { BorderBrush = Faded(_primary, 0.14d), BorderThickness = new Thickness(1, 0, 0, 0) };
        Grid.SetColumn(rule, 1);
        Grid.SetColumn(right, 1);
        grid.Children.Add(rule);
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
        var time = Digits($"{hh}:{mm}", 40d, "Jost 中粗", TextAlignment.Left);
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
        var time = Digits($"{hh}:{mm}", 78d, "Jost 极细", TextAlignment.Left);
        time.VerticalAlignment = VerticalAlignment.Bottom;
        time.Margin = new Thickness(-3, 0, 0, 6);
        root.Children.Add(time);
        return root;
    }

    // 2×2: weekday, day number and time over this month, each day with its lunar name.
    private UIElement LargeMonth(DateTime now, string hh, string mm, string weekday, string lunar, string? period)
    {
        var root = Frame(margin: new Thickness(18));
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        var label = Accent(weekday);
        label.FontSize = 13d;
        head.Children.Add(label);
        if (lunar.Length > 0)
        {
            head.Children.Add(Text(lunar, 12d, secondary: true, TextAlignment.Left, new Thickness(10, 0, 0, 0)));
        }
        root.Children.Add(Top(head));

        var hero = new DockPanel { Margin = new Thickness(0, 2, 0, 12) };
        var day = Digits(now.Day.ToString(), 58d, "Jost 细", TextAlignment.Left);
        hero.Children.Add(day);
        var time = Digits(Join(period, $"{hh}:{mm}"), 30d, "Jost 中粗", TextAlignment.Right);
        time.HorizontalAlignment = HorizontalAlignment.Right;
        time.VerticalAlignment = VerticalAlignment.Bottom;
        hero.Children.Add(time);
        root.Children.Add(Top(hero));
        root.Children.Add(MonthGrid(now, withLunar: _showLunar));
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

    /// <summary>This month from Monday, today in the accent colour, weekends and other months dimmed.</summary>
    private UniformGrid MonthGrid(DateTime now, bool withLunar)
    {
        var first = new DateTime(now.Year, now.Month, 1);
        var offset = ((int)first.DayOfWeek + 6) % 7;
        var days = offset + DateTime.DaysInMonth(now.Year, now.Month);
        var rows = (days + 6) / 7;
        var grid = new UniformGrid { Columns = 7, Rows = rows + 1, VerticalAlignment = VerticalAlignment.Top };
        foreach (var name in MondayFirst)
        {
            var head = Text(name.ToString(), 10d, secondary: true, TextAlignment.Center, default);
            head.FontWeight = FontWeights.SemiBold;
            grid.Children.Add(head);
        }
        for (var i = 0; i < rows * 7; i++)
        {
            var day = first.AddDays(i - offset);
            var today = day == now.Date;
            var inMonth = day.Month == now.Month;
            var cell = new StackPanel();
            var number = Digits(day.Day.ToString(), withLunar ? 13d : 12.5d, "Jost 中粗", TextAlignment.Center);
            cell.Children.Add(number);
            TextBlock? lunarText = null;
            if (withLunar)
            {
                lunarText = Text(LunarDayText.For(day), 8.5d, secondary: true, TextAlignment.Center, new Thickness(0, 1, 0, 0));
                cell.Children.Add(lunarText);
            }
            var badge = new Border
            {
                Margin = new Thickness(1.5d, 1d, 1.5d, 1d),
                Padding = new Thickness(0, withLunar ? 2 : 1.5d, 0, withLunar ? 2 : 1.5d),
                CornerRadius = new CornerRadius(8),
                Child = cell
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
            grid.Children.Add(badge);
        }
        return grid;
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

    private static Brush Faded(Brush brush, double opacity)
    {
        var copy = brush.CloneCurrentValue();
        copy.Opacity = opacity;
        copy.Freeze();
        return copy;
    }
}
