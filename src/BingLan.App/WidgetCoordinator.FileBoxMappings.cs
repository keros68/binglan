using System.IO;
using BingLan.App.Services;
using BingLan.App.Windows;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App;

public sealed partial class WidgetCoordinator
{
    private void WireFileBoxMappings(FileBoxWindow window)
    {
        window.ClaimedPaths = () => FileMappingService.ClaimedPaths(_state.FileBoxes);
        window.AllBoxStates = () => _state.FileBoxes;
        window.ExcludeClaimedByOtherBoxes = (target, paths) =>
            FileMappingService.WithoutPathsClaimedByOtherBoxes(_state.FileBoxes, target, paths);
        window.ReleaseFromOtherBoxes = (target, added) =>
        {
            var released = FileMappingService.ReleaseFromOtherBoxes(_state.FileBoxes, target, added);
            RefreshFileBoxes(released);
            return released.Select(box => box.Title).ToList();
        };
    }

    private IReadOnlyList<DuplicateMapping> FindDuplicateMappings() =>
        FileMappingService.FindDuplicates(_state.FileBoxes);

    private void RemoveDuplicateMappings(IReadOnlyList<DuplicateMapping> duplicates)
    {
        CaptureAll();
        if (FileMappingService.RemoveDuplicates(duplicates) == 0)
        {
            return;
        }
        RefreshFileBoxes(duplicates.SelectMany(duplicate => duplicate.Others).Distinct());
    }

    private Task _externalRenames = Task.CompletedTask;

    /// <summary>
    /// Carries mappings over to originals renamed outside the app. The gone-mapping sweep and
    /// the desktop import both await this first, so a renamed file keeps its box instead of
    /// being cleared as gone or collected again as a new desktop item. Calls queue behind
    /// each other on the UI thread.
    /// </summary>
    private Task FollowExternalRenamesAsync()
    {
        _externalRenames = FollowAfterAsync(_externalRenames);
        return _externalRenames;

        async Task FollowAfterAsync(Task previous)
        {
            await previous;
            try
            {
                await FollowPendingRenamesAsync();
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"收纳盒跟随原文件改名失败：{exception}");
            }
        }
    }

    // Mapped paths whose rename chain had not reached an existing name yet, with the name it
    // had reached (the next batch continues from there; the paths are kept from being cleared
    // as gone meanwhile), and how many batches each has waited.
    private IReadOnlyDictionary<string, string> _renameEnds = new Dictionary<string, string>();
    private HashSet<string> _renamesInFlight = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, int> _renameCarryRounds = new Dictionary<string, int>();

    // A mapping moves between boxes by reference. Copies are distinct even if two
    // boxes reuse an ID. For an auto-collection exclusion the box itself owns the path.
    private Dictionary<string, Dictionary<object, DirectoryIdentity>> _uncertainFileMappings =
        new(StringComparer.OrdinalIgnoreCase);

    private void UpdateUncertainFileMappings()
    {
        var directories = _mappingWatcher.TakeUncertainDirectories();
        if (directories.Count == 0 && _uncertainFileMappings.Count == 0) return;
        var next = new Dictionary<string, Dictionary<object, DirectoryIdentity>>(StringComparer.OrdinalIgnoreCase);
        foreach (var box in _state.FileBoxes)
        {
            foreach (var item in box.Items) Track(item.Path, item);
            foreach (var path in box.AutoCollectExcludedPaths) Track(path, box);
        }
        _uncertainFileMappings = next;

        void Track(string path, object owner)
        {
            _uncertainFileMappings.TryGetValue(path, out var previous);
            if (previous is null && directories.Count == 0) return;
            var directory = Path.GetDirectoryName(path) ?? string.Empty;
            // When A replaces B at the same path, a returning owner of A and a
            // newly displaced owner of B must be checked against different identities.
            if ((previous is null || !previous.TryGetValue(owner, out var original))
                && !directories.TryGetValue(directory, out original)) return;
            if (_mappingWatcher.RegisteredIdentity(directory) == original) return;
            if (!next.TryGetValue(path, out var affected))
                next[path] = affected = new(ReferenceEqualityComparer.Instance);
            affected[owner] = original;
        }
    }

    private bool IsUncertainFileMappingPath(string path) => _uncertainFileMappings.ContainsKey(path);

    // A parent-directory notification can legitimately move mappings whose own watcher
    // lost its path. Only the original directory object may authorize those rewrites.
    internal Task<IReadOnlySet<string>> VerifyDirectoryRenamesAsync(
        IReadOnlyList<(string OldPath, string NewPath)> renames)
    {
        if (renames.Count == 0 || _uncertainFileMappings.Count == 0)
            return Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty);
        var candidates = new List<(string OldPath, string Directory, DirectoryIdentity Identity)>();
        foreach (var (oldPath, newPath) in renames)
        {
            if (_uncertainFileMappings.TryGetValue(oldPath, out var previous)
                && Path.GetDirectoryName(newPath) is { } directory)
            {
                // The rewrite applies to every box with this path.
                var identity = previous.Values.First();
                if (previous.Values.All(value => value == identity))
                    candidates.Add((oldPath, directory, identity));
            }
        }
        if (candidates.Count == 0)
            return Task.FromResult<IReadOnlySet<string>>(System.Collections.Frozen.FrozenSet<string>.Empty);
        return Task.Run<IReadOnlySet<string>>(() =>
        {
            var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in candidates.GroupBy(entry => entry.Directory, StringComparer.OrdinalIgnoreCase))
            {
                var current = DirectoryIdentity.Read(group.Key);
                foreach (var entry in group)
                    if (entry.Identity == current) verified.Add(entry.OldPath);
            }
            return verified;
        });
    }

    private bool IsRenameInFlight(string path) =>
        _renamesInFlight.Count > 0 && _renamesInFlight.Contains(Path.TrimEndingDirectorySeparator(path));

    private async Task FollowPendingRenamesAsync()
    {
        await _mappingWatcher.RefreshWatchersAsync();
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state)) return;
        UpdateUncertainFileMappings();
        var renames = _mappingWatcher.TakeRenames()
            .Where(rename => !IsUncertainFileMappingPath(rename.OldPath)).ToArray();
        var inFlight = _renameEnds.Where(pair => !IsUncertainFileMappingPath(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        _renameEnds = inFlight;
        _renameCarryRounds = _renameCarryRounds.Where(pair => inFlight.ContainsKey(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        _renamesInFlight = new HashSet<string>(_renameCarryRounds.Keys, StringComparer.OrdinalIgnoreCase);
        if ((renames.Length == 0 && inFlight.Count == 0) || _isExiting)
        {
            return;
        }
        var mapped = _state.FileBoxes
            .SelectMany(box => box.Items.Select(item => item.Path).Concat(box.AutoCollectExcludedPaths))
            .ToArray();
        var (rewrites, unfinished) = await Task.Run(() =>
        {
            var resolved = OriginalFileRenameRules.ResolveExternalRenames(
                renames, mapped, inFlight, path => File.Exists(path) || Directory.Exists(path), out var pending);
            return (resolved, pending);
        });
        await _mappingWatcher.RefreshWatchersAsync();
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state)) return;
        UpdateUncertainFileMappings();
        var verifiedDirectories = await VerifyDirectoryRenamesAsync(rewrites);
        if (_isExiting || !UnclaimedDesktopRules.IsAutomationEffective(_state)) return;
        rewrites = rewrites.Where(rename => !IsUncertainFileMappingPath(rename.OldPath)
            || verifiedDirectories.Contains(rename.OldPath)).ToArray();
        unfinished = unfinished.Where(pair => !IsUncertainFileMappingPath(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        if (rewrites.Count > 0)
        {
            CaptureAll();
            var protectedPaths = _uncertainFileMappings.Count == 0 ? null : _uncertainFileMappings.Keys
                .Select(Path.TrimEndingDirectorySeparator)
                .Where(path => !verifiedDirectories.Contains(path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            OriginalFileRenameRules.ApplyExternalRenames(_state.FileBoxes, rewrites, protectedPaths);
        }

        // A second rename can land between taking a batch and checking the disk: a→b is
        // seen while b is already c. Remember that the mapping reached b, so the next batch,
        // with b→c, continues from b and ends at c. Keys inside a folder renamed in this
        // batch move with it.
        var ends = OriginalFileRenameRules.MoveKeys(unfinished, rewrites);
        _renameCarryRounds = OriginalFileRenameRules.NextCarryRounds(
            OriginalFileRenameRules.MoveKeys(_renameCarryRounds, rewrites), ends.Keys);
        _renamesInFlight = new HashSet<string>(_renameCarryRounds.Keys, StringComparer.OrdinalIgnoreCase);
        _renameEnds = ends
            .Where(pair => _renamesInFlight.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        if (_renamesInFlight.Count > 0)
        {
            _mappingWatcher.RequestSweep();
        }
        if (rewrites.Count == 0)
        {
            return;
        }

        foreach (var window in _windows.OfType<FileBoxWindow>())
        {
            window.ReloadAfterOriginalRename();
        }
        ScheduleSave();
    }

    private void RefreshFileBoxes(IEnumerable<FileBoxState> boxes)
    {
        var changed = false;
        foreach (var box in boxes)
        {
            changed = true;
            _windows.OfType<FileBoxWindow>().FirstOrDefault(window => window.Tabs.Any(tab => tab.Id == box.Id))
                ?.RefreshDesktopReconciledItems(box);
        }
        if (!changed)
        {
            return;
        }
        if (UnclaimedDesktopRules.IsAutomationEffective(_state))
        {
            _mappingWatcher.RequestSweep();
        }
        _settingsWindow?.RefreshUnclaimedDesktopSettings();
        ScheduleSave();
    }
}
