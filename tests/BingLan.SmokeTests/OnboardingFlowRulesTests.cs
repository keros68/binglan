using BingLan.Core.Models;

namespace BingLan.SmokeTests;

internal static class OnboardingFlowRulesTests
{
    public static void Run()
    {
        Check(OnboardingFlowRules.DefaultDesktopMode == DesktopMode.AppleStyle,
            "强制新人引导第 1 步默认桌面风格应为苹果式");
        Check(OnboardingFlowRules.DefaultGlassMode == GlassMode.Light,
            "强制新人引导默认卡片材质应为浅色玻璃");
        Check(OnboardingFlowRules.TotalSteps == 4 && OnboardingFlowRules.Steps.Count == 4,
            "强制新人引导应为 4 步流程");

        // Fresh install blocks initial desktop clutter; completed or no-onboarding starts desktop right away.
        Check(OnboardingFlowRules.ShouldBlockInitialDesktopSurfaces(showOnboarding: true, onboardingCompleted: false),
            "全新安装未完成引导时应先展示引导、延后铺开桌面");
        Check(!OnboardingFlowRules.ShouldBlockInitialDesktopSurfaces(showOnboarding: true, onboardingCompleted: true),
            "已完成引导的老用户升级后不应被引导阻塞桌面启动");
        Check(!OnboardingFlowRules.ShouldBlockInitialDesktopSurfaces(showOnboarding: false, onboardingCompleted: false),
            "关闭引导的隔离/测试运行不应阻塞桌面启动");

        foreach (var current in new bool?[] { true, false, null })
        {
            Check(OnboardingFlowRules.InitialStartupEnabled(true, true, current) == current,
                "安装版首次引导应保留自启设置，无法读取时不推断");
            Check(OnboardingFlowRules.InitialStartupEnabled(false, false, current) == current,
                "重开引导应保留自启设置");
            Check(OnboardingFlowRules.InitialStartupEnabled(true, false, current, hasExistingChoice: true) == current,
                "免安装版首次引导应保留已有的自启选择，包括系统禁用状态");
        }
        Check(OnboardingFlowRules.InitialStartupEnabled(true, false, false) == true
                && OnboardingFlowRules.InitialStartupEnabled(true, false, null) is null,
            "免安装版首次引导仅在可读取时默认勾选自启");

        // Mode-to-preset & Dock app step consistency (zero contradiction).
        Check(OnboardingFlowRules.IncludesDockStarterApps(DesktopMode.AppleStyle)
                && OnboardingFlowRules.IncludesDockStarterApps(DesktopMode.IceBlueHybrid)
                && !OnboardingFlowRules.IncludesDockStarterApps(DesktopMode.WindowsNative),
            "仅在启用 Dock 的桌面风格下展示常用应用固定列表");
        Check(OnboardingFlowRules.RecommendedPresetForMode(DesktopMode.AppleStyle) == DesktopLayoutPreset.TransparentApple,
            "苹果式风格应自动对齐通透苹果桌面布局");
        Check(OnboardingFlowRules.RecommendedPresetForMode(DesktopMode.IceBlueHybrid) == DesktopLayoutPreset.QuietInformation,
            "冰蓝混合风格应自动对齐静谧信息层布局");
        Check(OnboardingFlowRules.RecommendedPresetForMode(DesktopMode.WindowsNative) == DesktopLayoutPreset.QuietInformation,
            "Windows 原生风格应自动对齐静谧信息层布局");

        // Ready step tip mentions Win key for Apple mode.
        Check(OnboardingFlowRules.GetModeTipForReadyStep(DesktopMode.AppleStyle).Contains("Win"),
            "苹果式上手须知必须明确提示按 Win 键唤出开始菜单");

        // Mandatory close gate: cannot skip silently, only allows close on completion or explicit app exit.
        Check(OnboardingFlowRules.EvaluateCloseAttempt(isMandatory: true, isCompleted: false, isConfirmedExit: false)
                == OnboardingCloseAction.PromptContinueOrExit,
            "强制引导未完成时点击关闭必须拦截并提示继续或退出");
        Check(OnboardingFlowRules.EvaluateCloseAttempt(isMandatory: true, isCompleted: true, isConfirmedExit: false)
                == OnboardingCloseAction.AllowClose,
            "正常完成后应允许关闭引导窗口");
        Check(OnboardingFlowRules.EvaluateCloseAttempt(isMandatory: true, isCompleted: false, isConfirmedExit: true)
                == OnboardingCloseAction.AllowClose,
            "用户确认退出应用时应允许关闭并不锁死");
        Check(OnboardingFlowRules.EvaluateCloseAttempt(isMandatory: false, isCompleted: false, isConfirmedExit: false)
                == OnboardingCloseAction.AllowClose,
            "设置中心重开引导为非强制模式，允许直接取消关闭");

        Check(OnboardingFlowRules.ShouldMarkCompleted(completedThroughFinish: true)
                && !OnboardingFlowRules.ShouldMarkCompleted(completedThroughFinish: false),
            "只有完成引导最后一步才可标记 OnboardingCompleted");

        Check(OnboardingFlowRules.ShouldApplyChoice(isMandatory: true, DesktopMode.AppleStyle, DesktopMode.AppleStyle),
            "首次引导即使保持默认也应应用所选方案");
        Check(!OnboardingFlowRules.ShouldApplyChoice(isMandatory: false, DesktopMode.IceBlueHybrid, DesktopMode.IceBlueHybrid)
                && !OnboardingFlowRules.ShouldApplyChoice(isMandatory: false, GlassMode.Dark, GlassMode.Dark),
            "重新运行引导时未改动的方案与材质不应覆盖现有配置");
        Check(OnboardingFlowRules.ShouldApplyChoice(isMandatory: false, DesktopMode.WindowsNative, DesktopMode.AppleStyle),
            "重新运行引导时改选的方案应被应用");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
