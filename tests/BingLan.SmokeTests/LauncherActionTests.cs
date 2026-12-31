using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

public static class LauncherActionTests
{
    public static void Run()
    {
        static void Check(bool value) { if (!value) throw new InvalidOperationException("总览快捷操作规则错误"); }
        Check(LauncherActionRules.Parse("冰蓝设置")?.Kind == LauncherActionKind.Settings);
        Check(LauncherActionRules.Parse("设置 透明")?.Query == "透明");
        Check(LauncherActionRules.Parse(" /设置  圆角 ")?.Query == "圆角");
        Check(LauncherActionRules.Parse("/SETTINGS Dock")?.Query == "Dock");
        Check(LauncherActionRules.Parse("timer 10")?.Seconds == 600);
        Check(LauncherActionRules.Parse("计时 10 分钟")?.Seconds == 600);
        Check(LauncherActionRules.Parse("倒计时 1440分钟")?.Seconds == 86400);
        foreach (var invalid in new[] { "设置", "timer", "timer 0", "timer -1", "timer 1.5", "timer 1441", "timer 10; exit", "我的计时 10", "冰蓝设置文件.txt" })
            Check(LauncherActionRules.Parse(invalid) is null);
        var now = DateTimeOffset.UtcNow;
        var timer = new FocusAssistantState { CountdownTaskName = "保留" };
        var previous = timer.CountdownSeconds;
        Check(!LauncherActionRules.TryStartCountdown(timer, 600, now) && timer.CountdownSeconds == previous);
        timer.CountdownTaskName = string.Empty;
        timer.CountdownLoop = true;
        Check(!LauncherActionRules.TryStartCountdown(timer, 600, now) && !timer.CountdownRunning);
        timer.CountdownLoop = false;
        Check(!LauncherActionRules.TryStartCountdown(timer, 0, now));
        Check(LauncherActionRules.TryStartCountdown(timer, 600, now)
            && timer.CountdownRunning && timer.CountdownEndsAt == now.AddMinutes(10));
        Check(!LauncherActionRules.TryStartCountdown(timer, 1200, now) && timer.CountdownSeconds == 600);
        var state = new FocusAssistantState();
        Check(LauncherActionRules.CanStartCountdown(state));
        state.CountdownRunning = true;
        Check(!LauncherActionRules.CanStartCountdown(state));
        state.CountdownRunning = false;
        state.CountdownRemainingSeconds--;
        Check(!LauncherActionRules.CanStartCountdown(state));
        state.CountdownRemainingSeconds = 0;
        state.PhaseRemainingSeconds--;
        Check(!LauncherActionRules.CanStartCountdown(state));
        state.PhaseRunning = true;
        Check(!LauncherActionRules.CanStartCountdown(state));
    }
}
