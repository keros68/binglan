using System.Globalization;
using System.Text;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

public enum TodoReportRangePreset
{
    ThisWeek,
    LastWeek,
    ThisMonth,
    Last7Days,
    Last30Days
}

public sealed record TodoRangeReport(
    DateTime StartDate,
    DateTime EndDate,
    bool CompletedOnly,
    int CompletedCount,
    int OpenCount,
    string Text)
{
    public int TotalCount => CompletedCount + OpenCount;
}

/// <summary>
/// Builds plain-text/Markdown reports for a to-do card: fixed weekly summaries and
/// custom date-range exports. Only checkable to-dos count; events and countdowns are
/// not work items.
/// </summary>
public static class TodoReportRules
{
    private static readonly string[] WeekdayNames = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
    private static readonly CultureInfo ZhCnCulture = CultureInfo.GetCultureInfo("zh-CN");
    private static readonly string[] ExportDateFormats =
    [
        "yyyy-M-d",
        "yyyy/M/d",
        "yyyy.M.d",
        "yyyy年M月d日"
    ];

    public static bool TryParseExportDate(string? text, out DateTime date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = NormalizeExportDateText(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        if (DateTime.TryParseExact(
                normalized,
                ExportDateFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var exact)
            && exact.Year >= 1990)
        {
            date = exact.Date;
            return true;
        }

        if (DateTime.TryParse(normalized, ZhCnCulture, DateTimeStyles.None, out var parsed)
            && parsed.Year >= 1990)
        {
            date = parsed.Date;
            return true;
        }

        return false;
    }

    private static string NormalizeExportDateText(string text)
    {
        var buffer = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            buffer[i] = ch switch
            {
                >= '\uFF10' and <= '\uFF19' => (char)('0' + (ch - '\uFF10')), // Full-width digits ０-９
                '\u3000' => ' ',                                              // Ideographic space 　
                '\uFF0D' or '\u2014' or '\u2013' or '\u2212' => '-',          // － — – −
                '\uFF0F' or '\u3001' => '/',                                  // ／ 、
                '\uFF0E' or '\u3002' => '.',                                  // ． 。
                _ => ch
            };
        }

        return new string(buffer).Trim();
    }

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

    public static (DateTime Start, DateTime End) NormalizeRange(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        return start <= end ? (start, end) : (end, start);
    }

    public static (DateTime Start, DateTime End) GetPresetRange(
        TodoReportRangePreset preset,
        DateTime today,
        bool weekStartsOnSunday = false)
    {
        var day = today.Date;
        return preset switch
        {
            TodoReportRangePreset.ThisWeek =>
                (WeeklyCalendarRules.WeekStartOf(day, weekStartsOnSunday),
                 WeeklyCalendarRules.WeekStartOf(day, weekStartsOnSunday).AddDays(6)),
            TodoReportRangePreset.LastWeek =>
                (WeeklyCalendarRules.WeekStartOf(day, weekStartsOnSunday).AddDays(-7),
                 WeeklyCalendarRules.WeekStartOf(day, weekStartsOnSunday).AddDays(-1)),
            TodoReportRangePreset.ThisMonth =>
                (new DateTime(day.Year, day.Month, 1),
                 new DateTime(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month))),
            TodoReportRangePreset.Last7Days => (day.AddDays(-6), day),
            TodoReportRangePreset.Last30Days => (day.AddDays(-29), day),
            _ => (day.AddDays(-6), day)
        };
    }

    public static string BuildRangeFileName(DateTime startDate, DateTime endDate, bool completedOnly = true)
    {
        var (start, end) = NormalizeRange(startDate, endDate);
        var prefix = completedOnly ? "已完成待办" : "待办记录";
        return $"{prefix}-{start:yyyy-MM-dd}至{end:yyyy-MM-dd}.md";
    }

    public static string BuildRangeReport(
        TodoWidgetState widget,
        DateTime startDate,
        DateTime endDate,
        bool completedOnly = true) =>
        BuildRangeReportResult(widget, startDate, endDate, completedOnly).Text;

    public static int CountRangeItems(
        TodoWidgetState widget,
        DateTime startDate,
        DateTime endDate,
        bool completedOnly = true) =>
        BuildRangeReportResult(widget, startDate, endDate, completedOnly).TotalCount;

    public static TodoRangeReport BuildRangeReportResult(
        TodoWidgetState widget,
        DateTime startDate,
        DateTime endDate,
        bool completedOnly = true)
    {
        var (start, end) = NormalizeRange(startDate, endDate);
        var todos = (widget.Items ?? [])
            .Where(item => item.Kind == TodoItemKind.Todo && !string.IsNullOrWhiteSpace(item.Text))
            .ToList();

        var done = todos
            .Where(item => item.IsCompleted)
            .Select(item => (Item: item, EffectiveDate: EffectiveCompletedDate(item)))
            .Where(entry => entry.EffectiveDate is { } day && day >= start && day <= end)
            .OrderBy(entry => entry.EffectiveDate!.Value)
            .ThenBy(entry => entry.Item.Order)
            .Select(entry => (entry.Item, Date: entry.EffectiveDate!.Value))
            .ToList();

        var open = completedOnly
            ? new List<(TodoItemState Item, DateTime Date)>()
            : todos
                .Where(item => !item.IsCompleted && item.Date is { } day && day.Date >= start && day.Date <= end)
                .OrderBy(item => item.Date!.Value.Date)
                .ThenBy(item => item.Order)
                .Select(item => (Item: item, Date: item.Date!.Value.Date))
                .ToList();

        var report = new StringBuilder();
        if (completedOnly)
        {
            report.AppendLine($"# 已完成待办（{start:yyyy-MM-dd} ~ {end:yyyy-MM-dd}）");
            AppendDatedSection(report, $"已完成（{done.Count}）", done);
            if (done.Count == 0)
            {
                report.AppendLine().AppendLine("该时间段内没有已完成待办。");
            }
        }
        else
        {
            report.AppendLine($"# 待办记录（{start:yyyy-MM-dd} ~ {end:yyyy-MM-dd}）");
            AppendDatedSection(report, $"已完成（{done.Count}）", done);
            AppendDatedSection(report, $"未完成（{open.Count}）", open);
            if (done.Count + open.Count == 0)
            {
                report.AppendLine().AppendLine("该时间段内没有待办记录。");
            }
        }

        return new TodoRangeReport(
            start,
            end,
            completedOnly,
            done.Count,
            open.Count,
            report.ToString().TrimEnd());
    }

    private static DateTime? EffectiveCompletedDate(TodoItemState item) =>
        item.CompletedDate?.LocalDateTime.Date ?? item.Date?.Date;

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
            report.AppendLine($"- {date:MM-dd} {WeekdayNames[(int)date.DayOfWeek]} {NormalizeItemText(item.Text)}");
        }
    }

    private static void AppendDatedSection(
        StringBuilder report,
        string title,
        List<(TodoItemState Item, DateTime Date)> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        report.AppendLine().AppendLine($"## {title}");
        foreach (var (item, date) in items)
        {
            report.AppendLine($"- {date:MM-dd} {WeekdayNames[(int)date.DayOfWeek]} {NormalizeItemText(item.Text)}");
        }
    }

    private static string NormalizeItemText(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
