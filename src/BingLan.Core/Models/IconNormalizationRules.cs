namespace BingLan.Core.Models;

public readonly record struct IconCropRect(int X, int Y, int Size);

/// <summary>
/// Makes icons look the same size: many app icons ship with wide transparent margins, so
/// the visible art is found, cropped to a centred square and drawn at a fixed share of
/// the tile.
/// </summary>
public static class IconNormalizationRules
{
    /// <summary>Share of the tile the cropped art fills.</summary>
    public const double ContentScale = 0.88d;

    /// <summary>Pixels at or below this alpha count as transparent margin.</summary>
    public const byte AlphaThreshold = 16;

    /// <summary>
    /// The smallest square, centred on the visible art and kept inside the image, that
    /// holds every pixel above <see cref="AlphaThreshold"/>. Null when the image is empty,
    /// when the art already fills the image so cropping would change nothing, or when no
    /// such square fits inside a non-square image.
    /// </summary>
    public static IconCropRect? FindSquareCrop(byte[] bgra, int width, int height, int stride)
    {
        ArgumentNullException.ThrowIfNull(bgra);
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < stride * (height - 1) + width * 4)
        {
            return null;
        }

        int left = width, top = height, right = -1, bottom = -1;
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                if (bgra[row + x * 4 + 3] <= AlphaThreshold) continue;
                if (x < left) left = x;
                if (x > right) right = x;
                if (y < top) top = y;
                if (y > bottom) bottom = y;
            }
        }
        if (right < 0)
        {
            return null;
        }

        var side = Math.Max(right - left + 1, bottom - top + 1);
        if (side > Math.Min(width, height))
        {
            // No square inside a non-square image holds all the art; keep it whole.
            return null;
        }
        var centerX = (left + right + 1) / 2d;
        var centerY = (top + bottom + 1) / 2d;
        var x0 = (int)Math.Round(centerX - side / 2d);
        var y0 = (int)Math.Round(centerY - side / 2d);
        x0 = Math.Clamp(x0, 0, width - side);
        y0 = Math.Clamp(y0, 0, height - side);
        if (side >= Math.Min(width, height) && x0 == 0 && y0 == 0 && width == height)
        {
            return null;
        }
        return new IconCropRect(x0, y0, side);
    }
}
