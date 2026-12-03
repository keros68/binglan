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
        TestFullHidePriorityBlocksSuppression();
        TestTemporaryNativeDesktopOverride();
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

    private static void TestFullHidePriorityBlocksSuppression()
    {
        // TASKBAR-13 优先级：任务栏完全隐藏配置开启/运行中/待恢复期间，始终禁止隐藏顶栏。
        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: false,
                fullHideBlocked: true,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "任务栏完全隐藏受阻期间即使桌面图标可见也不得隐藏顶栏");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: true,
                fullHideBlocked: true,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "开启任务栏完全隐藏时应立即解除已有的桌面图标顶栏抑制");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: true,
                fullHideBlocked: true,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "任务栏完全隐藏受阻期间遇到 Unknown 也必须立即解除抑制");

        // 未受阻且开关打开时正常生效；开关关闭时始终不抑制。
        Assert(TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: false,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "未受任务栏完全隐藏阻塞且图标可见时应抑制顶栏");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: false,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "关闭联动开关后应立即解除顶栏抑制");
    }

    private static void TestTemporaryNativeDesktopOverride()
    {
        // 清爽桌面临时查看原生桌面图标期间，不得触发顶栏隐藏导致工作区抖动。
        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: false,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: true,
                consecutiveUnknownCount: 0),
            "临时查看原生桌面期间即使图标可见也不应隐藏顶栏");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Visible,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: true,
                consecutiveUnknownCount: 0),
            "临时查看原生桌面激活时应覆写解除抑制");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Hidden,
                previousSuppressed: false,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "退出临时查看且图标恢复隐藏后应保持显示顶栏");
    }

    private static void TestUnknownTriStateHoldAndFailOpen()
    {
        // 之前已抑制时，短暂 Unknown（consecutiveUnknownCount < 2）保持原状态；达到阈值后 fail-open 恢复顶栏。
        Assert(TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 0),
            "第 0 次 Unknown 计数下应保持先前抑制状态");

        Assert(TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 1),
            "单次瞬态 Unknown（< 2）应保持先前抑制状态避免闪烁");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: TopBarVisibilityRules.UnknownFailOpenThreshold),
            "连续 Unknown 达到阈值（2）后应 fail-open 解除抑制，防止 Explorer 重启后顶栏永久消失");

        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: true,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 10),
            "连续 Unknown 超过阈值应继续保持 fail-open");

        // 之前未抑制时，Unknown 永不误隐藏顶栏。
        Assert(!TopBarVisibilityRules.ResolveDesktopIconsSuppression(
                hideWhenDesktopIconsVisible: true,
                observedVisibility: DesktopIconsVisibility.Unknown,
                previousSuppressed: false,
                fullHideBlocked: false,
                temporaryNativeDesktopActive: false,
                consecutiveUnknownCount: 1),
            "先前未抑制时遇到 Unknown 不得隐藏顶栏");

        // 模拟 Explorer 重启的连续观测序列：Visible -> Unknown(1) -> Unknown(2) -> Visible -> Hidden。
        var suppressed = false;
        var unknownCount = 0;

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Visible, unknownCount);
        suppressed = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            true, DesktopIconsVisibility.Visible, suppressed, false, false, unknownCount);
        Assert(unknownCount == 0 && suppressed, "首次观测 Visible 应抑制顶栏");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Unknown, unknownCount);
        suppressed = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            true, DesktopIconsVisibility.Unknown, suppressed, false, false, unknownCount);
        Assert(unknownCount == 1 && suppressed, "首次 Unknown 应保持抑制状态");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Unknown, unknownCount);
        suppressed = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            true, DesktopIconsVisibility.Unknown, suppressed, false, false, unknownCount);
        Assert(unknownCount == 2 && !suppressed, "第二次连续 Unknown 应 fail-open 恢复顶栏");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Visible, unknownCount);
        suppressed = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            true, DesktopIconsVisibility.Visible, suppressed, false, false, unknownCount);
        Assert(unknownCount == 0 && suppressed, "Explorer 恢复并观测到 Visible 后应重置计数并恢复联动");

        unknownCount = TopBarVisibilityRules.NextConsecutiveUnknownCount(DesktopIconsVisibility.Hidden, unknownCount);
        suppressed = TopBarVisibilityRules.ResolveDesktopIconsSuppression(
            true, DesktopIconsVisibility.Hidden, suppressed, false, false, unknownCount);
        Assert(unknownCount == 0 && !suppressed, "观测到 Hidden 后应解除抑制");
    }
}
