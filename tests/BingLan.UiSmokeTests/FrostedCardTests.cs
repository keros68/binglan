using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;

/// <summary>磨砂卡片：底图跟随卡片位置，关闭磨砂或没有可用壁纸时回到半透明。</summary>
internal static class FrostedCardTests
{
    internal static void Run()
    {
        var picture = Path.Combine(Path.GetTempPath(), $"BingLan-frost-{Guid.NewGuid():N}.png");
        SavePicture(picture);
        var monitor = MonitorCatalog.GetAll().First(screen => screen.IsPrimary);
        var scale = monitor.Dpi / 96d;
        var style = new DesktopStyleState { CardBacking = CardBacking.Frosted, GlassDensity = 0.3 };
        var window = new TodoWidgetWindow(new TodoWidgetState { Title = "磨砂" });
        try
        {
            WallpaperFrostService.WallpaperForTests = picture;
            WallpaperFrostService.SetEnabled(true);
            window.ApplyStyle(style);
            window.ApplyPlacement(new WindowPlacement { Left = 60, Top = 60, Width = 260, Height = 220 }, false);
            window.Show();
            for (var i = 0; i < 100 && !WallpaperFrostService.IsAvailable; i++) Pump(50);
            Check(WallpaperFrostService.IsAvailable, "应算出模糊壁纸");
            Pump(100);
            var brush = window.WidgetBackgroundBrush as ImageBrush;
            Check(brush is not null, "磨砂卡片应使用图片底");
            var left = Middle(brush!);
            Check(left.A == 255 && left.R > left.B + 30, $"左侧卡片底图应偏红，实际 {left}");

            window.Left = monitor.Bounds.Right / scale - 360;
            Pump(200);
            Check(ReferenceEquals(brush, window.WidgetBackgroundBrush), "移动卡片不应重建外观");
            var right = Middle(brush!);
            Check(right.B > right.R + 30, $"移到右侧后底图应偏蓝，实际 {right}");

            WallpaperFrostService.WallpaperForTests = picture + ".missing";
            WallpaperFrostService.SetEnabled(false);
            WallpaperFrostService.SetEnabled(true);
            Pump(800);
            Check(!WallpaperFrostService.IsAvailable && Middle(brush!).A < 255, "读不到壁纸时应回到半透明");

            window.ApplyStyle(new DesktopStyleState { GlassDensity = 0.3 });
            Check(window.WidgetBackgroundBrush is SolidColorBrush, "关闭磨砂后应恢复纯色底");
        }
        finally
        {
            WallpaperFrostService.SetEnabled(false);
            WallpaperFrostService.WallpaperForTests = null;
            window.CanClose = true;
            window.Close();
            File.Delete(picture);
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void SavePicture(string path)
    {
        const int width = 800, height = 450;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            pixels[i * 4 + (i % width < width / 2 ? 2 : 0)] = 230;
            pixels[i * 4 + 3] = 255;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static Color Middle(ImageBrush brush)
    {
        var image = (BitmapSource)brush.ImageSource;
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(image.PixelWidth / 2, image.PixelHeight / 2, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
