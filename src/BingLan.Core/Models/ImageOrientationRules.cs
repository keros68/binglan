namespace BingLan.Core.Models;

/// <summary>How an image must be turned to appear upright, from its EXIF orientation tag.</summary>
public readonly record struct ImageOrientation(int RotationDegrees, bool FlipHorizontal, bool FlipVertical)
{
    public bool IsUpright => RotationDegrees == 0 && !FlipHorizontal && !FlipVertical;

    public bool SwapsAxes => RotationDegrees is 90 or 270;
}

public static class ImageOrientationRules
{
    public const long DefaultMaxDecodedPixels = 16L * 1024 * 1024;

    /// <summary>
    /// Maps an EXIF orientation value (1-8) to the transform that makes the picture upright:
    /// mirror first, then rotate clockwise. Missing or unknown values leave the picture as it is.
    /// </summary>
    public static ImageOrientation FromExif(int? value) => value switch
    {
        2 => new(0, true, false),
        3 => new(180, false, false),
        4 => new(0, false, true),
        5 => new(270, true, false),
        6 => new(90, false, false),
        7 => new(90, true, false),
        8 => new(270, false, false),
        _ => new(0, false, false)
    };

    /// <summary>
    /// Computes at most one WPF decode axis so aspect ratio is preserved, square-cropped tiles
    /// scale their shorter side to <paramref name="targetPixels"/>, rotated non-square previews
    /// bound their post-rotation display width, and total decoded pixels stay within
    /// <paramref name="maxDecodedPixels"/>.
    /// </summary>
    public static (int? DecodePixelWidth, int? DecodePixelHeight) ComputeDecodeDimensions(
        int rawWidth,
        int rawHeight,
        int? exifOrientation,
        int targetPixels,
        bool cropToSquare,
        long maxDecodedPixels = DefaultMaxDecodedPixels)
    {
        if (targetPixels <= 0)
        {
            return (null, null);
        }

        if (rawWidth <= 0 || rawHeight <= 0)
        {
            return (targetPixels, null);
        }

        var pixelBudget = maxDecodedPixels > 0 ? maxDecodedPixels : DefaultMaxDecodedPixels;
        var constrainWidth = cropToSquare
            ? rawWidth <= rawHeight
            : !FromExif(exifOrientation).SwapsAxes;

        if (constrainWidth)
        {
            var decodeW = Math.Min(rawWidth, targetPixels);
            var estimatedPixels = (double)decodeW * rawHeight * decodeW / rawWidth;
            if (estimatedPixels > pixelBudget)
            {
                var cappedH = (int)Math.Clamp(
                    Math.Floor(Math.Sqrt((double)pixelBudget * rawHeight / rawWidth)),
                    1d,
                    Math.Min(rawHeight, (double)int.MaxValue));
                return (null, cappedH);
            }

            return (decodeW, null);
        }
        else
        {
            var decodeH = Math.Min(rawHeight, targetPixels);
            var estimatedPixels = (double)decodeH * rawWidth * decodeH / rawHeight;
            if (estimatedPixels > pixelBudget)
            {
                var cappedW = (int)Math.Clamp(
                    Math.Floor(Math.Sqrt((double)pixelBudget * rawWidth / rawHeight)),
                    1d,
                    Math.Min(rawWidth, (double)int.MaxValue));
                return (cappedW, null);
            }

            return (null, decodeH);
        }
    }
}
