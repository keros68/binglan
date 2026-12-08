namespace BingLan.Core.Models;

/// <summary>
/// Describes one top-level settings navigation page entry.
/// </summary>
public sealed record SettingsNavigationPageDescriptor(
    string PageKey,
    string GroupKey,
    string Title,
    string Subtitle);

/// <summary>
/// Describes one non-clickable navigation group in the settings sidebar.
/// </summary>
public sealed record SettingsNavigationGroup(
    string GroupKey,
    IReadOnlyList<SettingsNavigationPageDescriptor> Pages);

/// <summary>
/// Canonical navigation target resolved from any current or legacy deep link.
/// </summary>
public readonly record struct SettingsRoute(
    string TopPage,
    string? SubView,
    string? Section);

/// <summary>
/// Pure navigation structure, canonical 4-page sidebar keys, single-level module subview routing,
/// legacy link normalization, and keyboard stepping rules for the settings window.
/// </summary>
public static class SettingsNavigationRules
{
    // 4 canonical top-level sidebar pages
    public const string SchemePageKey = "Scheme";
    public const string ModulesPageKey = "Modules";
    public const string AppearancePageKey = "Appearance";
    public const string GeneralPageKey = "General";

    // Single-level module detail subviews (opened inside Modules)
    public const string ComponentsPageKey = "Components";
    public const string TopBarPageKey = "TopBar";
    public const string DockPageKey = "Dock";
    public const string TaskbarPageKey = "Taskbar";
    public const string LauncherPageKey = "Launcher";
    public const string DisplaysPageKey = "Displays";

    // Legacy keys retained for deep-link and persisted state compatibility
    public const string DiagnosticsPageKey = "Diagnostics";
    public const string LegacyBarsPageKey = "Bars";

    public const string DefaultPageKey = SchemePageKey;
    public const string MainGroupKey = "Main";
    public const string FooterGroupKey = "Footer";

    public static IReadOnlyList<SettingsNavigationGroup> Groups { get; } =
    [
        new(
            MainGroupKey,
            [
                new(
                    SchemePageKey,
                    MainGroupKey,
                    "桌面方案",
                    "选一套桌面方案，各项随时可在「桌面模块」单独调整。"),
                new(
                    ModulesPageKey,
                    MainGroupKey,
                    "桌面模块",
                    "管理顶部信息条、冰蓝 Dock、任务栏、总览与桌面卡片。"),
                new(
                    AppearancePageKey,
                    MainGroupKey,
                    "外观主题",
                    "调整全局材质、配色、布局预设与主题包。")
            ]),
        new(
            FooterGroupKey,
            [
                new(
                    GeneralPageKey,
                    FooterGroupKey,
                    "通用设置",
                    "启动与更新、快捷键、备份与问题诊断。")
            ])
    ];

    public static IReadOnlyList<SettingsNavigationPageDescriptor> Pages { get; } =
        Groups.SelectMany(group => group.Pages).ToArray();

    private static readonly Dictionary<string, string> CanonicalTopPageKeys = Pages.ToDictionary(
        page => page.PageKey,
        page => page.PageKey,
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> ModuleSubViewKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ComponentsPageKey,
        TopBarPageKey,
        DockPageKey,
        TaskbarPageKey,
        LauncherPageKey,
        DisplaysPageKey
    };

    public static bool IsKnownPageKey(string? pageKey) =>
        !string.IsNullOrWhiteSpace(pageKey) && CanonicalTopPageKeys.ContainsKey(pageKey.Trim());

    public static bool IsModuleSubViewKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && ModuleSubViewKeys.Contains(key.Trim());

    /// <summary>
    /// Normalizes a persisted or requested top-level settings page key to one of the 4 canonical
    /// sidebar pages: legacy module pages map to <see cref="ModulesPageKey"/>, legacy diagnostics
    /// maps to <see cref="GeneralPageKey"/>, and unknown keys fall back to <see cref="DefaultPageKey"/>.
    /// </summary>
    public static string NormalizePageKey(string? pageKey, bool topBarAvailable = true)
    {
        if (string.IsNullOrWhiteSpace(pageKey))
        {
            return DefaultPageKey;
        }

        var trimmed = pageKey.Trim();
        if (CanonicalTopPageKeys.TryGetValue(trimmed, out var canonical))
        {
            return canonical;
        }

        if (EqualsIgnoreCase(trimmed, LegacyBarsPageKey)
            || ModuleSubViewKeys.Contains(trimmed))
        {
            return ModulesPageKey;
        }

        if (EqualsIgnoreCase(trimmed, DiagnosticsPageKey) || EqualsIgnoreCase(trimmed, "Feedback"))
        {
            return GeneralPageKey;
        }

        return DefaultPageKey;
    }

    /// <summary>
    /// Resolves any current or legacy settings deep link to its top-level page, optional
    /// single-level module subview, and optional in-page section/tab key.
    /// </summary>
    public static SettingsRoute ResolveRoute(string? link, bool topBarAvailable = true)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return new(DefaultPageKey, null, null);
        }

        var trimmed = link.Trim();
        if (EqualsIgnoreCase(trimmed, SchemePageKey)
            || EqualsIgnoreCase(trimmed, "DesktopMode")
            || EqualsIgnoreCase(trimmed, "Overall"))
        {
            return new(SchemePageKey, null, null);
        }

        if (EqualsIgnoreCase(trimmed, "CleanDesktop"))
        {
            return new(SchemePageKey, null, "CleanDesktop");
        }

        if (EqualsIgnoreCase(trimmed, ModulesPageKey))
        {
            return new(ModulesPageKey, null, null);
        }

        if (EqualsIgnoreCase(trimmed, ComponentsPageKey))
        {
            return new(ModulesPageKey, ComponentsPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, DisplaysPageKey))
        {
            return new(ModulesPageKey, DisplaysPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, LegacyBarsPageKey) || EqualsIgnoreCase(trimmed, DockPageKey))
        {
            return new(ModulesPageKey, DockPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, TopBarPageKey))
        {
            return new(ModulesPageKey, topBarAvailable ? TopBarPageKey : DockPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, TaskbarPageKey))
        {
            return new(ModulesPageKey, TaskbarPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, LauncherPageKey))
        {
            return new(ModulesPageKey, LauncherPageKey, null);
        }

        if (EqualsIgnoreCase(trimmed, AppearancePageKey) || EqualsIgnoreCase(trimmed, "Cards"))
        {
            return new(AppearancePageKey, null, null);
        }

        if (EqualsIgnoreCase(trimmed, "Layout") || EqualsIgnoreCase(trimmed, "Theme"))
        {
            return new(AppearancePageKey, null, "Layout");
        }

        if (EqualsIgnoreCase(trimmed, "Hotkeys"))
        {
            return new(GeneralPageKey, null, "Hotkeys");
        }

        if (EqualsIgnoreCase(trimmed, DiagnosticsPageKey) || EqualsIgnoreCase(trimmed, "Feedback"))
        {
            return new(GeneralPageKey, null, "Diagnostics");
        }

        if (EqualsIgnoreCase(trimmed, "Backup"))
        {
            return new(GeneralPageKey, null, "Backup");
        }

        if (EqualsIgnoreCase(trimmed, "Privacy"))
        {
            return new(GeneralPageKey, null, "Privacy");
        }

        if (EqualsIgnoreCase(trimmed, GeneralPageKey)
            || EqualsIgnoreCase(trimmed, "About")
            || EqualsIgnoreCase(trimmed, "Update"))
        {
            return new(GeneralPageKey, null, null);
        }

        return new(DefaultPageKey, null, null);
    }

    /// <summary>
    /// Backward-compatible tuple projection of <see cref="ResolveRoute"/>.
    /// </summary>
    public static (string Page, string? Section) ResolveLink(string? link, bool topBarAvailable = true)
    {
        var route = ResolveRoute(link, topBarAvailable);
        return (route.TopPage, route.SubView ?? route.Section);
    }

    public static int FindNextSelectableIndex(IReadOnlyList<bool> isSelectable, int currentIndex, int direction)
    {
        ArgumentNullException.ThrowIfNull(isSelectable);
        if (isSelectable.Count == 0 || direction == 0)
        {
            return -1;
        }

        var step = direction > 0 ? 1 : -1;
        var index = currentIndex;
        if (index < 0 || index >= isSelectable.Count)
        {
            return FindEdgeSelectableIndex(isSelectable, fromStart: step > 0);
        }

        for (var candidate = index + step; candidate >= 0 && candidate < isSelectable.Count; candidate += step)
        {
            if (isSelectable[candidate])
            {
                return candidate;
            }
        }

        return isSelectable[index] ? index : FindEdgeSelectableIndex(isSelectable, fromStart: step > 0);
    }

    public static int FindEdgeSelectableIndex(IReadOnlyList<bool> isSelectable, bool fromStart)
    {
        ArgumentNullException.ThrowIfNull(isSelectable);
        if (fromStart)
        {
            for (var i = 0; i < isSelectable.Count; i++)
            {
                if (isSelectable[i])
                {
                    return i;
                }
            }
        }
        else
        {
            for (var i = isSelectable.Count - 1; i >= 0; i--)
            {
                if (isSelectable[i])
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool EqualsIgnoreCase(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
