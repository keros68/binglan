using System.Windows;
using System.Windows.Media;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>Shared vector artwork for the weather card, forecasts, Dock and appearance preview.</summary>
internal sealed class WeatherGlyph : FrameworkElement
{
    private static readonly IReadOnlyDictionary<WeatherIconKind, DrawingGroup> Artwork =
        Enum.GetValues<WeatherIconKind>()
            .Where(kind => kind is not (WeatherIconKind.Unset or WeatherIconKind.Unknown))
            .ToDictionary(kind => kind, DrawSymbol);

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(WeatherGlyph),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Ink
    {
        get => (Brush)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    private WeatherIconKind _kind = WeatherIconKind.Unset;
    public WeatherIconKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            InvalidateVisual();
        }
    }

    public WeatherGlyph()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => AccessibilityThemeManager.HighContrastChanged += OnContrastChanged;
        Unloaded += (_, _) => AccessibilityThemeManager.HighContrastChanged -= OnContrastChanged;
    }

    private void OnContrastChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext context)
    {
        var contrast = AccessibilityThemeManager.IsHighContrastEnabled || SystemParameters.HighContrast;
        if (!contrast && Artwork.TryGetValue(Kind, out var drawing))
        {
            context.PushTransform(new ScaleTransform(RenderSize.Width / 32, RenderSize.Height / 32));
            context.DrawDrawing(drawing);
        }
        else
        {
            context.PushTransform(new ScaleTransform(RenderSize.Width / 24, RenderSize.Height / 24));
            context.DrawGeometry(null, Stroke(contrast ? SystemColors.WindowTextBrush : Ink, 2),
                Geometry.Parse(WeatherIconRules.GetPathData(Kind)));
        }
        context.Pop();
    }

    private static DrawingGroup DrawSymbol(WeatherIconKind kind)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            switch (kind)
            {
                case WeatherIconKind.Clear:
                    Sun(dc);
                    break;
                case WeatherIconKind.ClearNight:
                    Moon(dc);
                    break;
                case WeatherIconKind.PartlyCloudy:
                case WeatherIconKind.PartlyCloudyNight:
                    dc.PushTransform(new ScaleTransform(0.7, 0.7));
                    if (kind == WeatherIconKind.PartlyCloudyNight) Moon(dc);
                    else Sun(dc);
                    dc.Pop();
                    Cloud(dc, 5, 11, 0.94);
                    break;
                case WeatherIconKind.Cloudy:
                    Cloud(dc, 9, 5, 0.78, storm: true);
                    Cloud(dc, 1, 10, 0.96);
                    break;
                case WeatherIconKind.Fog:
                    Cloud(dc, 2, 3, 1);
                    dc.DrawGeometry(null, Stroke(Brush(0x92B3CC), 2.6),
                        Geometry.Parse("M3,23 H22 M11,28 H29"));
                    break;
                case WeatherIconKind.Rain:
                    Cloud(dc, 2, 2, 1, storm: true);
                    dc.DrawGeometry(null, Stroke(Gradient(0x52D8FF, 0x2582F6), 3.1),
                        Geometry.Parse("M10,21 L7.6,26 M17,22 L13.6,29 M24,21 L21.6,26"));
                    break;
                case WeatherIconKind.Snow:
                    Cloud(dc, 2, 2, 1);
                    dc.DrawGeometry(null, Stroke(Brush(0x38C7F0), 2.2),
                        Geometry.Parse("M9,21 V29 M5.5,23 L12.5,27 M5.5,27 L12.5,23 M23,21 V29 M19.5,23 L26.5,27 M19.5,27 L26.5,23"));
                    break;
                case WeatherIconKind.Thunderstorm:
                    Cloud(dc, 2, 2, 1, storm: true);
                    dc.DrawGeometry(Gradient(0xFFEF74, 0xFFAF22), Stroke(Brush(0xEF9225), 0.85),
                        Geometry.Parse("M15,14 H22 L17.7,20 H22 L11.5,30 L14.3,22.5 H10 Z"));
                    break;
            }
        }
        group.Freeze();
        return group;
    }

    private static void Sun(DrawingContext dc)
    {
        dc.DrawGeometry(null, Stroke(Gradient(0xFFCB37, 0xFF991F), 2.8),
            Geometry.Parse("M16,2 V5 M16,27 V30 M2,16 H5 M27,16 H30 M6,6 L8.2,8.2 M23.8,23.8 L26,26 M6,26 L8.2,23.8 M23.8,8.2 L26,6"));
        dc.DrawEllipse(Gradient(0xFFE96B, 0xFFAC18), Stroke(Brush(0xFFB323), 0.9), new Point(16, 16), 8, 8);
    }

    private static void Moon(DrawingContext dc)
    {
        dc.DrawGeometry(Gradient(0xFFF6CB, 0xB3C8FF), Stroke(Brush(0x899FE4), 0.9),
            Geometry.Parse("M14,2.7 A13.5,13.5 0 1 0 29.2,19.5 A12.8,12.8 0 0 1 14,2.7 Z"));
        dc.DrawGeometry(Gradient(0xFFEC88, 0xFFBF47), null,
            Geometry.Parse("M23,2 L24.5,6.5 L29,8 L24.5,9.5 L23,14 L21.5,9.5 L17,8 L21.5,6.5 Z"));
    }

    private static void Cloud(DrawingContext dc, double x, double y, double scale, bool storm = false)
    {
        dc.PushTransform(new TranslateTransform(x, y));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(storm ? Gradient(0xCEDFF4, 0x7696C5) : Gradient(0xFFFFFF, 0xBDD8F2),
            Stroke(Brush(storm ? 0x668AB7 : 0x8DB2D9), 0.85),
            Geometry.Parse("M6,16 A5.7,5.7 0 0 1 5.8,4.6 A8.1,8.1 0 0 1 21.1,5.5 A5.35,5.35 0 1 1 22,16 Z"));
        dc.Pop();
        dc.Pop();
    }

    private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static SolidColorBrush Brush(int value) => new(Rgb(value));
    private static LinearGradientBrush Gradient(int top, int bottom) => new(Rgb(top), Rgb(bottom), 90);
    private static Pen Stroke(Brush brush, double width) => new(brush, width)
    {
        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
    };
}
