using BingLan.Core.Services;

internal static class PerformanceDemandTests
{
    internal static void DemandTransitions()
    {
        Check(PerformanceSamplingRules.ResolveMode(false, false) == PerformanceSamplingMode.Normal,
            "有可见消费者且未进入游戏模式时维持正常采样");
        Check(PerformanceSamplingRules.ResolveMode(false, true) == PerformanceSamplingMode.Reduced,
            "所有消费者隐藏后保留低频基线，避免反复初始化采样器");
        Check(PerformanceSamplingRules.ResolveMode(false, false, energySaving: true) == PerformanceSamplingMode.Reduced,
            "节能状态下可见指标降频");
        Check(PerformanceSamplingRules.ResolveMode(true, false) == PerformanceSamplingMode.Reduced,
            "手动或全屏自动开启的游戏模式都应降频，包括另一屏仍显示读数时");
        Check(PerformanceSamplingRules.ResolveInterval(PerformanceSamplingMode.Normal) == TimeSpan.FromSeconds(1),
            "正常模式间隔保持一秒");
        Check(PerformanceSamplingRules.ResolveInterval(PerformanceSamplingMode.Reduced) == TimeSpan.FromSeconds(15),
            "低频采样继续独立计时");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
