namespace BingLan.Core.Models;

public enum OnboardingStep
{
    Style = 0,
    Personal = 1,
    StarterApps = 2,
    Ready = 3
}

public enum OnboardingCloseAction
{
    AllowClose,
    PromptContinueOrExit
}

/// <summary>
/// Pure state rules for the mandatory first-run onboarding guide:
/// step labels, mode-to-preset alignment, initial desktop deferral, and close gating.
/// </summary>
public static class OnboardingFlowRules
{
    public const DesktopMode DefaultDesktopMode = DesktopMode.AppleStyle;
    public const GlassMode DefaultGlassMode = GlassMode.Light;
    public const int TotalSteps = 4;

    public static IReadOnlyList<OnboardingStep> Steps { get; } =
    [
        OnboardingStep.Style,
        OnboardingStep.Personal,
        OnboardingStep.StarterApps,
        OnboardingStep.Ready
    ];

    /// <summary>
    /// On a fresh install where onboarding has not been completed, desktop surfaces stay
    /// deferred until the user finishes the guide so the first screen is clean and focused.
    /// </summary>
    public static bool ShouldBlockInitialDesktopSurfaces(bool showOnboarding, bool onboardingCompleted) =>
        showOnboarding && !onboardingCompleted;

    // A fresh portable copy can offer startup; an existing Windows choice is retained.
    public static bool? InitialStartupEnabled(
        bool isMandatory, bool isInstalled, bool? current, bool hasExistingChoice = false) =>
        current.HasValue && isMandatory && !isInstalled && !hasExistingChoice ? true : current;

    /// <summary>
    /// Dock starter apps are only offered when the chosen desktop mode displays the Dock.
    /// </summary>
    public static bool IncludesDockStarterApps(DesktopMode mode) =>
        mode != DesktopMode.WindowsNative;

    /// <summary>
    /// Aligns the initial layout preset with the chosen desktop mode so step 1 and step 4
    /// never contradict each other.
    /// </summary>
    public static DesktopLayoutPreset RecommendedPresetForMode(DesktopMode mode) => mode switch
    {
        DesktopMode.AppleStyle => DesktopLayoutPreset.TransparentApple,
        DesktopMode.IceBlueHybrid => DesktopLayoutPreset.QuietInformation,
        _ => DesktopLayoutPreset.QuietInformation
    };

    public static string GetStepTitle(OnboardingStep step, DesktopMode mode) => step switch
    {
        OnboardingStep.Style => "选择桌面风格",
        OnboardingStep.Personal => "称呼、天气与桌面",
        OnboardingStep.StarterApps => IncludesDockStarterApps(mode) ? "常用应用与启动" : "常用目录与启动",
        OnboardingStep.Ready => "30 秒上手须知",
        _ => "欢迎使用冰蓝桌面"
    };

    public static string GetShortStepLabel(OnboardingStep step) => step switch
    {
        OnboardingStep.Style => "选风格",
        OnboardingStep.Personal => "个性化",
        OnboardingStep.StarterApps => "常用入口",
        OnboardingStep.Ready => "上手须知",
        _ => string.Empty
    };

    public static string GetModeTipForReadyStep(DesktopMode mode) => mode switch
    {
        DesktopMode.AppleStyle => "按 Win 键可随时打开开始菜单；退出软件自动恢复系统任务栏与桌面图标。",
        DesktopMode.IceBlueHybrid => "Dock 悬浮在透明任务栏上方；退出软件自动恢复系统任务栏与桌面图标。",
        _ => "所有卡片只记录路径不移动原文件；退出软件自动恢复原生桌面图标。"
    };

    public static OnboardingCloseAction EvaluateCloseAttempt(
        bool isMandatory,
        bool isCompleted,
        bool isConfirmedExit) =>
        !isMandatory || isCompleted || isConfirmedExit
            ? OnboardingCloseAction.AllowClose
            : OnboardingCloseAction.PromptContinueOrExit;

    public static bool ShouldMarkCompleted(bool completedThroughFinish) =>
        completedThroughFinish;

    /// <summary>
    /// The first-run guide applies every choice; a replay applies only the choices the user
    /// changed, so finishing it with the defaults leaves an existing desktop as it was.
    /// </summary>
    public static bool ShouldApplyChoice<T>(bool isMandatory, T selected, T initial) where T : struct, Enum =>
        isMandatory || !EqualityComparer<T>.Default.Equals(selected, initial);
}
