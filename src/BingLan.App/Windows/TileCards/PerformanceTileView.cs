using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows.TileCards;

/// <summary>
/// Performance tiles in the ice-blue family: thin bars, or a quiet glowing line under each large
/// number that warms above 80%. CPU, memory, upload and download always stay on screen. The
/// standard tile's first style is the card's own panel and is drawn by the window.
/// </summary>
internal sealed class PerformanceTileView : Grid
{
    private const double HotPercent = 80d;
    private static readonly Brush HotBrush = Frozen(Color.FromRgb(0xFF, 0x9F, 0x6B));

    private CardTile _tile = CardTile.Small;
    private int _style;
    private Brush _primary = Brushes.White;
    private Brush _secondary = Brushes.White;
    private Brush _cpu = Brushes.DeepSkyBlue;
    private Brush _memory = Brushes.LightBlue;
    private Effect? _shadow;
    private PerformanceSnapshot _last = new(0d, 0d, 0d, 0d, DateTimeOffset.MinValue);

    /// <summary>The last minute of CPU readings at the shared 1 Hz sampling, for the large tile's line.</summary>
    private readonly RecentValues _cpuHistory = new(60);

    public void Configure(CardTile tile, int style, Brush primary, Brush secondary, Brush cpu, Brush memory, Effect? shadow)
    {
        _tile = tile;
        _style = style;
        _primary = primary;
        _secondary = secondary;
        _cpu = cpu;
        _memory = memory;
        _shadow = shadow;
        var (width, height) = CardTileRules.Size(tile, 1d);
        Width = width;
        Height = height;
        Render();
    }

    public void Update(PerformanceSnapshot snapshot)
    {
        _last = snapshot;
        _cpuHistory.Add(snapshot.CpuPercent);
        Render();
    }

    private void Render()
    {
        Children.Clear();
        if (_tile == CardTile.Large)
        {
            Children.Add(_style == 1 ? GlowLarge() : BarsLarge());
            return;
        }
        var standard = _tile != CardTile.Small;
        // Standard style 0 is the card's own panel, so the tile's own styles start at 1 there.
        var glow = standard ? _style == 2 : _style == 1;
        Children.Add(glow
            ? standard ? GlowStandard() : GlowSmall()
            : standard ? BarsStandard() : BarsSmall());
    }

    private UIElement BarsSmall()
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 16, 18, 16) };
        panel.Children.Add(BarMetric("CPU", _last.CpuPercent, _cpu, 24d));
        panel.Children.Add(Spaced(BarMetric("内存", _last.MemoryPercent, _memory, 24d), 10d));
        panel.Children.Add(Spaced(NetRows(11.5d), 10d));
        return panel;
    }

    private UIElement BarsStandard()
    {
        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 16, 18, 16) };
        var pair = TwoColumns(BarMetric("CPU", _last.CpuPercent, _cpu, 30d), BarMetric("内存", _last.MemoryPercent, _memory, 30d));
        root.Children.Add(pair);
        var net = TwoColumns(NetPair("↑ 上传", _last.UploadBytesPerSecond), NetPair("↓ 下载", _last.DownloadBytesPerSecond));
        net.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(net);
        return root;
    }

    private UIElement GlowSmall()
    {
        var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16) };
        var rest = new StackPanel();
        rest.Children.Add(Text($"内存 {PerformanceSamplingRules.FormatPercent(_last.MemoryPercent)}", 11.5d, secondary: true));
        rest.Children.Add(Text($"↑{PerformanceSamplingRules.FormatRate(_last.UploadBytesPerSecond)}", 11.5d, secondary: true));
        rest.Children.Add(Text($"↓{PerformanceSamplingRules.FormatRate(_last.DownloadBytesPerSecond)}", 11.5d, secondary: true));
        DockPanel.SetDock(rest, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(rest);
        root.Children.Add(GlowMetric("CPU", _last.CpuPercent, _cpu, 44d));
        return root;
    }

    private UIElement GlowStandard()
    {
        var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 16, 18, 16) };
        root.Children.Add(TwoColumns(GlowMetric("CPU", _last.CpuPercent, _cpu, 52d), GlowMetric("内存", _last.MemoryPercent, _memory, 52d)));
        var net = Text(
            $"↑ {PerformanceSamplingRules.FormatRate(_last.UploadBytesPerSecond)}    ↓ {PerformanceSamplingRules.FormatRate(_last.DownloadBytesPerSecond)}",
            12d,
            secondary: true);
        net.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(net);
        return root;
    }

    // 2×2: CPU and memory as large numbers over bars, the last minute of CPU, then the network.
    private UIElement BarsLarge()
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        var net = TwoColumns(NetPair("↑ 上传", _last.UploadBytesPerSecond), NetPair("↓ 下载", _last.DownloadBytesPerSecond));
        DockPanel.SetDock(net, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(net);
        var top = new StackPanel();
        top.Children.Add(BarMetric("CPU", _last.CpuPercent, _cpu, 40d));
        top.Children.Add(Spaced(BarMetric("内存", _last.MemoryPercent, _memory, 40d), 14d));
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var trend = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 12) };
        trend.Children.Add(Text("CPU · 最近 1 分钟", 11d, secondary: true));
        trend.Children.Add(Spaced(Sparkline(64d), 4d));
        root.Children.Add(trend);
        return root;
    }

    // 2×2: the two large numbers with their glowing lines, the last minute of CPU, the network.
    private UIElement GlowLarge()
    {
        var root = new DockPanel { Margin = new Thickness(20) };
        var net = Text(
            $"↑ {PerformanceSamplingRules.FormatRate(_last.UploadBytesPerSecond)}    ↓ {PerformanceSamplingRules.FormatRate(_last.DownloadBytesPerSecond)}",
            12d,
            secondary: true);
        net.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(net, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(net);
        var top = TwoColumns(GlowMetric("CPU", _last.CpuPercent, _cpu, 68d), GlowMetric("内存", _last.MemoryPercent, _memory, 68d));
        DockPanel.SetDock(top, System.Windows.Controls.Dock.Top);
        root.Children.Add(top);
        var line = Sparkline(64d);
        line.VerticalAlignment = VerticalAlignment.Bottom;
        root.Children.Add(line);
        return root;
    }

    /// <summary>
    /// The CPU readings this tile has received, as a line with a soft fill under it; it warms
    /// when the latest reading is above 80%. Empty until two readings have arrived.
    /// </summary>
    private FrameworkElement Sparkline(double height)
    {
        var values = _cpuHistory.ToList();
        var width = 2 * CardTileRules.CellSize + CardTileRules.CellGap - 40d;
        var host = new Grid { Height = height };
        if (values.Count < 2)
        {
            return host;
        }
        var hot = PerformanceSamplingRules.ClampPercent(values[^1]) >= HotPercent;
        var color = (hot ? HotBrush : _cpu) is SolidColorBrush { Color: var c } ? c : Colors.DeepSkyBlue;
        var step = width / (values.Count - 1);
        var points = new PointCollection(values.Count);
        for (var index = 0; index < values.Count; index++)
        {
            var share = PerformanceSamplingRules.ClampPercent(values[index]) / 100d;
            points.Add(new Point(index * step, height - share * (height - 2d) - 1d));
        }
        var area = new PointCollection(points) { new Point(points[^1].X, height), new Point(0d, height) };
        var fill = new LinearGradientBrush(Color.FromArgb(0x59, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90d);
        fill.Freeze();
        host.Children.Add(new System.Windows.Shapes.Polygon { Points = area, Fill = fill });
        host.Children.Add(new System.Windows.Shapes.Polyline
        {
            Points = points,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 1.5d,
            StrokeLineJoin = PenLineJoin.Round,
            Effect = _shadow
        });
        return host;
    }

    private FrameworkElement BarMetric(string label, double percent, Brush fill, double size)
    {
        var value = PerformanceSamplingRules.ClampPercent(percent);
        var stack = new StackPanel();
        var row = new DockPanel();
        var number = Digits(PerformanceSamplingRules.FormatPercent(percent), size);
        DockPanel.SetDock(number, System.Windows.Controls.Dock.Right);
        row.Children.Add(number);
        var name = Text(label, 12d, secondary: true);
        name.VerticalAlignment = VerticalAlignment.Bottom;
        name.Margin = new Thickness(0, 0, 0, size * 0.12d);
        row.Children.Add(name);
        stack.Children.Add(row);
        var bar = Bar(value / 100d, value >= HotPercent ? HotBrush : fill, 3d, glow: false);
        bar.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(bar);
        return stack;
    }

    private FrameworkElement GlowMetric(string label, double percent, Brush fill, double size)
    {
        var value = PerformanceSamplingRules.ClampPercent(percent);
        var stack = new StackPanel();
        var number = Digits($"{Math.Round(value)}", size, "Jost 细");
        number.Inlines.Add(new System.Windows.Documents.Run("%") { FontSize = size * 0.45d });
        stack.Children.Add(number);
        var line = Bar(Math.Max(value, 8d) / 100d, value >= HotPercent ? HotBrush : fill, 2d, glow: true);
        line.Margin = new Thickness(0, 6, 0, 4);
        stack.Children.Add(line);
        stack.Children.Add(Text(label, 11.5d, secondary: true));
        return stack;
    }

    /// <summary>A rounded bar filled to <paramref name="share"/>; the glow variant has no track.</summary>
    private Grid Bar(double share, Brush fill, double height, bool glow)
    {
        var track = new Grid { Height = height };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(share, 0.001d), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1d - share, 0.001d), GridUnitType.Star) });
        if (!glow)
        {
            var rail = new Border { CornerRadius = new CornerRadius(height / 2d), Background = Faded(_primary, 0.16d), Effect = _shadow };
            Grid.SetColumnSpan(rail, 2);
            track.Children.Add(rail);
        }
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(height / 2d),
            Background = fill,
            Effect = glow && fill is SolidColorBrush { Color: var color }
                ? new DropShadowEffect { Color = color, ShadowDepth = 0d, BlurRadius = 8d, Opacity = 0.6d }
                : _shadow
        });
        return track;
    }

    private DockPanel NetRows(double size)
    {
        var rows = new StackPanel();
        rows.Children.Add(NetPair("↑", _last.UploadBytesPerSecond, size));
        rows.Children.Add(NetPair("↓", _last.DownloadBytesPerSecond, size));
        var holder = new DockPanel();
        holder.Children.Add(rows);
        return holder;
    }

    private DockPanel NetPair(string label, double bytesPerSecond, double size = 12.5d)
    {
        var row = new DockPanel();
        var value = Digits(PerformanceSamplingRules.FormatRate(bytesPerSecond), size, "Jost");
        DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
        row.Children.Add(value);
        row.Children.Add(Text(label, size, secondary: true));
        return row;
    }

    private static Grid TwoColumns(UIElement left, UIElement right)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private static T Spaced<T>(T element, double top) where T : FrameworkElement
    {
        element.Margin = new Thickness(0, top, 0, 0);
        return element;
    }

    private TextBlock Digits(string text, double size, string font = "Jost")
    {
        var resolved = InstalledFontCatalog.Resolve(font);
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontFamily = InstalledFontCatalog.Create(resolved),
            FontWeight = InstalledFontCatalog.WeightOf(resolved, FontWeights.Normal),
            Foreground = _primary,
            Effect = _shadow,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
        };
    }

    private TextBlock Text(string text, double size, bool secondary) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = secondary ? _secondary : _primary,
        Effect = _shadow,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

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
