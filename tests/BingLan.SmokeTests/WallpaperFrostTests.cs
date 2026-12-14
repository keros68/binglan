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
