using System.Windows;
using System.Windows.Media;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace BingLan.App;

/// <summary>One selectable colour for the "time is up" glow.</summary>
internal sealed record FocusAlertSwatch(string Key, string Label, Color Color);

/// <summary>Pre-built frozen brushes for one alert glow colour.</summary>
internal sealed record FocusAlertGlowBrushes(Brush Background, Brush Border);

/// <summary>
/// The eight colours the alert glow can be painted with. The state only stores the key, so an
/// unknown or outdated value falls back to orange instead of throwing or going invisible.
/// </summary>
internal static class FocusAlertPalette
{
    public const string DefaultKey = FocusAssistantRules.DefaultAlertGlowColor;

    public static readonly IReadOnlyList<FocusAlertSwatch> All =
    [
        new FocusAlertSwatch("red", "红", Color.FromRgb(0xFF, 0x4D, 0x4F)),
        new FocusAlertSwatch("orange", "橙", Color.FromRgb(0xFF, 0x9A, 0x2E)),
        new FocusAlertSwatch("yellow", "黄", Color.FromRgb(0xFF, 0xD6, 0x0A)),
        new FocusAlertSwatch("green", "绿", Color.FromRgb(0x34, 0xC7, 0x59)),
        new FocusAlertSwatch("cyan", "青", Color.FromRgb(0x00, 0xD2, 0xD3)),
        new FocusAlertSwatch("blue", "蓝", Color.FromRgb(0x2E, 0x9B, 0xFF)),
        new FocusAlertSwatch("purple", "紫", Color.FromRgb(0xA8, 0x6B, 0xFF)),
        new FocusAlertSwatch("white", "白", Color.FromRgb(0xFF, 0xFF, 0xFF))
    ];

    /// <summary>Key → swatch, so a lookup is one hash hit instead of three linear scans.</summary>
    private static readonly Dictionary<string, FocusAlertSwatch> ByKey =
        All.ToDictionary(swatch => swatch.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<Color, FocusAlertGlowBrushes> GlowCache = [];

    /// <summary>
    /// The cache is keyed by colour and normally only ever sees the eight swatches, but a colour is
    /// an open value, so the bound keeps a stray caller from growing it forever.
    /// </summary>
    private const int MaxCachedGlowBrushes = 16;

    private static FocusAlertSwatch Find(string? key) =>
        key is not null && ByKey.TryGetValue(key.Trim(), out var swatch) ? swatch : All[1];

    public static string Normalize(string? key) => Find(key).Key;

    public static Color Resolve(string? key) => Find(key).Color;

    /// <summary>The swatch's own name, for the settings status line.</summary>
    public static string Label(string? key) => Find(key).Label;

    /// <summary>Returns cached, frozen rim/border brushes for <paramref name="color"/>.</summary>
    public static FocusAlertGlowBrushes GetGlowBrushes(Color color)
    {
        if (GlowCache.TryGetValue(color, out var cached))
        {
            return cached;
        }

        if (GlowCache.Count >= MaxCachedGlowBrushes)
        {
            GlowCache.Clear();
        }

        var background = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5d, 0.5d),
            Center = new Point(0.5d, 0.5d),
            RadiusX = 0.78d,
            RadiusY = 0.78d
        };
        background.GradientStops.Add(new GradientStop(WithAlpha(color, 0d), 0d));
        background.GradientStops.Add(new GradientStop(WithAlpha(color, 0.12d), 0.6d));
        background.GradientStops.Add(new GradientStop(WithAlpha(color, 0.5d), 1d));
        background.Freeze();

        var border = new SolidColorBrush(WithAlpha(color, 0.55d));
        border.Freeze();

        var brushes = new FocusAlertGlowBrushes(background, border);
        GlowCache[color] = brushes;
        return brushes;
    }

    internal static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0d, 1d) * byte.MaxValue), color.R, color.G, color.B);
}
