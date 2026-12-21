using BingLan.Core.Models;

namespace BingLan.Core.Services;

public static class UnclaimedDesktopRules
{
    public const string Title = "未归类";
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    // 图标左右、列表上下各留 20% 给排序。
    public static bool IsFolderDropZone(double offset, double extent) =>
        extent > 0 && offset >= extent * 0.2 && offset <= extent * 0.8;

    // 仅允许个人桌面的直接子项。悬停时和用户确认后都在后台检查实际路径。
    public static bool CanMoveIntoFolder(string desktop, IReadOnlyList<string> files, string folder)
    {
        if (files.Count == 0 || !Path.IsPathFullyQualified(desktop))
        {
            return false;
        }

        bool IsDesktopItem(string path, FileSystemInfo item) =>
            PathComparer.Equals(path, item.FullName)
            && PathComparer.Equals(Path.GetDirectoryName(item.FullName), Path.TrimEndingDirectorySeparator(desktop))
            && item.Exists && (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0
            && item.LinkTarget is null;

        try
        {
            if (!IsDesktopItem(folder, new DirectoryInfo(folder)))
            {
                return false;
            }
            foreach (var path in files)
            {
                var file = new FileInfo(path);
                if (!IsDesktopItem(path, file) || FileMappingService.IsPartialDownload(path)
                    || file.Extension.ToLowerInvariant() is ".lnk" or ".url" or ".appref-ms"
                    // SHFileOperation 不接受扩展长度路径。
                    || Path.Combine(folder, file.Name).Length >= 260)
                {
                    return false;
                }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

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
    /// Why the unclaimed-desktop box is or is not on screen, as a short list label and a
    /// sentence for the settings panel. The box has no window while it is off, empty or
    /// temporarily hidden, so the settings list shows this text in its place.
    /// </summary>
    public static (string Short, string Detail) DescribeStatus(AppState state, FileBoxState? view)
    {
        if (!state.CleanDesktopEnabled)
        {
            return ("未启用", "需先开启「隐藏 Windows 桌面图标」，未归类区才会出现。");
        }
        if (!state.UnclaimedDesktopEnabled)
        {
            return ("已关闭", "已关闭显示。打开下方开关后，未收纳的桌面项目会重新出现。");
        }
        if (view is not { Items.Count: > 0 })
        {
            return ("暂无文件", "桌面上没有未归类的文件，出现新文件时会自动显示。");
        }
        if (IsTemporarilyHidden(state, view))
        {
            return ("已暂时隐藏", "已暂时隐藏。有新的未归类文件时会再次出现，也可以点「现在显示」。");
        }
        return ("显示中", "未归类区正在显示。");
    }

    /// <summary>
    /// Whether to tell the user, once, that new desktop files stay in the unclaimed area
    /// because automatic filing is off while some box could take them. Fresh installs start
    /// with it on, so only a profile that kept it off is asked.
    /// </summary>
    public static bool ShouldShowAutoCollectHint(AppState state) =>
        !state.FileBoxAutoCollectHintShown && !state.FileBoxAutomationEnabled
        && state.FileBoxes.Any(box => !box.IsUnclaimedDesktop
            && (box.CollectFolders || box.CollectExtensions.Count > 0
                || box.DesktopCategory != DesktopGroupCategory.None));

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
        // 平时全透明会把未归类图标一并隐藏；这个视图只通过“仅显示图标”去掉底纹和边框。
        view.HideWhenIdle = false;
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
