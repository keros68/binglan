using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>磨砂卡片的底图：壁纸摆放方式、取图范围、可读性和配置默认值。</summary>
internal static class WallpaperFrostTests
{
    private static readonly (double, double, double, double) Canvas = (-1920, 0, 5760, 1080);

    internal static void Run()
    {
        Check(Place(WallpaperFit.Stretch) == (0, 0, 1920, 1080), "拉伸应铺满屏幕");
        Check(Place(WallpaperFit.Fill) == (0, -420, 1920, 1920), "填充应等比放大并居中裁切");
        Check(Place(WallpaperFit.Fit) == (420, 0, 1080, 1080), "适应应完整显示并居中");
        Check(Place(WallpaperFit.Center) == (460, 40, 1000, 1000), "居中应按原始大小");
        Check(Place(WallpaperFit.Tile) == (0, 0, 1000, 1000), "平铺应从左上角开始");
        Check(Place(WallpaperFit.Span) == (-1920, -2340, 5760, 5760), "跨区应按整个桌面摆放，再取本屏部分");

        // 左红右蓝的壁纸：卡片移到哪边，底图就应是哪边的颜色。
        var picture = new byte[200 * 100 * 4];
        for (var i = 0; i < 200 * 100; i++)
        {
            picture[i * 4 + (i % 200 < 100 ? 2 : 0)] = 200;
            picture[i * 4 + 3] = 255;
        }
        var frost = WallpaperFrost.Create(picture, 200, 100, 1d, WallpaperFit.Fill, 1600, 800, (0, 0, 1600, 800), (0, 0, 0));
        Check((frost.Width, frost.Height) == (400, 200), "底图应为屏幕的四分之一");
        var left = frost.Crop(40, 40, 400, 300, "#FFFFFF", 0.1, "#FFFFFF");
        var right = frost.Crop(1160, 40, 400, 300, "#FFFFFF", 0.1, "#FFFFFF");
        Check((left.Width, left.Height) == (102, 77) && left.Bgra.Length == 102 * 77 * 4, "取图应带一圈边，避免边缘变淡");
        Check(Pixel(left).R > 150 && Pixel(left).B < 60 && Pixel(right).B > 150 && Pixel(right).R < 60, "底图应取自卡片所在位置");
        Check(left.Bgra.Where((_, i) => i % 4 == 3).All(alpha => alpha == 255), "磨砂底图应不透明");
        var off = frost.Crop(1500, 700, 400, 300, "#FFFFFF", 0.1, "#FFFFFF");
        Check(Pixel(off).B > 150, "卡片超出屏幕的部分应沿用边缘颜色");

        var solid = WallpaperFrost.Create(null, 0, 0, 1d, WallpaperFit.Fill, 800, 400, (0, 0, 800, 400), (10, 120, 30));
        var plain = Pixel(solid.Crop(0, 0, 200, 100, "#FFFFFF", 0d, "#FFFFFF"));
        Check(Math.Abs(plain.G - 120) < 30 && plain.G > plain.R && plain.G > plain.B, "纯色桌面应使用背景色");

        // 白底深字落在黑壁纸上：提高底色浓度直到看得清；白底白字无法靠白色补救，保持用户的浓度。
        var raised = WallpaperFrost.ReadableTintOpacity((0, 0, 0), (40, 40, 40), "#FFFFFF", 0.1, "#1E2B3C");
        Check(raised is > 0.4 and <= 0.85, $"深字在黑壁纸上应提高底色，实际 {raised}");
        Check(WallpaperFrost.ReadableTintOpacity((200, 200, 200), (255, 255, 255), "#FFFFFF", 0.3, "#1E2B3C") == 0.3, "已经看得清时不应改浓度");
        Check(WallpaperFrost.ReadableTintOpacity((200, 200, 200), (255, 255, 255), "#FFFFFF", 0.3, "#FFFFFF") == 0.3, "提高浓度没有帮助时不应改");
        foreach (var dark in new[] { (byte)0, (byte)90 })
        {
            var opacity = WallpaperFrost.ReadableTintOpacity((dark, dark, dark), (255, 255, 255), "#16202C", 0.3, "#FFFFFF");
            Check(opacity > 0.5, "深色玻璃白字在白壁纸上应加深底色");
        }

        Check(JsonSerializer.Deserialize<DesktopStyleState>("{}")!.CardBacking == CardBacking.Translucent, "旧配置应保持半透明");
        Check(LocalStateStore.CreateDefault().Style.CardBacking == CardBacking.Frosted, "新安装默认磨砂");
        Check(new DesktopStyleState { CardBacking = CardBacking.Frosted }.Clone().CardBacking == CardBacking.Frosted, "复制外观应包含卡片背景");
        TestWallpaperInk();
    }

    private static void TestWallpaperInk()
    {
        var picture = new byte[200 * 100 * 4];
        for (var y = 0; y < 100; y++)
            Array.Fill(picture, byte.MaxValue, y * 200 * 4, 100 * 4);
        var screen = WallpaperFrost.Create(picture, 200, 100, 1d, WallpaperFit.Stretch,
            1600, 800, (0, 0, 1600, 800), (0, 0, 0), blur: false);
        Check(!screen.IsBlurred && screen.Width == 100 && screen.Height == 50,
            "只需要字色时不应生成磨砂图");
        var bright = screen.SampleBackdrop(-120, 80, 520, 360);
        var dark = screen.SampleBackdrop(1000, 100, 480, 380);
        Check(bright is { R: 1d, G: 1d, B: 1d } && dark is { R: 0d, G: 0d, B: 0d }
            && screen.SampleBackdrop(-500, 0, 300, 200) is null,
            "应单独取每张卡片与显示器相交的部分");
        var laptop = WallpaperFrost.Create(picture, 200, 100, 1d, WallpaperFit.Stretch,
            1366, 768, (0, 0, 1366, 768), (0, 0, 0), blur: false);
        Check(laptop.SampleBackdrop(1362, 0, 200, 200) is { R: 0d },
            "分辨率不是缩图倍数时，最右侧的可见区域仍应映射到屏幕内");
        var style = new DesktopStyleState { Glass = GlassMode.Clear, TextInk = TextInk.Auto };
        var appearance = new WidgetAppearanceState();
        DesktopStyleRules.ApplySharedCardLook(appearance, new DesktopStyleState(), style);
        WallpaperCardInk? Ink(ColorContrastRules.SrgbColor? backdrop) =>
            DesktopStyleRules.ResolveWallpaperInk(appearance, style,
                DesktopStyleRules.ResolveRenderedCard(appearance, style), backdrop);
        var saved = JsonSerializer.Serialize(appearance);
        Check(Ink(bright) is { IsDark: true, SecondaryAlpha: 1d }
            && Ink(dark) is { IsDark: false, Color: "#FFFFFF" } && Ink(null) is null,
            "透明卡片随所在区域选字色，读不到壁纸时沿用材质");
        Check(JsonSerializer.Serialize(appearance) == saved && appearance.TextColor == "#FFFFFF",
            "运行时字色不能写回卡片");
        for (int channel = 0; channel <= 255; channel++)
        {
            var v = channel / 255d;
            var sample = new ColorContrastRules.SrgbColor(v, v, v);
            var composite = ColorContrastRules.CompositeOver(
                ColorContrastRules.WithAlpha(appearance.BackgroundColor, appearance.BackgroundOpacity), sample);
            var ink = Ink(sample)!.Value;
            var contrast = ColorContrastRules.ContrastRatio(ColorContrastRules.ParseHex(ink.Color), composite);
            Check(contrast >= ColorContrastRules.MinimumNormalTextContrast, $"灰阶 {channel} 的文字对比度不足，实际 {contrast}");
        }
        foreach (var manual in new[] { TextInk.Dark, TextInk.White, TextInk.Custom })
        {
            style.TextInk = manual;
            appearance.TextColor = DesktopStyleRules.Appearance(style).TextColor;
            Check(Ink(bright) is null && Ink(dark) is null, "手动全局字色应优先");
        }
        style.TextInk = TextInk.Auto;
        appearance.TextColor = "#328C5A";
        Check(Ink(bright) is null && Ink(dark) is null, "单卡自定字色应优先");

        style.Glass = GlassMode.Dark;
        appearance.BackgroundColor = DesktopStyleRules.Appearance(style).BackgroundColor;
        appearance.TextColor = "#FFFFFF";
        appearance.BackgroundOpacity = 0.9d;
        Check(Ink(bright) is { IsDark: false },
            "高浓度深色背景应保留白字，不能只看壁纸");
        var frosted = WallpaperFrost.Create(null, 0, 0, 1d, WallpaperFit.Fill, 800, 400, (0, 0, 800, 400), (255, 255, 255));
        var frostInk = Ink(frosted.SampleBackdrop(0, 0, 400, 200))!.Value;
        var tint = Pixel(frosted.Crop(0, 0, 400, 200, appearance.BackgroundColor, appearance.BackgroundOpacity, frostInk.Color));
        Check(!frostInk.IsDark && ColorContrastRules.ContrastRatio(ColorContrastRules.ParseHex(frostInk.Color),
            new ColorContrastRules.SrgbColor(tint.R / 255d, tint.G / 255d, tint.B / 255d)) >= 4.5d,
            "深色磨砂卡片上的自动字色与合成底图应有足够的对比度");
        appearance.BackgroundOpacity = 0.08d;
        Check(Ink(bright) is { IsDark: true } && Ink(dark) is { IsDark: false },
            "低浓度的深色玻璃需考虑透出的壁纸");
    }

    private static (double, double, double, double) Place(WallpaperFit fit) =>
        WallpaperFrost.Place(1000, 1000, fit, 1920, 1080, Canvas);

    private static (byte R, byte G, byte B) Pixel(FrostedCrop crop)
    {
        var i = (crop.Height / 2 * crop.Width + crop.Width / 2) * 4;
        return (crop.Bgra[i + 2], crop.Bgra[i + 1], crop.Bgra[i]);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
