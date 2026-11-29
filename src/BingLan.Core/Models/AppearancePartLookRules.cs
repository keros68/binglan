namespace BingLan.Core.Models;

/// <summary>
/// The four fixed desktop surfaces managed in the "各部分外观" section of AppearancePage.
/// </summary>
public enum AppearancePartKind
{
    DesktopCards,
    Launcher,
    Dock,
    TopBar
}

/// <summary>
/// Metadata for one fixed row in the "各部分外观" section.
/// </summary>
public sealed record AppearancePartDescriptor(
    AppearancePartKind Kind,
    string Key,
    string Title);

/// <summary>
/// Computed display status and restore availability for one "各部分外观" row.
/// </summary>
public readonly record struct AppearancePartStatus(
    AppearancePartKind Kind,
    bool IsCustomized,
    string StatusText,
    bool CanRestoreFollow);

/// <summary>
/// Pure rules for the centralized "各部分外观" section on AppearancePage:
/// fixed row order, desktop cards status and cross-page summary text.
/// </summary>
public static class AppearancePartLookRules
{
    public const string SectionTitle = "各部分外观";

    public const string CardsPartKey = "Cards";
    public const string LauncherPartKey = "Launcher";
    public const string DockPartKey = "Dock";
    public const string TopBarPartKey = "TopBar";

    public const string FollowGlobalText = "跟随全局";
    public const string CustomizedText = "已自定义";
    public const string AllCardsFollowGlobalText = "全部跟随全局";

    public static IReadOnlyList<AppearancePartDescriptor> Parts { get; } =
    [
        new(AppearancePartKind.DesktopCards, CardsPartKey, "桌面卡片"),
        new(AppearancePartKind.Launcher, LauncherPartKey, "冰蓝总览卡"),
        new(AppearancePartKind.Dock, DockPartKey, "冰蓝 Dock"),
        new(AppearancePartKind.TopBar, TopBarPartKey, "顶部信息条")
    ];

    public static string GetPartKey(AppearancePartKind part) => part switch
    {
        AppearancePartKind.DesktopCards => CardsPartKey,
        AppearancePartKind.Launcher => LauncherPartKey,
        AppearancePartKind.Dock => DockPartKey,
        AppearancePartKind.TopBar => TopBarPartKey,
        _ => CardsPartKey
    };

    public static string GetPartTitle(AppearancePartKind part) => part switch
    {
        AppearancePartKind.DesktopCards => "桌面卡片",
        AppearancePartKind.Launcher => "冰蓝总览卡",
        AppearancePartKind.Dock => "冰蓝 Dock",
        AppearancePartKind.TopBar => "顶部信息条",
        _ => "桌面卡片"
    };

    public static bool TryParsePartKey(string? key, out AppearancePartKind part)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            part = default;
            return false;
        }

        switch (key.Trim())
        {
            case var s when string.Equals(s, CardsPartKey, StringComparison.OrdinalIgnoreCase):
                part = AppearancePartKind.DesktopCards;
                return true;
            case var s when string.Equals(s, LauncherPartKey, StringComparison.OrdinalIgnoreCase):
                part = AppearancePartKind.Launcher;
                return true;
            case var s when string.Equals(s, DockPartKey, StringComparison.OrdinalIgnoreCase):
                part = AppearancePartKind.Dock;
                return true;
            case var s when string.Equals(s, TopBarPartKey, StringComparison.OrdinalIgnoreCase):
                part = AppearancePartKind.TopBar;
                return true;
            default:
                part = default;
                return false;
        }
    }

    /// <summary>
    /// Evaluates the status of the Desktop Cards row based on how many cards use an independent look.
    /// </summary>
    public static AppearancePartStatus EvaluateDesktopCardsPart(int customCardCount)
    {
        var count = Math.Max(0, customCardCount);
        var hasCustom = count > 0;
        return new AppearancePartStatus(
            AppearancePartKind.DesktopCards,
            IsCustomized: hasCustom,
            StatusText: hasCustom ? $"{count} 张卡片使用独立外观" : AllCardsFollowGlobalText,
            CanRestoreFollow: hasCustom);
    }

    /// <summary>
    /// One-line summary header shown on LauncherPage, DockPage, and TopBarPage.
    /// </summary>
    public static string FormatPageSummary(bool followGlobal) =>
        followGlobal ? $"外观：{FollowGlobalText}" : $"外观：{CustomizedText}";

    /// <summary>
    /// Label of the Desktop Cards row's jump button.
    /// </summary>
    public static string FormatViewCardsButtonLabel(int customCardCount) =>
        customCardCount > 0 ? "查看使用独立外观的卡片 ›" : "前往桌面卡片页 ›";
}
