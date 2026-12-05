using System.Windows.Media;

namespace BingLan.App;

/// <summary>One selectable colour for the "time is up" glow.</summary>
internal sealed record FocusAlertSwatch(string Key, string Label, Color Color);

/// <summary>
/// The eight colours the alert glow can be painted with. The state only stores the key, so an
/// unknown or outdated value falls back to orange instead of throwing or going invisible.
/// </summary>
internal static class FocusAlertPalette
{
    public const string DefaultKey = "orange";

    public static readonly IReadOnlyList<FocusAlertSwatch> All = new[]
    {
        new FocusAlertSwatch("red", "红", Color.FromRgb(0xFF, 0x4D, 0x4F)),
        new FocusAlertSwatch("orange", "橙", Color.FromRgb(0xFF, 0x9A, 0x2E)),
        new FocusAlertSwatch("yellow", "黄", Color.FromRgb(0xFF, 0xD6, 0x0A)),
        new FocusAlertSwatch("green", "绿", Color.FromRgb(0x34, 0xC7, 0x59)),
        new FocusAlertSwatch("cyan", "青", Color.FromRgb(0x00, 0xD2, 0xD3)),
        new FocusAlertSwatch("blue", "蓝", Color.FromRgb(0x2E, 0x9B, 0xFF)),
        new FocusAlertSwatch("purple", "紫", Color.FromRgb(0xA8, 0x6B, 0xFF)),
        new FocusAlertSwatch("white", "白", Color.FromRgb(0xFF, 0xFF, 0xFF))
    };

    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return DefaultKey;
        var trimmed = key.Trim();
        foreach (var swatch in All)
        {
            if (string.Equals(swatch.Key, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return swatch.Key;
            }
        }
        return DefaultKey;
    }

    public static Color Resolve(string? key)
    {
        var normalized = Normalize(key);
        foreach (var swatch in All)
        {
            if (swatch.Key == normalized) return swatch.Color;
        }
        return All[1].Color;
    }

    /// <summary>The swatch's own name, for the settings status line.</summary>
    public static string Label(string? key)
    {
        var normalized = Normalize(key);
        foreach (var swatch in All)
        {
            if (swatch.Key == normalized) return swatch.Label;
        }
        return All[1].Label;
    }
}
