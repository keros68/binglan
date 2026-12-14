using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using Brush = System.Windows.Media.Brush;

namespace BingLan.App.Windows;

/// <summary>
/// The frosted card backing: a small picture cut from the blurred wallpaper behind the card, already
/// mixed with the card colour. One brush per card stays in place and only its picture is replaced, so
/// moving a card does not rebuild its appearance.
/// </summary>
public partial class WidgetWindowBase
{
    // Behind a blur this wide, smaller steps while dragging are not visible.
    private const int FrostDragStepPixels = 12;

    private ImageBrush? _frostBrush;
    private (string Color, double Opacity, string Text) _frostTint;
    private PixelRect _frostBounds;

    /// <summary>The brush behind a card's content: frosted when chosen, otherwise its translucent colour.</summary>
    protected Brush CardBackingBrush(string color, double opacity, string textColor)
    {
        if (AccessibilityThemeManager.IsHighContrastEnabled
            || CurrentStyle.CardBacking != CardBacking.Frosted
            || opacity <= WidgetAppearanceRules.MinimumBackgroundOpacity + 0.005d)
        {
            _frostBrush = null;
            return CreateAppearanceBrush(color, opacity);
        }

        _frostTint = (color, opacity, textColor);
        _frostBrush ??= new ImageBrush { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute };
        RefreshFrost(force: true);
        return _frostBrush;
    }

    private void RefreshFrost(bool force)
    {
        if (_frostBrush is not { } brush)
        {
            return;
        }
        var bounds = MultiScreenHost.TryReadWindowPixelBounds(this) ?? default;
        if (!force && bounds.Width == _frostBounds.Width && bounds.Height == _frostBounds.Height)
        {
            var moved = Math.Abs(bounds.Left - _frostBounds.Left) + Math.Abs(bounds.Top - _frostBounds.Top);
            if (moved == 0 || (_drag is { Moving: true } && moved < FrostDragStepPixels))
            {
                return;
            }
        }
        _frostBounds = bounds;

        var (color, opacity, text) = _frostTint;
        if (bounds.HasArea && WallpaperFrostService.For(bounds) is { } screen)
        {
            var crop = screen.Frost.Crop(bounds.Left - screen.Bounds.Left, bounds.Top - screen.Bounds.Top,
                bounds.Width, bounds.Height, color, opacity, text);
            var image = BitmapSource.Create(crop.Width, crop.Height, 96d, 96d, PixelFormats.Bgra32, null, crop.Bgra, crop.Width * 4);
            image.Freeze();
            brush.Viewbox = new Rect(1d, 1d, crop.Width - 2, crop.Height - 2);
            brush.ImageSource = image;
            return;
        }

        // No blurred wallpaper for now: the same translucent colour as an ordinary card.
        var fill = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color)!;
        byte[] pixel = [fill.B, fill.G, fill.R, (byte)Math.Round(Math.Clamp(opacity, 0d, 1d) * 255d)];
        var plain = BitmapSource.Create(3, 3, 96d, 96d, PixelFormats.Bgra32, null,
            Enumerable.Repeat(pixel, 9).SelectMany(value => value).ToArray(), 12);
        plain.Freeze();
        brush.Viewbox = new Rect(1d, 1d, 1d, 1d);
        brush.ImageSource = plain;
    }

    /// <summary>Follows the card and the wallpaper for as long as the window exists.</summary>
    private void HookFrost()
    {
        void OnWallpaperChanged() => RefreshFrost(force: true);
        WallpaperFrostService.Changed += OnWallpaperChanged;
        Closed += (_, _) => WallpaperFrostService.Changed -= OnWallpaperChanged;
        SourceInitialized += (_, _) => RefreshFrost(force: false);
    }
}
