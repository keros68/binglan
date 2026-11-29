using BingLan.Core.Models;

namespace BingLan.SmokeTests;

internal static class AppearancePartLookRulesTests
{
    public static void Run()
    {
        // 1. 固定四行顺序与元数据
        var parts = AppearancePartLookRules.Parts;
        Check(parts.Count == 4, $"「各部分外观」应固定为 4 行，实际 {parts.Count} 行");
        Check(parts.Select(p => (p.Kind, p.Key, p.Title)).SequenceEqual([
                (AppearancePartKind.DesktopCards, AppearancePartLookRules.CardsPartKey, "桌面卡片"),
                (AppearancePartKind.Launcher, AppearancePartLookRules.LauncherPartKey, "冰蓝总览卡"),
                (AppearancePartKind.Dock, AppearancePartLookRules.DockPartKey, "冰蓝 Dock"),
                (AppearancePartKind.TopBar, AppearancePartLookRules.TopBarPartKey, "顶部信息条")
            ]),
            "「各部分外观」四行顺序、键名或标题不匹配");

        foreach (var part in parts)
        {
            Check(AppearancePartLookRules.GetPartKey(part.Kind) == part.Key,
                $"GetPartKey({part.Kind}) 应返回 {part.Key}");
            Check(AppearancePartLookRules.GetPartTitle(part.Kind) == part.Title,
                $"GetPartTitle({part.Kind}) 应返回 {part.Title}");
            Check(AppearancePartLookRules.TryParsePartKey(part.Key, out var parsed) && parsed == part.Kind,
                $"TryParsePartKey({part.Key}) 应解析为 {part.Kind}");
            Check(AppearancePartLookRules.TryParsePartKey(part.Key.ToLowerInvariant(), out var lowerParsed) && lowerParsed == part.Kind,
                $"TryParsePartKey 应忽略大小写：{part.Key}");
        }
        Check(!AppearancePartLookRules.TryParsePartKey(null, out _)
                && !AppearancePartLookRules.TryParsePartKey("", out _)
                && !AppearancePartLookRules.TryParsePartKey("Unknown", out _),
            "空值或未知键不得解析为有效部分");

        // 2. 桌面卡片行状态（全部跟随全局 / N 张卡片使用独立外观）
        var cardsAllFollow = AppearancePartLookRules.EvaluateDesktopCardsPart(0);
        Check(!cardsAllFollow.IsCustomized
                && cardsAllFollow.StatusText == "全部跟随全局"
                && !cardsAllFollow.CanRestoreFollow,
            "0 张卡片独立外观时应显示“全部跟随全局”且禁用恢复跟随");

        var cardsNegative = AppearancePartLookRules.EvaluateDesktopCardsPart(-3);
        Check(!cardsNegative.IsCustomized
                && cardsNegative.StatusText == "全部跟随全局"
                && !cardsNegative.CanRestoreFollow,
            "负数卡片计数应钳制为 0");

        var cardsSomeCustom = AppearancePartLookRules.EvaluateDesktopCardsPart(2);
        Check(cardsSomeCustom.IsCustomized
                && cardsSomeCustom.StatusText == "2 张卡片使用独立外观"
                && cardsSomeCustom.CanRestoreFollow,
            "N 张卡片独立外观时应显示“N 张卡片使用独立外观”且启用恢复跟随");

        // 3. 摘要文案与按钮文案
        Check(AppearancePartLookRules.FormatPageSummary(followGlobal: true) == "外观：跟随全局",
            "跟随全局页内摘要应为“外观：跟随全局”");
        Check(AppearancePartLookRules.FormatPageSummary(followGlobal: false) == "外观：已自定义",
            "已自定义页内摘要应为“外观：已自定义”");
        Check(AppearancePartLookRules.FormatViewCardsButtonLabel(0) == "前往桌面卡片页 ›"
                && AppearancePartLookRules.FormatViewCardsButtonLabel(1) == "查看使用独立外观的卡片 ›",
            "桌面卡片行跳转按钮文案应随自定义卡片数量变化");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
