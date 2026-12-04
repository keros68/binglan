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

    public static double FileBoxTileHeight(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 72d,
        IconSizeLevel.Large => 94d,
        _ => 82d
    };

    public static double FileBoxTileMinWidth(IconSizeLevel level) => Normalize(level) switch
    {
        IconSizeLevel.Small => 58d,
        IconSizeLevel.Large => 80d,
        _ => 66d
    };
}
