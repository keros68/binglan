using BingLan.Core.Models;

namespace BingLan.Core.Services;

public static class UnclaimedDesktopRules
{
    public const string Title = "未归类";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static IEnumerable<FileBoxState> EligibleTargets(IEnumerable<FileBoxState> boxes) =>
        boxes.Where(box => !box.IsUnclaimedDesktop && ScreenProfileAccessor.IsPrimary(box.ScreenKey));

    public static FileBoxState? FindTarget(AppState state) =>
        state.UnclaimedDesktopMode == UnclaimedDesktopMode.RouteToBox
            ? EligibleTargets(state.FileBoxes).FirstOrDefault(box => box.Id == state.UnclaimedDesktopTargetBoxId)
            : null;

    public static bool NormalizePreference(AppState state)
    {
        if (Enum.IsDefined(state.UnclaimedDesktopMode)
            && (state.UnclaimedDesktopMode == UnclaimedDesktopMode.RouteToBox
                ? FindTarget(state) is not null
                : state.UnclaimedDesktopTargetBoxId is null))
        {
            return false;
        }

        SetPreference(state,
            state.UnclaimedDesktopMode == UnclaimedDesktopMode.Hidden
                ? UnclaimedDesktopMode.Hidden
                : UnclaimedDesktopMode.ShowOnNewItems,
            null);
        return true;
    }

    public static void SetPreference(AppState state, UnclaimedDesktopMode mode, Guid? targetBoxId)
    {
        state.UnclaimedDesktopMode = mode;
        state.UnclaimedDesktopTargetBoxId = targetBoxId;
        ClearDismissed(state);
    }

    public static void ClearDismissed(AppState state) => state.UnclaimedDesktopDismissedPaths.Clear();

    public static List<string> NormalizePaths(IEnumerable<string>? paths) =>
        (paths ?? []).Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim()).Distinct(PathComparer).ToList();

    public static void Dismiss(AppState state, FileBoxState view) =>
        state.UnclaimedDesktopDismissedPaths = NormalizePaths(view.Items.Select(item => item.Path));

    public static bool PruneDismissedPaths(AppState state, FileBoxState view)
    {
        var current = view.Items.Select(item => item.Path).ToHashSet(PathComparer);
        return state.UnclaimedDesktopDismissedPaths.RemoveAll(path => !current.Contains(path)) > 0;
    }

    public static bool ShouldShowWindow(AppState state, FileBoxState? view)
    {
        if (!state.CleanDesktopEnabled || state.UnclaimedDesktopMode == UnclaimedDesktopMode.Hidden
            || view is not { Items.Count: > 0 })
        {
            return false;
        }

        var dismissed = state.UnclaimedDesktopDismissedPaths.ToHashSet(PathComparer);
        return view.Items.Any(item => !dismissed.Contains(item.Path));
    }

    public static bool IsTemporarilyHidden(AppState state, FileBoxState? view) =>
        state.CleanDesktopEnabled && state.UnclaimedDesktopMode != UnclaimedDesktopMode.Hidden
        && view is { Items.Count: > 0 } && !ShouldShowWindow(state, view);

    /// <summary>
    /// Where items that are in no box go when a box is designated for them: one that matches
    /// a box's collect rules or category goes there, the rest go to <paramref name="target"/>.
    /// An item the user removed from its destination stays in the unclaimed view.
    /// </summary>
    public static IReadOnlyDictionary<Guid, IReadOnlyList<string>> PlanRoute(
        FileBoxState view, PreparedDesktopEntries prepared, IReadOnlyList<FileBoxState> boxes, FileBoxState target)
    {
        var distribution = FileMappingService.DistributePreparedAutomatically(
            prepared, ScreenProfileAccessor.FilterPrimaryFileBoxes(boxes), boxes);
        var routes = distribution.ByBox.ToDictionary(pair => pair.Key, pair => pair.Value);
        var excluded = target.AutoCollectExcludedPaths.ToHashSet(PathComparer);
        var order = view.Items.ToDictionary(item => item.Path, item => item.Order, PathComparer);
        var rest = distribution.Unclaimed.Values.SelectMany(paths => paths)
            .Where(path => !excluded.Contains(path))
            .OrderBy(path => order.GetValueOrDefault(path, int.MaxValue))
            .ToArray();
        if (rest.Length > 0)
        {
            routes[target.Id] = [.. routes.GetValueOrDefault(target.Id) ?? [], .. rest];
        }
        return routes;
    }

    public static int AppendToTarget(FileBoxState view, FileBoxState target, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return 0;
        }
        var titles = new Dictionary<string, string>(PathComparer);
        foreach (var item in view.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.Title))
            {
                titles.TryAdd(item.Path, item.Title);
            }
        }
        return FileMappingService.AddPrepared(target, paths, titles);
    }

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
        var claimed = FileMappingService.ClaimedPaths(boxes);
        var wanted = desktop.Entries
            .Where(path => !claimed.Contains(path))
            .ToDictionary(path => path, PathComparer);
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
