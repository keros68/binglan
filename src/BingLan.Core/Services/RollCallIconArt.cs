namespace BingLan.Core.Services;

/// <summary>
/// Stroke artwork for the roll-call card's category icons: one outline
/// icon per hardware category from the Lucide icon library
/// (ISC License, https://lucide.dev), converted from the library's
/// 24x24 SVG sources into WPF path mini-language. The app renders
/// them as stroked paths in the card's text brush, so the icons are
/// drawn shapes (a chip, a memory stick, a graphics card) instead of
/// font glyphs, and they follow the card theme like text does.
/// Geometry strings were validated against WPF's parser and the
/// 24x24 grid before being frozen into this table.
/// </summary>
public static class RollCallIconArt
{
    /// <summary>Artwork for categories the table does not know (Lucide "pc-case").</summary>
    public const string FallbackGeometry = "M7,2 L17,2 A2,2 0 0 1 19,4 L19,20 A2,2 0 0 1 17,22 L7,22 A2,2 0 0 1 5,20 L5,4 A2,2 0 0 1 7,2 Z M15 14h.01 M9 6h6 M9 10h6";

    /// <summary>The Lucide icon name behind the fallback artwork.</summary>
    public const string FallbackIconName = "pc-case";

    private static readonly IReadOnlyDictionary<string, (string IconName, string Geometry)> Table =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["处理器"] = ("cpu", "M12 20v2 M12 2v2 M17 20v2 M17 2v2 M2 12h2 M2 17h2 M2 7h2 M20 12h2 M20 17h2 M20 7h2 M7 20v2 M7 2v2 M6,4 L18,4 A2,2 0 0 1 20,6 L20,18 A2,2 0 0 1 18,20 L6,20 A2,2 0 0 1 4,18 L4,6 A2,2 0 0 1 6,4 Z M9,8 L15,8 A1,1 0 0 1 16,9 L16,15 A1,1 0 0 1 15,16 L9,16 A1,1 0 0 1 8,15 L8,9 A1,1 0 0 1 9,8 Z"),
            ["内存"] = ("memory-stick", "M12 12v-2 M12 18v-2 M16 12v-2 M16 18v-2 M2 11h1.5 M20 18v-2 M20.5 11H22 M4 18v-2 M8 12v-2 M8 18v-2 M4,6 L20,6 A2,2 0 0 1 22,8 L22,14 A2,2 0 0 1 20,16 L4,16 A2,2 0 0 1 2,14 L2,8 A2,2 0 0 1 4,6 Z"),
            ["显卡"] = ("gpu", "M2 17h18a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2H2 M2 21V3 M7 17v3a1 1 0 0 0 1 1h5a1 1 0 0 0 1-1v-3 M14,11 A2,2 0 1 1 18,11 A2,2 0 1 1 14,11 M6,11 A2,2 0 1 1 10,11 A2,2 0 1 1 6,11"),
            ["硬盘"] = ("hard-drive", "M10 16h.01 M2.212 11.577a2 2 0 0 0-.212.896V18a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-5.527a2 2 0 0 0-.212-.896L18.55 5.11A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z M21.946 12.013H2.054 M6 16h.01"),
            ["主板"] = ("circuit-board", "M5,3 L19,3 A2,2 0 0 1 21,5 L21,19 A2,2 0 0 1 19,21 L5,21 A2,2 0 0 1 3,19 L3,5 A2,2 0 0 1 5,3 Z M11 9h4a2 2 0 0 0 2-2V3 M7,9 A2,2 0 1 1 11,9 A2,2 0 1 1 7,9 M7 21v-4a2 2 0 0 1 2-2h4 M13,15 A2,2 0 1 1 17,15 A2,2 0 1 1 13,15"),
            ["显示器"] = ("monitor", "M4,3 L20,3 A2,2 0 0 1 22,5 L22,15 A2,2 0 0 1 20,17 L4,17 A2,2 0 0 1 2,15 L2,5 A2,2 0 0 1 4,3 Z M8,21 L16,21 M12,17 L12,21"),
            // Custom-drawn in the same Lucide stroke style (owner picked
            // variant A on 2026-11-30): a USB receiver dongle — plug with
            // two contact squares on top, rounded stick body, signal arcs
            // at the upper right. Lucide has no USB-dongle artwork; the
            // old "router" outline did not read as the real device.
            ["接收器"] = ("usb-dongle-custom", "M4 8.6 V3 a1 1 0 0 1 1-1 h6 a1 1 0 0 1 1 1 v5.6 M6 4.5 V3.5 h1 v1 Z M9 4.5 V3.5 h1 v1 Z M5.5 8 h5 a2.5 2.5 0 0 1 2.5 2.5 v8 a2.5 2.5 0 0 1-2.5 2.5 h-5 A2.5 2.5 0 0 1 3 18.5 v-8 A2.5 2.5 0 0 1 5.5 8 Z M8 17.5 h.01 M13.1 4.4 A3.5 3.5 0 0 1 15 7 M14.4 1.7 A6.5 6.5 0 0 1 18 6.8"),
            ["鼠标"] = ("mouse", "M12,2 L12,2 A7,7 0 0 1 19,9 L19,15 A7,7 0 0 1 12,22 L12,22 A7,7 0 0 1 5,15 L5,9 A7,7 0 0 1 12,2 Z M12 6v4"),
            ["无线鼠标"] = ("mouse", "M12,2 L12,2 A7,7 0 0 1 19,9 L19,15 A7,7 0 0 1 12,22 L12,22 A7,7 0 0 1 5,15 L5,9 A7,7 0 0 1 12,2 Z M12 6v4"),
            ["键盘"] = ("keyboard", "M10 8h.01 M12 12h.01 M14 8h.01 M16 12h.01 M18 8h.01 M6 8h.01 M7 16h10 M8 12h.01 M4,4 L20,4 A2,2 0 0 1 22,6 L22,18 A2,2 0 0 1 20,20 L4,20 A2,2 0 0 1 2,18 L2,6 A2,2 0 0 1 4,4 Z"),
            ["无线键盘"] = ("keyboard", "M10 8h.01 M12 12h.01 M14 8h.01 M16 12h.01 M18 8h.01 M6 8h.01 M7 16h10 M8 12h.01 M4,4 L20,4 A2,2 0 0 1 22,6 L22,18 A2,2 0 0 1 20,20 L4,20 A2,2 0 0 1 2,18 L2,6 A2,2 0 0 1 4,4 Z"),
            ["耳机"] = ("headphones", "M3 14h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a9 9 0 0 1 18 0v7a2 2 0 0 1-2 2h-1a2 2 0 0 1-2-2v-3a2 2 0 0 1 2-2h3"),
            ["手柄"] = ("gamepad-2", "M6,11 L10,11 M8,9 L8,13 M15,12 L15.01,12 M18,10 L18.01,10 M17.32 5H6.68a4 4 0 0 0-3.978 3.59c-.006.052-.01.101-.017.152C2.604 9.416 2 14.456 2 16a3 3 0 0 0 3 3c1 0 1.5-.5 2-1l1.414-1.414A2 2 0 0 1 9.828 16h4.344a2 2 0 0 1 1.414.586L17 18c.5.5 1 1 2 1a3 3 0 0 0 3-3c0-1.545-.604-6.584-.685-7.258-.007-.05-.011-.1-.017-.151A4 4 0 0 0 17.32 5z"),
            ["音箱"] = ("speaker", "M6,2 L18,2 A2,2 0 0 1 20,4 L20,20 A2,2 0 0 1 18,22 L6,22 A2,2 0 0 1 4,20 L4,4 A2,2 0 0 1 6,2 Z M12 6h.01 M8,14 A4,4 0 1 1 16,14 A4,4 0 1 1 8,14 M12 14h.01"),
            ["音频设备"] = ("audio-lines", "M2 10v3 M6 6v11 M10 3v18 M14 8v7 M18 5v13 M22 10v3"),
            ["USB设备"] = ("usb", "M9,7 A1,1 0 1 1 11,7 A1,1 0 1 1 9,7 M3,20 A1,1 0 1 1 5,20 A1,1 0 1 1 3,20 M4.7 19.3 19 5 M21,3 l-3,1 l2,2 Z M9.26 7.68 5 12l2 5 M10,14 l5,2 l3.5,-3.5 M18,12 l1,-1 l1,1 l-1,1 Z"),
            ["蓝牙设备"] = ("bluetooth", "M7,7 l10,10 l-5,5 V2l5 5L7 17"),
            ["无线设备"] = ("wifi", "M12 20h.01 M2 8.82a15 15 0 0 1 20 0 M5 12.859a10 10 0 0 1 14 0 M8.5 16.429a5 5 0 0 1 7 0"),
        };

    /// <summary>Categories with dedicated artwork.</summary>
    public static IReadOnlyCollection<string> Categories => (IReadOnlyCollection<string>)Table.Keys;

    /// <summary>Path mini-language for a category, or the fallback artwork.</summary>
    public static string GeometryFor(string? category) =>
        category is not null && Table.TryGetValue(category, out var entry)
            ? entry.Geometry
            : FallbackGeometry;

    /// <summary>The Lucide icon name a category's artwork came from.</summary>
    public static string IconNameFor(string? category) =>
        category is not null && Table.TryGetValue(category, out var entry)
            ? entry.IconName
            : FallbackIconName;
}
