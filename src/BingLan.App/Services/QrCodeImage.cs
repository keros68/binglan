using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Common;

namespace BingLan.App.Services;

/// <summary>
/// Turns a QR-login session's payload into a displayable image. Two
/// shapes come back from the companion (verified 2026-12-02): a bare
/// login URL (netease/kugou) that must be rendered locally — ZXing.Net
/// (Apache-2.0, see NOTICE.md) encodes the matrix, this class paints
/// the pixel data into a BitmapSource — and a data-URI PNG (qq) that
/// only needs decoding. Null when neither shape yields an image.
/// </summary>
public static class QrCodeImage
{
    /// <summary>Renders <paramref name="content"/> as a QR code of about <paramref name="size"/> px.</summary>
    public static BitmapSource? FromText(string? content, int size = 264)
    {
        if (string.IsNullOrWhiteSpace(content) || size <= 0)
        {
            return null;
        }
        try
        {
            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new EncodingOptions
                {
                    Width = size,
                    Height = size,
                    Margin = 2
                }
            };
            var pixelData = writer.Write(content);
            var bitmap = BitmapSource.Create(
                pixelData.Width,
                pixelData.Height,
                96,
                96,
                PixelFormats.Bgra32,
                null,
                pixelData.Pixels,
                pixelData.Width * 4);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is WriterException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Decodes raw image bytes (a remotely fetched QR PNG, qq_wx's shape); null on any mismatch.</summary>
    public static BitmapSource? FromBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Decodes a `data:image/png;base64,...` URI into an image; null on any mismatch.</summary>
    public static BitmapSource? FromDataUri(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri))
        {
            return null;
        }
        var comma = dataUri.IndexOf(',');
        if (!dataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || comma < 0)
        {
            return null;
        }
        try
        {
            var bytes = Convert.FromBase64String(dataUri[(comma + 1)..].Trim());
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is System.FormatException or IOException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
