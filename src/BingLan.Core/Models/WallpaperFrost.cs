namespace BingLan.Core.Models;

/// <summary>How Windows lays the wallpaper out; the values of DESKTOP_WALLPAPER_POSITION.</summary>
public enum WallpaperFit
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    Span = 5
}

/// <summary>A small opaque picture for one card's backing, with a one-pixel border to sample from.</summary>
public sealed record FrostedCrop(int Width, int Height, byte[] Bgra, double TintOpacity);

/// <summary>
/// Shared wallpaper for one monitor. A frosted backing uses a quarter-size blur and ink alone
/// uses a smaller, unblurred image. Coordinates are physical pixels relative to the monitor.
/// </summary>
public sealed class WallpaperFrost
{
    public const int Reduction = 4;
    public const int InkReduction = 16;
    private const int BlurRadius = 7;
    private const int BlurPasses = 3;
    private const double Saturation = 1.2d;
    private const double MaximumTintOpacity = 0.85d;

    // Above the 4.5 normal text needs, so the dimmer secondary text on the same card stays readable too.
    private const double TargetTextContrast = 6.5d;

    /// <summary>The blur already hides clutter, so frosted cards need less of their colour than translucent ones.</summary>
    private const double TintShare = 0.65d;

    private readonly byte[] _pixels;

    private readonly double _scaleX;
    private readonly double _scaleY;

    private WallpaperFrost(int width, int height, byte[] pixels, bool blurred, int monitorWidth, int monitorHeight)
    {
        (Width, Height, _pixels, IsBlurred) = (width, height, pixels, blurred);
        _scaleX = width / (double)Math.Max(1, monitorWidth);
        _scaleY = height / (double)Math.Max(1, monitorHeight);
    }

    public int Width { get; }
    public int Height { get; }
    public bool IsBlurred { get; }

    /// <summary>
    /// Lays the wallpaper out the way Windows does and blurs it. <paramref name="sourceScale"/> is the
    /// decoded picture's size relative to the original file, which the centred and tiled layouts need.
    /// For a spanned wallpaper <paramref name="canvas"/> is the whole desktop relative to this monitor.
    /// </summary>
    public static WallpaperFrost Create(
        byte[]? bgra,
        int sourceWidth,
        int sourceHeight,
        double sourceScale,
        WallpaperFit fit,
        int monitorWidth,
        int monitorHeight,
        (double Left, double Top, double Width, double Height) canvas,
        (byte R, byte G, byte B) background,
        bool blur = true)
    {
        var reduction = blur ? Reduction : InkReduction;
        var width = Math.Max(1, monitorWidth / reduction);
        var height = Math.Max(1, monitorHeight / reduction);
        var planes = new[] { new float[width * height], new float[width * height], new float[width * height] };
        Array.Fill(planes[0], background.B);
        Array.Fill(planes[1], background.G);
        Array.Fill(planes[2], background.R);
        if (bgra is not null && sourceWidth > 0 && sourceHeight > 0 && bgra.Length >= sourceWidth * sourceHeight * 4)
        {
            var place = Place(sourceWidth / sourceScale, sourceHeight / sourceScale, fit, monitorWidth, monitorHeight, canvas);
            Draw(planes, width, height, bgra, sourceWidth, sourceHeight, place, fit == WallpaperFit.Tile,
                monitorWidth / (double)width, monitorHeight / (double)height);
        }

        if (blur)
        {
            var scratch = new float[width * height];
            foreach (var plane in planes)
            {
                for (var pass = 0; pass < BlurPasses; pass++)
                {
                    BlurRows(plane, scratch, width, height);
                    BlurColumns(scratch, plane, width, height);
                }
            }
        }

        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            double b = planes[0][i], g = planes[1][i], r = planes[2][i];
            // Blurring greys colours out; a little saturation keeps the wallpaper recognisable.
            var grey = 0.114d * b + 0.587d * g + 0.299d * r;
            pixels[i * 4] = ToByte(blur ? grey + (b - grey) * Saturation : b);
            pixels[i * 4 + 1] = ToByte(blur ? grey + (g - grey) * Saturation : g);
            pixels[i * 4 + 2] = ToByte(blur ? grey + (r - grey) * Saturation : r);
            pixels[i * 4 + 3] = 255;
        }
        return new WallpaperFrost(width, height, pixels, blur, monitorWidth, monitorHeight);
    }

    /// <summary>Sample just the visible card area, with constant work even for a full-screen card.</summary>
    public ColorContrastRules.SrgbColor? SampleBackdrop(int left, int top, int width, int height)
    {
        var x0 = Math.Max(0, left * _scaleX);
        var y0 = Math.Max(0, top * _scaleY);
        var x1 = Math.Min(Width, (left + (double)width) * _scaleX);
        var y1 = Math.Min(Height, (top + (double)height) * _scaleY);
        if (x1 <= x0 || y1 <= y0) return null;

        const int grid = 9;
        int red = 0, green = 0, blue = 0;
        for (var y = 0; y < grid; y++)
        {
            var row = (int)(y0 + (y + 0.5d) * (y1 - y0) / grid);
            for (var x = 0; x < grid; x++)
            {
                var column = (int)(x0 + (x + 0.5d) * (x1 - x0) / grid);
                var offset = (row * Width + column) * 4;
                blue += _pixels[offset];
                green += _pixels[offset + 1];
                red += _pixels[offset + 2];
            }
        }
        const double divisor = grid * grid * 255d;
        return new ColorContrastRules.SrgbColor(red / divisor, green / divisor, blue / divisor);
    }

    /// <summary>Where the whole picture lands, in monitor pixels; parts outside are cut off.</summary>
    public static (double Left, double Top, double Width, double Height) Place(
        double imageWidth,
        double imageHeight,
        WallpaperFit fit,
        double monitorWidth,
        double monitorHeight,
        (double Left, double Top, double Width, double Height) canvas)
    {
        var area = fit == WallpaperFit.Span ? canvas : (Left: 0d, Top: 0d, Width: monitorWidth, Height: monitorHeight);
        if (fit == WallpaperFit.Stretch)
        {
            return area;
        }
        if (fit == WallpaperFit.Tile)
        {
            return (0d, 0d, imageWidth, imageHeight);
        }
        var scale = fit switch
        {
            WallpaperFit.Center => 1d,
            WallpaperFit.Fit => Math.Min(area.Width / imageWidth, area.Height / imageHeight),
            _ => Math.Max(area.Width / imageWidth, area.Height / imageHeight)
        };
        var (width, height) = (imageWidth * scale, imageHeight * scale);
        return (area.Left + (area.Width - width) / 2d, area.Top + (area.Height - height) / 2d, width, height);
    }

    /// <summary>
    /// Cuts out a card's backing and tints it with the card colour. The tint gets denser, up to 85%,
    /// when the text would otherwise be hard to read on the brightest or darkest part behind it.
    /// </summary>
    public FrostedCrop Crop(
        double left,
        double top,
        double width,
        double height,
        string tint,
        double tintOpacity,
        string text)
    {
        var columns = Math.Clamp((int)Math.Ceiling(width / Reduction), 1, 2048);
        var rows = Math.Clamp((int)Math.Ceiling(height / Reduction), 1, 2048);
        var stride = (columns + 2) * 4;
        var result = new byte[stride * (rows + 2)];
        double darkest = double.MaxValue, brightest = double.MinValue;
        (byte R, byte G, byte B) dark = default, bright = default;
        for (var y = 0; y < rows + 2; y++)
        {
            var sourceY = (top + (y - 0.5d) * height / rows) * _scaleY - 0.5d;
            for (var x = 0; x < columns + 2; x++)
            {
                var sourceX = (left + (x - 0.5d) * width / columns) * _scaleX - 0.5d;
                var i = y * stride + x * 4;
                Sample(sourceX, sourceY, result, i);
                var light = 0.0722d * result[i] + 0.7152d * result[i + 1] + 0.2126d * result[i + 2];
                if (light < darkest) (darkest, dark) = (light, (result[i + 2], result[i + 1], result[i]));
                if (light > brightest) (brightest, bright) = (light, (result[i + 2], result[i + 1], result[i]));
            }
        }

        var opacity = ReadableTintOpacity(dark, bright, tint, tintOpacity * TintShare, text);
        var (tintR, tintG, tintB) = Parse(tint);
        for (var i = 0; i < result.Length; i += 4)
        {
            result[i] = ToByte(result[i] + (tintB - result[i]) * opacity);
            result[i + 1] = ToByte(result[i + 1] + (tintG - result[i + 1]) * opacity);
            result[i + 2] = ToByte(result[i + 2] + (tintR - result[i + 2]) * opacity);
            result[i + 3] = 255;
        }
        return new FrostedCrop(columns + 2, rows + 2, result, opacity);
    }

    /// <summary>The lightest tint, starting from the chosen one, that keeps normal text readable.</summary>
    public static double ReadableTintOpacity(
        (byte R, byte G, byte B) darkest,
        (byte R, byte G, byte B) brightest,
        string tint,
        double opacity,
        string text)
    {
        var start = Math.Clamp(opacity, 0d, 1d);
        var best = start;
        var bestContrast = Contrast(start);
        for (var value = start; bestContrast < TargetTextContrast && value < MaximumTintOpacity;)
        {
            value = Math.Min(MaximumTintOpacity, value + 0.03d);
            var contrast = Contrast(value);
            // A tint close to the text colour only makes things worse; keep what the user chose.
            if (contrast > bestContrast) (best, bestContrast) = (value, contrast);
        }
        return best;

        double Contrast(double value) => Math.Min(Against(darkest, value), Against(brightest, value));

        double Against((byte R, byte G, byte B) pixel, double value)
        {
            var (r, g, b) = Parse(tint);
            var blended = Luminance(pixel.R + (r - pixel.R) * value, pixel.G + (g - pixel.G) * value, pixel.B + (b - pixel.B) * value);
            var ink = Parse(text);
            var textLuminance = Luminance(ink.R, ink.G, ink.B);
            return (Math.Max(blended, textLuminance) + 0.05d) / (Math.Min(blended, textLuminance) + 0.05d);
        }
    }

    private static double Luminance(double r, double g, double b) =>
        0.2126d * Linear(r) + 0.7152d * Linear(g) + 0.0722d * Linear(b);

    private static double Linear(double channel)
    {
        var value = channel / 255d;
        return value <= 0.04045d ? value / 12.92d : Math.Pow((value + 0.055d) / 1.055d, 2.4d);
    }

    private static (byte R, byte G, byte B) Parse(string rgb)
    {
        var hex = rgb.TrimStart('#');
        hex = hex.Length == 8 ? hex[2..] : hex;
        return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    private void Sample(double x, double y, byte[] target, int offset)
    {
        x = Math.Clamp(x, 0d, Width - 1d);
        y = Math.Clamp(y, 0d, Height - 1d);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        double fx = x - x0, fy = y - y0;
        for (var channel = 0; channel < 3; channel++)
        {
            double At(int px, int py) => _pixels[(py * Width + px) * 4 + channel];
            target[offset + channel] = ToByte(
                (At(x0, y0) * (1 - fx) + At(x1, y0) * fx) * (1 - fy) + (At(x0, y1) * (1 - fx) + At(x1, y1) * fx) * fy);
        }
    }

    private static void Draw(
        float[][] planes, int width, int height,
        byte[] source, int sourceWidth, int sourceHeight,
        (double Left, double Top, double Width, double Height) place, bool tile,
        double stepX, double stepY)
    {
        for (var y = 0; y < height; y++)
        {
            var v = ((y + 0.5d) * stepY - place.Top) / place.Height;
            if (tile) v -= Math.Floor(v);
            if (v is < 0d or >= 1d) continue;
            var sourceY = Math.Clamp(v * sourceHeight - 0.5d, 0d, sourceHeight - 1d);
            int y0 = (int)sourceY, y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = (float)(sourceY - y0);
            for (var x = 0; x < width; x++)
            {
                var u = ((x + 0.5d) * stepX - place.Left) / place.Width;
                if (tile) u -= Math.Floor(u);
                if (u is < 0d or >= 1d) continue;
                var sourceX = Math.Clamp(u * sourceWidth - 0.5d, 0d, sourceWidth - 1d);
                int x0 = (int)sourceX, x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = (float)(sourceX - x0);
                int a = (y0 * sourceWidth + x0) * 4, b = (y0 * sourceWidth + x1) * 4;
                int c = (y1 * sourceWidth + x0) * 4, d = (y1 * sourceWidth + x1) * 4;
                var target = y * width + x;
                for (var channel = 0; channel < 3; channel++)
                {
                    planes[channel][target] =
                        (source[a + channel] * (1 - fx) + source[b + channel] * fx) * (1 - fy)
                        + (source[c + channel] * (1 - fx) + source[d + channel] * fx) * fy;
                }
            }
        }
    }

    // Box blurs whose edges repeat the nearest pixel; three passes are close to a Gaussian.
    private static void BlurRows(float[] from, float[] to, int width, int height)
    {
        const float weight = 1f / (BlurRadius * 2 + 1);
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            var sum = from[row] * (BlurRadius + 1);
            for (var i = 1; i <= BlurRadius; i++) sum += from[row + Math.Min(i, width - 1)];
            for (var x = 0; x < width; x++)
            {
                to[row + x] = sum * weight;
                sum += from[row + Math.Min(x + BlurRadius + 1, width - 1)] - from[row + Math.Max(x - BlurRadius, 0)];
            }
        }
    }

    private static void BlurColumns(float[] from, float[] to, int width, int height)
    {
        const float weight = 1f / (BlurRadius * 2 + 1);
        var sums = new float[width];
        for (var x = 0; x < width; x++)
        {
            sums[x] = from[x] * (BlurRadius + 1);
            for (var i = 1; i <= BlurRadius; i++) sums[x] += from[Math.Min(i, height - 1) * width + x];
        }
        for (var y = 0; y < height; y++)
        {
            int next = Math.Min(y + BlurRadius + 1, height - 1) * width, old = Math.Max(y - BlurRadius, 0) * width;
            for (var x = 0; x < width; x++)
            {
                to[y * width + x] = sums[x] * weight;
                sums[x] += from[next + x] - from[old + x];
            }
        }
    }

    private static byte ToByte(double value) => (byte)Math.Clamp(value + 0.5d, 0d, 255d);
}
