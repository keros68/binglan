using BingLan.Core.TopBar;

namespace BingLan.Core.Models;

/// <summary>
/// Which calendar days carry open to-dos, events or countdowns, for the dots on the time card's
/// week and month tiles. Only counts and days leave the to-do cards; never their text.
/// </summary>
/// <param name="Days">Each marked day; true when it holds an open to-do past its deadline.</param>
/// <param name="OpenToday">Open to-dos on today's list, the same number the top bar shows.</param>
/// <param name="Overdue">Open to-dos whose deadline day has passed.</param>
public sealed record TodoCalendarMarks(IReadOnlyDictionary<DateTime, bool> Days, int OpenToday, int Overdue)
{
    public static TodoCalendarMarks Empty { get; } = new(new Dictionary<DateTime, bool>(), 0, 0);

    public bool HasMark(DateTime day, out bool overdue) => Days.TryGetValue(day.Date, out overdue);
}

public static class TodoCalendarRules
{
    /// <summary>
    /// Marks the days from <paramref name="from"/> to <paramref name="to"/> (inclusive) across all
    /// to-do cards. An open to-do sits on its deadline day, or on its calendar day when it has no
    /// deadline; it is overdue once its deadline day is before today. Events mark their day and
    /// countdowns their target day. Completed and blank entries are ignored.
    /// </summary>
    public static TodoCalendarMarks Summarize(
        IEnumerable<TodoWidgetState> widgets,
        DateTime today,
        DateTime from,
        DateTime to)
    {
        ArgumentNullException.ThrowIfNull(widgets);
        var list = widgets as IReadOnlyCollection<TodoWidgetState> ?? widgets.ToList();
        var first = from.Date;
        var last = to.Date;
        var days = new Dictionary<DateTime, bool>();
        var overdue = 0;
        foreach (var item in list.SelectMany(widget => widget.Items))
        {
            if (string.IsNullOrWhiteSpace(item.Text))
            {
                continue;
            }
            DateTime? day;
            var late = false;
            switch (item.Kind)
            {
                case TodoItemKind.Todo when !item.IsCompleted:
                    day = item.DeadlineDate ?? item.Date;
                    late = item.DeadlineDate is { } deadline && deadline.Date < today.Date;
                    if (late)
                    {
                        overdue++;
                    }
                    break;
                case TodoItemKind.Event:
                    day = item.Date;
                    break;
                case TodoItemKind.Countdown:
                    day = item.DeadlineDate;
                    break;
                default:
                    continue;
            }
            if (day is not { } marked || marked.Date < first || marked.Date > last)
            {
                continue;
            }
            days[marked.Date] = late || (days.TryGetValue(marked.Date, out var already) && already);
        }
        return new TodoCalendarMarks(days, TopBarModuleRules.CountIncompleteTodosToday(list, today), overdue);
    }
}
