using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BingLan.App.Windows.TileCards;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// Hosts the grid tiles of the time card. A card without a tile keeps its free size and the
/// layouts below never run; with a tile, the window takes the tile's size times the screen's
/// card scale and the content scales as a whole. The tile layouts live in <c>TileCards</c>.
/// </summary>
public partial class InformationWidgetWindow
{
    private TimeTileView? _timeTile;

    /// <summary>Counts of to-dos per day for the calendar tiles; the coordinator supplies it.</summary>
    public Func<DateTime, DateTime, TodoCalendarMarks>? TodoMarksSource { get; set; }

    /// <summary>Redraws a calendar tile after a to-do card changed.</summary>
    public void RefreshTodoMarks() => _timeTile?.Redraw();

    /// <summary>The tile this window shows, or null for a free-size card.</summary>
    private CardTile? ActiveTile =>
        _componentKind == DesktopComponentKind.TimeDate && _experience is not null
            ? _experience.GetComponent(DesktopComponentKind.TimeDate).Tile
            : null;

    private void ApplyTileLayout(DesktopComponentState timeDate, bool showTimeDate)
    {
        if (ActiveTile is not { } tile)
        {
            ClearTileHost();
            ClockPanel.ClearValue(FrameworkElement.LayoutTransformProperty);
            return;
        }

        var scale = CardTileRules.CoerceCardScale(_experience.CardScale);
        var content = new ScaleTransform(scale, scale);
        if (CardTileRules.UsesClockLayout(DesktopComponentKind.TimeDate, tile, timeDate.TileStyle))
        {
            // The standard tile's first styles are the clock card's own layouts, kept in step
            // with the layout chosen in settings.
            timeDate.TileStyle = (int)ClockLayoutRules.CoercePreset(State.ClockLayout);
            ClearTileHost();
            ClockPanel.LayoutTransform = content;
        }
        else
        {
            ClockPanel.Visibility = Visibility.Collapsed;
            ClockPanel.ClearValue(FrameworkElement.LayoutTransformProperty);
            var backing = DesktopStyleRules.ResolveRenderedCard(timeDate, CurrentStyle).BackgroundOpacity;
            var shadow = backing >= 0.05d || AccessibilityThemeManager.IsHighContrastEnabled
                ? null
                : (System.Windows.Media.Effects.Effect)FindResource("NakedTextContrastShadow");
            _timeTile ??= new TimeTileView();
            _timeTile.TodoMarks = TodoMarksSource;
            _timeTile.Configure(
                tile,
                timeDate.TileStyle,
                GetComponentTextBrush(timeDate),
                GetComponentSecondaryTextBrush(timeDate, backing),
                AccessibilityThemeManager.IsHighContrastEnabled
                    ? SystemColors.HighlightBrush
                    : TryFindResource("PerformanceAccentBrush") as Brush ?? Brushes.DeepSkyBlue,
                shadow,
                GhostOpacity(timeDate, backing),
                timeDate.FontFamily,
                State.Use24HourClock,
                State.ShowDate,
                State.ShowDate && State.ShowLunarDate);
            TileHost.Content = _timeTile;
            TileHost.LayoutTransform = content;
            TileHost.Visibility = showTimeDate ? Visibility.Visible : Visibility.Collapsed;
        }

        var (minWidth, minHeight) = CardTileRules.Size(CardTile.Small, scale);
        MinWidth = minWidth;
        MinHeight = minHeight;
        var (width, height) = CardTileRules.Size(tile, scale);
        // The saved size follows the tile, so the size floor and a later switch back to free
        // size both start from what is on screen.
        timeDate.Placement.Width = width;
        timeDate.Placement.Height = height;
        Width = width;
        Height = height;
    }

    /// <summary>
    /// The weekday watermark's opacity: none on a clear card or in high contrast, a little
    /// fainter behind dark text on a light card than behind light text on a dark one.
    /// </summary>
    private static double GhostOpacity(DesktopComponentState component, double backing)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled || backing < DesktopStyleRules.MinimumGlassDensity)
        {
            return 0d;
        }
        try
        {
            var ink = (Color)ColorConverter.ConvertFromString(WidgetAppearanceRules.CoerceTextColor(component.Appearance.TextColor));
            var luminance = (0.2126d * ink.R + 0.7152d * ink.G + 0.0722d * ink.B) / 255d;
            return luminance > 0.5d ? 0.11d : 0.08d;
        }
        catch (FormatException)
        {
            return 0.11d;
        }
    }

    private void ClearTileHost()
    {
        TileHost.Visibility = Visibility.Collapsed;
        TileHost.Content = null;
        TileHost.ClearValue(FrameworkElement.LayoutTransformProperty);
        _timeTile = null;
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

    /// <summary>Dragging a tile's corner picks the nearest tile when the drag ends.</summary>
    protected override void OnResizeEnded()
    {
        base.OnResizeEnded();
        if (ActiveTile is not { } current || _componentKind is not { } kind)
        {
            return;
        }
        var next = CardTileRules.NearestTile(Width, Height, _experience.CardScale);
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
            var tiles = _componentKind == DesktopComponentKind.TimeDate;
            separator.Visibility = size.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
            if (!tiles)
            {
                style.Visibility = Visibility.Collapsed;
                return;
            }
            var tile = ActiveTile;
            // A locked card keeps its size; its style can still change.
            size.IsEnabled = !IsWidgetLocked;
            size.Items.Clear();
            AddChoice(size, "自由尺寸", tile is null, () => SetTile(null));
            foreach (var option in Enum.GetValues<CardTile>())
            {
                AddChoice(size, CardTileRules.DisplayName(option), tile == option, () => SetTile(option));
            }

            style.Items.Clear();
            style.Visibility = tile is null ? Visibility.Collapsed : Visibility.Visible;
            if (tile is { } current)
            {
                var chosen = _experience.GetComponent(DesktopComponentKind.TimeDate).TileStyle;
                for (var index = 0; index < CardTileRules.StyleCount(DesktopComponentKind.TimeDate, current); index++)
                {
                    var choice = index;
                    AddChoice(style, TimeStyleName(current, index), chosen == index, () => SetTileStyle(choice));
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
