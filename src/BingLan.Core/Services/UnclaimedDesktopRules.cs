using BingLan.Core.Models;

namespace BingLan.Core.Services;

public static class UnclaimedDesktopRules
{
    public const string Title = "未归类";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static void SetEnabled(AppState state, bool enabled)
    {
        state.UnclaimedDesktopEnabled = enabled;
        ClearDismissed(state);
    }

    public static void SetFrameless(AppState state, bool frameless) =>
        state.UnclaimedDesktopFrameless = frameless;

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
        if (!state.CleanDesktopEnabled || !state.UnclaimedDesktopEnabled
            || view is not { Items.Count: > 0 })
        {
            return false;
        }

        var dismissed = state.UnclaimedDesktopDismissedPaths.ToHashSet(PathComparer);
        return view.Items.Any(item => !dismissed.Contains(item.Path));
    }

    public static bool IsTemporarilyHidden(AppState state, FileBoxState? view) =>
        state.CleanDesktopEnabled && state.UnclaimedDesktopEnabled
        && view is { Items.Count: > 0 } && !ShouldShowWindow(state, view);

    /// <summary>
    /// Whether filesystem watching should run to keep the unclaimed-desktop area in sync
    /// and clear mappings whose originals were deleted.
    /// </summary>
    public static bool ShouldWatchMappings(AppState state) =>
        state.FileBoxAutomationEnabled || state.CleanDesktopEnabled;

    /// <summary>
    /// Whether newly appearing desktop items are automatically routed into existing ordinary
    /// boxes. Decoupled from <see cref="AppState.CleanDesktopEnabled"/> so new items land in
    /// the unclaimed-desktop area until the user moves or organises them, unless auto-refresh
    /// is explicitly enabled.
    /// </summary>
    public static bool ShouldAutoCollectIntoOrdinaryBoxes(AppState state) =>
        state.FileBoxAutomationEnabled;

    public static bool IsAutomationEffective(AppState state) =>
        ShouldWatchMappings(state);

    /// <summary>
    /// Whether the unclaimed-desktop box should hide its card chrome (background, border,
    /// header and footer) while idle and display only its icons directly on the wallpaper.
    /// </summary>
    public static bool ShouldUseFramelessIdleVisual(
        bool isUnclaimedDesktop,
        bool framelessEnabled,
        bool isHideWhenIdleEnabled,
        bool isEdgeDocked,
        bool isCollapsed,
        bool isHighContrast,
        bool isChromeRevealed,
        bool isInteractionActive,
        bool isDraggingOrResizing,
        bool isWidgetSelected,
        bool isKeyboardFocusWithin,
        bool isPeekRevealed,
        bool isSettingsRevealed)
    {
        if (!isUnclaimedDesktop || !framelessEnabled || isHideWhenIdleEnabled
            || isEdgeDocked || isCollapsed || isHighContrast)
        {
            return false;
        }

        return !isChromeRevealed
            && !isInteractionActive
            && !isDraggingOrResizing
            && !isWidgetSelected
            && !isKeyboardFocusWithin
            && !isPeekRevealed
            && !isSettingsRevealed;
    }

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
