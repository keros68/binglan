namespace BingLan.Core.Models;

/// <summary>How an image must be turned to appear upright, from its EXIF orientation tag.</summary>
public readonly record struct ImageOrientation(int RotationDegrees, bool FlipHorizontal, bool FlipVertical)
{
    public bool IsUpright => RotationDegrees == 0 && !FlipHorizontal && !FlipVertical;
}

public static class ImageOrientationRules
{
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
}
