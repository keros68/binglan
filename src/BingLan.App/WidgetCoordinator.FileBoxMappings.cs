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
