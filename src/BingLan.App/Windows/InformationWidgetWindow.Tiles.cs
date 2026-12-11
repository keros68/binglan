using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.App.Windows.TileCards;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// Hosts the grid tiles of the time, weather and performance cards. A card without a tile keeps
/// its free size and the layouts below never run; with a tile, the window takes the tile's size
/// times the screen's card scale and the content scales as a whole. Each kind's first standard
/// styles are its own free-size layout; the other layouts live in <c>TileCards</c> and get their
/// data from the window's existing clock, sampler and weather updates.
/// </summary>
public partial class InformationWidgetWindow
{
    private TimeTileView? _timeTile;
    private PerformanceTileView? _performanceTile;
    private WeatherTileView? _weatherTile;
    private PerformanceSnapshot? _lastPerformance;
    private WeatherSnapshot? _lastWeather;

    /// <summary>Counts of to-dos per day for the calendar tiles; the coordinator supplies it.</summary>
    public Func<DateTime, DateTime, TodoCalendarMarks>? TodoMarksSource { get; set; }

    /// <summary>Redraws a calendar tile after a to-do card changed.</summary>
    public void RefreshTodoMarks() => _timeTile?.Redraw();

    /// <summary>The tile this window shows, or null for a free-size card.</summary>
    private CardTile? ActiveTile =>
        _componentKind is { } kind && CardTileRules.SupportsTiles(kind) && _experience is not null
            ? _experience.GetComponent(kind).Tile
            : null;

    private void ApplyTileLayout(bool visible)
    {
        RestoreCardPanels();
        if (ActiveTile is not { } tile || _componentKind is not { } kind)
        {
            ClearTileHost();
            return;
        }

        var component = _experience.GetComponent(kind);
        var scale = CardTileRules.CoerceCardScale(_experience.CardScale);
        var content = new ScaleTransform(scale, scale);
        if (CardTileRules.UsesCardLayout(kind, tile, component.TileStyle))
        {
            ClearTileHost();
            switch (kind)
            {
                case DesktopComponentKind.TimeDate:
                    // The clock card's layouts stay in step with the layout chosen in settings.
                    component.TileStyle = (int)ClockLayoutRules.CoercePreset(State.ClockLayout);
                    ClockPanel.LayoutTransform = content;
                    break;
                case DesktopComponentKind.Performance:
                    PerformanceCard.LayoutTransform = content;
                    Grid.SetRowSpan(PerformanceCard, 3);
                    PerformanceCard.VerticalAlignment = VerticalAlignment.Center;
                    break;
                // The weather panel already scales itself to fill its frame.
            }
        }
        else
        {
            ClockPanel.Visibility = Visibility.Collapsed;
            PerformanceCard.Visibility = Visibility.Collapsed;
            WeatherCard.Visibility = Visibility.Collapsed;
            var backing = DesktopStyleRules.ResolveRenderedCard(component, CurrentStyle).BackgroundOpacity;
            var shadow = backing >= 0.05d || AccessibilityThemeManager.IsHighContrastEnabled
                ? null
                : (System.Windows.Media.Effects.Effect)FindResource("NakedTextContrastShadow");
            var primary = GetComponentTextBrush(component);
            var secondary = GetComponentSecondaryTextBrush(component, backing);
            var accent = AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.HighlightBrush
                : TryFindResource("PerformanceAccentBrush") as Brush ?? Brushes.DeepSkyBlue;
            var lightAccent = AccessibilityThemeManager.IsHighContrastEnabled
                ? SystemColors.HighlightBrush
                : IsLightInk(component) ? LightIceOnDark : LightIceOnLight;
            FrameworkElement view;
            switch (kind)
            {
                case DesktopComponentKind.Performance:
                    _timeTile = null;
                    _weatherTile = null;
                    _performanceTile ??= new PerformanceTileView();
                    _performanceTile.Configure(tile, component.TileStyle, primary, secondary, accent, lightAccent, shadow);
                    if (_lastPerformance is { } sample)
                    {
                        _performanceTile.Update(sample);
                    }
                    view = _performanceTile;
                    break;
                case DesktopComponentKind.Weather:
                    _timeTile = null;
                    _performanceTile = null;
                    _weatherTile ??= new WeatherTileView();
                    _weatherTile.Configure(tile, component.TileStyle, primary, secondary, accent, lightAccent, shadow);
                    if (_lastWeather is { } weather)
                    {
                        _weatherTile.Update(weather);
                    }
                    view = _weatherTile;
                    break;
                default:
                    _performanceTile = null;
                    _weatherTile = null;
                    _timeTile ??= new TimeTileView();
                    _timeTile.TodoMarks = TodoMarksSource;
                    _timeTile.Configure(
                        tile,
                        component.TileStyle,
                        primary,
                        secondary,
                        accent,
                        shadow,
                        GhostOpacity(component, backing),
                        component.FontFamily,
                        State.Use24HourClock,
                        State.ShowDate,
                        State.ShowDate && State.ShowLunarDate);
                    view = _timeTile;
                    break;
            }
            TileHost.Content = view;
            TileHost.LayoutTransform = content;
            TileHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        var (minWidth, minHeight) = CardTileRules.Size(CardTile.Small, scale);
        MinWidth = minWidth;
        MinHeight = minHeight;
        var (width, height) = CardTileRules.Size(tile, scale);
        // The saved size follows the tile, so the size floor and a later switch back to free
        // size both start from what is on screen.
        component.Placement.Width = width;
        component.Placement.Height = height;
        Width = width;
        Height = height;
    }

    /// <summary>Puts the free-size panels back to how the window's XAML lays them out.</summary>
    private void RestoreCardPanels()
    {
        ClockPanel.ClearValue(FrameworkElement.LayoutTransformProperty);
        PerformanceCard.ClearValue(FrameworkElement.LayoutTransformProperty);
        PerformanceCard.ClearValue(FrameworkElement.VerticalAlignmentProperty);
        Grid.SetRowSpan(PerformanceCard, 1);
    }

    private void OnTilePerformance(PerformanceSnapshot snapshot)
    {
        _lastPerformance = snapshot;
        _performanceTile?.Update(snapshot);
    }

    private void OnTileWeather(WeatherSnapshot snapshot)
    {
        _lastWeather = snapshot;
        _weatherTile?.Update(snapshot);
    }

    private static readonly Brush LightIceOnDark = FrozenBrush(Color.FromRgb(0x9A, 0xD8, 0xFF));
    private static readonly Brush LightIceOnLight = FrozenBrush(Color.FromRgb(0x5A, 0x8F, 0xB8));

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    /// <summary>Whether the card's text colour is light, meaning it sits on a dark card.</summary>
    private static bool IsLightInk(DesktopComponentState component)
    {
        try
        {
            var ink = (Color)ColorConverter.ConvertFromString(WidgetAppearanceRules.CoerceTextColor(component.Appearance.TextColor));
            return (0.2126d * ink.R + 0.7152d * ink.G + 0.0722d * ink.B) / 255d > 0.5d;
        }
        catch (FormatException)
        {
            return true;
        }
    }

    /// <summary>
    /// The weekday watermark's opacity: none on a clear card or in high contrast, a little
    /// fainter behind dark text on a light card than behind light text on a dark one.
    /// </summary>
    private static double GhostOpacity(DesktopComponentState component, double backing) =>
        AccessibilityThemeManager.IsHighContrastEnabled || backing < DesktopStyleRules.MinimumGlassDensity
            ? 0d
            : IsLightInk(component) ? 0.11d : 0.08d;

    private void ClearTileHost()
    {
        TileHost.Visibility = Visibility.Collapsed;
        TileHost.Content = null;
        TileHost.ClearValue(FrameworkElement.LayoutTransformProperty);
        _timeTile = null;
        _performanceTile = null;
        _weatherTile = null;
    }

    private void SetTile(CardTile? tile)
    {
        if (_componentKind is not { } kind || !CardTileRules.SupportsTiles(kind))
        {
            return;
        }
        var component = _experience.GetComponent(kind);
        if (component.Tile == tile)
        {
            return;
        }
        component.Tile = tile;
        component.TileStyle = tile is { } next ? CardTileRules.InitialStyle(kind, next, State.ClockLayout) : 0;
        ApplyDesktopExperience(_experience);
        NotifyStateChanged();
    }

    private void SetTileStyle(int style)
    {
        if (_componentKind is not { } kind)
        {
            return;
        }
        var component = _experience.GetComponent(kind);
        if (component.Tile is not { } tile)
        {
            return;
        }
        component.TileStyle = CardTileRules.CoerceStyle(kind, tile, style);
        if (CardTileRules.UsesClockLayout(kind, tile, component.TileStyle))
        {
            State.ClockLayout = (ClockLayoutPreset)component.TileStyle;
        }
        ApplyDesktopExperience(_experience);
        NotifyStateChanged();
    }

    /// <summary>Dragging a tile's corner picks the nearest tile the card offers when the drag ends.</summary>
    protected override void OnResizeEnded()
    {
        base.OnResizeEnded();
        if (ActiveTile is not { } current || _componentKind is not { } kind)
        {
            return;
        }
        var next = CardTileRules.Clamp(kind, CardTileRules.NearestTile(Width, Height, _experience.CardScale));
        var component = _experience.GetComponent(kind);
        if (next != current)
        {
            component.Tile = next;
            component.TileStyle = CardTileRules.InitialStyle(kind, next, State.ClockLayout);
        }
        ApplyDesktopExperience(_experience);
        NotifyStateChanged();
    }

    protected override void PopulateContextMenu(ContextMenu menu)
    {
        // The base builds the menu before this window knows its card, so the entries decide
        // whether to show each time the menu opens.
        var separator = new Separator();
        var size = new MenuItem { Header = "尺寸" };
        var style = new MenuItem { Header = "样式" };
        menu.Opened += (_, _) =>
        {
            var tiles = _componentKind is { } shown && CardTileRules.SupportsTiles(shown);
            separator.Visibility = size.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
            if (!tiles || _componentKind is not { } kind)
            {
                style.Visibility = Visibility.Collapsed;
                return;
            }
            var tile = ActiveTile;
            // A locked card keeps its size; its style can still change.
            size.IsEnabled = !IsWidgetLocked;
            size.Items.Clear();
            AddChoice(size, "自由尺寸", tile is null, () => SetTile(null));
            foreach (var option in Enum.GetValues<CardTile>().Where(option => CardTileRules.SupportsTile(kind, option)))
            {
                AddChoice(size, CardTileRules.DisplayName(option), tile == option, () => SetTile(option));
            }

            style.Items.Clear();
            style.Visibility = tile is null ? Visibility.Collapsed : Visibility.Visible;
            if (tile is { } current)
            {
                var chosen = _experience.GetComponent(kind).TileStyle;
                for (var index = 0; index < CardTileRules.StyleCount(kind, current); index++)
                {
                    var choice = index;
                    AddChoice(style, StyleName(kind, current, index), chosen == index, () => SetTileStyle(choice));
                }
            }
        };
        menu.Items.Add(separator);
        menu.Items.Add(size);
        menu.Items.Add(style);
    }

    private static void AddChoice(MenuItem parent, string header, bool isChecked, Action apply)
    {
        var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
        item.Click += (_, _) => apply();
        parent.Items.Add(item);
    }

    private static string StyleName(DesktopComponentKind kind, CardTile tile, int style) => kind switch
    {
        DesktopComponentKind.Performance => (tile, style) switch
        {
            (CardTile.Standard, 0) => "原有排版",
            (CardTile.Standard, 2) or (CardTile.Small, 1) => "微光线",
            _ => "细条"
        },
        DesktopComponentKind.Weather => (tile, style) switch
        {
            (CardTile.Standard, 0) => "原有排版",
            (CardTile.Small, 0) => "图标",
            (CardTile.Standard, 2) => "逐小时",
            _ => "温差标尺"
        },
        _ => TimeStyleName(tile, style)
    };

    private static string TimeStyleName(CardTile tile, int style) => (tile, style) switch
    {
        (CardTile.Standard, 4) => "日期与本周",
        (CardTile.Standard, 5) => "表盘与日期",
        (CardTile.Standard, 6) => "大数字与今日进度",
        (CardTile.Standard, 7) => "层叠字",
        (CardTile.Standard, 8) => "冰线竖栏",
        (CardTile.Standard, _) => ClockLayoutRules.GetDisplayName((ClockLayoutPreset)style),
        (CardTile.Large, 1) => "海报",
        (CardTile.Large, 2) => "月历",
        (CardTile.Large, 3) => "大表盘",
        (CardTile.Large, 4) => "层叠字",
        (CardTile.Large, _) => "本周日期",
        (_, 1) => "上下排列",
        (_, 2) => "表盘",
        (_, 3) => "日历页",
        (_, 4) => "数字",
        (_, 5) => "层叠字",
        _ => "居中"
    };
}
