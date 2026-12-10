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

    private async Task FollowPendingRenamesAsync()
    {
        var renames = _mappingWatcher.TakeRenames();
        if (renames.Count == 0 || _isExiting)
        {
            return;
        }
        var mapped = _state.FileBoxes
            .SelectMany(box => box.Items.Select(item => item.Path).Concat(box.AutoCollectExcludedPaths))
            .ToArray();
        var rewrites = await Task.Run(() => OriginalFileRenameRules.ResolveExternalRenames(
            renames, mapped, path => File.Exists(path) || Directory.Exists(path)));
        if (rewrites.Count == 0 || _isExiting)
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
