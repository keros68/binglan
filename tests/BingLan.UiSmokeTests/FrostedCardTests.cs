using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BingLan.App;
using BingLan.App.Dock;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;

/// <summary>磨砂卡片：底图跟随卡片位置，关闭磨砂或没有可用壁纸时回到半透明。</summary>
internal static class FrostedCardTests
{
    internal static void Run()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "BingLan-Verify", $"wallpaper-{Guid.NewGuid():N}"));
        var picture = Path.Combine(folder.FullName, "background.png");
        try
        {
            TestFrost(picture);
            TestWallpaperInk(picture);
        }
        finally
        {
            File.Delete(picture);
            folder.Delete();
        }
    }

    private static void TestFrost(string picture)
    {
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
        }
    }

    private static void TestWallpaperInk(string picture)
    {
        SavePicture(picture, splitLightDark: true);
        var monitor = MonitorCatalog.GetAll().First(screen => screen.IsPrimary);
        var scale = monitor.Dpi / 96d;
        var right = monitor.Bounds.Right / scale - 380;
        var style = new DesktopStyleState { Glass = GlassMode.Dark, GlassDensity = 0.1d };
        var todo = new TodoWidgetWindow(new TodoWidgetState { Title = "待办" });
        var note = new NoteWidgetWindow(new NoteWidgetState { Title = "便签", Content = "记录" });
        var box = new FileBoxWindow(new FileBoxState { Title = "文件" });
        WidgetWindowBase[] cards = [todo, note, box];
        try
        {
            WallpaperFrostService.WallpaperForTests = picture;
            WallpaperFrostService.SetEnabled(false, sampleInk: true);
            for (var i = 0; i < 100 && !WallpaperFrostService.IsAvailable; i++) Pump(50);
            Check(WallpaperFrostService.For(monitor.Bounds) is { Frost.IsBlurred: false },
                "仅开启自动字色应使用非磨砂的小图");
            foreach (var card in cards)
            {
                DesktopStyleRules.ApplySharedCardLook(card.WidgetAppearance, new DesktopStyleState(), style);
                if (card == note) note.SetBodyColor("#FFFFFF");
                card.ApplyStyle(style);
                card.ApplyPlacement(new WindowPlacement { Left = 40, Top = 60, Width = 320, Height = 215 }, false);
                card.Show();
            }
            Pump(150);
            foreach (var card in cards)
            {
                Check(Dark(card.WidgetTextBrush) && Dark(card.WidgetSecondaryTextBrush)
                    && Dark(card.WidgetDividerBrush) && DarkBorder(card)
                    && card.WidgetBackgroundBrush is SolidColorBrush && card.WidgetAppearance.TextColor == "#FFFFFF",
                    $"{card.Title} 在白壁纸上应使用深色字和边框，不改保存的白色和半透明底");
                var title = (System.Windows.Controls.TextBox)card.FindName("TitleEditor");
                Check(Dark(title.Foreground), $"{card.Title} 的标题也应跟随字色");
            }
            var editor = (System.Windows.Controls.TextBox)note.FindName("BodyEditor");
            var settings = (System.Windows.Controls.Button)todo.FindName("SettingsButton");
            var add = (System.Windows.Controls.Button)todo.FindName("AddTodoButton");
            Check(Dark(editor.Foreground) && Dark(editor.CaretBrush) && Dark(settings.Foreground)
                && Dark(add.BorderBrush) && note.State.BodyTypography.Color == "#FFFFFF",
                "便签正文、光标、操作图标和按钮描边应使用显示字色");

            Check(todo.BeginDrag(100, 100), "应能开始拖动");
            todo.DragTo(100 + (int)((right - 40) * scale), 100);
            Check(Dark(todo.WidgetTextBrush), "拖动经过分区时不应反复切换字色");
            todo.EndDrag(committed: true);
            Pump(120);
            Check(White(todo.WidgetTextBrush) && White(settings.Foreground) && White(add.BorderBrush) && !DarkBorder(todo)
                && Dark(box.WidgetTextBrush), "松手后按每张卡片所在区域单独切换字色和边框");
            box.SetWidgetBackgroundOpacity(WidgetAppearanceRules.MinimumBackgroundOpacity);
            Check(Dark(box.WidgetTextBrush) && box.WidgetBorderThickness == new Thickness(0)
                && box.WidgetDividerBrush == Brushes.Transparent, "无底板模式应保留透明边框和分隔线");

            note.SetBodyColor("#327A56");
            note.Left = right;
            Pump(100);
            Check(White(note.WidgetTextBrush) && editor.Foreground is SolidColorBrush { Color: { R: 0x32, G: 0x7A, B: 0x56 } },
                "移动便签不得覆盖独立的正文字色");
            box.SetWidgetTextColor("#7352BA");
            Check(box.WidgetTextBrush is SolidColorBrush { Color: { R: 0x73, G: 0x52, B: 0xBA } },
                "单卡手动字色应保持原值");
            todo.Left = 40;
            var fixedInk = style.Clone();
            fixedInk.TextInk = TextInk.White;
            todo.ApplyStyle(fixedInk);
            Check(White(todo.WidgetTextBrush), "手动白字不应被白壁纸覆盖");
            todo.ApplyStyle(style);
            Pump(100);
            Check(Dark(todo.WidgetTextBrush), "切回自动应当立即取当前背景");
            try
            {
                AccessibilityThemeManager.SetHighContrastForTesting(true);
                Check(todo.WidgetTextBrush == SystemColors.WindowTextBrush && editor.Foreground == SystemColors.WindowTextBrush,
                    "高对比度模式应使用系统字色");
            }
            finally
            {
                AccessibilityThemeManager.SetHighContrastForTesting(false);
            }
            Check(Dark(todo.WidgetTextBrush), "退出高对比度模式后应恢复自动字色");

            WallpaperFrostService.WallpaperForTests = picture + ".missing";
            WallpaperFrostService.OnDisplayChanged();
            for (var i = 0; i < 100 && WallpaperFrostService.IsAvailable; i++) Pump(50);
            Check(!WallpaperFrostService.IsAvailable && White(todo.WidgetTextBrush),
                "壁纸不可读时应回退到材质的原字色");
        }
        finally
        {
            WallpaperFrostService.SetEnabled(false);
            WallpaperFrostService.WallpaperForTests = null;
            foreach (var card in cards)
            {
                card.CanClose = true;
                card.Close();
            }
        }

        static bool Dark(Brush brush) => brush is SolidColorBrush { Color: { R: < 90, G: < 90, B: < 90 } };
        static bool White(Brush brush) => brush is SolidColorBrush { Color: { R: 255, G: 255, B: 255 } };
        static bool DarkBorder(WidgetWindowBase card) => card.WidgetBorderBrush is LinearGradientBrush rim
            && rim.GradientStops[0].Color.R < 90 && rim.GradientStops[0].Color.A > 0;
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

    private static void SavePicture(string path, bool splitLightDark = false)
    {
        const int width = 800, height = 450;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            if (splitLightDark)
                Array.Fill(pixels, i % width < width / 2 ? byte.MaxValue : (byte)0, i * 4, 3);
            else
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
