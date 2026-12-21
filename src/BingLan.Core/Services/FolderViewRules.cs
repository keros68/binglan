using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>One entry read from a folder box's folder.</summary>
public sealed record FolderViewEntry(string Name, string FullPath, bool IsDirectory, DateTime ModifiedUtc)
{
    public bool IsReparsePoint { get; init; }
    public bool CanBrowse => IsDirectory && !IsReparsePoint;
}

/// <summary>
/// Rules for a file box that shows a folder's contents read-only: which entries to leave
/// out, the order, how many to show and when a box may switch to or from showing a folder.
/// </summary>
public static class FolderViewRules
{
    /// <summary>Most entries shown in one folder box; the rest open in File Explorer.</summary>
    public const int MaxShown = 60;

    /// <summary>Entries read at most; a larger folder reads as "20000+".</summary>
    public const int CountCeiling = 20000;

    /// <summary>Only allow a step back within the selected folder, including drive and share roots.</summary>
    public static string? ParentFolder(string root, string current)
    {
        var relative = Path.GetRelativePath(root, current);
        if (relative is "." or ".." || Path.IsPathRooted(relative)
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }
        return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
    }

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
        var collector = new FolderViewCollector(newestFirst);
        foreach (var entry in entries)
        {
            collector.Add(entry);
        }
        return collector.Shown;
    }

    /// <summary>The display order: folders first, then by name, or newest first then by name.</summary>
    public static int Compare(FolderViewEntry left, FolderViewEntry right, bool newestFirst)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var kind = (left.IsDirectory ? 0 : 1).CompareTo(right.IsDirectory ? 0 : 1);
        if (kind != 0)
        {
            return kind;
        }
        if (newestFirst)
        {
            var time = right.ModifiedUtc.CompareTo(left.ModifiedUtc);
            if (time != 0)
            {
                return time;
            }
        }
        return StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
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

/// <summary>
/// Keeps the first <see cref="FolderViewRules.MaxShown"/> entries of a folder in display
/// order while reading it once, with memory bounded by the shown count. The caller stops
/// reading after <see cref="FolderViewRules.CountCeiling"/> entries, so for a folder that
/// large the order covers the entries read and the footer says "20000+"; raise the ceiling
/// only together with measured listing times on slow shares.
/// </summary>
public sealed class FolderViewCollector
{
    private readonly bool _newestFirst;
    // A max-heap on display order: the root is the entry that would be dropped first.
    private readonly PriorityQueue<FolderViewEntry, FolderViewEntry> _kept;

    public FolderViewCollector(bool newestFirst)
    {
        _newestFirst = newestFirst;
        _kept = new PriorityQueue<FolderViewEntry, FolderViewEntry>(
            Comparer<FolderViewEntry>.Create((left, right) => FolderViewRules.Compare(right, left, newestFirst)));
    }

    /// <summary>Entries offered so far.</summary>
    public int Total { get; private set; }

    public void Add(FolderViewEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Total++;
        if (_kept.Count < FolderViewRules.MaxShown)
        {
            _kept.Enqueue(entry, entry);
        }
        else if (FolderViewRules.Compare(entry, _kept.Peek(), _newestFirst) < 0)
        {
            _kept.DequeueEnqueue(entry, entry);
        }
    }

    /// <summary>The kept entries in display order.</summary>
    public IReadOnlyList<FolderViewEntry> Shown
    {
        get
        {
            var list = _kept.UnorderedItems.Select(item => item.Element).ToList();
            list.Sort((left, right) => FolderViewRules.Compare(left, right, _newestFirst));
            return list;
        }
    }
}
