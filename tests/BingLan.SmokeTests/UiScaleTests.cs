using System.Globalization;
using System.Text.RegularExpressions;

namespace BingLan.SmokeTests;

/// <summary>Text sizes and corner radii written in the app's surfaces stay on the shared scale.</summary>
internal static partial class UiScaleTests
{
    private static readonly double[] FontSizes = [11, 12, 13, 15, 19, 24, 36, 46];
    private static readonly double[] Radii = [0, 1.5, 6, 8, 12, 16];

    // Moved over in their own step: the settings window, the first-run guide, the Dock and the appearance samples.
    private static readonly string[] Pending =
        ["SettingsWindow", "SettingsTheme", "Onboarding", "IceBlueDockWindow", "AppearancePreview", "AppearanceSampleView"];

    // The clock flyout's large time and the overview card's panel and app initial have sizes of their own,
    // and the battery card's three-character name has only 44 DIPs.
    private static readonly HashSet<string> Exceptions =
    [
        "TopBarWindow.ClockFlyout.cs font 30", "LauncherPanelWindow.xaml font 30", "LauncherPanelWindow.xaml radius 24",
        "TopBarWindow.Surface.cs radius 20", "PeripheralBatteryWidgetWindow.xaml.cs font 9.5"
    ];

    internal static void Run()
    {
        var app = Path.Combine(FindRepoRoot(), "src", "BingLan.App");
        var offScale = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            var relative = Path.GetRelativePath(app, file);
            if (Path.GetExtension(name) is not (".xaml" or ".cs") || relative.StartsWith("obj") || relative.StartsWith("bin")
                || Pending.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                continue;
            }
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var near = string.Join('\n', lines[Math.Max(0, i - 4)..Math.Min(lines.Length, i + 5)]);
                foreach (Match match in FontSize().Matches(lines[i]))
                {
                    // Icon glyphs are drawn to fit their button, not read as text.
                    Check("font", match.Groups[1].Value, FontSizes, IconGlyph().IsMatch(near));
                }
                foreach (Match match in Radius().Matches(lines[i]))
                {
                    var value = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                    // Dots, thin bars and tiny markers are rounded by half their own height.
                    Check("radius", value, Radii, Number(value) <= 4
                        || Height().Matches(near).Any(height => Number(height.Groups[1].Value) / 2 == Number(value)));
                }

                void Check(string kind, string value, double[] scale, bool exempt)
                {
                    if (!exempt && !scale.Contains(Number(value)) && !Exceptions.Contains($"{name} {kind} {value}"))
                    {
                        offScale.Add($"{relative}:{i + 1} {kind} {value}");
                    }
                }
            }
        }
        if (offScale.Count > 0)
        {
            throw new InvalidOperationException("以下字号或圆角不在统一数值内：\n" + string.Join('\n', offScale));
        }
    }

    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);

    [GeneratedRegex("""FontSize(?:"\s+Value)?\s*=\s*"?(\d+(?:\.\d+)?)d?\b""")]
    private static partial Regex FontSize();

    [GeneratedRegex("""CornerRadius(?:"\s+Value)?\s*=\s*"(\d+(?:\.\d+)?)"|new CornerRadius\((\d+(?:\.\d+)?)d?\)""")]
    private static partial Regex Radius();

    [GeneratedRegex("""Height\s*=\s*"?(\d+(?:\.\d+)?)""")]
    private static partial Regex Height();

    [GeneratedRegex("""IconFont|GlyphFont|Fluent Icons|MDL2|GlyphFor|KindGlyph|Glyph\}|Text = "\\u""")]
    private static partial Regex IconGlyph();

    private static string FindRepoRoot()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory); current is not null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "BingLan.slnx")))
            {
                return current.FullName;
            }
        }
        throw new InvalidOperationException($"无法从 {AppContext.BaseDirectory} 向上定位仓库根目录");
    }
}
