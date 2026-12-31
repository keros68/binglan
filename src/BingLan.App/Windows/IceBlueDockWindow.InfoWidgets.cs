using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using BingLan.App.Windows.TileCards;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Brush = System.Windows.Media.Brush;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace BingLan.App.Windows;

/// <summary>
/// One-cell information widgets: weather, date, CPU and network speed. Weather and date follow
/// the widgets' minute tick (weather also asks the shared service to refresh when due); CPU and
/// network speed follow the shared performance sampler, which the host runs only while one of
/// them is on.
/// </summary>
public partial class IceBlueDockWindow
{
    private IPerformanceSamplingService? _performanceSampler;
    private readonly PerformanceProjection _performance;
    internal event Action? PerformanceDemandChanged;
    internal bool HasOpenPerformanceDetails => _performancePanel is not null;
    internal bool HasVisiblePerformanceDemand => !_closing && !_sessionLocked &&
        ((IsVisible && (_cpuWidget is not null || _netWidget is not null)) || HasOpenPerformanceDetails);

    private void UpdatePerformanceDemand()
    {
        var active = HasVisiblePerformanceDemand;
        if (_performance.Active == active) return;
        _performance.Active = active;
        if (active && _performance.Latest is { } sample) UpdatePerformanceWidgets(sample);
        PerformanceDemandChanged?.Invoke();
    }

    private void OnPerformanceVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        UpdatePerformanceDemand();

    private WeatherGlyph? _weatherIcon;
    private TextBlock? _weatherTemperature;
    private FrameworkElement? _weatherWidget;
    private TextBlock? _dateMonth;
    private TextBlock? _dateDay;
    private Path? _cpuRing;
    private TextBlock? _cpuText;
    private FrameworkElement? _cpuWidget;
    private TextBlock? _netUp;
    private TextBlock? _netDown;
    private FrameworkElement? _netWidget;
    private PerformanceTileView? _performancePanel;

    /// <summary>The shared performance sampler; the Dock only listens to it.</summary>
    internal IPerformanceSamplingService? PerformanceSampler
    {
        get => _performanceSampler;
        set
        {
            if (_performanceSampler is { } previous)
            {
                _performance.Active = false;
                previous.Sampled -= _performance.Receive;
                IsVisibleChanged -= OnPerformanceVisibilityChanged;
            }
            _performanceSampler = value;
            if (value is not null)
            {
                value.Sampled += _performance.Receive;
                IsVisibleChanged += OnPerformanceVisibilityChanged;
                _performance.Active = HasVisiblePerformanceDemand;
            }
        }
    }

    private int InfoWidgetCount => ControlCenterServices is null ? 0 : Math.Min(_infoWidgetLimit, DockWidgetRules.InfoWidgetCount(_state));

    private void ResetInfoWidgets()
    {
        _weatherIcon = null;
        _weatherTemperature = null;
        _weatherWidget = null;
        _dateMonth = null;
        _dateDay = null;
        _cpuRing = null;
        _cpuText = null;
        _cpuWidget = null;
        _netUp = null;
        _netDown = null;
        _netWidget = null;
    }

    private void AddInfoWidgets()
    {
        if (ControlCenterServices is null)
        {
            return;
        }
        var remaining = InfoWidgetCount;
        if (_state.ShowWeatherWidget && remaining-- > 0)
        {
            ItemPanel.Children.Add(BuildWeatherWidget());
        }
        var dateOnly = DockWidgetRules.ClockDisplayMode(_state) == DockClockDisplayMode.DateOnly && remaining-- > 0;
        if (dateOnly)
        {
            ItemPanel.Children.Add(BuildDateWidget());
        }
        if (_state.ShowCpuWidget && remaining-- > 0)
        {
            ItemPanel.Children.Add(BuildCpuWidget());
        }
        if (_state.ShowNetSpeedWidget && remaining > 0)
        {
            ItemPanel.Children.Add(BuildNetSpeedWidget());
        }
        if (_weatherWidget is not null || dateOnly)
        {
            _minuteWidgets = true;
            ArmClockTimer();
        }
        if (_performance.Active && _performance.Latest is { } sample) UpdatePerformanceWidgets(sample);
    }

    private Button InfoButton(FrameworkElement content, string name, string toolTip)
    {
        var button = new Button
        {
            Content = content,
            Padding = RunningDotPadding(),
            Width = _effectiveIconSize + 16,
            Height = _effectiveIconSize + 16,
            Margin = IsVertical ? new Thickness(0, 4, 0, 4) : new Thickness(4, 0, 4, 0),
            Style = (Style)Resources["DockItemButtonStyle"],
            ToolTip = toolTip,
            Focusable = true
        };
        ApplyToolTipPlacement(button);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private TextBlock InkText(double size, FontWeight? weight = null)
    {
        var text = new TextBlock
        {
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "DockRunningDotBrush");
        return text;
    }

    // ---- Weather ----

    private FrameworkElement BuildWeatherWidget()
    {
        var size = _effectiveIconSize;
        _weatherIcon = new WeatherGlyph
        {
            Width = size * 0.46,
            Height = size * 0.46,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _weatherIcon.SetResourceReference(WeatherGlyph.InkProperty, "DockRunningDotBrush");
        _weatherTemperature = InkText(Math.Clamp(size * 0.3, 10, 15), FontWeights.SemiBold);
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_weatherIcon);
        stack.Children.Add(_weatherTemperature);
        var button = InfoButton(stack, "天气", "天气");
        button.Click += (_, _) => ToggleWidgetPanel(button, "weather", BuildWeatherPanel);
        _weatherWidget = button;
        UpdateWeatherWidget(refreshIfDue: true);
        return button;
    }

    private void UpdateWeatherWidget(bool refreshIfDue)
    {
        if (_weatherIcon is null || _weatherTemperature is null || _weatherWidget is null
            || ControlCenterServices?.Environment is not { } environment)
        {
            return;
        }
        if (refreshIfDue)
        {
            environment.RefreshWeatherIfDue();
        }
        var weather = environment.ReadWeather();
        _weatherIcon.Kind = WeatherIconRules.FromCondition(weather?.Condition, weather?.IsDay);
        _weatherTemperature.Text = DockWidgetRules.Temperature(weather?.TemperatureCelsius);
        var name = weather is null
            ? "天气：还没有数据，请在天气设置里选择城市"
            : $"天气：{weather.City} {weather.Condition} {DockWidgetRules.Temperature(weather.TemperatureCelsius)}";
        _weatherWidget.ToolTip = name.Replace("天气：", string.Empty, StringComparison.Ordinal);
        AutomationProperties.SetName(_weatherWidget, name);
    }

    private FrameworkElement BuildWeatherPanel(NonActivatingPopupMenu menu)
    {
        var tile = new WeatherTileView();
        // The weather card's hourly tile, from the same cached request.
        tile.Configure(CardTile.Standard, 2, menu.TextBrush, Muted(menu.TextBrush), IceBlue, IceBlue, null);
        if (ControlCenterServices?.Environment.ReadWeather() is { } weather)
        {
            tile.Update(weather);
        }
        AutomationProperties.SetName(tile, "天气详情");
        return tile;
    }

    // ---- Date ----

    private FrameworkElement BuildDateWidget()
    {
        var size = _effectiveIconSize;
        _dateMonth = new TextBlock
        {
            FontSize = Math.Clamp(size * 0.23, 8, 14),
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _dateDay = new TextBlock
        {
            FontSize = Math.Clamp(size * 0.51, 13, 30),
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0x28, 0x3C)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        // A calendar page as large as an app icon: a coloured strip with the month over the day.
        var page = new Grid { Width = size, Height = size, ClipToBounds = true };
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(size * 0.3) });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var paper = new Border { CornerRadius = new CornerRadius(size * 0.21), Background = Brushes.White };
        Grid.SetRowSpan(paper, 2);
        var strip = new Border
        {
            CornerRadius = new CornerRadius(size * 0.21, size * 0.21, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0xE0, 0x45, 0x6A)),
            Child = _dateMonth
        };
        page.Children.Add(paper);
        page.Children.Add(strip);
        Grid.SetRow(_dateDay, 1);
        page.Children.Add(_dateDay);
        var button = InfoButton(page, "日期", "日历");
        button.Click += (_, _) => OpenCalendar(button);
        UpdateDateWidget();
        return button;
    }

    private void UpdateDateWidget()
    {
        if (_dateMonth is null || _dateDay is null)
        {
            return;
        }
        var now = DateTime.Now;
        _dateMonth.Text = DockWidgetRules.DateMonth(now);
        _dateDay.Text = now.Day.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_dateDay.Parent is FrameworkElement page && page.Parent is Button button)
        {
            AutomationProperties.SetName(button, $"日期：{DockWidgetRules.ClockDate(now)}");
        }
    }

    // ---- CPU and network speed ----

    private FrameworkElement BuildCpuWidget()
    {
        var size = _effectiveIconSize * 0.82;
        var track = new Ellipse { Width = size, Height = size, StrokeThickness = Math.Max(2.5, size * 0.1), Opacity = 0.3 };
        track.SetResourceReference(Shape.StrokeProperty, "DockRunningDotBrush");
        _cpuRing = new Path
        {
            Width = size,
            Height = size,
            Stroke = IceBlue,
            StrokeThickness = Math.Max(2.5, size * 0.1),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        _cpuText = InkText(Math.Clamp(size * 0.28, 9, 13), FontWeights.SemiBold);
        _cpuText.VerticalAlignment = VerticalAlignment.Center;
        var ring = new Grid { Width = size, Height = size };
        ring.Children.Add(track);
        ring.Children.Add(_cpuRing);
        ring.Children.Add(_cpuText);
        var button = InfoButton(ring, "CPU", "CPU");
        button.Click += (_, _) => ToggleWidgetPanel(button, "performance", BuildPerformancePanel);
        _cpuWidget = button;
        _cpuText.Text = "--";
        return button;
    }

    private FrameworkElement BuildNetSpeedWidget()
    {
        var size = Math.Clamp(_effectiveIconSize * 0.27, 9, 13);
        _netUp = InkText(size);
        _netDown = InkText(size);
        _netUp.Text = "↑ --";
        _netDown.Text = "↓ --";
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_netUp);
        stack.Children.Add(_netDown);
        var button = InfoButton(stack, "网速", "上传与下载");
        button.Click += (_, _) => ToggleWidgetPanel(button, "performance", BuildPerformancePanel);
        _netWidget = button;
        return button;
    }

    private void UpdatePerformanceWidgets(PerformanceSnapshot snapshot)
    {
        if (_cpuRing is not null && _cpuText is not null && _cpuWidget is not null)
        {
            var percent = Math.Clamp(snapshot.CpuPercent, 0, 100);
            _cpuText.Text = $"{percent:0}%";
            _cpuRing.Data = RingArc(_cpuRing.Width, _cpuRing.StrokeThickness, percent / 100d);
            _cpuRing.Stroke = percent >= 80 ? WarmBrush : IceBlue;
            AutomationProperties.SetName(_cpuWidget, $"CPU：{percent:0}%");
        }
        if (_netUp is not null && _netDown is not null && _netWidget is not null)
        {
            _netUp.Text = $"↑{DockWidgetRules.CompactRate(snapshot.UploadBytesPerSecond)}";
            _netDown.Text = $"↓{DockWidgetRules.CompactRate(snapshot.DownloadBytesPerSecond)}";
            var name = $"上传 {PerformanceSamplingRules.FormatRate(snapshot.UploadBytesPerSecond)}，下载 {PerformanceSamplingRules.FormatRate(snapshot.DownloadBytesPerSecond)}";
            _netWidget.ToolTip = name;
            AutomationProperties.SetName(_netWidget, $"网速：{name}");
        }
        _performancePanel?.Update(snapshot);
    }

    private static readonly SolidColorBrush WarmBrush = FrozenBrush(Color.FromRgb(0xFF, 0x9F, 0x6B));

    /// <summary>An arc from twelve o'clock, clockwise, covering the given share of the ring.</summary>
    private static Geometry RingArc(double size, double thickness, double share)
    {
        if (share <= 0.001)
        {
            return Geometry.Empty;
        }
        var radius = (size - thickness) / 2;
        var center = new Point(size / 2, size / 2);
        if (share >= 0.999)
        {
            return new EllipseGeometry(center, radius, radius);
        }
        var angle = share * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, share > 0.5, SweepDirection.Clockwise, true));
        var geometry = new PathGeometry([figure]);
        geometry.Freeze();
        return geometry;
    }

    private FrameworkElement BuildPerformancePanel(NonActivatingPopupMenu menu)
    {
        var tile = new PerformanceTileView();
        // The performance card's thin-bar tile; it follows the same samples while open.
        tile.Configure(CardTile.Standard, 1, menu.TextBrush, Muted(menu.TextBrush), IceBlue, IceBlue, null);
        if (_performance.Latest is { } sample)
        {
            tile.Update(sample);
        }
        _performancePanel = tile;
        _performance.Active = HasVisiblePerformanceDemand;
        PerformanceDemandChanged?.Invoke();
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_performancePanel, tile))
            {
                _performancePanel = null;
                _performance.Active = HasVisiblePerformanceDemand;
                PerformanceDemandChanged?.Invoke();
            }
        };
        var stack = new StackPanel();
        stack.Children.Add(tile);
        var link = new Button
        {
            Content = "任务管理器 ›",
            Margin = new Thickness(0, 6, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Style = (Style)Resources["DockItemButtonStyle"],
            Foreground = menu.TextBrush,
            Padding = new Thickness(10, 4, 10, 4)
        };
        AutomationProperties.SetName(link, "打开任务管理器");
        link.Click += (_, _) =>
        {
            menu.IsOpen = false;
            ControlCenterServices?.Environment.OpenTaskManagerPerformance();
        };
        stack.Children.Add(link);
        stack.Height = tile.Height + 40;
        AutomationProperties.SetName(stack, "性能详情");
        return stack;
    }
}
