namespace BingLan.Core.Models;

/// <summary>How large the icons of a file box or the overview card are drawn.</summary>
public enum IconSizeLevel
{
    Standard = 0,
    Small = 1,
    Large = 2
}

/// <summary>Tile geometry, in DIPs, for each icon size level.</summary>
public static class IconSizeRules
{
    public static IconSizeLevel Normalize(IconSizeLevel level) =>
        Enum.IsDefined(level) ? level : IconSizeLevel.Standard;

    public static double LauncherIcon(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 36d,
        IconSizeLevel.Large => 56d,
        _ => 44d
    };

    public static double LauncherTileWidth(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 96d,
        IconSizeLevel.Large => 134d,
        _ => 110d
    };

    public static double LauncherTileHeight(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 87d,
        IconSizeLevel.Large => 107d,
        _ => 95d
    };

    public static double FileBoxIcon(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 34d,
        IconSizeLevel.Large => 54d,
        _ => 43d
    };

    /// <summary>The height reserved for the icon above the name in a file box tile.</summary>
    public static double FileBoxIconRow(IconSizeLevel level) => FileBoxIcon(level) + 2d;

    /// <summary>Font size of a file box tile name: smaller icons get smaller names, never below 12.</summary>
    public static double FileBoxNameFontSize(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 12d,
        IconSizeLevel.Large => 14d,
        _ => 13d
    };

    /// <summary>Line height of a file box tile name, applied to TileName in FileBoxWindow.xaml.</summary>
    public static double FileBoxNameLineHeight(IconSizeLevel level) => FileBoxNameFontSize(level) + 3d;

    public const int FileBoxNameMaxLines = 2;

    /// <summary>
    /// Vertical space in a file box tile outside the icon row and the name lines:
    /// tile padding 3 + 2, name top margin 2, and the 1 + 1 tile border of the high-contrast theme.
    /// </summary>
    public const double FileBoxTileChrome = 9d;

    /// <summary>Tall enough for the icon row plus two full name lines, so the second line is never clipped.</summary>
    public static double FileBoxTileHeight(IconSizeLevel level) =>
        FileBoxIconRow(level) + FileBoxTileChrome + FileBoxNameLineHeight(level) * FileBoxNameMaxLines;

    public static double FileBoxTileMinWidth(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 58d,
        IconSizeLevel.Large => 80d,
        _ => 66d
    };
}
