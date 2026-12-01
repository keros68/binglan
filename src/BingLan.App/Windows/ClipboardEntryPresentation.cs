using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

/// <summary>
/// How one history entry presents itself, shared by the history panel
/// and the desktop card so both faces label, time-stamp and preview an
/// entry identically (the EcoPaste card layout: a header row with the
/// source icon, the kind label and the time, then the content itself).
/// </summary>
internal static class ClipboardEntryPresentation
{
    /// <summary>
    /// The header's kind label. A text-family entry whose whole content
    /// is one web address is a 链接 (link), whatever format it was
    /// captured in; rich entries otherwise name their format.
    /// </summary>
    internal static string KindLabel(ClipboardHistoryEntry entry) => entry.Kind switch
    {
        ClipboardHistoryEntryKind.Image => "图片",
        ClipboardHistoryEntryKind.Files => "文件",
        _ when ClipboardHistoryRules.IsUrlText(entry.Text) => "链接",
        ClipboardHistoryEntryKind.Html => "HTML",
        ClipboardHistoryEntryKind.Rtf => "RTF",
        _ => "文本"
    };

    /// <summary>Header time: today's captures show HH:mm, older ones MM-dd HH:mm.</summary>
    internal static string TimeLabel(ClipboardHistoryEntry entry)
    {
        var local = entry.CapturedAtUtc.ToLocalTime();
        return local.Date == DateTime.Now.Date
            ? local.ToString("HH:mm")
            : local.ToString("MM-dd HH:mm");
    }

    /// <summary>
    /// The body text under the header: the full text for text-family
    /// entries (the view wraps and trims it to two lines), the copied
    /// file names for file entries.
    /// </summary>
    internal static string BodyText(ClipboardHistoryEntry entry) => entry.Kind switch
    {
        ClipboardHistoryEntryKind.Files => FileBodyText(entry),
        _ => entry.Text ?? entry.Preview
    };

    private static string FileBodyText(ClipboardHistoryEntry entry)
    {
        var names = entry.FilePaths
            .Select(FileNameOf)
            .Where(name => name.Length > 0)
            .ToList();
        if (names.Count == 0)
        {
            return entry.Preview;
        }
        var shown = string.Join("\n", names.Take(2));
        return names.Count > 2 ? shown + $"\n等 {names.Count} 个文件" : shown;
    }

    /// <summary>
    /// The file-name part of a path, cut after the last separator of
    /// either kind — the same rule as
    /// <see cref="ClipboardHistoryRules.PreviewForFiles"/>.
    /// </summary>
    private static string FileNameOf(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var cut = trimmed.LastIndexOfAny(['\\', '/']);
        return cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
    }

    /// <summary>Decodes a base64 PNG (entry thumbnail or source icon); null when unusable.</summary>
    internal static BitmapImage? LoadBitmap(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception exception) when (exception is FormatException or NotSupportedException)
        {
            return null;
        }
    }

    // Entry images are never resolved from the stored thumbnail
    // alone: thumbnails written by early builds can be blank while
    // the original next to them is intact, and the zero-alpha rescue
    // lives on the service chain. Both faces go through
    // ClipboardHistoryService.LoadEntryImage (original file, then
    // thumbnail, then null → placeholder) and show the result in the
    // card's image band: an Image element with Stretch=Uniform over a
    // solid dark block, so the whole picture is always visible —
    // letterboxed in the card's own dark tones, never cropped
    // (EcoPaste's rule, not a fill-and-crop).

    /// <summary>
    /// Height of a card's image band: the band spans the card's inner
    /// width, so its height follows the picture's own aspect ratio —
    /// a tall screenshot stays tall instead of being squashed into a
    /// fixed strip — but never beyond the owner's cap
    /// (<see cref="ClipboardHistorySettings.ImageMaxHeightPx"/>,
    /// default 64 px, EcoPaste's image_max_height): the aspect ratio
    /// only decides the height within the cap. The picture inside is
    /// scaled whole (Uniform), so a clamped band letterboxes instead
    /// of cropping. No image (the placeholder block) gets a modest
    /// fixed height, itself within the cap.
    /// </summary>
    internal static double ImageBandHeight(double displayWidth, BitmapSource? image, double maxHeightPx)
    {
        var cap = maxHeightPx > 0 ? maxHeightPx : ClipboardHistorySettings.DefaultImageMaxHeightPx;
        if (image is null || image.PixelWidth <= 0 || displayWidth <= 0)
        {
            return Math.Min(72d, cap);
        }
        var height = displayWidth * image.PixelHeight / (double)image.PixelWidth;
        return Math.Clamp(height, Math.Min(48d, cap), cap);
    }
}
