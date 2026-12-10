using System.Text.Json;
using System.Text.Json.Serialization;

namespace BingLan.Core.Models;

/// <summary>How tile names appear on the resident overview card.</summary>
public enum ResidentLabelMode
{
    SingleLine = 0,
    TwoLines = 1,
    Hidden = 2
}

/// <summary>When the search box and group chips of the resident card are shown.</summary>
public enum ResidentChromeMode
{
    OnHover = 0,
    Always = 1,
    Hidden = 2
}

/// <summary>
/// Machine-local look of the overview card kept on the desktop. Colours, opacity and
/// corner radius belong to the desktop component's appearance; these are the grid
/// and icon choices. Never exported in theme packs.
/// </summary>
public sealed class LauncherResidentPreferences
{
    public const double MinIconSize = 32d;
    public const double MaxIconSize = 96d;
    public const double DefaultIconSize = 64d;
    public const double MaxGapX = 48d;
    public const double MaxGapY = 40d;
    public const double DefaultGapX = 22d;
    public const double DefaultGapY = 18d;
    public const double MinLabelSize = 10d;
    public const double MaxLabelSize = 16d;
    public const double DefaultLabelSize = 12d;
    public const int MaxGroupKeyLength = 64;

    public double IconSize { get; set; } = DefaultIconSize;
    public double GapX { get; set; } = DefaultGapX;
    public double GapY { get; set; } = DefaultGapY;
    public ResidentLabelMode LabelMode { get; set; } = ResidentLabelMode.SingleLine;
    public double LabelSize { get; set; } = DefaultLabelSize;

    /// <summary>Takes every icon from the largest system frame instead of the 48 px one.</summary>
    public bool HighResolutionIcons { get; set; } = true;

    /// <summary>Trims transparent margins so every icon looks the same size.</summary>
    public bool NormalizeIcons { get; set; } = true;

    public ResidentChromeMode ChromeMode { get; set; } = ResidentChromeMode.OnHover;

    /// <summary>The chip last selected: null for all apps, a category name or a group id.</summary>
    public string? SelectedGroup { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public void Normalize()
    {
        IconSize = Clamp(IconSize, MinIconSize, MaxIconSize, DefaultIconSize);
        GapX = Clamp(GapX, 0d, MaxGapX, DefaultGapX);
        GapY = Clamp(GapY, 0d, MaxGapY, DefaultGapY);
        LabelSize = Clamp(LabelSize, MinLabelSize, MaxLabelSize, DefaultLabelSize);
        if (!Enum.IsDefined(LabelMode)) LabelMode = ResidentLabelMode.SingleLine;
        if (!Enum.IsDefined(ChromeMode)) ChromeMode = ResidentChromeMode.OnHover;
        SelectedGroup = string.IsNullOrWhiteSpace(SelectedGroup) || SelectedGroup.Length > MaxGroupKeyLength
            ? null
            : SelectedGroup.Trim();
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
