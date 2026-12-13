using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// Weather tiles: a sky symbol with the temperature, or today's range as a thin ruler with the
/// current temperature marked on it. The standard tile's first style is the card's own panel
/// and is drawn by the window. Data comes from the window's existing weather refresh.
/// </summary>
internal sealed class WeatherTileView : Grid
{
    private const double Padding = 18d;

    private CardTile _tile = CardTile.Small;
    private int _style;
    private Brush _primary = Brushes.White;
    private Brush _secondary = Brushes.White;
    private Brush _accent = Brushes.DeepSkyBlue;
    private Brush _accentLight = Brushes.LightBlue;
    private Effect? _shadow;
    private WeatherSnapshot? _last;

    public void Configure(CardTile tile, int style, Brush primary, Brush secondary, Brush accent, Brush accentLight, Effect? shadow)
    {
        _tile = tile;
        _style = style;
        _primary = primary;
        _secondary = secondary;
        _accent = accent;
        _accentLight = accentLight;
        _shadow = shadow;
        var (width, height) = CardTileRules.Size(tile, 1d);
        Width = width;
        Height = height;
        Render();
    }

    public void Update(WeatherSnapshot snapshot)
    {
        _last = snapshot;
        Render();
    }

    private void Render()
    {
        Children.Clear();
        if (_tile == CardTile.Large)
        {
            Children.Add(_style == 1 ? RangeLarge() : HourlyLarge());
            return;
        }
        var standard = _tile != CardTile.Small;
        Children.Add(standard
            ? _style == 2 ? HourlyStandard() : RangeStandard()
            : _style == 1 ? RangeSmall() : IconSmall());
    }

    private string City => _last is null || _last.Status == WeatherStatus.NoCity
        ? "未选择城市"
        : WeatherSnapshot.CompactLocation(_last.City);

    private string Condition => _last?.Condition is { Length: > 0 } condition ? condition : "暂无天气";

    private string Temperature => _last?.TemperatureCelsius is { } value ? $"{value:0.#}°" : "--";

    private string Range => _last is { DailyHighCelsius: { } high, DailyLowCelsius: { } low } ? $"{high:0.#}° / {low:0.#}°" : "-- / --";

    // 1×1: icon and place on top, temperature and range below.
    private UIElement IconSmall()
    {
        var root = new DockPanel { Margin = new Thickness(Padding, 16, Padding, 16) };
        var top = new DockPanel();
        var icon = CurrentIcon(34d);
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        top.Children.Add(icon);
        var place = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        place.Children.Add(Title(City, 13d, TextAlignment.Right));
        place.Children.Add(Text(Condition, 12d, secondary: true, TextAlignment.Right));
        top.Children.Add(place);
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        bottom.Children.Add(Digits(Temperature, 46d));
        bottom.Children.Add(Text(Range, 12d, secondary: true, TextAlignment.Left));
        root.Children.Add(bottom);
        return root;
    }

    // 1×1: place, temperature and today's range as a ruler.
    private UIElement RangeSmall()
    {
        var root = new DockPanel { Margin = new Thickness(Padding, 16, Padding, 16) };
        var header = new DockPanel();
        var icon = CurrentIcon(29d);
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Right);
        header.Children.Add(icon);
        var place = new StackPanel();
        place.Children.Add(Title(City, 13d, TextAlignment.Left));
        place.Children.Add(Text(Condition, 12d, secondary: true, TextAlignment.Left));
        header.Children.Add(place);
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        root.Children.Add(header);
        var ruler = Ruler(CardTileRules.CellSize - 2 * Padding);
        DockPanel.SetDock(ruler, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(ruler);
        var temperature = Digits(Temperature, 46d);
        temperature.VerticalAlignment = VerticalAlignment.Bottom;
        temperature.Margin = new Thickness(0, 0, 0, 12);
        root.Children.Add(temperature);
        return root;
    }

    // 2×1: temperature with place and condition, then today's range as a ruler.
    private UIElement RangeStandard()
    {
        var root = new DockPanel { Margin = new Thickness(Padding, 16, Padding, 16) };
        var top = new DockPanel();
        var temperature = Digits(Temperature, 50d);
        DockPanel.SetDock(temperature, System.Windows.Controls.Dock.Left);
        top.Children.Add(temperature);
        var icon = CurrentIcon(34d);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Right);
        top.Children.Add(icon);
        var place = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        place.Children.Add(Title(City, 14d, TextAlignment.Left));
        var detail = _last?.HumidityPercent is { } humidity ? $"{Condition} · 湿度 {humidity}%" : Condition;
        place.Children.Add(Text(detail, 12d, secondary: true, TextAlignment.Left));
        top.Children.Add(place);
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        bottom.Children.Add(Text("今天的温度范围", 11.5d, secondary: true, TextAlignment.Left));
        var ruler = Ruler(2 * CardTileRules.CellSize + CardTileRules.CellGap - 2 * Padding);
        ruler.Margin = new Thickness(0, 10, 0, 0);
        bottom.Children.Add(ruler);
        root.Children.Add(bottom);
        return root;
    }

    // 2×1: icon, temperature, range and place on top; the next hours along the bottom.
    private UIElement HourlyStandard()
    {
        var root = new DockPanel { Margin = new Thickness(Padding, 16, Padding, 16) };
        var top = TopRow(46d);
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var hours = HourRow();
        hours.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(hours);
        return root;
    }

    // 2×2: the standard hourly tile on top, then today and the next two days.
    private UIElement HourlyLarge()
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        var top = TopRow(54d);
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var hours = HourRow();
        hours.Margin = new Thickness(0, 18, 0, 0);
        DockPanel.SetDock(hours, System.Windows.Controls.Dock.Top);
        root.Children.Add(hours);
        var days = DayRows(_last?.Days ?? []);
        days.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(days);
        return root;
    }

    // 2×2: place and icon, a very large temperature, today's ruler, then the next two days.
    private UIElement RangeLarge()
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        var header = new DockPanel();
        var icon = CurrentIcon(34d);
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Right);
        header.Children.Add(icon);
        var place = new StackPanel();
        place.Children.Add(Title(City, 15d, TextAlignment.Left));
        var detail = _last?.HumidityPercent is { } humidity ? $"{Condition} · 湿度 {humidity}%" : Condition;
        place.Children.Add(Text(detail, 12.5d, secondary: true, TextAlignment.Left));
        header.Children.Add(place);
        DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
        root.Children.Add(header);
        var temperature = Digits(Temperature, 84d);
        temperature.Margin = new Thickness(0, 14, 0, 12);
        DockPanel.SetDock(temperature, System.Windows.Controls.Dock.Top);
        root.Children.Add(temperature);
        var today = new StackPanel();
        today.Children.Add(Text("今天的温度范围", 11.5d, secondary: true, TextAlignment.Left));
        var ruler = Ruler(2 * CardTileRules.CellSize + CardTileRules.CellGap - 40d);
        ruler.Margin = new Thickness(0, 10, 0, 0);
        today.Children.Add(ruler);
        DockPanel.SetDock(today, System.Windows.Controls.Dock.Top);
        root.Children.Add(today);
        var days = DayRows((_last?.Days ?? []).Skip(1).ToArray());
        days.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(days);
        return root;
    }

    private DockPanel TopRow(double temperatureSize)
    {
        var top = new DockPanel();
        var icon = CurrentIcon(34d);
        icon.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(icon, System.Windows.Controls.Dock.Left);
        top.Children.Add(icon);
        var temperature = Digits(Temperature, temperatureSize);
        temperature.Margin = new Thickness(12, 0, 10, 0);
        DockPanel.SetDock(temperature, System.Windows.Controls.Dock.Left);
        top.Children.Add(temperature);
        var range = Text(Range, 12d, secondary: true, TextAlignment.Left);
        range.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(range, System.Windows.Controls.Dock.Left);
        top.Children.Add(range);
        var place = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        place.Children.Add(Title(City, 14d, TextAlignment.Right));
        var detail = _last?.HumidityPercent is { } humidity ? $"{Condition} · 湿度 {humidity}%" : Condition;
        place.Children.Add(Text(detail, 12d, secondary: true, TextAlignment.Right));
        top.Children.Add(place);
        return top;
    }

    private FrameworkElement HourRow()
    {
        if (_last?.Hours is not { Count: > 0 } hours)
        {
            return Text("暂无逐小时预报", 12d, secondary: true, TextAlignment.Left);
        }
        var row = new Grid();
        for (var index = 0; index < hours.Count; index++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var hour = hours[index];
            var cell = new StackPanel();
            cell.Children.Add(Text(index == 0 ? "现在" : $"{hour.Time.Hour}时", 12d, secondary: true, TextAlignment.Center));
            var glyph = Icon(18d, hour.Condition, hour.IsDay);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.Margin = new Thickness(0, 4, 0, 4);
            cell.Children.Add(glyph);
            cell.Children.Add(Text($"{hour.TemperatureCelsius:0}°", 12d, secondary: false, TextAlignment.Center));
            Grid.SetColumn(cell, index);
            row.Children.Add(cell);
        }
        return row;
    }

    /// <summary>
    /// One row per day: name, icon, low, a bar placed on the shared low-to-high scale of the
    /// rows shown, and high.
    /// </summary>
    private FrameworkElement DayRows(IReadOnlyList<WeatherDay> days)
    {
        var stack = new StackPanel();
        if (days.Count == 0)
        {
            stack.Children.Add(Text("暂无未来几天的预报", 12d, secondary: true, TextAlignment.Left));
            return stack;
        }
        var lowest = days.Min(day => day.LowCelsius);
        var highest = days.Max(day => day.HighCelsius);
        var span = Math.Max(1d, highest - lowest);
        var gradient = new LinearGradientBrush(ColorOf(_accentLight), ColorOf(_accent), 0d);
        gradient.Freeze();
        foreach (var day in days)
        {
            var row = new Grid { Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 9, 0, 0) };
            foreach (var width in new[] { 40d, 26d, 36d, double.NaN, 36d })
            {
                row.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = double.IsNaN(width) ? new GridLength(1, GridUnitType.Star) : new GridLength(width)
                });
            }
            var name = Text(DayName(day.Date), 12.5d, secondary: false, TextAlignment.Left);
            row.Children.Add(name);
            var glyph = Icon(18d, day.Condition);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(glyph, 1);
            row.Children.Add(glyph);
            var low = Text($"{day.LowCelsius:0}°", 12.5d, secondary: true, TextAlignment.Right);
            low.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(low, 2);
            row.Children.Add(low);
            var bar = new Grid { Height = 3d, VerticalAlignment = VerticalAlignment.Center };
            var start = (day.LowCelsius - lowest) / span;
            var end = (day.HighCelsius - lowest) / span;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(start, 0.001d), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(end - start, 0.02d), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1d - end, 0.001d), GridUnitType.Star) });
            var rail = new Border { CornerRadius = new CornerRadius(1.5d), Background = Faded(_primary, 0.16d) };
            Grid.SetColumnSpan(rail, 3);
            bar.Children.Add(rail);
            var fill = new Border { CornerRadius = new CornerRadius(1.5d), Background = gradient, Effect = _shadow };
            Grid.SetColumn(fill, 1);
            bar.Children.Add(fill);
            Grid.SetColumn(bar, 3);
            row.Children.Add(bar);
            var high = Text($"{day.HighCelsius:0}°", 12.5d, secondary: false, TextAlignment.Right);
            Grid.SetColumn(high, 4);
            row.Children.Add(high);
            stack.Children.Add(row);
        }
        return stack;
    }

    private static string DayName(DateTime date) => (date.Date - DateTime.Today).Days switch
    {
        0 => "今天",
        1 => "明天",
        2 => "后天",
        _ => $"周{"日一二三四五六"[(int)date.DayOfWeek]}"
    };

    private static Brush Faded(Brush brush, double opacity)
    {
        var copy = brush.CloneCurrentValue();
        copy.Opacity = opacity;
        copy.Freeze();
        return copy;
    }

    /// <summary>
    /// A thin bar from today's low to high with a marker at the current temperature; the
    /// marker is left out when the range is unknown.
    /// </summary>
    private StackPanel Ruler(double width)
    {
        var stack = new StackPanel();
        var track = new Grid { Height = 11d };
        var gradient = new LinearGradientBrush(ColorOf(_accentLight), ColorOf(_accent), 0d);
        gradient.Freeze();
        track.Children.Add(new Border
        {
            Height = 3d,
            CornerRadius = new CornerRadius(1.5d),
            Background = gradient,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = _shadow
        });
        if (_last is { TemperatureCelsius: { } now, DailyHighCelsius: { } high, DailyLowCelsius: { } low })
        {
            var share = high > low ? Math.Clamp((now - low) / (high - low), 0d, 1d) : 0.5d;
            track.Children.Add(new Ellipse
            {
                Width = 11d,
                Height = 11d,
                Fill = Brushes.White,
                Stroke = _accent,
                StrokeThickness = 2d,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(share * (width - 11d), 0, 0, 0)
            });
        }
        stack.Children.Add(track);
        var labels = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var high_ = Text(_last?.DailyHighCelsius is { } h ? $"{h:0.#}°" : "--", 11.5d, secondary: true, TextAlignment.Right);
        DockPanel.SetDock(high_, System.Windows.Controls.Dock.Right);
        labels.Children.Add(high_);
        labels.Children.Add(Text(_last?.DailyLowCelsius is { } l ? $"{l:0.#}°" : "--", 11.5d, secondary: true, TextAlignment.Left));
        stack.Children.Add(labels);
        return stack;
    }

    private WeatherGlyph CurrentIcon(double size) => Icon(size, _last?.Condition, _last?.IsDay);

    private WeatherGlyph Icon(double size, string? condition, bool? isDay = null) => new()
    {
        Width = size,
        Height = size,
        Ink = _primary,
        VerticalAlignment = VerticalAlignment.Top,
        Kind = WeatherIconRules.FromCondition(condition, isDay),
        Effect = _shadow
    };

    private TextBlock Digits(string text, double size)
    {
        var resolved = InstalledFontCatalog.Resolve("Jost 细");
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = InstalledFontCatalog.Create(resolved),
            FontWeight = InstalledFontCatalog.WeightOf(resolved, FontWeights.Light),
            Foreground = _primary,
            Effect = _shadow,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
        };
    }

    private TextBlock Title(string text, double size, TextAlignment alignment)
    {
        var block = Text(text, size, secondary: false, alignment);
        block.FontWeight = FontWeights.SemiBold;
        return block;
    }

    private TextBlock Text(string text, double size, bool secondary, TextAlignment alignment) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = secondary ? _secondary : _primary,
        Effect = _shadow,
        TextAlignment = alignment,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private static Color ColorOf(Brush brush) => brush is SolidColorBrush { Color: var color } ? color : Colors.DeepSkyBlue;
}
