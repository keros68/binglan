using BingLan.Core.Models;

namespace BingLan.Core.Services;

public static class UnclaimedDesktopRules
{
    public const string Title = "未归类";

    public static bool IsAutomationEffective(AppState state) =>
        state.FileBoxAutomationEnabled || state.CleanDesktopEnabled;

    public static void Normalize(IEnumerable<FileBoxState> boxes)
    {
        var unclaimed = boxes.Where(box => box.IsUnclaimedDesktop).ToList();
        var view = unclaimed.FirstOrDefault(box => ScreenProfileAccessor.IsPrimary(box.ScreenKey))
            ?? unclaimed.FirstOrDefault();
        foreach (var box in unclaimed)
        {
            box.IsUnclaimedDesktop = ReferenceEquals(box, view);
        }
        if (view is null)
        {
            return;
        }

        view.Title = Title;
        view.ScreenKey = null;
        view.IsHidden = false;
        view.DesktopCategory = DesktopGroupCategory.None;
        view.CollectExtensions.Clear();
        view.CollectFolders = false;
        view.AutoCollectExcludedPaths.Clear();
        view.GroupId = null;
        view.TabOrder = 0;
        view.IsActiveTab = false;
        view.HoverSwitchTabs = false;
    }

    public static (IReadOnlyList<string> Append, IReadOnlyDictionary<Guid, string> Remove) Plan(
        FileBoxState view, DesktopEntrySnapshot desktop, IEnumerable<FileBoxState> boxes)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var claimed = boxes.Where(box => !box.IsUnclaimedDesktop)
            .SelectMany(box => box.Items)
            .Select(item => item.Path)
            .ToHashSet(comparer);
        var wanted = desktop.Entries
            .Where(path => !claimed.Contains(path))
            .ToDictionary(path => path, comparer);
        var remove = new Dictionary<Guid, string>();
        foreach (var item in view.Items)
        {
            if (wanted.TryGetValue(item.Path, out var current))
            {
                if (string.Equals(current, item.Path, StringComparison.Ordinal))
                {
                    wanted.Remove(item.Path);
                }
                else
                {
                    // A case-only rename must refresh the path and its default display name.
                    remove[item.Id] = item.Path;
                }
                continue;
            }

            var parent = FileMappingService.IsShellEntry(item.Path) ? null : Path.GetDirectoryName(item.Path);
            if (claimed.Contains(item.Path) || parent is null || !desktop.Roots.Contains(parent)
                || (desktop.ReadableRoots.Contains(parent) && !desktop.UnreadableEntries.Contains(item.Path)))
            {
                remove[item.Id] = item.Path;
            }
        }
        return (desktop.Entries.Where(wanted.ContainsKey).ToArray(), remove);
    }
}
