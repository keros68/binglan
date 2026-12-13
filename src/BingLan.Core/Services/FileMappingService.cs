using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>A file held by more than one box, with the copy to keep.</summary>
public sealed record DuplicateMapping(string Path, FileMappingState KeptMapping, FileBoxState Keep,
    IReadOnlyList<FileBoxState> Others);

public enum FileMappingSortMode
{
    Manual,
    Name,
    Type,
    Modified
}

/// <summary>A named group of file types a box can collect, such as documents or images.</summary>
public sealed record CollectType(string Key, string Name, IReadOnlyList<string> Extensions);

/// <summary>Which box each desktop item goes to, and the items no box collects.</summary>
public sealed record DesktopDistribution(
    IReadOnlyDictionary<Guid, IReadOnlyList<string>> ByBox,
    IReadOnlyDictionary<DesktopGroupCategory, IReadOnlyList<string>> Unclaimed);

public sealed record PreparedDesktopEntries(
    IReadOnlyDictionary<DesktopGroupCategory, IReadOnlyList<string>> Entries,
    IReadOnlySet<string> TemporarilyHiddenPaths);

public sealed record DesktopEntrySnapshot(
    IReadOnlyList<string> Entries,
    IReadOnlySet<string> Roots,
    IReadOnlySet<string> ReadableRoots,
    IReadOnlySet<string> UnreadableEntries);

/// <summary>What clicking "自动整理" on a single file box window should do.</summary>
public enum SingleBoxOrganizeAction
{
    FullDesktop,
    ActiveBoxCollectAndClean,
    ActiveBoxCleanOnly
}

/// <summary>Resolved scope for a single file box window's "自动整理" action.</summary>
public sealed record SingleBoxOrganizePlan(
    SingleBoxOrganizeAction Action,
    IReadOnlySet<Guid> TargetBoxIds);

public static class FileMappingService
{
    /// <summary>Non-overlapping presets selected together by “全部文档”.</summary>
    public static IReadOnlyList<CollectType> DocumentTypes { get; } =
    [
        new("word", "Word", [".doc", ".docx", ".wps"]),
        new("excel", "Excel", [".xls", ".xlsx", ".csv", ".et"]),
        new("ppt", "PPT", [".ppt", ".pptx", ".dps"]),
        new("txt", "TXT", [".txt"]),
        new("pdf", "PDF", [".pdf"]),
        new("otherDocuments", "MD / RTF", [".md", ".rtf"])
    ];

    /// <summary>File type groups offered when choosing what a box collects.</summary>
    public static IReadOnlyList<CollectType> CollectTypes { get; } =
    [
        new("apps", "软件与快捷方式", [".lnk", ".url", ".exe", ".com", ".bat", ".cmd", ".appref-ms"]),
        new("images", "图片", [".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".heic", ".ico", ".tif", ".tiff"]),
        new("videos", "视频", [".mp4", ".mkv", ".mov", ".avi", ".wmv", ".flv", ".webm"]),
        new("audio", "音乐", [".mp3", ".flac", ".wav", ".aac", ".m4a", ".ogg"]),
        new("archives", "压缩包", [".zip", ".rar", ".7z", ".tar", ".gz", ".iso"]),
        .. DocumentTypes
    ];

    /// <summary>
    /// Turns typed extensions ("pdf, .DOCX  txt") into a clean list (".pdf", ".docx",
    /// ".txt"): lower case, leading dot, no duplicates, no blanks.
    /// </summary>
    public static List<string> NormalizeExtensions(IEnumerable<string>? extensions) =>
        (extensions ?? [])
            .SelectMany(value => (value ?? string.Empty).Split([' ', ',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries))
            .Select(value => value.Trim().ToLowerInvariant())
            .Where(value => value.Length > 0 && value.Trim('.').Length > 0 && value.Length <= 16)
            .Select(value => value.StartsWith('.') ? value : "." + value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Assigns each desktop item that is in no box yet to the first box, in box order, that
    /// collects it: boxes with their own file types first, then the original category boxes
    /// (software, folders, other files). Items no box collects are returned by category, so
    /// missing category boxes can be created for them. Items already in a box stay where
    /// they are. Nothing on disk is touched.
    /// </summary>
    /// <param name="claimed">Paths already in a box; defaults to those in <paramref name="boxes"/>.</param>
    public static DesktopDistribution Distribute(IEnumerable<string> paths, IReadOnlyList<FileBoxState> boxes,
        IReadOnlySet<string>? claimed = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        claimed ??= ClaimedPaths(boxes);
        return Distribute(ClassifyDesktopEntries(paths.Where(path => !claimed.Contains(NormalizePath(path)))), boxes,
            automaticCandidates: null);
    }

    public static string NormalizePath(string path) =>
        string.IsNullOrEmpty(path) || IsShellEntry(path)
            ? path
            : Path.TrimEndingDirectorySeparator(path);

    /// <summary>Paths held by any box. The unclaimed-items view does not count.</summary>
    public static HashSet<string> ClaimedPaths(IEnumerable<FileBoxState> boxes) =>
        boxes.Where(box => !box.IsUnclaimedDesktop).SelectMany(box => box.Items)
            .Select(item => NormalizePath(item.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> WithoutPathsClaimedByOtherBoxes(IEnumerable<FileBoxState> boxes,
        FileBoxState target, IReadOnlyList<string> paths)
    {
        var claimed = ClaimedPaths(boxes.Where(box => box.Id != target.Id));
        return paths.Where(path => !claimed.Contains(NormalizePath(path))).ToArray();
    }

    /// <summary>
    /// A file lives in one box: after the user adds it to <paramref name="target"/>, removes
    /// it from every other box, keeping its custom name. Returns the boxes it left.
    /// </summary>
    public static IReadOnlyList<FileBoxState> ReleaseFromOtherBoxes(IEnumerable<FileBoxState> boxes,
        FileBoxState target, IReadOnlyList<FileMappingState> added)
    {
        var incoming = new Dictionary<string, FileMappingState>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in added)
        {
            incoming.TryAdd(NormalizePath(item.Path), item);
        }
        var released = new List<FileBoxState>();
        foreach (var box in boxes.Where(box => !box.IsUnclaimedDesktop && box.Id != target.Id).ToList())
        {
            var leaving = box.Items.Where(item => incoming.ContainsKey(NormalizePath(item.Path))).ToList();
            if (leaving.Count == 0)
            {
                continue;
            }
            foreach (var item in leaving)
            {
                var arrival = incoming[NormalizePath(item.Path)];
                if (string.IsNullOrWhiteSpace(arrival.Title))
                {
                    arrival.Title = item.Title;
                }
                box.Items.Remove(item);
                ExcludeAutoCollection(box, item.Path);
            }
            Normalize(box);
            released.Add(box);
        }
        return released;
    }

    /// <summary>
    /// Files held by more than one box. The copy in a box the user filled by hand is kept
    /// ahead of a box with collect rules, and that ahead of a category box. Removal is
    /// suggested only when every other copy sits in a box that organising fills, because a
    /// second hand-filled box usually means the user copied the item there.
    /// </summary>
    public static IReadOnlyList<DuplicateMapping> FindDuplicates(IEnumerable<FileBoxState> boxes)
    {
        static int Rank(FileBoxState box) => box.CollectFolders || box.CollectExtensions.Count > 0 ? 1
            : box.DesktopCategory != DesktopGroupCategory.None ? 2 : 0;

        return boxes.Where(box => !box.IsUnclaimedDesktop)
            .SelectMany(box => box.Items.Select(item => (Box: box, Item: item)))
            .GroupBy(entry => NormalizePath(entry.Item.Path), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.DistinctBy(entry => entry.Box.Id).OrderBy(entry => Rank(entry.Box)).ToList())
            .Where(copies => copies.Count > 1)
            .Select(copies => new DuplicateMapping(
                copies[0].Item.Path, copies[0].Item, copies[0].Box,
                copies.Skip(1).Select(entry => entry.Box).ToList()))
            .ToList();
    }

    /// <summary>Removes the extra copies of the chosen duplicates. Files are not touched.</summary>
    public static int RemoveDuplicates(IEnumerable<DuplicateMapping> duplicates)
    {
        var removed = 0;
        foreach (var duplicate in duplicates)
        {
            var target = NormalizePath(duplicate.Path);
            // The kept copy may have been removed while the list was open.
            if (duplicate.Keep.Items.All(item => !StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(item.Path), target)))
            {
                continue;
            }
            foreach (var box in duplicate.Others)
            {
                var count = box.Items.RemoveAll(
                    item => StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(item.Path), target));
                if (count > 0)
                {
                    ExcludeAutoCollection(box, target);
                    Normalize(box);
                    removed += count;
                }
            }
        }
        return removed;
    }

    private static DesktopDistribution Distribute(
        IReadOnlyDictionary<DesktopGroupCategory, IReadOnlyList<string>> entries,
        IReadOnlyList<FileBoxState> boxes,
        IReadOnlySet<string>? automaticCandidates = null)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        // A folder box shows its folder and never receives filed items.
        var targets = boxes.Where(box => !box.IsUnclaimedDesktop && box.SourceFolder is null).ToList();
        var custom = targets.Where(box => box.CollectFolders || box.CollectExtensions.Count > 0).ToList();
        var byBox = new Dictionary<Guid, List<string>>();
        var unclaimed = new Dictionary<DesktopGroupCategory, List<string>>();
        foreach (var (category, categoryPaths) in entries)
        {
            foreach (var path in categoryPaths)
            {
                if (automaticCandidates is not null && !automaticCandidates.Contains(path))
                {
                    continue;
                }

                var isFolder = category == DesktopGroupCategory.Folders;
                var extension = Path.GetExtension(path).ToLowerInvariant();
                var box = custom.FirstOrDefault(candidate => isFolder
                        ? candidate.CollectFolders
                        : candidate.CollectExtensions.Contains(extension))
                    ?? targets.FirstOrDefault(candidate => candidate.DesktopCategory == category);
                if (automaticCandidates is not null && box is not null
                    && box.AutoCollectExcludedPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                var list = box is null
                    ? unclaimed.TryGetValue(category, out var pending) ? pending : unclaimed[category] = []
                    : byBox.TryGetValue(box.Id, out var assigned) ? assigned : byBox[box.Id] = [];
                list.Add(path);
            }
        }

        return new DesktopDistribution(
            byBox.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value),
            unclaimed.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value));
    }

    /// <summary>Whether this box collects desktop items by folder rule, extension rule, or category.</summary>
    public static bool HasCollectRules(FileBoxState box)
    {
        ArgumentNullException.ThrowIfNull(box);
        return !box.IsUnclaimedDesktop
            && box.SourceFolder is null
            && (box.CollectFolders
                || box.CollectExtensions.Count > 0
                || box.DesktopCategory != DesktopGroupCategory.None);
    }

    /// <summary>
    /// Resolves what clicking "自动整理" on a file box should do from its active tab alone.
    /// Only the unclaimed desktop view triggers full desktop organization; a regular box
    /// (including a tab inside a grouped box) never touches other boxes or tabs.
    /// </summary>
    public static SingleBoxOrganizePlan PlanSingleBoxOrganize(FileBoxState activeTab)
    {
        ArgumentNullException.ThrowIfNull(activeTab);
        if (activeTab.IsUnclaimedDesktop)
        {
            return new SingleBoxOrganizePlan(
                SingleBoxOrganizeAction.FullDesktop,
                System.Collections.Frozen.FrozenSet<Guid>.Empty);
        }

        var targetIds = new HashSet<Guid> { activeTab.Id };
        return HasCollectRules(activeTab)
            ? new SingleBoxOrganizePlan(SingleBoxOrganizeAction.ActiveBoxCollectAndClean, targetIds)
            : new SingleBoxOrganizePlan(SingleBoxOrganizeAction.ActiveBoxCleanOnly, targetIds);
    }

    /// <summary>
    /// Bounded intervals (+5s, then +15s cumulative) for re-probing items initially marked
    /// missing at startup when external, network, or cloud-synced drives mount late.
    /// </summary>
    public static IReadOnlyList<TimeSpan> StartupMissingReprobeIntervals { get; } =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10)
    ];

    /// <summary>
    /// Runs a bounded sequence of delayed re-probes while missing items remain.
    /// Stops immediately on cancellation, once all items recover, or after all intervals run.
    /// </summary>
    public static async Task RunBoundedMissingReprobesAsync(
        IReadOnlyList<TimeSpan> intervals,
        Func<bool> hasMissingItems,
        Func<CancellationToken, Task> reprobeMissingAsync,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intervals);
        ArgumentNullException.ThrowIfNull(hasMissingItems);
        ArgumentNullException.ThrowIfNull(reprobeMissingAsync);

        if (cancellationToken.IsCancellationRequested || !hasMissingItems())
        {
            return;
        }

        var wait = delayAsync ?? Task.Delay;
        foreach (var interval in intervals)
        {
            await wait(interval, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !hasMissingItems())
            {
                return;
            }

            await reprobeMissingAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested || !hasMissingItems())
            {
                return;
            }
        }
    }

    /// <summary>
    /// What one box's own "自动整理" may apply from a desktop distribution: the paths routed
    /// to <paramref name="boxIds"/>, and how many other items belong to other boxes or to
    /// no box at all and so stay where they are.
    /// </summary>
    public static (IReadOnlyDictionary<Guid, IReadOnlyList<string>> Mine, int Elsewhere) SliceForBoxes(
        DesktopDistribution distribution, IReadOnlySet<Guid> boxIds)
    {
        var mine = distribution.ByBox.Where(pair => boxIds.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var elsewhere = distribution.ByBox.Where(pair => !boxIds.Contains(pair.Key)).Sum(pair => pair.Value.Count)
            + distribution.Unclaimed.Sum(pair => pair.Value.Count);
        return (mine, elsewhere);
    }

    /// <summary>Reads the current file type of desktop notification paths before routing.</summary>
    public static PreparedDesktopEntries PrepareAutomaticDesktopEntries(IEnumerable<string> paths)
    {
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return new PreparedDesktopEntries(ClassifyDesktopEntries(paths, hidden), hidden);
    }

    /// <summary>Routes prepared paths using current collection rules and mappings on all screens.</summary>
    public static DesktopDistribution DistributePreparedAutomatically(
        PreparedDesktopEntries prepared,
        IReadOnlyList<FileBoxState> eligibleBoxes, IEnumerable<FileBoxState> allBoxes)
    {
        var entries = prepared.Entries;
        // Keep the lookup proportional to the notification batch while checking the live mappings once.
        var pending = entries.Values.SelectMany(paths => paths)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in allBoxes.Where(box => !box.IsUnclaimedDesktop).SelectMany(box => box.Items))
        {
            if (pending.Count == 0)
            {
                break;
            }
            pending.Remove(mapping.Path);
        }
        return Distribute(entries, eligibleBoxes, pending);
    }

    private const string ShellEntryPrefix = "shell:";

    private static readonly HashSet<string> ApplicationExtensions = new(
        [".lnk", ".url", ".exe", ".com", ".bat", ".cmd", ".appref-ms"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shell namespace entries (e.g. "shell:MyComputerFolder") are identified by path
    /// prefix rather than a filesystem check, since they never resolve to a real path.
    /// </summary>
    public static bool IsShellEntry(string path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith(ShellEntryPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsMissing(FileMappingState mapping) => IsMissing(mapping.Path);

    public static bool IsMissing(string path) =>
        !IsShellEntry(path) && !File.Exists(path) && !Directory.Exists(path);

    /// <summary>
    /// A confirmed missing leaf in a readable directory. Inaccessible paths retain their mappings.
    /// </summary>
    public static bool IsGone(string path, Func<string, FileAttributes>? readAttributes = null,
        Action<string>? probeDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path) || IsShellEntry(path) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var attributesOf = readAttributes ?? File.GetAttributes;
        try
        {
            attributesOf(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // An unavailable mount or share can also report not-found.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }

        try
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
            if (string.IsNullOrEmpty(parent))
            {
                return false;
            }
            // Opening the containing directory follows junctions and mounts. Reading
            // only the first entry also works for an empty directory without a full scan.
            (probeDirectory ?? ProbeDirectory)(parent);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static void ProbeDirectory(string path)
    {
        using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        _ = entries.MoveNext();
    }

    /// <summary>Removes only mappings whose identity and path still match the cleanup snapshot.</summary>
    public static int RemoveGone(FileBoxState box, IReadOnlyDictionary<Guid, string> gonePaths)
    {
        var removed = box.Items.RemoveAll(item => gonePaths.TryGetValue(item.Id, out var originalPath)
            && string.Equals(item.Path, originalPath, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            Normalize(box);
        }
        return removed;
    }

    /// <summary>Checks immutable path snapshots off the UI thread for later conditional cleanup.</summary>
    public static IReadOnlyDictionary<Guid, string> CollectGonePaths(IEnumerable<(Guid Id, string Path)> mappings)
    {
        var gone = new Dictionary<Guid, string>();
        foreach (var (id, path) in mappings)
        {
            if (IsGone(path))
            {
                gone[id] = path;
            }
        }
        return gone;
    }

    /// <summary>
    /// Paths a box refuses to auto-collect because the user took that file out of it. The
    /// refusal is about one file: once it is gone, a new file with the same name (a fresh
    /// "新建 Microsoft Excel 工作表.xlsx") is another file and must be collected again.
    /// </summary>
    public static IReadOnlySet<string> CollectGoneAutoCollectionExclusions(IEnumerable<string> excludedPaths) =>
        excludedPaths.Where(path => IsGone(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static int RemoveAutoCollectionExclusions(IEnumerable<FileBoxState> boxes, IReadOnlySet<string> paths) =>
        paths.Count == 0
            ? 0
            : boxes.Sum(box => box.AutoCollectExcludedPaths.RemoveAll(paths.Contains));

    /// <summary>Extensions of in-progress downloads and temp files; not collected yet.</summary>
    private static readonly HashSet<string> PartialDownloadExtensions = new(
        [".crdownload", ".part", ".partial", ".download", ".tmp", ".opdownload"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True while a download or temp file is still being written; it becomes collectable
    /// when renamed to its final name.
    /// </summary>
    public static bool IsPartialDownload(string path) =>
        PartialDownloadExtensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Existing parent folders of the given paths, used to watch for deletions. Shell
    /// namespace entries have no real folder and are skipped.
    /// </summary>
    public static IReadOnlySet<string> CollectExistingParentDirectories(IEnumerable<string> paths)
    {
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || IsShellEntry(path))
            {
                continue;
            }

            string? parent;
            try
            {
                parent = Path.GetDirectoryName(Path.GetFullPath(path));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
            {
                parents.Add(parent);
            }
        }
        return parents;
    }

    public static IReadOnlyList<string> EnumerateDirectChildren(IEnumerable<string> directories) =>
        ReadDesktopEntries(directories).Entries;

    public static DesktopEntrySnapshot ReadDesktopEntries(IEnumerable<string> directories)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var roots = new HashSet<string>(comparer);
        var readableRoots = new HashSet<string>(comparer);
        var entries = new HashSet<string>(comparer);
        var unreadableEntries = new HashSet<string>(comparer);

        foreach (var rawDirectory in directories)
        {
            if (string.IsNullOrWhiteSpace(rawDirectory))
            {
                continue;
            }

            string directory;
            try
            {
                directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawDirectory));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (!roots.Add(directory) || !Directory.Exists(directory))
            {
                continue;
            }

            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(
                             directory,
                             "*",
                             SearchOption.TopDirectoryOnly))
                {
                    if (IsPartialDownload(entry))
                    {
                        continue;
                    }

                    var path = Path.GetFullPath(entry);
                    if (ReadDesktopEntryAttributes(path) is not { } attributes)
                    {
                        unreadableEntries.Add(path);
                    }
                    else if (IsVisibleDesktopEntry(attributes))
                    {
                        entries.Add(path);
                    }
                }
                readableRoots.Add(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One unavailable desktop root must not block imports from the other root.
            }
        }

        return new DesktopEntrySnapshot(
            entries.OrderBy(GetDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(path => path, comparer)
                .ToArray(),
            roots,
            readableRoots,
            unreadableEntries);
    }

    private static FileAttributes? ReadDesktopEntryAttributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static int AddExisting(FileBoxState box, IEnumerable<string> paths) =>
        AddPaths(box, paths, checkExistence: true);

    /// <summary>
    /// Commits full paths whose existence was checked during background preparation.
    /// Only mapping records are updated; a final dedupe handles overlapping imports.
    /// </summary>
    public static int AddPrepared(FileBoxState box, IEnumerable<string> fullPaths, bool explicitImport = true) =>
        AddPaths(box, fullPaths, checkExistence: false, explicitImport);

    private static int AddPaths(FileBoxState box, IEnumerable<string> paths, bool checkExistence, bool explicitImport = true)
    {
        // A folder box shows its folder; it never takes mappings, even from an add that
        // started before the box switched.
        if (box.SourceFolder is not null)
        {
            return 0;
        }
        var known = box.Items.Select(x => NormalizePath(x.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var rawPath in paths)
        {
            var path = rawPath;
            if (checkExistence)
            {
                try
                {
                    path = Path.GetFullPath(rawPath);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    continue;
                }
            }
            path = NormalizePath(path);
            if (known.Contains(path) || (checkExistence && !File.Exists(path) && !Directory.Exists(path)))
            {
                continue;
            }

            known.Add(path);
            if (explicitImport)
            {
                AllowAutoCollection(box, path);
            }
            box.Items.Add(new FileMappingState
            {
                Path = path,
                Order = box.Items.Count
            });
            added++;
        }

        Normalize(box);
        return added;
    }

    /// <summary>
    /// Adds a named system entry (a shell namespace path such as "shell:RecycleBinFolder",
    /// or a real known-folder path such as Downloads) with a fixed display title. Dedupes
    /// against existing mappings by path, same as <see cref="AddExisting"/>.
    /// </summary>
    public static int AddSystemEntry(FileBoxState box, string path, string title)
    {
        if (box.SourceFolder is not null)
        {
            return 0;
        }
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (box.Items.Any(item => comparer.Equals(item.Path, path)))
        {
            return 0;
        }

        if (!IsShellEntry(path) && !File.Exists(path) && !Directory.Exists(path))
        {
            return 0;
        }

        box.Items.Add(new FileMappingState
        {
            Path = path,
            Title = title,
            Order = box.Items.Count
        });
        AllowAutoCollection(box, path);
        Normalize(box);
        return 1;
    }

    /// <summary>
    /// Replaces an invalid mapping's path (and any stored title) while keeping its Id and
    /// order. Never touches the filesystem; shell namespace entries cannot be relinked
    /// since they never resolve to a real path.
    /// </summary>
    public static bool Relink(FileBoxState box, Guid itemId, string newPath)
    {
        var item = box.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || IsShellEntry(item.Path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(newPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return false;
        }

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return false;
        }

        var comparer = StringComparer.OrdinalIgnoreCase;
        if (box.Items.Any(other => other.Id != itemId && comparer.Equals(other.Path, fullPath)))
        {
            return false;
        }

        ExcludeAutoCollection(box, item.Path);
        AllowAutoCollection(box, fullPath);
        item.Path = fullPath;
        item.Title = null;
        return true;
    }

    /// <summary>
    /// Sets the name a mapping shows in its box; a blank name goes back to the file name.
    /// Only the box's own state changes, never the file on disk.
    /// </summary>
    public static bool Rename(FileBoxState box, Guid itemId, string? displayName)
    {
        var item = box.Items.FirstOrDefault(x => x.Id == itemId);
        var blank = string.IsNullOrWhiteSpace(displayName);
        // A shell namespace entry has no file name to fall back to.
        if (item is null || (blank && IsShellEntry(item.Path)))
        {
            return false;
        }

        item.Title = blank ? null : displayName!.Trim();
        return true;
    }

    /// <summary>
    /// Moves a mapping to the end of another box, keeping its display name. Returns false
    /// and leaves both boxes unchanged when the target already maps the same path.
    /// </summary>
    public static bool Transfer(FileBoxState source, FileBoxState target, Guid itemId)
    {
        if (target.IsUnclaimedDesktop || target.SourceFolder is not null || source.SourceFolder is not null)
        {
            return false;
        }

        var item = source.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null ||
            ReferenceEquals(source, target) ||
            target.Items.Any(other => StringComparer.OrdinalIgnoreCase.Equals(other.Path, item.Path)))
        {
            return false;
        }

        source.Items.Remove(item);
        if (!source.IsUnclaimedDesktop)
        {
            ExcludeAutoCollection(source, item.Path);
        }
        AllowAutoCollection(target, item.Path);
        Normalize(source);
        item.Order = target.Items.Count;
        target.Items.Add(item);
        Normalize(target);
        return true;
    }

    /// <summary>
    /// Copies one mapping from <paramref name="source"/> into <paramref name="target"/> while
    /// keeping the source box and original file on disk untouched.
    /// </summary>
    public static bool CopyMapping(
        FileBoxState source,
        FileBoxState target,
        Guid itemId,
        out FileMappingState? copied)
    {
        copied = null;
        if (target.IsUnclaimedDesktop)
        {
            return false;
        }

        var item = source.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null ||
            ReferenceEquals(source, target) ||
            target.Items.Any(other => StringComparer.OrdinalIgnoreCase.Equals(other.Path, item.Path)))
        {
            return false;
        }

        copied = new FileMappingState
        {
            Path = item.Path,
            Title = item.Title,
            Order = target.Items.Count
        };
        target.Items.Add(copied);
        AllowAutoCollection(target, copied.Path);
        Normalize(target);
        return true;
    }

    public static IReadOnlyDictionary<DesktopGroupCategory, IReadOnlyList<string>>
        ClassifyDesktopEntries(IEnumerable<string> paths) => ClassifyDesktopEntries(paths, temporarilyHiddenPaths: null);

    private static bool IsVisibleDesktopEntry(FileAttributes attributes) =>
        (attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;

    private static IReadOnlyDictionary<DesktopGroupCategory, IReadOnlyList<string>>
        ClassifyDesktopEntries(IEnumerable<string> paths, ISet<string>? temporarilyHiddenPaths)
    {
        var groups = new Dictionary<DesktopGroupCategory, List<string>>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string path;
            try
            {
                path = Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (!known.Add(path) || GetDesktopCategory(path, temporarilyHiddenPaths) is not { } category)
            {
                continue;
            }

            if (!groups.TryGetValue(category, out var entries))
            {
                entries = [];
                groups.Add(category, entries);
            }
            entries.Add(path);
        }

        return groups.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value
                .OrderBy(GetDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray());
    }

    public static bool Remove(FileBoxState box, Guid itemId, bool excludeFromAutomaticCollection = true)
    {
        var item = box.Items.FirstOrDefault(candidate => candidate.Id == itemId);
        var removed = box.Items.RemoveAll(x => x.Id == itemId) > 0;
        if (removed)
        {
            if (excludeFromAutomaticCollection)
            {
                ExcludeAutoCollection(box, item!.Path);
            }
            Normalize(box);
        }
        return removed;
    }

    private static void ExcludeAutoCollection(FileBoxState box, string path)
    {
        if (!IsShellEntry(path) && !box.AutoCollectExcludedPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            box.AutoCollectExcludedPaths.Add(path);
        }
    }

    private static void AllowAutoCollection(FileBoxState box, string path) =>
        box.AutoCollectExcludedPaths.RemoveAll(excluded => string.Equals(excluded, path, StringComparison.OrdinalIgnoreCase));

    public static bool Move(FileBoxState box, Guid itemId, int offset)
    {
        var ordered = box.Items.OrderBy(x => x.Order).ToList();
        var currentIndex = ordered.FindIndex(x => x.Id == itemId);
        if (currentIndex < 0)
        {
            return false;
        }

        var targetIndex = Math.Clamp(currentIndex + offset, 0, ordered.Count - 1);
        if (targetIndex == currentIndex)
        {
            return false;
        }

        (ordered[currentIndex], ordered[targetIndex]) = (ordered[targetIndex], ordered[currentIndex]);
        ApplyOrder(ordered);
        return true;
    }

    /// <summary>Inserts the dragged mappings next to the target, preserving their relative order.</summary>
    public static bool Reorder(FileBoxState box, IReadOnlyCollection<Guid> itemIds, Guid targetId, bool after)
    {
        var selected = itemIds.ToHashSet();
        if (selected.Count == 0 || selected.Contains(targetId))
        {
            return false;
        }

        var ordered = box.Items.OrderBy(item => item.Order).ToList();
        var moving = ordered.Where(item => selected.Contains(item.Id)).ToList();
        var remaining = ordered.Where(item => !selected.Contains(item.Id)).ToList();
        var targetIndex = remaining.FindIndex(item => item.Id == targetId);
        if (targetIndex < 0 || moving.Count != selected.Count)
        {
            return false;
        }

        remaining.InsertRange(after ? targetIndex + 1 : targetIndex, moving);
        if (remaining.SequenceEqual(ordered))
        {
            return false;
        }

        ApplyOrder(remaining);
        box.Items = remaining;
        return true;
    }

    public static void Sort(FileBoxState box, FileMappingSortMode mode)
    {
        IEnumerable<FileMappingState> ordered = box.Items.OrderBy(x => x.Order);
        ordered = mode switch
        {
            FileMappingSortMode.Name => ordered
                .OrderBy(GetDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase),
            FileMappingSortMode.Type => ordered
                .OrderBy(item => GetTypeSortKey(item.Path), StringComparer.OrdinalIgnoreCase)
                .ThenBy(GetDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase),
            // Newest first; a target that no longer exists sinks to the end.
            FileMappingSortMode.Modified => ordered
                .OrderByDescending(item => GetModifiedTime(item.Path))
                .ThenBy(GetDisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase),
            _ => ordered
        };

        ApplyOrder(ordered.ToList());
    }

    public static void Normalize(FileBoxState box)
    {
        var ordered = box.Items.OrderBy(x => x.Order).ToList();
        ApplyOrder(ordered);
        box.Items = ordered;
    }

    private static void ApplyOrder(IReadOnlyList<FileMappingState> ordered)
    {
        for (var index = 0; index < ordered.Count; index++)
        {
            ordered[index].Order = index;
        }
    }

    /// <summary>
    /// The name a mapping shows in its box: the user's title, or the file name with the
    /// shortcut/program suffix hidden the way Explorer hides known extensions. This is
    /// also the name sort key, so tiles and ordering never disagree.
    /// </summary>
    public static string GetDisplayName(FileMappingState item) =>
        string.IsNullOrWhiteSpace(item.Title) ? GetDisplayName(item.Path) : item.Title;

    /// <summary>Whether the path's extension marks a launcher (shortcut, program or
    /// script), the way the desktop's own grouping classifies applications.</summary>
    public static bool IsLauncherName(string path) =>
        ApplicationExtensions.Contains(Path.GetExtension(path));

    public static string GetDisplayName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar));
        if (string.IsNullOrEmpty(name))
        {
            return path;
        }

        // Shortcut and program suffixes are noise next to the icon, so they are hidden
        // the way Explorer hides them; a name that is only the suffix keeps it.
        return ApplicationExtensions.Contains(Path.GetExtension(name)) &&
               Path.GetFileNameWithoutExtension(name) is { Length: > 0 } stripped
            ? stripped
            : name;
    }

    private static DateTime GetModifiedTime(string path)
    {
        try
        {
            // Works for folders too; a missing path reports 1601-01-01 and so sorts last.
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTime.MinValue;
        }
    }

    private static string GetTypeSortKey(string path)
    {
        if (Directory.Exists(path))
        {
            return "0|文件夹";
        }

        var extension = Path.GetExtension(path);
        return string.IsNullOrEmpty(extension)
            ? "1|无扩展名"
            : $"2|{extension}";
    }

    private static DesktopGroupCategory? GetDesktopCategory(string path, ISet<string>? temporarilyHiddenPaths)
    {
        if (temporarilyHiddenPaths is not null)
        {
            if (IsPartialDownload(path) || ReadDesktopEntryAttributes(path) is not { } attributes)
            {
                return null;
            }
            if (!IsVisibleDesktopEntry(attributes))
            {
                temporarilyHiddenPaths.Add(path);
                return null;
            }
            if ((attributes & FileAttributes.Directory) != 0)
            {
                return DesktopGroupCategory.Folders;
            }
        }
        else if (Directory.Exists(path))
        {
            return DesktopGroupCategory.Folders;
        }
        else if (!File.Exists(path))
        {
            return null;
        }

        return ApplicationExtensions.Contains(Path.GetExtension(path))
            ? DesktopGroupCategory.Applications
            : DesktopGroupCategory.Files;
    }

    private static readonly (string Path, string Label)[] DefaultKnownSourceRoots = BuildDefaultKnownSourceRoots();

    private static (string Path, string Label)[] BuildDefaultKnownSourceRoots()
    {
        var roots = new List<(string Path, string Label)>();
        void Add(string? folder, string label)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            var normalized = NormalizePath(folder);
            if (!string.IsNullOrEmpty(normalized))
            {
                roots.Add((normalized, label));
            }
        }

        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "桌面");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "公共桌面");
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            Add(Path.Combine(userProfile, "Downloads"), "下载");
        }
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "文档");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "图片");
        // Match deeper roots before shallower ones (e.g. Desktop under UserProfile).
        return roots.OrderByDescending(entry => entry.Path.Length).ToArray();
    }

    /// <summary>
    /// Formats a concise human-readable source directory label for a mapped entry
    /// (e.g. "桌面", "公共桌面", "下载", or the parent folder path).
    /// </summary>
    public static string FormatSourceLocation(string path) =>
        FormatSourceLocation(path, DefaultKnownSourceRoots);

    public static string FormatSourceLocation(
        string path,
        string? userDesktop = null,
        string? commonDesktop = null,
        string? downloads = null,
        string? documents = null,
        string? pictures = null)
    {
        var roots = new List<(string Path, string Label)>();
        void Add(string? folder, string label)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            var normalized = NormalizePath(folder);
            if (!string.IsNullOrEmpty(normalized))
            {
                roots.Add((normalized, label));
            }
        }
        Add(userDesktop, "桌面");
        Add(commonDesktop, "公共桌面");
        Add(downloads, "下载");
        Add(documents, "文档");
        Add(pictures, "图片");
        return FormatSourceLocation(path, roots.OrderByDescending(entry => entry.Path.Length).ToArray());
    }

    private static string FormatSourceLocation(string path, IReadOnlyList<(string Path, string Label)> knownRoots)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        if (IsShellEntry(path))
        {
            return "系统位置";
        }

        var normalized = NormalizePath(path);
        var parent = Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(parent))
        {
            return normalized;
        }
        parent = NormalizePath(parent);

        foreach (var (rootPath, label) in knownRoots)
        {
            if (parent.Equals(rootPath, StringComparison.OrdinalIgnoreCase))
            {
                return label;
            }
            if (parent.Length > rootPath.Length
                && parent.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)
                && (parent[rootPath.Length] == Path.DirectorySeparatorChar
                    || parent[rootPath.Length] == Path.AltDirectorySeparatorChar))
            {
                return label + parent[rootPath.Length..];
            }
        }
        return parent;
    }
}
