using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// Layered-type and ice-line time layouts. The layered weekday is a faint 得意黑 watermark
/// behind the time: no shadow, fainter on light cards, and left out on clear cards where it
/// would float on the wallpaper.
/// </summary>
internal sealed partial class TimeTileView
{
    // 1×1: "周五" in the corner, the time and date along the bottom.
    private UIElement LayeredSmall(DateTime now, string hh, string mm, string? period)
    {
        var root = Clipped();
        AddGhost(root, $"周{ShortWeekdays[(int)now.DayOfWeek]}", 96d, new Thickness(0, -8, -14, 0));
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 16, 18, 16) };
        panel.Children.Add(ClockDigits($"{hh}:{mm}", 44d, "Jost 细", TextAlignment.Left));
        panel.Children.Add(Text(Join(period, ShortDate(now)), 12.5d, secondary: true, TextAlignment.Left, new Thickness(0, 6, 0, 0)));
        root.Children.Add(panel);
        return root;
    }

    // 2×1: "周五" on the right, the time and date on the left.
    private UIElement LayeredStandard(DateTime now, string hh, string mm, string lunar, string? period)
    {
        var root = Clipped();
        AddGhost(root, $"周{ShortWeekdays[(int)now.DayOfWeek]}", 132d, new Thickness(0, 12, -16, 0));
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0) };
        panel.Children.Add(ClockDigits($"{hh}:{mm}", 62d, "Jost 细", TextAlignment.Left));
        panel.Children.Add(DateLine(now, lunar, period, 14d, new Thickness(0, 8, 0, 0)));
        root.Children.Add(panel);
        return root;
    }

    // 2×2: "周" over the weekday on the right, a large time and the date at the bottom.
    private UIElement LayeredLarge(DateTime now, string hh, string mm, string lunar, string? period)
    {
        var root = Clipped();
        var ghost = AddGhost(root, $"周\n{ShortWeekdays[(int)now.DayOfWeek]}", 200d, new Thickness(0, -10, -20, 0));
        if (ghost is not null)
        {
            ghost.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            ghost.LineHeight = 190d;
        }
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(20) };
        panel.Children.Add(ClockDigits($"{hh}:{mm}", 88d, "Jost 细", TextAlignment.Left));
        panel.Children.Add(DateLine(now, lunar, period, 15d, new Thickness(0, 10, 0, 0)));
        root.Children.Add(panel);
        return root;
    }

    // 2×1: the time, a fading ice-blue line, then the weekday and lunar day written vertically.
    private UIElement IceLineStandard(DateTime now, string hh, string mm, string date, string weekday, string lunar, string? period)
    {
        var grid = new Grid { Margin = new Thickness(18, 16, 18, 16) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(ClockDigits($"{hh}:{mm}", 60d, "Jost 细", TextAlignment.Left));
        left.Children.Add(Text(Join(period, date), 13d, secondary: true, TextAlignment.Left, new Thickness(0, 8, 0, 0)));
        grid.Children.Add(left);

        var rule = IceRule(vertical: true);
        rule.Margin = new Thickness(16, 6, 16, 6);
        Grid.SetColumn(rule, 1);
        grid.Children.Add(rule);

        var days = Vertical(weekday, 24d, secondary: false);
        days.FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve("得意黑"));
        Grid.SetColumn(days, 2);
        grid.Children.Add(days);
        if (lunar.Length > 0)
        {
            var moon = Vertical(lunar, 12d, secondary: true);
            moon.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(moon, 3);
            grid.Children.Add(moon);
        }
        return grid;
    }

    private string ShortDate(DateTime now) =>
        _showDate ? $"{now.Month}月{now.Day}日 周{ShortWeekdays[(int)now.DayOfWeek]}" : "";

    private TextBlock DateLine(DateTime now, string lunar, string? period, double size, Thickness margin)
    {
        var line = Text(Join(period, ShortDate(now)), size, secondary: false, TextAlignment.Left, margin);
        if (lunar.Length > 0)
        {
            line.Inlines.Add(new System.Windows.Documents.Run($" · {lunar}") { Foreground = _secondary });
        }
        return line;
    }

    private static Grid Clipped() => new() { ClipToBounds = true };

    /// <summary>Adds the watermark at the top right, or nothing on a clear card.</summary>
    private TextBlock? AddGhost(Grid root, string text, double size, Thickness margin)
    {
        if (_ghostOpacity <= 0d)
        {
            return null;
        }
        var ghost = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = InstalledFontCatalog.Create(InstalledFontCatalog.Resolve("得意黑")),
            Foreground = _primary,
            Opacity = _ghostOpacity,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            TextAlignment = TextAlignment.Center,
            Margin = margin,
            IsHitTestVisible = false
        };
        root.Children.Add(ghost);
        return ghost;
    }

    /// <summary>Text set one character per line, for the vertical weekday and lunar day.</summary>
    private TextBlock Vertical(string text, double size, bool secondary)
    {
        var block = Text(string.Join("\n", text.ToCharArray()), size, secondary, TextAlignment.Center, default);
        block.VerticalAlignment = VerticalAlignment.Center;
        block.TextTrimming = TextTrimming.None;
        block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        block.LineHeight = size * 1.12d;
        return block;
    }
}
