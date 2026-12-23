namespace PersonalPlanner;

// Recurring tasks. Semantics (documented in the README):
//   * A repeating task is a single master whose current occurrence is its Due date (or PlannedDate when it has no due date).
//   * Nothing is generated in advance; the master simply moves to its next occurrence when the current one is completed,
//     and the finished occurrence is kept as an ordinary completed copy without the rule.
//   * Completing an already completed task, undoing, batch completion and restarting never create a second copy.
//   * Monthly rules keep the anchor day of the month and fall back to the last day of shorter months.
internal static class Recurrence
{
    internal static DateOnly? Next(RepeatRule rule, DateOnly current)
    {
        try
        {
            var next = rule.Frequency switch
            {
                RepeatFrequency.Daily => current.AddDays(Math.Clamp(rule.Interval, 1, 3650)),
                RepeatFrequency.Weekly => NextWeekly(rule, current),
                RepeatFrequency.Monthly => NextMonthly(rule, current),
                _ => NextYearly(rule, current)
            };
            // A rule that cannot advance any more (beyond 9999) has ended.
            if (next <= current) return null;
            return rule.Until is { } until && next > until ? null : next;
        }
        catch (ArgumentOutOfRangeException)
        {
            // Beyond the calendar (for example after 9999-12-31) the rule simply ends.
            return null;
        }
    }

    internal static DateOnly? Next(RepeatRule rule, TodoItem todo) => todo.RepeatAnchor is { } anchor ? Next(rule, anchor) : null;

    private static DateOnly NextWeekly(RepeatRule rule, DateOnly current)
    {
        var interval = Math.Clamp(rule.Interval, 1, 3650);
        var days = rule.Days is { Length: > 0 } selected ? selected.Select(day => ((int)day + 6) % 7).ToHashSet() : null;
        if (days is null) return current.AddDays(7 * interval);
        var monday = CalendarDates.Monday(current);
        for (var offset = 1; offset <= 7 * interval + 7; offset++)
        {
            var candidate = current.AddDays(offset);
            if (!days.Contains(((int)candidate.DayOfWeek + 6) % 7)) continue;
            var weeks = (CalendarDates.Monday(candidate).DayNumber - monday.DayNumber) / 7;
            if (weeks % interval == 0) return candidate;
        }
        return current.AddDays(7 * interval);
    }

    private static DateOnly NextMonthly(RepeatRule rule, DateOnly current)
    {
        var anchor = Math.Clamp(rule.AnchorDay ?? current.Day, 1, 31);
        var month = current.AddMonths(Math.Clamp(rule.Interval, 1, 1200));
        if (month.Year > 9999) return current; // treated as "no next" by the caller below
        var day = Math.Min(anchor, DateTime.DaysInMonth(month.Year, month.Month));
        var candidate = new DateOnly(month.Year, month.Month, day);
        // When the clamped day lands on or before the current occurrence (only possible right after a clamped month), step once more.
        return candidate <= current ? NextMonthly(rule with { AnchorDay = anchor }, current.AddMonths(1)) : candidate;
    }

    private static DateOnly NextYearly(RepeatRule rule, DateOnly current)
    {
        var year = current.Year + Math.Clamp(rule.Interval, 1, 9000);
        if (year > 9999) return current;
        var month = current.Month;
        var day = Math.Min(current.Day, DateTime.DaysInMonth(year, month));
        return new DateOnly(year, month, day);
    }

    // The finished copy of an occurrence keeps its dates and execution window; only the rule and the inbox flags go.
    internal static TodoItem FinishedCopy(TodoItem todo, DateOnly today) => todo with
    {
        Id = Guid.NewGuid(), Done = true, CompletedOn = today, Repeat = null, InInbox = false,
        ReminderList = null, Reminders = DeadlineReminders.None
    };

    // The master after its current occurrence was completed: open again on the next occurrence, or without the rule when it ended.
    // Every date the task carries moves by the same number of days, so the planned date keeps its offset to the due date
    // (including a zero offset when both fall on the same day) and never drifts onto the finished occurrence.
    internal static TodoItem Advanced(TodoItem todo, DateOnly? next)
    {
        var moved = todo with { Repeat = null };
        if (next is not { } date) return moved;
        var shift = date.DayNumber - todo.RepeatAnchor!.Value.DayNumber;
        moved = moved with
        {
            Repeat = todo.Repeat, Done = false, CompletedOn = null, ExecStart = null, ExecEnd = null, InProgress = false,
            // Subtasks reopen for the next occurrence and their own deadlines move by the same shift as the task.
            Subtasks = todo.Subtasks is null ? null : todo.Checklist.Select(item => item with { Done = false, CompletedOn = null, Due = Shift(item.Due, shift) }).ToArray()
        };
        return moved with { Due = Shift(todo.Due, shift), PlannedDate = Shift(todo.PlannedDate, shift) };
    }

    // Moves a date by the recurrence shift; a date that would leave the calendar is dropped rather than failing.
    private static DateOnly? Shift(DateOnly? date, int shift)
    {
        if (date is not { } value) return null;
        try { return value.AddDays(shift); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    internal static string Describe(RepeatRule rule)
    {
        var interval = Math.Clamp(rule.Interval, 1, 3650);
        var prefix = interval == 1 ? "" : $"每 {interval} ";
        var text = rule.Frequency switch
        {
            RepeatFrequency.Daily => $"{prefix}天",
            RepeatFrequency.Weekly when rule.Days is { Length: > 0 } days => (interval == 1 ? "每周 " : $"每 {interval} 周 ") + string.Join("、", days.Select(day => CalendarDates.Days[((int)day + 6) % 7])),
            RepeatFrequency.Weekly => $"{prefix}周",
            RepeatFrequency.Monthly => $"{prefix}月（{(rule.AnchorDay is { } anchor && anchor != 31 ? $"{anchor} 日" : "月末")}）",
            _ => $"{prefix}年"
        };
        return rule.Until is { } until ? $"{text}，直到 {until:yyyy年M月d日}" : text;
    }
}
