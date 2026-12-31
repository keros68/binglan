using BingLan.Core.Models;

namespace BingLan.Core.Services;

public static class TodoService
{
    /// <summary>
    /// A new card starts empty: the user adds entries themselves (the + button, a
    /// cell click, or the day editor) instead of receiving placeholder blanks.
    /// </summary>
    public static TodoWidgetState CreateDefaultWidget() => new();

    public static TodoItemState Add(TodoWidgetState widget, string text = "")
    {
        var item = new TodoItemState
        {
            Text = text,
            Order = widget.Items.Count == 0 ? 0 : widget.Items.Max(x => x.Order) + 1,
            Date = DateTime.Today,
            CreatedDate = DateTimeOffset.Now
        };
        widget.Items.Add(item);
        Normalize(widget);
        return item;
    }

    /// <summary>Adds an entry placed on one calendar day of the weekly view.</summary>
    public static TodoItemState Add(TodoWidgetState widget, string text, DateTime? date, string? linkedPath = null)
    {
        var item = Add(widget, text);
        item.Date = date ?? DateTime.Today;
        if (linkedPath is not null) AddLinkedPaths(item, [linkedPath]);
        return item;
    }

    /// <summary>
    /// Places legacy undated entries on their original creation day. Entries without a
    /// creation stamp use their completion day, then the supplied migration day as a
    /// last resort. This preserves their identity, order, text, and completion history
    /// while making every entry reachable from a calendar day.
    /// </summary>
    public static int MigrateUndatedItems(TodoWidgetState widget, DateTime fallbackDate)
    {
        var migrated = 0;
        foreach (var item in widget.Items)
        {
            if (item.Date is not null)
            {
                continue;
            }

            item.Date = item.CreatedDate?.Date ?? item.CompletedDate?.Date ?? fallbackDate.Date;
            migrated++;
        }
        return migrated;
    }

    public static bool Remove(TodoWidgetState widget, Guid itemId)
    {
        var removed = widget.Items.RemoveAll(x => x.Id == itemId) > 0;
        if (removed)
        {
            Normalize(widget);
        }
        return removed;
    }

    public static int RemoveCompleted(TodoWidgetState widget)
    {
        var removed = widget.Items.RemoveAll(x => x.IsCompleted);
        if (removed > 0)
        {
            Normalize(widget);
        }
        return removed;
    }

    /// <summary>
    /// Clears completed entries inside one visible scope only, so tidying the today
    /// list never wipes the dated history shown in the weekly view.
    /// </summary>
    public static int RemoveCompleted(TodoWidgetState widget, Func<TodoItemState, bool> scope)
    {
        var removed = widget.Items.RemoveAll(x => x.IsCompleted && scope(x));
        if (removed > 0)
        {
            Normalize(widget);
        }
        return removed;
    }

    /// <summary>
    /// Removes entries whose text is empty or whitespace. A blank entry is only a
    /// place to type, so it survives solely while it is being typed into
    /// (<paramref name="keep"/>); once editing ends it is not a task.
    /// </summary>
    public static List<TodoItemState> RemoveBlank(
        TodoWidgetState widget,
        Func<TodoItemState, bool>? keep = null)
    {
        var blanks = widget.Items
            .Where(x => string.IsNullOrWhiteSpace(x.Text) && keep?.Invoke(x) != true)
            .ToList();
        if (blanks.Count > 0)
        {
            widget.Items.RemoveAll(blanks.Contains);
            Normalize(widget);
        }
        return blanks;
    }

    /// <summary>
    /// Toggles completion by id and records when the entry was completed.
    /// Returns false when the entry is missing, is not a checkable to-do (events and
    /// countdowns cannot complete), or is already in that state.
    /// </summary>
    public static bool SetCompleted(TodoWidgetState widget, Guid itemId, bool completed)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Kind != TodoItemKind.Todo || item.IsCompleted == completed)
        {
            return false;
        }
        item.IsCompleted = completed;
        StampCompletion(item);
        item.RefreshCountdownLabel();
        return true;
    }

    /// <summary>
    /// Stamps when an entry was completed from its current state, so every toggle
    /// path (card checkbox, weekly cell, top bar row) records the same field.
    /// Idempotent: re-running it on container regeneration never rewrites an
    /// existing stamp, so render passes cannot distort completion times.
    /// </summary>
    public static void StampCompletion(TodoItemState item)
    {
        StampCompletion(item, DateTime.Now);
    }

    public static void StampCompletion(TodoItemState item, DateTime now)
    {
        if (item.IsCompleted)
        {
            var civilNow = DateTime.SpecifyKind(now, DateTimeKind.Unspecified);
            if (item.ReminderEnabled && TodoReminderRules.GetOriginalDeadline(item) is { } baseTrigger)
            {
                var effectiveTrigger = item.ReminderSnoozeUntil is { } snooze
                    && DateTime.SpecifyKind(snooze, DateTimeKind.Unspecified) > baseTrigger
                    ? DateTime.SpecifyKind(snooze, DateTimeKind.Unspecified)
                    : baseTrigger;
                if (effectiveTrigger <= civilNow)
                {
                    // Acknowledge an already-due trigger so unchecking the item immediately does not re-fire it.
                    if (item.ReminderAcknowledgedFor is not { } existing
                        || DateTime.SpecifyKind(existing, DateTimeKind.Unspecified) < effectiveTrigger)
                    {
                        item.ReminderAcknowledgedFor = effectiveTrigger;
                    }
                    item.ReminderSnoozeUntil = null;
                }
            }
            if (item.CompletedDate is null)
            {
                item.CompletedDate = DateTimeOffset.Now;
            }
        }
        else if (item.CompletedDate is not null)
        {
            item.CompletedDate = null;
        }
    }

    /// <summary>
    /// Sets whether an entry is a checkable to-do, an untickable calendar event, or an
    /// untickable day countdown. Converting to an event or countdown clears its
    /// completion state; the calendar day reorders so marker entries sit ahead of
    /// to-dos. Returns false when the entry is missing or already has that kind.
    /// </summary>
    public static bool SetKind(TodoWidgetState widget, Guid itemId, TodoItemKind kind)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Kind == kind)
        {
            return false;
        }
        item.Kind = kind;
        if (kind != TodoItemKind.Todo)
        {
            item.IsCompleted = false;
            item.IsPersistent = false;
            StampCompletion(item);
        }
        if (kind == TodoItemKind.Countdown)
        {
            item.DeadlineDate ??= item.Date ?? DateTime.Today;
            item.Date = item.DeadlineDate;
        }
        else if (kind == TodoItemKind.Event)
        {
            item.DeadlineDate = null;
            item.DeadlineTime = null;
            item.ReminderEnabled = false;
            item.ReminderSound = false;
            item.ReminderSnoozeUntil = null;
            item.ReminderAcknowledgedFor = null;
        }
        ReorderDay(widget, item);
        return true;
    }

    /// <summary>
    /// Sets an event's optional time of day; null removes it. The calendar day reorders
    /// so timed events ascend by time ahead of untimed events. Returns false when the
    /// entry is missing or already holds that time.
    /// </summary>
    public static bool SetTime(TodoWidgetState widget, Guid itemId, TimeOnly? time)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Time == time)
        {
            return false;
        }
        item.Time = time;
        ReorderDay(widget, item);
        return true;
    }

    /// <summary>
    /// Sets a to-do's optional deadline or a countdown's required target. Calendar
    /// placement is preserved for to-dos and follows the target for countdowns.
    /// </summary>
    public static bool SetDeadline(TodoWidgetState widget, Guid itemId, DateTime? date, TimeOnly? time = null)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        time = date is null ? null : time;
        if (item is null || item.Kind == TodoItemKind.Event ||
            (item.Kind == TodoItemKind.Countdown && date is null) ||
            (item.DeadlineDate == date?.Date && item.DeadlineTime == time))
        {
            return false;
        }
        item.DeadlineDate = date;
        item.DeadlineTime = time;
        item.ReminderSnoozeUntil = null;
        item.ReminderAcknowledgedFor = null;
        if (date is null || time is null)
        {
            item.ReminderEnabled = false;
            item.ReminderSound = false;
        }
        if (item.Kind == TodoItemKind.Countdown)
        {
            item.Date = date;
        }
        ReorderDay(widget, item);
        return true;
    }

    /// <summary>
    /// Sets whether a timed deadline or countdown fires a local reminder (and optional chime).
    /// Returns false when the item is missing, lacks a timed deadline, or already holds the state.
    /// </summary>
    public static bool SetReminder(TodoWidgetState widget, Guid itemId, bool enabled, bool sound)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Kind == TodoItemKind.Event)
        {
            return false;
        }
        var effectiveEnabled = enabled && item.DeadlineDate is not null && item.DeadlineTime is not null;
        var effectiveSound = effectiveEnabled && sound;
        if (item.ReminderEnabled == effectiveEnabled && item.ReminderSound == effectiveSound)
        {
            return false;
        }
        var wasEnabled = item.ReminderEnabled;
        item.ReminderEnabled = effectiveEnabled;
        item.ReminderSound = effectiveSound;
        if (wasEnabled != effectiveEnabled)
        {
            // Only clear snooze/acknowledgement when toggling the reminder itself on or off,
            // so changing the sound switch alone preserves an active snooze or prior dismissal.
            item.ReminderSnoozeUntil = null;
            item.ReminderAcknowledgedFor = null;
        }
        return true;
    }

    /// <summary>
    /// Sets whether an open to-do stays pinned in today's list across calendar days until completed.
    /// Returns false when the entry is missing, is not a to-do, or already holds that state.
    /// </summary>
    public static bool SetPersistent(TodoWidgetState widget, Guid itemId, bool persistent)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Kind != TodoItemKind.Todo || item.IsPersistent == persistent)
        {
            return false;
        }
        item.IsPersistent = persistent;
        return true;
    }

    private static void ReorderDay(TodoWidgetState widget, TodoItemState item)
    {
        if (item.Date is { } date)
        {
            OrderCompletedWithinScope(widget, x => x.Date == date, null);
        }
    }

    /// <summary>
    /// Inside one completion group, timed events ascend by time ahead of untimed events,
    /// untimed events keep their manual order, countdown entries follow in their manual
    /// order, and to-dos come last in their manual order.
    /// </summary>
    private static IEnumerable<TodoItemState> EventsBeforeTodos(List<TodoItemState> items) =>
        items
            .Where(x => x.Kind == TodoItemKind.Event)
            .OrderBy(x => x.Time is null)
            .ThenBy(x => x.Time)
            .Concat(items.Where(x => x.Kind == TodoItemKind.Countdown))
            .Concat(items.Where(x => x.Kind != TodoItemKind.Event && x.Kind != TodoItemKind.Countdown));

    /// <summary>How long before its deadline an open to-do counts as due soon.</summary>
    public static readonly TimeSpan DueSoonWindow = TimeSpan.FromHours(24);

    /// <summary>The most linked paths one entry keeps; beyond this drops are ignored.</summary>
    public const int MaximumLinkedPaths = 16;

    /// <summary>
    /// Whether an open to-do's deadline is within the due-soon window, overdue included:
    /// a timed deadline compares against the wall clock, a date-only deadline turns due
    /// soon on the day before it. Events, countdowns and completed entries never are.
    /// </summary>
    public static bool IsDueSoon(TodoItemState item, DateTime now)
    {
        if (item.Kind != TodoItemKind.Todo || item.IsCompleted || item.DeadlineDate is not { } target)
        {
            return false;
        }
        return item.DeadlineTime is { } time
            ? target.Date.Add(time.ToTimeSpan()) <= now + DueSoonWindow
            : target.Date <= now.Date.AddDays(1);
    }

    private static DateTime DeadlineMoment(TodoItemState item) =>
        item.DeadlineTime is { } time
            ? item.DeadlineDate!.Value.Date.Add(time.ToTimeSpan())
            : item.DeadlineDate!.Value.Date;

    // The today list's arrangement inside one completion group: timed events first, then
    // due-soon to-dos closest deadline first, then countdown entries, then the rest.
    private static Func<List<TodoItemState>, IEnumerable<TodoItemState>> TodayArrangement()
    {
        var now = DateTime.Now;
        return items => items
            .Where(x => x.Kind == TodoItemKind.Event)
            .OrderBy(x => x.Time is null)
            .ThenBy(x => x.Time)
            .Concat(items.Where(x => IsDueSoon(x, now)).OrderBy(DeadlineMoment))
            .Concat(items.Where(x => x.Kind == TodoItemKind.Countdown))
            .Concat(items.Where(x =>
                x.Kind != TodoItemKind.Event
                && x.Kind != TodoItemKind.Countdown
                && !IsDueSoon(x, now)));
    }

    /// <summary>
    /// Cleans candidate link paths into unique full paths: blanks and malformed values
    /// are dropped, duplicates fold case-insensitively, and the count is capped.
    /// </summary>
    public static List<string> NormalizeLinkedPathList(IEnumerable<string?>? paths)
    {
        var result = new List<string>();
        if (paths is null)
        {
            return result;
        }
        foreach (var raw in paths)
        {
            if (result.Count >= MaximumLinkedPaths)
            {
                break;
            }
            var candidate = raw?.Trim();
            if (string.IsNullOrEmpty(candidate))
            {
                continue;
            }
            // .NET no longer rejects characters Windows forbids, so check them here.
            if (candidate.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0)
            {
                continue;
            }
            string full;
            try
            {
                full = System.IO.Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (!result.Contains(full, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(full);
            }
        }
        return result;
    }

    /// <summary>Adds link paths to an entry, skipping blanks, malformed values and duplicates; returns how many were added.</summary>
    public static int AddLinkedPaths(TodoItemState item, IEnumerable<string?>? paths)
    {
        ArgumentNullException.ThrowIfNull(item);
        var known = new HashSet<string>(item.LinkedPaths, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var path in NormalizeLinkedPathList(paths))
        {
            if (item.LinkedPaths.Count >= MaximumLinkedPaths)
            {
                break;
            }
            if (known.Add(path))
            {
                item.LinkedPaths.Add(path);
                added++;
            }
        }
        return added;
    }

    /// <summary>Removes one link path, matched case-insensitively; true when it was there.</summary>
    public static bool RemoveLinkedPath(TodoItemState item, string path)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(path);
        var existing = item.LinkedPaths.FirstOrDefault(candidate =>
            string.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return false;
        }
        item.LinkedPaths.Remove(existing);
        return true;
    }

    /// <summary>
    /// Moves a day's events ahead of its to-dos by reusing that day's order slots, so
    /// entries on other days keep their positions. Manual reorders and editor saves call
    /// it right away, so a to-do placed above an event settles back at once.
    /// Returns whether the day's order changed.
    /// </summary>
    public static bool PlaceEventsFirst(TodoWidgetState widget, DateTime date)
    {
        var day = ItemsForDate(widget, date);
        if (!day.Any(x => x.Kind is TodoItemKind.Event or TodoItemKind.Countdown))
        {
            return false;
        }
        var slots = day.Select(x => x.Order).ToList();
        var arranged = EventsBeforeTodos(day).ToList();
        if (arranged.SequenceEqual(day))
        {
            return false;
        }
        for (var i = 0; i < arranged.Count; i++)
        {
            arranged[i].Order = slots[i];
        }
        widget.Items = widget.Items.OrderBy(x => x.Order).ToList();
        return true;
    }

    /// <summary>
    /// Reorders entries within <paramref name="scope"/> after <paramref name="toggledItemId"/>
    /// changes completion state so incomplete entries stay above completed entries:
    /// a newly completed entry sinks to the bottom of the scope (tail of completed entries),
    /// while a newly uncompleted entry rises back to the tail of incomplete entries.
    /// Entries outside <paramref name="scope"/> keep their relative positions.
    /// </summary>
    public static bool SinkCompletedWithinScope(
        TodoWidgetState widget, Guid toggledItemId, Func<TodoItemState, bool> scope)
        => OrderCompletedWithinScope(widget, scope, toggledItemId);

    /// <summary>
    /// Keeps the current today list's incomplete entries ahead of completed ones when
    /// its membership changes (for example, after midnight or after adding an entry).
    /// The order within each group and all out-of-scope positions remain unchanged.
    /// Inside the incomplete group the day's events stay ahead, then open to-dos whose
    /// deadline is due soon (closest first), then countdown entries.
    /// </summary>
    public static bool NormalizeTodayCompletionOrder(TodoWidgetState widget, DateTime today)
        => OrderCompletedWithinScope(widget, x => BelongsToTodayList(x, today, widget.CarryOverIncomplete), null, TodayArrangement());

    private static bool OrderCompletedWithinScope(
        TodoWidgetState widget,
        Func<TodoItemState, bool> scope,
        Guid? toggledItemId,
        Func<List<TodoItemState>, IEnumerable<TodoItemState>>? arrangement = null)
    {
        var ordered = widget.Items.OrderBy(x => x.Order).ToList();
        var scopedIndices = new List<int>();
        var scopedItems = new List<TodoItemState>();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (scope(ordered[i]))
            {
                scopedIndices.Add(i);
                scopedItems.Add(ordered[i]);
            }
        }

        var toggled = toggledItemId is { } id
            ? scopedItems.FirstOrDefault(x => x.Id == id)
            : null;
        if ((toggledItemId is not null && toggled is null) || scopedItems.Count <= 1)
        {
            return false;
        }

        var incomplete = scopedItems
            .Where(x => !x.IsCompleted && !ReferenceEquals(x, toggled))
            .ToList();
        var completed = scopedItems
            .Where(x => x.IsCompleted && !ReferenceEquals(x, toggled))
            .ToList();

        if (toggled is { IsCompleted: true })
        {
            completed.Add(toggled);
        }
        else if (toggled is not null)
        {
            incomplete.Add(toggled);
        }

        var reorderedScope = new List<TodoItemState>(scopedItems.Count);
        var arrange = arrangement ?? EventsBeforeTodos;
        reorderedScope.AddRange(arrange(incomplete));
        reorderedScope.AddRange(arrange(completed));

        var changed = false;
        for (var i = 0; i < scopedItems.Count; i++)
        {
            if (!ReferenceEquals(scopedItems[i], reorderedScope[i]))
            {
                changed = true;
                break;
            }
        }

        if (!changed)
        {
            return false;
        }

        for (var i = 0; i < scopedIndices.Count; i++)
        {
            ordered[scopedIndices[i]] = reorderedScope[i];
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = i;
        }

        widget.Items = ordered;
        return true;
    }

    /// <summary>
    /// Automatically sinks a completed entry to the bottom (or raises an uncompleted entry
    /// back above completed entries) within its calendar day. Today's list uses the same
    /// day scope as the weekly calendar.
    /// </summary>
    public static bool SinkCompleted(TodoWidgetState widget, Guid toggledItemId, DateTime today)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == toggledItemId);
        if (item is null)
        {
            return false;
        }

        if (BelongsToTodayList(item, today, widget.CarryOverIncomplete))
        {
            return SinkCompletedWithinScope(
                widget, toggledItemId, x => BelongsToTodayList(x, today, widget.CarryOverIncomplete));
        }

        return item.Date is { } date &&
               SinkCompletedWithinScope(widget, toggledItemId, x => x.Date == date);
    }

    public static bool Move(TodoWidgetState widget, Guid itemId, int offset)
    {
        var ordered = widget.Items.OrderBy(x => x.Order).ToList();
        var index = ordered.FindIndex(x => x.Id == itemId);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= ordered.Count)
        {
            return false;
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = i;
        }
        widget.Items = ordered;
        return true;
    }

    /// <summary>
    /// Moves an entry past its neighbours inside one visible scope, leaving entries
    /// outside the scope (other days, other views) untouched.
    /// </summary>
    public static bool MoveWithinScope(
        TodoWidgetState widget, Guid itemId, int offset, Func<TodoItemState, bool> scope)
    {
        var ordered = widget.Items.Where(scope).OrderBy(x => x.Order).ToList();
        var index = ordered.FindIndex(x => x.Id == itemId);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= ordered.Count)
        {
            return false;
        }

        (ordered[index].Order, ordered[target].Order) = (ordered[target].Order, ordered[index].Order);
        Normalize(widget);
        if (ordered[index].Date is { } date)
        {
            PlaceEventsFirst(widget, date);
        }
        return true;
    }

    /// <summary>Moves an entry past its neighbours on the same calendar day.</summary>
    public static bool MoveWithinDate(TodoWidgetState widget, Guid itemId, int offset)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        return item?.Date is { } date && MoveWithinScope(widget, itemId, offset, x => x.Date == date);
    }

    /// <summary>
    /// Moves one entry to a different calendar day, keeping text and completion state.
    /// When <paramref name="withinDayIndex"/> is provided, inserts the entry at that
    /// 0-based position within <paramref name="targetDate"/>'s entries and normalizes
    /// global <see cref="TodoItemState.Order"/> without collisions.
    /// </summary>
    public static bool MoveToDate(
        TodoWidgetState widget, Guid itemId, DateTime targetDate, int? withinDayIndex = null)
    {
        var item = widget.Items.FirstOrDefault(x => x.Id == itemId);
        if (item is null || item.Date == targetDate)
        {
            return false;
        }
        item.Date = targetDate;
        if (item.Kind == TodoItemKind.Countdown)
        {
            item.DeadlineDate = targetDate;
        }
        if (withinDayIndex is { } targetDayIndex)
        {
            var targetGroup = widget.Items
                .Where(x => x.Date == targetDate && x.Id != item.Id)
                .OrderBy(x => x.Order)
                .ToList();
            var insertIndex = Math.Clamp(targetDayIndex, 0, targetGroup.Count);
            targetGroup.Insert(insertIndex, item);
            var nonTarget = widget.Items
                .Where(x => x.Date != targetDate)
                .OrderBy(x => x.Order)
                .ToList();
            nonTarget.AddRange(targetGroup);
            for (var i = 0; i < nonTarget.Count; i++)
            {
                nonTarget[i].Order = i;
            }
            widget.Items = nonTarget;
        }
        else
        {
            Normalize(widget);
            PlaceEventsFirst(widget, targetDate);
        }
        return true;
    }

    /// <summary>The entries placed on one calendar day, in their manual order.</summary>
    public static List<TodoItemState> ItemsForDate(TodoWidgetState widget, DateTime date) =>
        widget.Items.Where(x => x.Date == date).OrderBy(x => x.Order).ToList();

    /// <summary>
    /// Replaces one calendar day's entries with the given editor lines, in order:
    /// unchanged lines match by text first (establishing order anchors), remaining lines
    /// reuse unclaimed existing entries within the same anchor span in order (in-place
    /// edits keep their Id and completion state, whereas lines inserted outside an
    /// unclaimed span become new incomplete entries). A span holding fewer lines than
    /// unclaimed entries had something deleted, so it reuses none of them. Surplus
    /// entries are removed, and
    /// blank lines are skipped. A leading "1. "/"1、" numbering prefix is display sugar
    /// and is stripped, while content like "3D建模" survives untouched. Events then
    /// move ahead of the day's to-dos.
    /// Returns how many entries the day holds afterwards.
    /// </summary>
    public static int SyncDayItems(TodoWidgetState widget, DateTime date, IReadOnlyList<string> lines)
    {
        var texts = lines
            .Select(StripNumberPrefix)
            .Where(line => line.Length > 0)
            .ToList();

        var dayItems = ItemsForDate(widget, date);
        var resolved = new TodoItemState?[texts.Count];
        var claimed = new bool[dayItems.Count];
        var matchedOldIndex = new int[texts.Count];
        Array.Fill(matchedOldIndex, -1);

        for (var i = 0; i < texts.Count; i++)
        {
            for (var j = 0; j < dayItems.Count; j++)
            {
                if (!claimed[j] && dayItems[j].Text == texts[i])
                {
                    resolved[i] = dayItems[j];
                    claimed[j] = true;
                    matchedOldIndex[i] = j;
                    break;
                }
            }
        }

        // For each unmatched line, only reuse an unclaimed entry that sits within the
        // same anchor span (prevJ, nextJ) bounded by the nearest preceding and succeeding
        // exact-text matches. That preserves Id and completion timestamps for in-place
        // text edits (whether completed or not), while preventing a deleted entry before
        // an anchor from transferring its completion state to a newly added line after
        // the anchor (or vice versa).
        // A span with fewer lines than free entries means something in it was deleted, and
        // which free entry belonged to which edited line can no longer be told. Handing the
        // edited line the first free entry would give it a deleted entry's completion state,
        // so such a span only produces new entries. Counted before any reuse claims entries.
        var spanOf = new (int Prev, int Next)[texts.Count];
        var spanLines = new Dictionary<(int, int), int>();
        var spanFreeEntries = new Dictionary<(int, int), int>();
        for (var i = 0; i < texts.Count; i++)
        {
            if (resolved[i] is not null)
            {
                continue;
            }

            var prevJ = -1;
            for (var p = i - 1; p >= 0; p--)
            {
                if (matchedOldIndex[p] >= 0)
                {
                    prevJ = matchedOldIndex[p];
                    break;
                }
            }

            var nextJ = dayItems.Count;
            for (var s = i + 1; s < texts.Count; s++)
            {
                if (matchedOldIndex[s] >= 0)
                {
                    nextJ = matchedOldIndex[s];
                    break;
                }
            }

            var key = (prevJ, nextJ);
            spanOf[i] = key;
            spanLines[key] = spanLines.GetValueOrDefault(key) + 1;
            if (!spanFreeEntries.ContainsKey(key))
            {
                var free = 0;
                for (var j = prevJ + 1; j < nextJ; j++)
                {
                    if (!claimed[j])
                    {
                        free++;
                    }
                }
                spanFreeEntries[key] = free;
            }
        }

        for (var i = 0; i < texts.Count; i++)
        {
            if (resolved[i] is not null)
            {
                continue;
            }

            var (prevJ, nextJ) = spanOf[i];
            var reuseIndex = -1;
            if (spanLines[spanOf[i]] >= spanFreeEntries[spanOf[i]])
            {
                for (var j = prevJ + 1; j < nextJ; j++)
                {
                    if (!claimed[j])
                    {
                        reuseIndex = j;
                        break;
                    }
                }
            }

            if (reuseIndex >= 0)
            {
                var reused = dayItems[reuseIndex];
                claimed[reuseIndex] = true;
                reused.Text = texts[i];
                resolved[i] = reused;
            }
            else
            {
                resolved[i] = new TodoItemState
                {
                    Text = texts[i],
                    Date = date,
                    CreatedDate = DateTimeOffset.Now
                };
            }
        }

        var daySet = dayItems.ToHashSet();
        var others = widget.Items
            .OrderBy(x => x.Order)
            .Where(x => !daySet.Contains(x))
            .ToList();
        others.AddRange(resolved!);
        for (var i = 0; i < others.Count; i++)
        {
            others[i].Order = i;
        }
        widget.Items = others;
        PlaceEventsFirst(widget, date);
        return resolved.Length;
    }

    private static string StripNumberPrefix(string line)
    {
        var trimmed = line.Trim();
        var index = 0;
        while (index < trimmed.Length && char.IsAsciiDigit(trimmed[index]))
        {
            index++;
        }
        if (index == 0)
        {
            return trimmed;
        }
        var after = index;
        if (after < trimmed.Length && (trimmed[after] == '.' || trimmed[after] == '、' || trimmed[after] == '．'))
        {
            after++;
            while (after < trimmed.Length && char.IsWhiteSpace(trimmed[after]))
            {
                after++;
            }
            return trimmed[after..];
        }
        return trimmed;
    }

    /// <summary>
    /// The today list is a projection of the weekly calendar's current day. Countdown
    /// entries, open to-dos with deadlines, open persistent to-dos, and (when enabled on the
    /// card) incomplete to-dos from earlier days also stay visible across calendar days.
    /// </summary>
    public static bool BelongsToTodayList(
        TodoItemState item,
        DateTime today,
        bool carryOverIncomplete = false) =>
        item.Kind == TodoItemKind.Countdown ||
        (item.Kind == TodoItemKind.Todo && !item.IsCompleted &&
            (item.DeadlineDate is not null
             || item.IsPersistent
             || (carryOverIncomplete && item.Date is { } carryDate && carryDate.Date <= today.Date))) ||
        (item.Date is { } date && date.Date == today.Date);

    /// <summary>
    /// Calendar-only deadlines count dates. Timed deadlines use local wall-clock time
    /// to minute precision; future partial minutes round up and overdue minutes round down.
    /// </summary>
    public static string? CountdownLabel(TodoItemState item, DateTime now)
    {
        if (item.Kind == TodoItemKind.Event || item.DeadlineDate is not { } target ||
            (item.Kind == TodoItemKind.Todo && item.IsCompleted))
        {
            return null;
        }
        if (item.DeadlineTime is { } time)
        {
            // Deadlines are local civil times, like calendar events. Time-zone changes
            // keep the chosen clock time; this is not an elapsed-time stopwatch.
            var remaining = target.Date.Add(time.ToTimeSpan()) - DateTime.SpecifyKind(now, DateTimeKind.Unspecified);
            if (remaining == TimeSpan.Zero)
            {
                return "已到期";
            }
            if (remaining.Duration() < TimeSpan.FromMinutes(1))
            {
                return remaining > TimeSpan.Zero ? "不足 1 分钟" : "已到期";
            }
            var minutes = (long)(remaining > TimeSpan.Zero
                ? Math.Ceiling(remaining.TotalMinutes) : Math.Floor(-remaining.TotalMinutes));
            var parts = new List<string>();
            if (minutes / 1440 > 0) parts.Add($"{minutes / 1440} 天");
            if (minutes / 60 % 24 > 0) parts.Add($"{minutes / 60 % 24} 小时");
            if (minutes % 60 > 0) parts.Add($"{minutes % 60} 分钟");
            return $"{(remaining > TimeSpan.Zero ? "还剩" : "已过")} {string.Join(" ", parts)}";
        }
        var days = (target.Date - now.Date).Days;
        return days switch
        {
            0 => "今天",
            > 0 => $"还剩 {days} 天",
            _ => $"已过 {-days} 天"
        };
    }

    /// <summary>
    /// Formats a concise date (and clock time when set) to sit beside <see cref="CountdownLabel"/>
    /// so users can read both the exact date/time and remaining countdown without hovering.
    /// </summary>
    public static string? DeadlineDateLabel(TodoItemState item, DateTime now)
    {
        if (item.Kind == TodoItemKind.Event || item.DeadlineDate is not { } target ||
            (item.Kind == TodoItemKind.Todo && item.IsCompleted))
        {
            return null;
        }
        if (item.DeadlineTime is { } time)
        {
            var days = (target.Date - now.Date).Days;
            var dayPrefix = days switch
            {
                0 => "今天",
                1 => "明天",
                -1 => "昨天",
                _ => target.Year == now.Year ? $"{target:M月d日}" : $"{target:yyyy/M/d}"
            };
            return $"{dayPrefix} {time:HH:mm}";
        }
        return target.Year == now.Year ? $"{target:M月d日}" : $"{target:yyyy/M/d}";
    }

    public static void Normalize(TodoWidgetState widget)
    {
        widget.Items = widget.Items
            .OrderBy(x => x.Order)
            .Select((item, index) =>
            {
                item.Order = index;
                return item;
            })
            .ToList();
        foreach (var item in widget.Items)
        {
            item.LinkedPaths ??= [];
            var cleaned = NormalizeLinkedPathList(item.LinkedPaths);
            if (!cleaned.SequenceEqual(item.LinkedPaths, StringComparer.OrdinalIgnoreCase))
            {
                item.LinkedPaths.Clear();
                foreach (var path in cleaned)
                {
                    item.LinkedPaths.Add(path);
                }
            }
        }
    }
}
