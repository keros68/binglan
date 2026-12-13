using BingLan.Core.Models;

namespace BingLan.Core.Services;

public enum OriginalFileRenameBlock
{
    None,
    ShellEntry,
    Missing,
    ProtectedLocation
}

public enum OriginalFileRenameResult
{
    Renamed,
    NameTaken,
    Failed
}

/// <summary>
/// The part of a file name the rename box edits. Shortcut and program suffixes that a
/// box hides (<see cref="FileMappingService.IsLauncherName"/>) stay outside the editable
/// text and are put back, so a rename cannot break a shortcut by dropping ".lnk".
/// <see cref="SelectLength"/> covers the name before the extension, as Explorer selects it.
/// </summary>
public sealed record EditableFileName(string Editable, string HiddenSuffix, int SelectLength);

/// <summary>
/// Renames an original file or folder from a file box. Renaming is its own menu action,
/// separate from changing the display name and from removing the mapping; it never
/// deletes anything and can be reversed by renaming again. Drive roots, well-known
/// folders and system entries are refused, like deleting originals. After a rename every
/// mapping of the old path, and of anything inside a renamed folder, follows the new path.
/// </summary>
public static class OriginalFileRenameRules
{
    private const int MaxNameLength = 255;

    private static readonly HashSet<string> ReservedNames = new(
        ["CON", "PRN", "AUX", "NUL",
         "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"],
        StringComparer.OrdinalIgnoreCase);

    public static OriginalFileRenameBlock Check(string path, bool exists, IEnumerable<string> protectedFolders) =>
        OriginalFileDeleteRules.Check(path, exists, onFixedLocalDrive: true, protectedFolders) switch
        {
            OriginalFileDeleteBlock.None => OriginalFileRenameBlock.None,
            OriginalFileDeleteBlock.ShellEntry => OriginalFileRenameBlock.ShellEntry,
            OriginalFileDeleteBlock.Missing => OriginalFileRenameBlock.Missing,
            _ => OriginalFileRenameBlock.ProtectedLocation
        };

    public static string Describe(OriginalFileRenameBlock block) => block switch
    {
        OriginalFileRenameBlock.ShellEntry => "系统入口不能重命名，可以修改显示名称",
        OriginalFileRenameBlock.Missing => "原文件已不存在，可以重新定位或从收纳盒移除",
        OriginalFileRenameBlock.ProtectedLocation => "这是磁盘根目录或系统文件夹，不能从文件收纳盒重命名",
        _ => string.Empty
    };

    public static EditableFileName SplitName(string path, bool isDirectory)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (isDirectory)
        {
            return new EditableFileName(name, string.Empty, name.Length);
        }

        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        if (stem.Length == 0)
        {
            return new EditableFileName(name, string.Empty, name.Length);
        }
        return FileMappingService.IsLauncherName(name)
            ? new EditableFileName(stem, extension, stem.Length)
            : new EditableFileName(name, string.Empty, extension.Length > 0 ? stem.Length : name.Length);
    }

    /// <summary>
    /// Returns the full new path for <paramref name="input"/> typed in the rename box, or
    /// null with <paramref name="error"/> set when the name cannot be used. An unchanged
    /// name returns null with no error.
    /// </summary>
    public static string? BuildTargetPath(string oldPath, string input, string hiddenSuffix, out string? error)
    {
        error = null;
        var trimmed = (input ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            error = "名称不能为空";
            return null;
        }
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "名称不能包含下列字符：\\ / : * ? \" < > |";
            return null;
        }
        if (trimmed.EndsWith('.') || trimmed is "." or "..")
        {
            error = "名称不能以“.”结尾";
            return null;
        }

        var name = trimmed + hiddenSuffix;
        var stem = name.Split('.')[0];
        if (ReservedNames.Contains(stem.TrimEnd()))
        {
            error = $"“{stem}”是系统保留名称，请换一个名称";
            return null;
        }
        if (name.Length > MaxNameLength)
        {
            error = "名称过长";
            return null;
        }

        var source = Path.TrimEndingDirectorySeparator(oldPath);
        if (string.Equals(Path.GetFileName(source), name, StringComparison.Ordinal))
        {
            return null;
        }
        var directory = Path.GetDirectoryName(source);
        if (string.IsNullOrEmpty(directory))
        {
            error = "无法确定所在文件夹";
            return null;
        }
        return Path.Combine(directory, name);
    }

    /// <summary>
    /// Renames on disk. A change of letter case only is allowed; any other existing item
    /// with the new name is left untouched and reported as taken.
    /// </summary>
    public static OriginalFileRenameResult Rename(string oldPath, string newPath) =>
        Rename(oldPath, newPath, Directory.Move, out _);

    /// <summary>
    /// <see cref="Rename(string, string)"/> with the folder move supplied, so a failing
    /// second step of a case-only folder rename can be tested. When that step fails the
    /// folder is moved back to its original name; if even that fails,
    /// <paramref name="strandedPath"/> names where the folder now is.
    /// </summary>
    public static OriginalFileRenameResult Rename(
        string oldPath,
        string newPath,
        Action<string, string> moveDirectory,
        out string? strandedPath)
    {
        ArgumentNullException.ThrowIfNull(moveDirectory);
        strandedPath = null;
        var source = Path.TrimEndingDirectorySeparator(oldPath);
        var target = Path.TrimEndingDirectorySeparator(newPath);
        var caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(target) || Directory.Exists(target)))
        {
            return OriginalFileRenameResult.NameTaken;
        }

        try
        {
            if (Directory.Exists(source))
            {
                if (!caseOnly)
                {
                    moveDirectory(source, target);
                    return OriginalFileRenameResult.Renamed;
                }

                // Directory.Move refuses a target that differs from the source only in case,
                // so the folder passes through a short temporary name in the same folder.
                var interim = InterimPath(source);
                moveDirectory(source, interim);
                try
                {
                    moveDirectory(interim, target);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    try
                    {
                        moveDirectory(interim, source);
                    }
                    catch (Exception rollback) when (rollback is IOException or UnauthorizedAccessException)
                    {
                        strandedPath = interim;
                    }
                    return OriginalFileRenameResult.Failed;
                }
            }
            else if (File.Exists(source))
            {
                File.Move(source, target);
            }
            else
            {
                return OriginalFileRenameResult.Failed;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return OriginalFileRenameResult.Failed;
        }
        return OriginalFileRenameResult.Renamed;
    }

    private static string InterimPath(string source)
    {
        var directory = Path.GetDirectoryName(source) ?? string.Empty;
        var name = Path.GetFileName(source);
        var suffix = "~bl" + Guid.NewGuid().ToString("N")[..4];
        var interimName = name.Length + suffix.Length <= MaxNameLength ? name + suffix : suffix;
        return Path.Combine(directory, interimName);
    }

    /// <summary>
    /// Points every mapping of <paramref name="oldPath"/>, and of anything inside it when a
    /// folder was renamed, at the new path, including the paths a box keeps out of automatic
    /// collection. The renamed item itself drops its custom display name so it shows the new
    /// name. A box that already held the new path (such as a mapping left behind by a deleted
    /// file of that name) keeps only the renamed mapping. Returns how many mappings changed.
    /// </summary>
    public static int RewritePaths(IEnumerable<FileBoxState> boxes, string oldPath, string newPath) =>
        RewritePaths(boxes, oldPath, newPath, null);

    private static int RewritePaths(IEnumerable<FileBoxState> boxes, string oldPath, string newPath,
        IReadOnlySet<string>? protectedPaths)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        var source = Path.TrimEndingDirectorySeparator(oldPath);
        var target = Path.TrimEndingDirectorySeparator(newPath);
        // A folder rewrite also touches descendants. Neither a pending original
        // nor a pending destination may be overwritten by an ancestor rename.
        string? Resolve(string path)
        {
            var next = Rebase(path, source, target);
            if (next is null || protectedPaths is null) return next;
            return protectedPaths.Contains(SamePathKey(path)) || protectedPaths.Contains(next) ? null : next;
        }

        var changed = 0;
        foreach (var box in boxes)
        {
            var rewritten = new List<FileMappingState>();
            foreach (var item in box.Items)
            {
                if (Resolve(item.Path) is { } rebased)
                {
                    if (string.Equals(Path.TrimEndingDirectorySeparator(item.Path), source, StringComparison.OrdinalIgnoreCase))
                    {
                        item.Title = null;
                    }
                    item.Path = rebased;
                    rewritten.Add(item);
                    changed++;
                }
            }
            if (rewritten.Count > 0)
            {
                var newPaths = rewritten.Select(item => SamePathKey(item.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                box.Items.RemoveAll(item => !rewritten.Contains(item) && newPaths.Contains(SamePathKey(item.Path)));
            }

            var excluded = new List<string>();
            var excludedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in box.AutoCollectExcludedPaths)
            {
                var next = Resolve(path) ?? path;
                if (excludedKeys.Add(SamePathKey(next)))
                {
                    excluded.Add(next);
                }
            }
            box.AutoCollectExcludedPaths.Clear();
            box.AutoCollectExcludedPaths.AddRange(excluded);
        }
        return changed;
    }

    /// <summary>
    /// Turns renames seen outside the app, in the order they happened, into path rewrites
    /// for <paramref name="mappedPaths"/>. Each mapped path is carried through every rename of
    /// it or of a folder above it; it is rewritten only when it no longer exists and the
    /// path it ends at does. A safe-save that renames the original away and a new copy back
    /// (as Office does) leaves the original in place, so it is not rewritten.
    /// </summary>
    public static IReadOnlyList<(string OldPath, string NewPath)> ResolveExternalRenames(
        IReadOnlyList<(string OldPath, string NewPath)> renames,
        IEnumerable<string> mappedPaths,
        Func<string, bool> exists) =>
        ResolveExternalRenames(renames, mappedPaths, exists, out _);

    /// <summary>
    /// Rounds a batch of renames may be carried into the next one while a mapped path is
    /// still unfinished. A later rename event usually completes the chain within one round;
    /// past this the mapping is left to the gone-mapping sweep.
    /// </summary>
    public const int MaxRenameCarryRounds = 3;

    /// <summary>
    /// As <see cref="ResolveExternalRenames(IReadOnlyList{ValueTuple{string, string}}, IEnumerable{string}, Func{string, bool})"/>.
    /// <paramref name="unfinished"/> lists the mapped paths (without a trailing separator)
    /// that no longer exist and whose renames end at a path that does not exist either: a
    /// further rename may not have been seen yet, so the caller keeps these mappings from
    /// being cleared as gone meanwhile.
    /// </summary>
    public static IReadOnlyList<(string OldPath, string NewPath)> ResolveExternalRenames(
        IReadOnlyList<(string OldPath, string NewPath)> renames,
        IEnumerable<string> mappedPaths,
        Func<string, bool> exists,
        out IReadOnlyList<string> unfinished)
    {
        var rewrites = ResolveExternalRenames(
            renames, mappedPaths, new Dictionary<string, string>(), exists, out var ends);
        unfinished = [.. ends.Keys];
        return rewrites;
    }

    /// <summary>
    /// Follows a batch of renames for the mapped paths, continuing the unfinished ones from
    /// where the previous batch left them. <paramref name="inFlight"/> maps such a path to the
    /// name its chain had reached; only the new renames are applied after it, so an earlier
    /// rename is never replayed and a mapping cannot be sent along an old chain to another
    /// file. <paramref name="unfinished"/> returns the paths whose chain still ends at a name
    /// that does not exist, with that name, for the caller to pass back next time.
    /// </summary>
    public static IReadOnlyList<(string OldPath, string NewPath)> ResolveExternalRenames(
        IReadOnlyList<(string OldPath, string NewPath)> renames,
        IEnumerable<string> mappedPaths,
        IReadOnlyDictionary<string, string> inFlight,
        Func<string, bool> exists,
        out IReadOnlyDictionary<string, string> unfinished)
    {
        ArgumentNullException.ThrowIfNull(renames);
        ArgumentNullException.ThrowIfNull(mappedPaths);
        ArgumentNullException.ThrowIfNull(inFlight);
        ArgumentNullException.ThrowIfNull(exists);
        var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        unfinished = pending;
        var steps = renames
            .Where(rename => !string.IsNullOrEmpty(rename.OldPath) && !string.IsNullOrEmpty(rename.NewPath))
            .Select(rename => (Source: Path.TrimEndingDirectorySeparator(rename.OldPath),
                Target: Path.TrimEndingDirectorySeparator(rename.NewPath)))
            .ToArray();
        var rewrites = new List<(string, string)>();
        if (steps.Length == 0 && inFlight.Count == 0)
        {
            return rewrites;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapped in mappedPaths)
        {
            var start = SamePathKey(mapped);
            if (start.Length == 0 || !seen.Add(start))
            {
                continue;
            }
            var current = inFlight.TryGetValue(start, out var reached) ? SamePathKey(reached) : start;
            foreach (var (source, target) in steps)
            {
                current = Rebase(current, source, target) ?? current;
            }
            // A rename that only changes letter case leaves the old spelling "existing".
            var caseOnly = string.Equals(current, start, StringComparison.OrdinalIgnoreCase);
            if (string.Equals(current, start, StringComparison.Ordinal) || (!caseOnly && exists(start)))
            {
                continue;
            }
            if (exists(current))
            {
                rewrites.Add((start, current));
            }
            else if (!caseOnly)
            {
                pending[start] = current;
            }
        }
        return rewrites;
    }

    /// <summary>
    /// Writes resolved external renames into the boxes, deeper paths first: rewriting a folder
    /// also moves the paths inside it, so a file renamed together with its folder
    /// (A\x → B\y while A → B) must be rewritten before the folder turns its old path into B\x.
    /// </summary>
    public static void ApplyExternalRenames(
        IEnumerable<FileBoxState> boxes,
        IReadOnlyList<(string OldPath, string NewPath)> rewrites,
        IReadOnlySet<string>? protectedPaths = null)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(rewrites);
        var boxList = boxes as IReadOnlyCollection<FileBoxState> ?? boxes.ToList();
        foreach (var (oldPath, newPath) in DeepestFirst(rewrites))
        {
            RewritePaths(boxList, oldPath, newPath, protectedPaths);
        }
    }

    /// <summary>
    /// Moves keys that lie inside a renamed folder along with it, in the order
    /// <see cref="ApplyExternalRenames"/> uses, so an unfinished chain kept under its mapped
    /// path is still found after the folder holding that path was rewritten.
    /// </summary>
    public static IReadOnlyDictionary<string, T> MoveKeys<T>(
        IReadOnlyDictionary<string, T> entries,
        IReadOnlyList<(string OldPath, string NewPath)> rewrites)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(rewrites);
        var moved = entries.ToDictionary(pair => SamePathKey(pair.Key), pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        foreach (var (oldPath, newPath) in DeepestFirst(rewrites))
        {
            var source = SamePathKey(oldPath);
            var target = SamePathKey(newPath);
            foreach (var key in moved.Keys.ToList())
            {
                if (Rebase(key, source, target) is { } next && !string.Equals(next, key, StringComparison.Ordinal))
                {
                    var value = moved[key];
                    moved.Remove(key);
                    moved[next] = value;
                }
            }
        }
        return moved;
    }

    private static IEnumerable<(string OldPath, string NewPath)> DeepestFirst(
        IReadOnlyList<(string OldPath, string NewPath)> rewrites) =>
        rewrites.OrderByDescending(rewrite => SamePathKey(rewrite.OldPath).Length);

    /// <summary>
    /// Counts carry rounds per unfinished mapped path. A path still unfinished after
    /// <see cref="MaxRenameCarryRounds"/> rounds is dropped and left to the gone-mapping
    /// sweep; other paths keep their own count, so a stuck chain never takes the protection
    /// away from a new one.
    /// </summary>
    public static IReadOnlyDictionary<string, int> NextCarryRounds(
        IReadOnlyDictionary<string, int> previous,
        IEnumerable<string> unfinished)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(unfinished);
        var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in unfinished)
        {
            var key = SamePathKey(path);
            var rounds = (previous.TryGetValue(key, out var earlier) ? earlier : 0) + 1;
            if (key.Length > 0 && rounds <= MaxRenameCarryRounds)
            {
                next[key] = rounds;
            }
        }
        return next;
    }

    // A folder saved with or without its trailing separator is the same entry.
    private static string SamePathKey(string path) =>
        string.IsNullOrEmpty(path) ? string.Empty : Path.TrimEndingDirectorySeparator(path);

    private static string? Rebase(string path, string source, string target)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        if (string.Equals(trimmed, source, StringComparison.OrdinalIgnoreCase))
        {
            return target;
        }
        var prefix = source + Path.DirectorySeparatorChar;
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? target + trimmed[source.Length..]
            : null;
    }
}
