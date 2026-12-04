using System.Text;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>
/// Builds the plain-text weekly report a to-do card copies to the clipboard. Only
/// checkable to-dos count; events and countdowns are not work items.
/// </summary>
public static class TodoReportRules
{
    private static readonly string[] WeekdayNames = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    public static string BuildWeeklyReport(TodoWidgetState widget, DateTime weekStart)
    {
        var start = weekStart.Date;
        var end = start.AddDays(6);
        var todos = widget.Items
            .Where(item => item.Kind == TodoItemKind.Todo && item.Date is not null && !string.IsNullOrWhiteSpace(item.Text))
            .OrderBy(item => item.Date)
            .ThenBy(item => item.Order)
            .ToList();

        var done = todos.Where(item => item.IsCompleted && InWeek(item, start, end)).ToList();
        var open = todos.Where(item => !item.IsCompleted && InWeek(item, start, end)).ToList();
        var carried = todos.Where(item => !item.IsCompleted && item.Date!.Value.Date < start).ToList();

        var report = new StringBuilder();
        report.AppendLine($"# 周报（{start:yyyy-MM-dd} ~ {end:yyyy-MM-dd}）");
        AppendSection(report, $"已完成（{done.Count}）", done);
        AppendSection(report, $"未完成（{open.Count}）", open);
        if (carried.Count > 0)
        {
            AppendSection(report, $"往期遗留（{carried.Count}）", carried);
        }

        if (done.Count + open.Count + carried.Count == 0)
        {
            report.AppendLine().AppendLine("本周没有待办记录。");
        }

        return report.ToString().TrimEnd();
    }

    private static bool InWeek(TodoItemState item, DateTime start, DateTime end) =>
        item.Date!.Value.Date >= start && item.Date.Value.Date <= end;

    private static void AppendSection(StringBuilder report, string title, List<TodoItemState> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        report.AppendLine().AppendLine($"## {title}");
        foreach (var item in items)
        {
            var date = item.Date!.Value;
            var text = string.Join(' ', item.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            report.AppendLine($"- {date:MM-dd} {WeekdayNames[(int)date.DayOfWeek]} {text}");
        }
    }
}
