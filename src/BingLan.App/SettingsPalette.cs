using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using SystemColors = System.Windows.SystemColors;

namespace BingLan.App;

/// <summary>
/// The "glacier mica" colours of the settings centre, in a light and a dark set. Over the
/// Mica backdrop the surfaces are translucent layers; without it each translucent colour
/// is blended onto the page colour, so Windows 10 and "transparency effects off" get the
/// same colours as solid, readable fills. High contrast replaces everything with opaque
/// system colours.
/// </summary>
internal static class SettingsPalette
{
    private const string LightPage = "#F3F6FA";
    private const string DarkPage = "#10151E";

    private enum HighContrast
    {
        Window,
        WindowText,
        Control,
        ControlText,
        Highlight,
        HighlightText
    }

    // Keys the settings window shares with the dialogs and cards that use the app-level
    // ice palette; they are only overridden inside the settings window.
    private static readonly (string Key, string Light, string Dark, HighContrast System)[] SharedTokens =
    [
        ("IcePageBrush", LightPage, DarkPage, HighContrast.Window),
        ("IceInkBrush", "#0F1B2D", "#EDF2F8", HighContrast.WindowText),
        ("IceMutedInkBrush", "#5A667A", "#97A3B6", HighContrast.WindowText),
        ("IceActionBrush", "#3F7FB0", "#55BDF6", HighContrast.Highlight),
        ("IceActionTextBrush", "#FFFFFF", "#06131F", HighContrast.HighlightText),
        ("SettingsNavigationBrush", "#9EF6FAFD", "#26000000", HighContrast.Control),
        ("SettingsSurfaceBrush", "#C7FFFFFF", "#10FFFFFF", HighContrast.Window),
        ("SettingsSurfaceHoverBrush", "#B8ECF2F8", "#09FFFFFF", HighContrast.Control),
        ("SettingsSurfaceBorderBrush", "#14102440", "#12FFFFFF", HighContrast.WindowText),
        ("SettingsControlBrush", "#C7FFFFFF", "#10FFFFFF", HighContrast.Control),
        ("SettingsControlHoverBrush", "#B8ECF2F8", "#17FFFFFF", HighContrast.Control),
        ("SettingsControlBorderBrush", "#26102440", "#21FFFFFF", HighContrast.ControlText),
        ("SettingsToggleOffBrush", "#64748B", "#97A3B6", HighContrast.WindowText),
        ("SettingsTrackBrush", "#26102440", "#21FFFFFF", HighContrast.ControlText),
        ("SettingsSegmentTrackBrush", "#B8ECF2F8", "#09FFFFFF", HighContrast.Control),
        ("SettingsNavSelectedBrush", "#F2FFFFFF", "#1FFFFFFF", HighContrast.Highlight),
        ("SettingsNavSelectedTextBrush", "#3F7FB0", "#EDF2F8", HighContrast.HighlightText),
        ("SettingsChoiceSelectedBrush", "#E6FFFFFF", "#1AFFFFFF", HighContrast.Window),
        ("SettingsBadgeBrush", "#243F7FB0", "#2955BDF6", HighContrast.Control),
        ("SettingsBadgeTextBrush", "#5A667A", "#97A3B6", HighContrast.ControlText),
        ("SettingsCoordinateTextBrush", "#5A667A", "#97A3B6", HighContrast.WindowText),
        ("SettingsPreviewBrush", "#B8ECF2F8", "#09FFFFFF", HighContrast.Window)
    ];

    // Keys only the redesigned settings styles use; the app-level palette carries their
    // light values so dialogs that share the settings theme resolve them too.
    private static readonly (string Key, string Light, string Dark, HighContrast System)[] OwnTokens =
    [
        ("SettingsFaintInkBrush", "#98A3B3", "#5E6A7C", HighContrast.WindowText),
        ("SettingsAccentSoftBrush", "#243F7FB0", "#2955BDF6", HighContrast.Highlight),
        ("SettingsSelectedTextBrush", "#0F1B2D", "#EDF2F8", HighContrast.HighlightText),
        ("SettingsKnobBrush", "#FFFFFF", "#FFFFFF", HighContrast.HighlightText),
        ("SettingsKnobOffBrush", "#FFFFFF", "#E6EDF5", HighContrast.WindowText),
        ("SettingsToggleTrackOffBrush", "#CFD9E3", "#26FFFFFF", HighContrast.Control),
        ("SettingsToggleBorderBrush", "#00FFFFFF", "#00FFFFFF", HighContrast.ControlText),
        ("SettingsWarnBrush", "#29FFB74D", "#1FFFB74D", HighContrast.Window),
        ("SettingsWarnTextBrush", "#8A5300", "#F0C063", HighContrast.WindowText),
        ("SettingsOkBrush", "#1F9D57", "#4CCB86", HighContrast.Highlight),
        ("SettingsHighlightBrush", "#59FFD666", "#2EFFD666", HighContrast.Highlight),
        ("SettingsDangerTextBrush", "#C2413B", "#FF8A80", HighContrast.WindowText),
        ("SettingsMapBarBrush", "#C7121A26", "#C7121A26", HighContrast.Control),
        ("SettingsMapTaskbarBrush", "#99121A26", "#99121A26", HighContrast.Control),
        ("SettingsMapDockBrush", "#47FFFFFF", "#33FFFFFF", HighContrast.Control),
        ("SettingsMapTextBrush", "#FFFFFF", "#FFFFFF", HighContrast.ControlText),
        ("SettingsMapDeskTextBrush", "#8CFFFFFF", "#8CFFFFFF", HighContrast.WindowText),
        // Lume-inspired Glacier Glass module cards & segmented tab tokens
        ("SettingsCardBrush", "#CCFFFFFF", "#12FFFFFF", HighContrast.Window),
        ("SettingsCardHoverBrush", "#EBFFFFFF", "#1BFFFFFF", HighContrast.Control),
        ("SettingsCardBorderBrush", "#E6FFFFFF", "#24FFFFFF", HighContrast.WindowText),
        ("SettingsCardHoverBorderBrush", "#BCD6EA", "#6655BDF6", HighContrast.Highlight),
        ("SettingsTileIconBgBrush", "#E3EEF6", "#2C55BDF6", HighContrast.Control),
        ("SettingsTileIconOffBgBrush", "#E6EDF4", "#0DFFFFFF", HighContrast.Control),
        ("SettingsTileGlyphBrush", "#3F7FB0", "#7CD4FF", HighContrast.WindowText),
        ("SettingsTileGlyphOffBrush", "#8E9FB2", "#7A869A", HighContrast.WindowText),
        ("SettingsPillTrackBrush", "#0F102440", "#10FFFFFF", HighContrast.Control),
        ("SettingsPillActiveBrush", "#EEFFFFFF", "#20FFFFFF", HighContrast.Highlight),
        ("SettingsRecommendedBgBrush", "#243F7FB0", "#2955BDF6", HighContrast.Highlight),
        ("SettingsRecommendedTextBrush", "#2F6690", "#7CD4FF", HighContrast.HighlightText)
    ];

    // Separate windows (pop-ups) cannot show the backdrop, so these stay opaque.
    private static readonly (string Key, string Light, string Dark, HighContrast System)[] OpaqueTokens =
    [
        ("SettingsPopupBrush", "#FFFFFF", "#1B212B", HighContrast.Window),
        ("SettingsPopupBorderBrush", "#D3D9E1", "#333B47", HighContrast.WindowText)
    ];

    internal static void ApplyApplicationDefaults(ResourceDictionary target, bool highContrast) =>
        Apply(target, highContrast, dark: false, translucent: false, includeShared: false);

    internal static void ApplyToWindow(ResourceDictionary target, bool highContrast, bool dark, bool translucent)
    {
        // Notify the window's dynamic resources once, after all its brushes are in place.
        target.BeginInit();
        try
        {
            Apply(target, highContrast, dark, translucent, includeShared: true);
        }
        finally
        {
            target.EndInit();
        }
    }

    private static void Apply(
        ResourceDictionary target,
        bool highContrast,
        bool dark,
        bool translucent,
        bool includeShared)
    {
        var page = Parse(dark ? DarkPage : LightPage);
        var tokens = includeShared ? SharedTokens.Concat(OwnTokens) : OwnTokens.AsEnumerable();
        foreach (var (key, light, darkValue, system) in tokens)
        {
            target[key] = highContrast
                ? SystemBrush(system)
                : Solid(translucent ? Parse(dark ? darkValue : light) : Blend(Parse(dark ? darkValue : light), page));
        }
        foreach (var (key, light, darkValue, system) in OpaqueTokens)
        {
            target[key] = highContrast ? SystemBrush(system) : Solid(Parse(dark ? darkValue : light));
        }

        // A cool glacier gradient behind the cards: over Mica it is a layer the wallpaper still
        // tints; without the backdrop the same colours are drawn solid.
        target["SettingsWindowTintBrush"] = highContrast
            ? SystemColors.WindowBrush
            : dark
                ? Gradient(translucent ? "#E00B1424" : "#0B1424", translucent ? "#E0142842" : "#142842")
                : Vertical(("#9CC6E4", 0), ("#C4DDEE", 0.42), ("#E8F1F7", 0.78), ("#F7FAFC", 1));
        target["SettingsAccentFillBrush"] = highContrast
            ? SystemColors.HighlightBrush
            : Gradient(dark ? "#8AD8FF" : "#6FA8D4", dark ? "#55BDF6" : "#3F7FB0");
        target["SettingsMapWallpaperBrush"] = highContrast
            ? SystemColors.WindowBrush
            : dark ? Gradient("#2F6A9C", "#0A1729") : Vertical(("#7FB1D8", 0), ("#AACDE7", 0.55), ("#DEEDF6", 1));
        // A soft band just below each card lifts it off the glacier gradient.
        target["SettingsLiftShadowBrush"] = highContrast
            ? SystemColors.WindowBrush
            : Solid(Parse(dark ? "#59000000" : "#142F6A9E"));
        // Light only: the snow line along the foot of the window and the sky of the desktop preview.
        target["SettingsSnowBackBrush"] = highContrast ? SystemColors.WindowBrush : dark ? Brushes.Transparent : Solid(Parse("#D9E2EEF6"));
        target["SettingsSnowFrontBrush"] = highContrast ? SystemColors.WindowBrush : dark ? Brushes.Transparent : Vertical(("#F2FFFFFF", 0), ("#E6F3FAFE", 1));
        target["SettingsRimLightBrush"] = highContrast ? SystemColors.HighlightBrush : Horizontal(
            ("#008DBBDD", 0), (dark ? "#9955BDF6" : "#998DBBDD", 0.25), (dark ? "#E6BFE9FF" : "#F2FFFFFF", 0.5),
            (dark ? "#9955BDF6" : "#998DBBDD", 0.75), ("#008DBBDD", 1));
        // The desktop preview always shows a light desktop, so its parts keep dark ink in either theme.
        target["SettingsHeroMiniBrush"] = highContrast ? SystemColors.WindowBrush : Solid(Parse("#D9FFFFFF"));
        target["SettingsHeroMiniHotBrush"] = highContrast ? SystemColors.HighlightBrush : Solid(Parse("#6FA8D4"));
        target["SettingsHeroAccentBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(Parse("#3F7FB0"));
        target["SettingsHeroIconBgBrush"] = highContrast ? SystemColors.WindowBrush : Solid(Parse("#E3EEF6"));
        target["SettingsHeroInkBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(Parse("#0F1D2E"));
        target["SettingsHeroMutedBrush"] = highContrast ? SystemColors.WindowTextBrush : Solid(Parse("#52657A"));
        target["SettingsTopFadeBrush"] = highContrast ? SystemColors.WindowBrush
            : dark ? Vertical(("#0B1424", 0), ("#000B1424", 1)) : Vertical(("#A3CAE6", 0), ("#00A3CAE6", 1));
        target["SettingsSkySheenBrush"] = highContrast ? SystemColors.WindowBrush : Solid(Parse("#22FFFFFF"));
        target["SettingsHeroSkyBrush"] = highContrast
            ? SystemColors.WindowBrush
            : Vertical(("#6AA4CF", 0), ("#9BC5E3", 0.58), ("#D8E9F4", 1));
    }

    private static Brush SystemBrush(HighContrast system) => system switch
    {
        HighContrast.WindowText => SystemColors.WindowTextBrush,
        HighContrast.Control => SystemColors.ControlBrush,
        HighContrast.ControlText => SystemColors.ControlTextBrush,
        HighContrast.Highlight => SystemColors.HighlightBrush,
        HighContrast.HighlightText => SystemColors.HighlightTextBrush,
        _ => SystemColors.WindowBrush
    };

    private static Color Blend(Color color, Color page)
    {
        var alpha = color.A / 255d;
        return Color.FromRgb(
            (byte)Math.Round(color.R * alpha + page.R * (1 - alpha)),
            (byte)Math.Round(color.G * alpha + page.G * (1 - alpha)),
            (byte)Math.Round(color.B * alpha + page.B * (1 - alpha)));
    }

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value)!;

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Gradient(string from, string to)
    {
        var brush = new LinearGradientBrush(Parse(from), Parse(to), new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
        brush.Freeze();
        return brush;
    }
    private static LinearGradientBrush Horizontal(params (string Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 0) };
        foreach (var (color, offset) in stops)
        {
            brush.GradientStops.Add(new GradientStop(Parse(color), offset));
        }
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush Vertical(params (string Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(0, 1) };
        foreach (var (color, offset) in stops)
        {
            brush.GradientStops.Add(new GradientStop(Parse(color), offset));
        }
        brush.Freeze();
        return brush;
    }
}
