using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;
using BingLan.Core.Models;

namespace BingLan.App.Services;

/// <summary>
/// Icons for the resident overview card. High resolution takes every icon from the system's
/// largest frame (the Dock resolver stops at 48 px, which blurs at tile sizes); normalisation
/// crops transparent margins so the art fills the same share of every tile. Results share the
/// launcher icon cache under their own keys, so the Dock and file boxes keep their icons.
/// </summary>
internal static class ResidentLauncherIcons
{
    internal static string Key(LauncherPanelEntry entry, bool highResolution, bool normalize) =>
        $"resident:{(highResolution ? 'h' : 's')}{(normalize ? 'n' : 'r')}\0" + LauncherPanelWindow.IconIdentity(entry);

    /// <summary>
    /// Loads are shared between callers through the icon cache, so they run to completion:
    /// a caller that no longer needs the icon simply ignores the result.
    /// </summary>
    internal static Task<ImageSource?> LoadAsync(LauncherPanelEntry entry, bool highResolution, bool normalize)
    {
        var key = Key(entry, highResolution, normalize);
        return LauncherIconCache.GetOrLoadAsync(key, async () =>
        {
            // Shell icon extraction is serialised through a small gate: a full card asks for
            // over a hundred icons at once, and unbounded parallel shell calls cost tens of MB.
            // Unlike the pop-up card's gate it never gives up, so every tile gets its icon.
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    var icon = highResolution ? TryHighResolution(entry) : null;
                    icon ??= ExtractStandard(entry);
                    if (icon is Freezable { IsFrozen: false, CanFreeze: true } freezable)
                    {
                        freezable.Freeze();
                    }
                    return normalize && icon is BitmapSource bitmap ? Normalize(bitmap) : icon;
                }).ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        });
    }

    private static readonly SemaphoreSlim Gate = new(2, 2);

    private static ImageSource? ExtractStandard(LauncherPanelEntry entry)
    {
        try
        {
            return LauncherPanelWindow.ExtractIcon(entry, LauncherPanelWindow.IconIdentity(entry), entry.Candidate.DisplayName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static ImageSource? TryHighResolution(LauncherPanelEntry entry)
    {
        try
        {
            if (entry.Pinned is { IconFile: { Length: > 0 } } custom)
            {
                // A user-chosen icon is used as it is.
                return DockAppResolver.Resolve(new DockItem(LauncherPanelWindow.IconIdentity(entry), entry.Candidate.DisplayName, custom, null)).Icon;
            }
            // Same source order as the pop-up card, so both share the icons Windows already holds;
            // only the 48 px Dock frame is replaced by the large one.
            if (!string.IsNullOrWhiteSpace(entry.IconSource))
            {
                return ShellIconProvider.GetIcon(entry.IconSource);
            }
            if (entry.Pinned is { AppUserModelId: { Length: > 0 } aumid })
            {
                return ShellIconProvider.GetIcon(DockAppResolver.AppsFolderPath(aumid));
            }
            var target = entry.Pinned?.TargetPath ?? entry.Pinned?.ExecutablePath ?? entry.Candidate.Path;
            return string.IsNullOrWhiteSpace(target) ? null : ShellIconProvider.GetIcon(target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static ImageSource Normalize(BitmapSource source)
    {
        try
        {
            var bgra = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);
            if (IconNormalizationRules.FindSquareCrop(pixels, width, height, stride) is not { } crop)
            {
                return source;
            }
            var cropped = new CroppedBitmap(bgra, new Int32Rect(crop.X, crop.Y, crop.Size, crop.Size));
            cropped.Freeze();
            return cropped;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return source;
        }
    }
}
