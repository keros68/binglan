using BingLan.Core.Models;
using BingLan.Core.TopBar;

namespace BingLan.SmokeTests;

public static class TopBarActivityTests
{
    public static void Run()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var now = new DateTimeOffset(2026, 12, 30, 23, 59, 35, TimeSpan.FromHours(8));
        var focus = new FocusAssistantState
        {
            CountdownRunning = true, CountdownEndsAt = now.AddSeconds(72),
            PhaseRunning = true, PhaseEndsAt = now.AddSeconds(35)
        };
        var hint = new TopBarActivity(TopBarActivityKind.Volume, 31);
        TopBarActivity At(int seconds, long remaining = 0, bool quiet = false) =>
            TopBarActivity.Resolve(focus, now.AddSeconds(seconds), 4, hint, remaining, quiet);
        Check(At(0, 1) == hint && hint.NeedsSeconds, "临时反馈优先，到期后自动恢复");
        Check(At(0, 1, true) == default && At(0, 0, true) == default, "免打扰时仅保留日期和时间");
        Check(At(1) == new TopBarActivity(TopBarActivityKind.Phase, 34), "同时运行时优先更早到期的番茄钟");
        Check(At(35) == new TopBarActivity(TopBarActivityKind.Countdown, 37), "跨日后不显示过期的计时");
        Check(At(72) == new TopBarActivity(TopBarActivityKind.Todos, 4) && !At(72).NeedsSeconds,
            "计时到期后回退到待办，不额外刷新秒数");
        focus.CountdownRunning = focus.PhaseRunning = false;
        Check(At(5).Kind == TopBarActivityKind.Todos, "已暂停计时不能掩盖待办");
        Check(TopBarActivity.Resolve(null, now, 0, hint, -1, false) == default, "关闭计时卡且无待办时显示日期");
        Check(TopBarRules.EffectiveClockStyle(new TopBarState()) != TopBarClockStyle.Activity,
            "默认顶栏不得改变原有布局");
    }
}
