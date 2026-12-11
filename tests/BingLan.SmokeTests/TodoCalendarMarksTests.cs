using BingLan.Core.Models;

namespace BingLan.SmokeTests;

/// <summary>Dots on the time card's calendar tiles: which days carry to-dos and which are overdue.</summary>
internal static class TodoCalendarMarksTests
{
    public static void Run()
    {
        var today = new DateTime(2026, 12, 11);
        var first = new TodoWidgetState
        {
            Items =
            [
                new TodoItemState { Text = "写周报", Kind = TodoItemKind.Todo, Date = today },
                new TodoItemState { Text = "交材料", Kind = TodoItemKind.Todo, Date = today.AddDays(-5), DeadlineDate = today.AddDays(-2) },
                new TodoItemState { Text = "已完成", Kind = TodoItemKind.Todo, Date = today.AddDays(1), IsCompleted = true },
                new TodoItemState { Text = "  ", Kind = TodoItemKind.Todo, Date = today.AddDays(2) },
                new TodoItemState { Text = "范围外", Kind = TodoItemKind.Todo, Date = today.AddDays(60) }
            ]
        };
        var second = new TodoWidgetState
        {
            Items =
            [
                new TodoItemState { Text = "例会", Kind = TodoItemKind.Event, Date = today.AddDays(3) },
                new TodoItemState { Text = "春节", Kind = TodoItemKind.Countdown, DeadlineDate = today.AddDays(4) },
                new TodoItemState { Text = "同一天", Kind = TodoItemKind.Todo, Date = today.AddDays(-2) }
            ]
        };

        var marks = TodoCalendarRules.Summarize([first, second], today, today.AddDays(-10), today.AddDays(20));

        Check(marks.HasMark(today, out var todayLate) && !todayLate, "今天的待办点普通圆点");
        Check(marks.HasMark(today.AddDays(-2), out var late) && late, "过了截止日的待办点过期圆点，同一天的普通待办不覆盖它");
        Check(marks.Overdue == 1, "只有过了截止日的未完成待办算过期");
        Check(!marks.HasMark(today.AddDays(1), out _), "已完成的待办不点");
        Check(!marks.HasMark(today.AddDays(2), out _), "空白条目不点");
        Check(!marks.HasMark(today.AddDays(60), out _), "范围外的日子不点");
        Check(marks.HasMark(today.AddDays(3), out _) && marks.HasMark(today.AddDays(4), out _),
            "事件点在它的日子，倒数日点在目标日，跨多张待办卡汇总");
        Check(marks.OpenToday >= 1, "今天未完成的待办数与顶栏同一口径");
        Check(TodoCalendarRules.Summarize([], today, today, today).Days.Count == 0, "没有待办卡时没有圆点");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
