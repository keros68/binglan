using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

/// <summary>
/// Rules for multi-reason top bar suppression and hiding the top bar when Windows desktop icons are visible.
/// </summary>
public static class TopBarVisibilityTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Run()
    {
        TestSuppressionReasonStacking();
        TestDesktopIconsAndTaskbarRecovery();
        TestUnknownTriStateHoldAndFailOpen();
    }

    private static void TestSuppressionReasonStacking()
    {
        Assert((int)DesktopIconsVisibility.Unknown == 0
            && (int)DesktopIconsVisibility.Visible == 1
            && (int)DesktopIconsVisibility.Hidden == 2,
            "桌面图标可见性三态枚举值应稳定");
        Assert(TopBarSuppressionReason.None == 0
            && (int)TopBarSuppressionReason.GameMode == 1
            && (int)TopBarSuppressionReason.DesktopIconsVisible == 2,
            "顶栏抑制原因位标志应互不重叠");

        var reasons = TopBarSuppressionReason.None;
        Assert(!TopBarVisibilityRules.IsSuppressed(reasons), "初始不应处于抑制状态");
        Assert(!TopBarVisibilityRules.IsSuppressedBy(reasons, TopBarSuppressionReason.None),
            "None 不应被视为有效抑制原因");
        Assert(!TopBarVisibilityRules.IsSuppressedBy(reasons, TopBarSuppressionReason.GameMode)
            && !TopBarVisibilityRules.IsSuppressedBy(reasons, TopBarSuppressionReason.DesktopIconsVisible),
            "初始各单独原因均应为未激活");

        // 1. 桌面图标可见先触发抑制：None -> DesktopIconsVisible（有效状态变化，需 Apply）。
        var afterDesktop = TopBarVisibilityRules.UpdateSuppression(
            reasons, TopBarSuppressionReason.DesktopIconsVisible, suppressed: true);
        Assert(TopBarVisibilityRules.DidEffectiveSuppressionChange(reasons, afterDesktop),
            "从无抑制到桌面图标抑制应触发一次状态切换");
        Assert(TopBarVisibilityRules.IsSuppressed(afterDesktop)
            && TopBarVisibilityRules.IsSuppressedBy(afterDesktop, TopBarSuppressionReason.DesktopIconsVisible)
            && !TopBarVisibilityRules.IsSuppressedBy(afterDesktop, TopBarSuppressionReason.GameMode),
            "应仅记录桌面图标抑制原因，避免免打扰漏登记");

        // 2. 叠加游戏模式：DesktopIconsVisible -> GameMode | DesktopIconsVisible（已抑制，不重复 Apply）。
        var stacked = TopBarVisibilityRules.UpdateSuppression(
            afterDesktop, TopBarSuppressionReason.GameMode, suppressed: true);
        Assert(!TopBarVisibilityRules.DidEffectiveSuppressionChange(afterDesktop, stacked),
            "已有抑制原因时叠加第二个原因不应触发冗余 Apply");
        Assert(TopBarVisibilityRules.IsSuppressed(stacked)
            && TopBarVisibilityRules.IsSuppressedBy(stacked, TopBarSuppressionReason.GameMode)
            && TopBarVisibilityRules.IsSuppressedBy(stacked, TopBarSuppressionReason.DesktopIconsVisible),
            "游戏模式与桌面图标抑制应可同时叠加");

        // 3. 游戏中用户隐藏桌面图标：解除桌面图标原因，但游戏模式仍保持顶栏抑制。
        var onlyGame = TopBarVisibilityRules.UpdateSuppression(
            stacked, TopBarSuppressionReason.DesktopIconsVisible, suppressed: false);
        Assert(!TopBarVisibilityRules.DidEffectiveSuppressionChange(stacked, onlyGame),
            "仅清除其中一个叠加原因时有效抑制状态不变");
        Assert(TopBarVisibilityRules.IsSuppressed(onlyGame)
            && TopBarVisibilityRules.IsSuppressedBy(onlyGame, TopBarSuppressionReason.GameMode)
            && !TopBarVisibilityRules.IsSuppressedBy(onlyGame, TopBarSuppressionReason.DesktopIconsVisible),
            "隐藏桌面图标后游戏模式抑制仍须生效");

        // 4. 退出游戏模式：GameMode -> None（恢复顶栏，触发一次 Apply）。
        var cleared = TopBarVisibilityRules.UpdateSuppression(
            onlyGame, TopBarSuppressionReason.GameMode, suppressed: false);
        Assert(TopBarVisibilityRules.DidEffectiveSuppressionChange(onlyGame, cleared),
            "最后一个抑制原因清除时应触发恢复");
        Assert(!TopBarVisibilityRules.IsSuppressed(cleared) && cleared == TopBarSuppressionReason.None,
            "全部原因清除后应回到 None");

        // 5. 反向顺序：先游戏模式再桌面图标，退出游戏模式后因桌面图标可见仍保持隐藏。
        var gameFirst = TopBarVisibilityRules.UpdateSuppression(
            TopBarSuppressionReason.None, TopBarSuppressionReason.GameMode, suppressed: true);
        var gamePlusDesktop = TopBarVisibilityRules.UpdateSuppression(
            gameFirst, TopBarSuppressionReason.DesktopIconsVisible, suppressed: true);
        var desktopOnly = TopBarVisibilityRules.UpdateSuppression(
            gamePlusDesktop, TopBarSuppressionReason.GameMode, suppressed: false);
        Assert(!TopBarVisibilityRules.DidEffectiveSuppressionChange(gamePlusDesktop, desktopOnly)
            && TopBarVisibilityRules.IsSuppressed(desktopOnly)
            && TopBarVisibilityRules.IsSuppressedBy(desktopOnly, TopBarSuppressionReason.DesktopIconsVisible)
            && !TopBarVisibilityRules.IsSuppressedBy(desktopOnly, TopBarSuppressionReason.GameMode),
            "退出游戏模式后若桌面图标仍可见，应继续保持桌面图标抑制");

        // 6. 幂等性与 None 保护。
        Assert(TopBarVisibilityRules.UpdateSuppression(desktopOnly, TopBarSuppressionReason.None, true) == desktopOnly,
            "传入 None 不应改变当前抑制标志");
        Assert(!TopBarVisibilityRules.DidEffectiveSuppressionChange(
            desktopOnly,
            TopBarVisibilityRules.UpdateSuppression(desktopOnly, TopBarSuppressionReason.DesktopIconsVisible, true)),
            "重复写入同一原因不应触发切换");
    }

    private static void TestDesktopIconsAndTaskbarRecovery()
    {
        var requested = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Visible, previouslyRequested: false, consecutiveUnknownCount: 0);
        Assert(requested, "显示桌面图标时应请求隐藏顶栏，双击临时查看也按实际图标状态处理");
        Assert(TopBarVisibilityRules.ResolveDesktopIconsBars(requested, fullHideEnabled: false, restorePending: false)
                == (true, false),
            "普通模式下只收起顶栏");
        Assert(TopBarVisibilityRules.ResolveDesktopIconsBars(requested, fullHideEnabled: true, restorePending: true)
                == (false, true),
            "任务栏完全隐藏时先暂停完全隐藏，恢复完成前保留顶栏");
        Assert(TopBarVisibilityRules.ResolveDesktopIconsBars(requested, fullHideEnabled: false, restorePending: true)
                == (false, false),
            "即使已关闭完全隐藏，恢复失败或仍在重试时也要保留顶栏");
        Assert(TopBarVisibilityRules.ResolveDesktopIconsBars(requested, fullHideEnabled: true, restorePending: false)
                == (true, true),
            "确认恢复后隐藏顶栏，桌面图标可见期间保持暂停完全隐藏");

        var cancelled = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Hidden, requested, 0);
        Assert(!cancelled && TopBarVisibilityRules.ResolveDesktopIconsBars(cancelled, true, true) == (false, false)
            && TopBarVisibilityRules.ResolveDesktopIconsBars(cancelled, true, false) == (false, false),
            "恢复期间再次隐藏图标，恢复完成后也不能收起顶栏或暂停完全隐藏");
        Assert(!TopBarVisibilityRules.ShouldHideForDesktopIcons(false, DesktopIconsVisibility.Visible, requested, 0),
            "关闭联动后立即解除隐藏请求");
    }

    private static void TestUnknownTriStateHoldAndFailOpen()
    {
        // 之前已抑制时，短暂 Unknown（consecutiveUnknownCount < 2）保持原状态；达到阈值后 fail-open 恢复顶栏。
        Assert(TopBarVisibilityRules.ShouldHideForDesktopIcons(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previouslyRequested: true,
                consecutiveUnknownCount: 0),
            "第 0 次 Unknown 计数下应保持先前抑制状态");

        Assert(TopBarVisibilityRules.ShouldHideForDesktopIcons(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previouslyRequested: true,
                consecutiveUnknownCount: 1),
            "单次瞬态 Unknown（< 2）应保持先前抑制状态避免闪烁");

        Assert(!TopBarVisibilityRules.ShouldHideForDesktopIcons(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previouslyRequested: true,
                consecutiveUnknownCount: TopBarVisibilityRules.UnknownFailOpenThreshold),
            "连续 Unknown 达到阈值（2）后应 fail-open 解除抑制，防止 Explorer 重启后顶栏永久消失");

        Assert(!TopBarVisibilityRules.ShouldHideForDesktopIcons(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previouslyRequested: true,
                consecutiveUnknownCount: 10),
            "连续 Unknown 超过阈值应继续保持 fail-open");

        // 之前未抑制时，Unknown 永不误隐藏顶栏。
        Assert(!TopBarVisibilityRules.ShouldHideForDesktopIcons(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previouslyRequested: false,
                consecutiveUnknownCount: 1),
            "先前未抑制时遇到 Unknown 不得隐藏顶栏");

        // 模拟 Explorer 重启的连续观测序列：Visible -> Unknown(1) -> Unknown(2) -> Visible -> Hidden。
        var suppressed = false;
        var unknownCount = 0;

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Visible, unknownCount);
        suppressed = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Visible, suppressed, unknownCount);
        Assert(unknownCount == 0 && suppressed, "首次观测 Visible 应抑制顶栏");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Unknown, unknownCount);
        suppressed = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Unknown, suppressed, unknownCount);
        Assert(unknownCount == 1 && suppressed, "首次 Unknown 应保持抑制状态");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Unknown, unknownCount);
        suppressed = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Unknown, suppressed, unknownCount);
        Assert(unknownCount == 2 && !suppressed, "第二次连续 Unknown 应 fail-open 恢复顶栏");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Visible, unknownCount);
        suppressed = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Visible, suppressed, unknownCount);
        Assert(unknownCount == 0 && suppressed, "Explorer 恢复并观测到 Visible 后应重置计数并恢复联动");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Hidden, unknownCount);
        suppressed = TopBarVisibilityRules.ShouldHideForDesktopIcons(
            true, DesktopIconsVisibility.Hidden, suppressed, unknownCount);
        Assert(unknownCount == 0 && !suppressed, "观测到 Hidden 后应解除抑制");
    }
}
