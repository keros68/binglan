namespace BingLan.Core.Models;

/// <summary>
/// Decides which files a file box may open to draw a picture thumbnail. Everything else keeps
/// its system icon, so showing a box never downloads cloud files or decodes huge images.
/// </summary>
public static class FileBoxThumbnailRules
{
    /// <summary>Larger files fall back to the system icon.</summary>
    public const long MaximumBytes = 20L * 1024 * 1024;

    // Formats WPF can decode directly. Layered or camera-raw formats (psd, ai, raw, dng...) and
    // svg stay on the system icon: they are large, slow or not decodable here.
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".avif", ".ico"
    };

    // Opening a file with these attributes makes OneDrive and similar providers download it.
    private const FileAttributes CloudPlaceholder =
        FileAttributes.Offline | (FileAttributes)0x40000 /* RecallOnOpen */ | (FileAttributes)0x400000 /* RecallOnDataAccess */;

    public static bool ShouldDecode(string extension, FileAttributes attributes, long length) =>
        Extensions.Contains(extension)
        && (attributes & (FileAttributes.Directory | CloudPlaceholder)) == 0
        && length is > 0 and <= MaximumBytes;
}
