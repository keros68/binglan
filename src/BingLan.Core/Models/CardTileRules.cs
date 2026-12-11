namespace BingLan.Core.Models;

/// <summary>The grid sizes a tile card can take: one cell, two cells side by side, or two by two.</summary>
public enum CardTile
{
    Small = 0,
    Standard = 1,
    Large = 2
}

/// <summary>
/// Sizes, styles and scale of tile cards (time, weather, performance). Sizes are DIPs at card
/// scale 1, which Windows display scaling already enlarges per monitor; the per-screen card
/// scale only adjusts that when the user wants larger or smaller cards. A card without a tile
/// keeps the free size it had before tiles existed.
/// </summary>
public static class CardTileRules
{
    public const double CellSize = 168d;
    public const double CellGap = 12d;
    public const double DefaultCardScale = 1d;
    public const double MinimumCardScale = 0.75d;
    public const double MaximumCardScale = 1.5d;

    // A resize past this share of the next cell picks the bigger tile.
    private const double TileThreshold = 1.45d;

    public static bool SupportsTiles(DesktopComponentKind kind) =>
        kind is DesktopComponentKind.TimeDate or DesktopComponentKind.Weather or DesktopComponentKind.Performance;

    /// <summary>Weather and performance offer the small and standard tiles; time offers all three.</summary>
    public static bool SupportsTile(DesktopComponentKind kind, CardTile tile) =>
        SupportsTiles(kind) && Enum.IsDefined(tile) && (kind == DesktopComponentKind.TimeDate || tile != CardTile.Large);

    /// <summary>The tile a card can take nearest to the one asked for.</summary>
    public static CardTile Clamp(DesktopComponentKind kind, CardTile tile) =>
        SupportsTile(kind, tile) ? tile : CardTile.Standard;

    public static (int Columns, int Rows) Cells(CardTile tile) => tile switch
    {
        CardTile.Small => (1, 1),
        CardTile.Large => (2, 2),
        _ => (2, 1)
    };

    public static string DisplayName(CardTile tile) => tile switch
    {
        CardTile.Small => "小 1×1",
        CardTile.Large => "大 2×2",
        _ => "标准 2×1"
    };

    /// <summary>The tile's size in DIPs at the given card scale.</summary>
    public static (double Width, double Height) Size(CardTile tile, double cardScale)
    {
        var (columns, rows) = Cells(tile);
        var scale = CoerceCardScale(cardScale);
        return ((columns * CellSize + (columns - 1) * CellGap) * scale, (rows * CellSize + (rows - 1) * CellGap) * scale);
    }

    /// <summary>The tile nearest to a size the user dragged a card to.</summary>
    public static CardTile NearestTile(double width, double height, double cardScale)
    {
        var pitch = (CellSize + CellGap) * CoerceCardScale(cardScale);
        if (!double.IsFinite(width) || !double.IsFinite(height) || pitch <= 0)
        {
            return CardTile.Standard;
        }
        if (height / pitch > TileThreshold)
        {
            return CardTile.Large;
        }
        return width / pitch > TileThreshold ? CardTile.Standard : CardTile.Small;
    }

    /// <summary>
    /// Styles a card offers at a tile. The time card keeps its earlier layouts first (the four
    /// clock layouts on the standard tile, two on the others) and adds the widget-style ones
    /// after them; weather and performance have two each.
    /// </summary>
    public static int StyleCount(DesktopComponentKind kind, CardTile tile) =>
        kind == DesktopComponentKind.TimeDate
            ? tile switch
            {
                CardTile.Standard => ClockLayoutCount + 5,
                CardTile.Large => 5,
                _ => 6
            }
            : tile == CardTile.Standard ? 3 : 2;

    /// <summary>
    /// A tile drawn by the card's own free-size layout: the clock card's layouts on the standard
    /// time tile, and the first style of the standard weather and performance tiles.
    /// </summary>
    public static bool UsesCardLayout(DesktopComponentKind kind, CardTile tile, int style) =>
        kind == DesktopComponentKind.TimeDate
            ? UsesClockLayout(kind, tile, style)
            : SupportsTiles(kind) && tile == CardTile.Standard && style == 0;

    /// <summary>A standard time tile whose style is one of the clock card's own layouts.</summary>
    public static bool UsesClockLayout(DesktopComponentKind kind, CardTile tile, int style) =>
        kind == DesktopComponentKind.TimeDate && tile == CardTile.Standard && style >= 0 && style < ClockLayoutCount;

    private static int ClockLayoutCount => Enum.GetValues<ClockLayoutPreset>().Length;
    public static int CoerceStyle(DesktopComponentKind kind, CardTile tile, int style) =>
        style >= 0 && style < StyleCount(kind, tile) ? style : 0;

    /// <summary>The style a card starts with when it first takes a tile.</summary>
    public static int InitialStyle(DesktopComponentKind kind, CardTile tile, ClockLayoutPreset clockLayout) =>
        kind == DesktopComponentKind.TimeDate && tile == CardTile.Standard && Enum.IsDefined(clockLayout)
            ? (int)clockLayout
            : 0;

    /// <summary>Gives a card a tile (or the free size) and the style it starts with there.</summary>
    public static void SetTile(DesktopComponentState component, CardTile? tile, ClockLayoutPreset clockLayout)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (tile is { } wanted && !SupportsTile(component.Kind, wanted))
        {
            return;
        }
        component.Tile = tile;
        component.TileStyle = tile is { } next ? InitialStyle(component.Kind, next, clockLayout) : 0;
    }

    /// <summary>
    /// Picks a style at the card's tile. Returns the clock layout the time card should use when
    /// the style is one of its own layouts, so the free-size card keeps the same look.
    /// </summary>
    public static ClockLayoutPreset? SetStyle(DesktopComponentState component, int style)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (component.Tile is not { } tile)
        {
            return null;
        }
        component.TileStyle = CoerceStyle(component.Kind, tile, style);
        return UsesClockLayout(component.Kind, tile, component.TileStyle) ? (ClockLayoutPreset)component.TileStyle : null;
    }

    /// <summary>The name of a style as the card menu and the settings page show it.</summary>
    public static string StyleName(DesktopComponentKind kind, CardTile tile, int style) => kind switch
    {
        DesktopComponentKind.Performance => (tile, style) switch
        {
            (CardTile.Standard, 0) => "原有排版",
            (CardTile.Standard, 2) or (CardTile.Small, 1) or (CardTile.Large, 1) => "微光线",
            _ => "细条"
        },
        DesktopComponentKind.Weather => (tile, style) switch
        {
            (CardTile.Standard, 0) => "原有排版",
            (CardTile.Small, 0) => "图标",
            (CardTile.Standard, 2) or (CardTile.Large, 0) => "逐小时",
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

    public static double CoerceCardScale(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinimumCardScale, MaximumCardScale) : DefaultCardScale;

    /// <summary>Snaps an offset from the work area's edge to the nearest cell boundary.</summary>
    public static double SnapToGrid(double offset, double cardScale)
    {
        var pitch = (CellSize + CellGap) * CoerceCardScale(cardScale);
        return double.IsFinite(offset) ? Math.Max(0, Math.Round(offset / pitch)) * pitch : 0;
    }

    /// <summary>Clears a tile a card kind does not support and keeps the style within range.</summary>
    public static void Normalize(DesktopComponentState component)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (component.Tile is { } tile && (!Enum.IsDefined(tile) || !SupportsTiles(component.Kind)))
        {
            component.Tile = null;
        }
        else if (component.Tile is { } kept)
        {
            component.Tile = Clamp(component.Kind, kept);
        }
        component.TileStyle = component.Tile is { } current
            ? CoerceStyle(component.Kind, current, component.TileStyle)
            : 0;
    }
}
