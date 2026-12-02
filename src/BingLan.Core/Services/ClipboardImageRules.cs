namespace BingLan.Core.Services;

/// <summary>How the alpha channel of a BGRA pixel buffer reads.</summary>
public enum BgraAlphaClass
{
    /// <summary>
    /// At least one pixel carries a non-zero alpha — a normal image
    /// (fully opaque, or honestly transparent like a PNG icon). Never
    /// to be "repaired".
    /// </summary>
    Normal,

    /// <summary>
    /// Every alpha byte is zero yet RGB carries a picture: the broken
    /// form some applications hand over (a DIB whose alpha byte was
    /// never written — WeChat image copies are the observed case).
    /// Renderers honour the alpha and show nothing; forcing the alpha
    /// opaque restores the picture that is actually there.
    /// </summary>
    ZeroAlphaWithContent,

    /// <summary>
    /// Every alpha byte is zero and RGB is all zero too: genuinely
    /// empty pixels, nothing to rescue.
    /// </summary>
    ZeroAlphaBlank
}

/// <summary>
/// Pure pixel-buffer rules for clipboard images. No WPF, no IO — the
/// App layer materialises a bitmap into a BGRA buffer and this class
/// decides whether the buffer is the broken zero-alpha form.
/// </summary>
public static class ClipboardImageRules
{
    /// <summary>Pixels sampled in the cheap first pass before any full scan.</summary>
    private const int SampleBudget = 4096;

    /// <summary>
    /// Classifies a 32-bit BGRA buffer (4 bytes per pixel, alpha at
    /// offset 3, rows laid out at <paramref name="stride"/> bytes).
    /// Two passes: an evenly spread sample first — one non-zero alpha
    /// in the sample already proves the image normal — then, only
    /// when the sample suggests the anomaly, a full scan confirming
    /// every alpha is zero before anyone flattens anything. A real
    /// transparent image therefore costs one sample pass and is never
    /// misread: flattening requires the full scan to find no non-zero
    /// alpha anywhere. Buffers too small or strides too narrow for the
    /// stated geometry classify as <see cref="BgraAlphaClass.Normal"/>:
    /// what cannot be verified is never "repaired".
    /// </summary>
    public static BgraAlphaClass ClassifyBgra32(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride)
    {
        if (width <= 0 || height <= 0 || stride < width * 4)
        {
            return BgraAlphaClass.Normal;
        }
        var needed = (long)(height - 1) * stride + (long)width * 4;
        if (pixels.Length < needed)
        {
            return BgraAlphaClass.Normal;
        }

        var total = (long)width * height;
        var step = Math.Max(1L, total / SampleBudget);
        var hasContent = false;
        for (var index = 0L; index < total; index += step)
        {
            var offset = (int)(index / width) * stride + (int)(index % width) * 4;
            if (pixels[offset + 3] != 0)
            {
                return BgraAlphaClass.Normal;
            }
            if (pixels[offset] != 0 || pixels[offset + 1] != 0 || pixels[offset + 2] != 0)
            {
                hasContent = true;
            }
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                var offset = row + x * 4;
                if (pixels[offset + 3] != 0)
                {
                    return BgraAlphaClass.Normal;
                }
                if (!hasContent
                    && (pixels[offset] != 0 || pixels[offset + 1] != 0 || pixels[offset + 2] != 0))
                {
                    hasContent = true;
                }
            }
        }
        return hasContent ? BgraAlphaClass.ZeroAlphaWithContent : BgraAlphaClass.ZeroAlphaBlank;
    }

    /// <summary>
    /// The repair half of the pair: when <see cref="ClassifyBgra32"/>
    /// proves the buffer is the broken zero-alpha form, forces every
    /// pixel's alpha byte to opaque in place and returns true. Any
    /// other classification — normal, honestly transparent, genuinely
    /// blank, or geometry that cannot be verified — leaves the buffer
    /// byte-for-byte untouched and returns false, so a caller can use
    /// the return value alone to decide whether a re-encode or a file
    /// rewrite is warranted. Row padding bytes are never written.
    /// </summary>
    public static bool TryFlattenZeroAlpha(
        Span<byte> pixels,
        int width,
        int height,
        int stride)
    {
        if (ClassifyBgra32(pixels, width, height, stride)
            != BgraAlphaClass.ZeroAlphaWithContent)
        {
            return false;
        }
        for (var y = 0; y < height; y++)
        {
            var row = y * stride;
            for (var x = 0; x < width; x++)
            {
                pixels[row + x * 4 + 3] = 255;
            }
        }
        return true;
    }
}
