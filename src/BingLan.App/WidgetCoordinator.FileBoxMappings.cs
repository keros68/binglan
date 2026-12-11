using System.IO;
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

    // Renames carried into the next batch for mapped paths whose chain had not reached an
    // existing name yet, those paths (kept from being cleared as gone meanwhile) and how many
    // rounds each has been carried.
    private IReadOnlyList<(string OldPath, string NewPath)> _carriedRenames = [];
    private HashSet<string> _renamesInFlight = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, int> _renameCarryRounds = new Dictionary<string, int>();
    private const int MaxCarriedRenames = 1000;

    private bool IsRenameInFlight(string path) =>
        _renamesInFlight.Count > 0 && _renamesInFlight.Contains(Path.TrimEndingDirectorySeparator(path));

    private async Task FollowPendingRenamesAsync()
    {
        var carried = _carriedRenames;
        var fresh = _mappingWatcher.TakeRenames().ToArray();
        var inFlight = _renamesInFlight;
        _carriedRenames = [];
        if ((carried.Count == 0 && fresh.Length == 0) || _isExiting)
        {
            return;
        }
        var mapped = _state.FileBoxes
            .SelectMany(box => box.Items.Select(item => item.Path).Concat(box.AutoCollectExcludedPaths))
            .ToArray();
        var (rewrites, unfinished) = await Task.Run(() =>
        {
            var resolved = OriginalFileRenameRules.ResolveExternalRenames(
                carried, fresh, mapped, inFlight, path => File.Exists(path) || Directory.Exists(path), out var pending);
            return (resolved, pending);
        });
        if (_isExiting)
        {
            return;
        }

        // A second rename can land between taking a batch and checking the disk: a→b is
        // seen while b is already c. Carry the renames so the next batch, with b→c, ends at c;
        // they replay only for the paths still unfinished.
        _renameCarryRounds = OriginalFileRenameRules.NextCarryRounds(_renameCarryRounds, unfinished);
        _renamesInFlight = new HashSet<string>(_renameCarryRounds.Keys, StringComparer.OrdinalIgnoreCase);
        if (_renamesInFlight.Count > 0)
        {
            // 未完成的路径各自最多带 MaxRenameCarryRounds 轮；这里再限总条数，持续有新改名时也不会无限增长。
            _carriedRenames = [.. carried.Concat(fresh).TakeLast(MaxCarriedRenames)];
            _mappingWatcher.RequestSweep();
        }
        if (rewrites.Count == 0)
        {
            return;
        }

        CaptureAll();
        foreach (var (oldPath, newPath) in rewrites)
        {
            OriginalFileRenameRules.RewritePaths(_state.FileBoxes, oldPath, newPath);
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
