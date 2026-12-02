using System.Text.Json;
using BingLan.Core.Models;

/// <summary>卡片定时自动隐藏：延迟钳制、到期判定与剪贴板卡状态字段持久化。</summary>
internal static class WidgetAutoHideTests
{
    internal static void RunAll()
    {
        TestClamp();
        TestIsDue();
        TestStateDefaultsAndClamp();
        TestPersistenceRoundTrip();
        TestLegacyJsonDefaults();
    }

    private static void TestClamp()
    {
        Check(WidgetAutoHideRules.ClampMinutes(-5) == 0, "负数应钳制为 0");
        Check(WidgetAutoHideRules.ClampMinutes(0) == 0, "0 保持 0（禁用）");
        Check(WidgetAutoHideRules.ClampMinutes(180) == 180, "180 保持 180");
        Check(WidgetAutoHideRules.ClampMinutes(99999) == WidgetAutoHideRules.MaximumMinutes,
            "超大值应钳制为上限");
    }

    private static void TestIsDue()
    {
        const long t0 = 1_000_000;
        Check(!WidgetAutoHideRules.IsDue(0, t0, t0 + 10_000_000), "0 分钟永不到期");
        Check(!WidgetAutoHideRules.IsDue(180, t0, t0 + 179 * 60_000), "未满 180 分钟不到期");
        Check(WidgetAutoHideRules.IsDue(180, t0, t0 + 180 * 60_000), "满 180 分钟到期");
        Check(WidgetAutoHideRules.IsDue(1, t0, t0 + 61_000), "1 分钟后到期");
    }

    private static void TestStateDefaultsAndClamp()
    {
        var clipboard = new ClipboardWidgetState();
        Check(!clipboard.IsHidden && clipboard.AutoHideMinutes == 0, "剪贴板卡默认不隐藏、不自动隐藏");
        clipboard.AutoHideMinutes = 99999;
        Check(clipboard.AutoHideMinutes == WidgetAutoHideRules.MaximumMinutes, "剪贴板卡延迟应被钳制");
        clipboard.AutoHideMinutes = -3;
        Check(clipboard.AutoHideMinutes == 0, "剪贴板卡负延迟应钳制为 0");
    }

    private static void TestPersistenceRoundTrip()
    {
        var state = new AppState();
        state.ClipboardWidgets.Add(new ClipboardWidgetState { IsHidden = true, AutoHideMinutes = 180 });

        var json = JsonSerializer.Serialize(state);
        var parsed = JsonSerializer.Deserialize<AppState>(json)!;
        Check(parsed.ClipboardWidgets[0].IsHidden, "剪贴板卡 IsHidden 应往返保留");
        Check(parsed.ClipboardWidgets[0].AutoHideMinutes == 180, "剪贴板卡 AutoHideMinutes 应往返保留");
    }

    private static void TestLegacyJsonDefaults()
    {
        // Older state files carry no clipboard card at all; the list must default to empty.
        const string legacy = """{ "TodoWidgets": [ { "Title": "旧待办" } ] }""";
        var parsed = JsonSerializer.Deserialize<AppState>(legacy)!;
        Check(parsed.ClipboardWidgets.Count == 0, "旧文件剪贴板卡列表应默认为空（迁移时补卡）");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("自动隐藏测试失败：" + message);
        }
    }
}
