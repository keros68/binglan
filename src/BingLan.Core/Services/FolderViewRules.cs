using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>One entry read from a folder box's folder.</summary>
public sealed record FolderViewEntry(string Name, string FullPath, bool IsDirectory, DateTime ModifiedUtc);

/// <summary>
/// Rules for a file box that shows a folder's contents read-only: which entries to leave
/// out, the order, how many to show and when a box may switch to or from showing a folder.
/// </summary>
public static class FolderViewRules
{
    /// <summary>Most entries shown in one folder box; the rest open in File Explorer.</summary>
    public const int MaxShown = 60;

    /// <summary>Entries counted at most; a larger folder reads as "1000+".</summary>
    public const int CountCeiling = 1000;

    private static readonly HashSet<string> SkippedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini", "Thumbs.db"
    };

    private static readonly HashSet<string> SkippedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".crdownload", ".part", ".download", ".partial"
    };

    /// <summary>
    /// Whether an entry stays out of the box: hidden and system entries, folder settings and
    /// thumbnail caches, Office lock files (~$) and downloads still in progress.
    /// </summary>
    public static bool ShouldSkip(string name, FileAttributes attributes, bool isDirectory)
    {
        if (string.IsNullOrEmpty(name)
            || (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0
            || SkippedNames.Contains(name)
            || name.StartsWith("~$", StringComparison.Ordinal))
        {
            return true;
        }
        return !isDirectory && SkippedExtensions.Contains(Path.GetExtension(name));
    }

    /// <summary>Folders first, then by name or newest first, at most <see cref="MaxShown"/>.</summary>
    public static IReadOnlyList<FolderViewEntry> Arrange(IEnumerable<FolderViewEntry> entries, bool newestFirst)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var folders = entries.OrderBy(entry => entry.IsDirectory ? 0 : 1);
        var ordered = newestFirst
            ? folders.ThenByDescending(entry => entry.ModifiedUtc).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            : folders.ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase);
        return ordered.Take(MaxShown).ToList();
    }

    /// <summary>The line under the tiles when not everything fits; null when it all shows.</summary>
    public static string? FormatOverflow(int shown, int total, bool countCapped)
    {
        if (!countCapped && total <= shown)
        {
            return null;
        }
        var totalText = countCapped ? $"{CountCeiling}+" : total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $"仅显示前 {shown} 项（共 {totalText} 项）";
    }

    /// <summary>
    /// Whether a box may start showing a folder: only an empty standalone box, so no
    /// mappings the user arranged are dropped or hidden.
    /// </summary>
    public static bool CanShowFolder(FileBoxState box)
    {
        ArgumentNullException.ThrowIfNull(box);
        return !box.IsUnclaimedDesktop && box.GroupId is null && box.SourceFolder is null && box.Items.Count == 0;
    }

    /// <summary>
    /// Turns a box into a folder box. Its organising rules are cleared so automatic filing
    /// never targets it.
    /// </summary>
    public static void ShowFolder(FileBoxState box, string folder)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        box.SourceFolder = Path.TrimEndingDirectorySeparator(folder);
        box.CollectExtensions.Clear();
        box.CollectFolders = false;
        box.DesktopCategory = DesktopGroupCategory.None;
        box.AutoCollectExcludedPaths.Clear();
    }

    /// <summary>The title for a new folder box: the folder's own name, or the drive for a root.</summary>
    public static string TitleFor(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var trimmed = Path.TrimEndingDirectorySeparator(folder);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? folder : name;
    }
}
