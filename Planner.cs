namespace PersonalPlanner;

internal sealed record Unscheduled(TodoItem Todo, int Minutes, string Reason);
internal sealed record PlanRemoval(TimeBlock Block, string Reason);
internal sealed record DeadlineConflict(TodoItem Todo, TimeBlock Block);
internal sealed record Plan(int Revision, TimeBlock[] Added, PlanRemoval[] Removed, Unscheduled[] Unscheduled,
    DeadlineConflict[] DeadlineConflicts)
{
    internal bool HasChanges => Added.Length > 0 || Removed.Length > 0;
}

internal static class Planner
{
    private const int MinimumSplitMinutes = 15;

    private sealed record Slot(DateTime Start, DateTime End)
    {
        internal int Minutes => (int)(End - Start).TotalMinutes;
    }

    internal static Plan Build(ScheduleState state, Preferences settings, DateTime now, int revision)
    {
        var end = now.Date.AddDays(7);
        var activeTodos = state.Todos.Where(todo => !todo.Done).ToDictionary(todo => todo.Id);
        var autoTodos = activeTodos.Values.Where(todo => todo.AutoSchedule && todo.Minutes is >= MinimumSplitMinutes).ToDictionary(todo => todo.Id);
        var removed = new List<PlanRemoval>();
        var deadlineConflicts = new List<DeadlineConflict>();
        foreach (var block in state.Blocks)
        {
            if (block.Done || block.End <= now || !activeTodos.TryGetValue(block.TodoId, out var todo)) continue;
            var movable = !block.Locked && block.Start >= now && autoTodos.ContainsKey(todo.Id);
            if (todo.Deadline is { } deadline && block.End > deadline)
            {
                if (movable) removed.Add(new(block, "超过待办截止时间"));
                else deadlineConflicts.Add(new(todo, block));
            }
            else if (movable && block.Start < end && state.Events.Any(item => CalendarDates.Overlaps(block.Start, block.End, item.Start, item.End)))
            {
                removed.Add(new(block, "与固定日程冲突"));
            }
        }
        var removedIds = removed.Select(item => item.Block.Id).ToHashSet();
        var retained = state.Blocks.Where(block => !removedIds.Contains(block.Id)).ToArray();
        var busy = state.Events.Select(item => new Slot(item.Start, item.End))
            .Concat(retained.Where(block => !block.Done && activeTodos.ContainsKey(block.TodoId))
                .Select(block => new Slot(block.Start, block.End))).ToArray();
        var free = FreeSlots(settings, now, end, busy);
        var added = new List<TimeBlock>();
        var unscheduled = new List<Unscheduled>();
        var blockedTodos = deadlineConflicts.Select(item => item.Todo.Id).ToHashSet();
        var retainedByTodo = retained.ToLookup(block => block.TodoId);
        var remaining = new List<(TodoItem Todo, int Minutes)>();
        foreach (var todo in autoTodos.Values)
        {
            var minutes = todo.Minutes!.Value - retainedByTodo[todo.Id].Sum(block => MinutesBeforeDeadline(block, todo.Deadline, now));
            if (minutes <= 0) continue;
            if (blockedTodos.Contains(todo.Id)) unscheduled.Add(new(todo, minutes, "请先调整超期的时间块"));
            else remaining.Add((todo, minutes));
        }

        while (remaining.Count > 0)
        {
            var ranked = remaining.Select(item => (item.Todo, item.Minutes, Options: Options(free, item.Todo, item.Minutes, end)))
                .OrderBy(item => item.Options.Count == 0)
                .ThenBy(item => item.Options.Count)
                .ThenBy(item => item.Todo.Deadline ?? DateTime.MaxValue)
                .ThenBy(item => item.Todo.Quadrant)
                .ThenBy(item => item.Todo.Title, StringComparer.Ordinal)
                .First();
            remaining.Remove((ranked.Todo, ranked.Minutes));
            var minutes = ranked.Minutes;
            foreach (var slot in ranked.Options.OrderBy(slot => ranked.Todo.AllowSplit && slot.Minutes < Math.Min(30, ranked.Minutes)))
            {
                Place(slot);
                if (minutes == 0) break;
            }
            if (ranked.Todo.AllowSplit && minutes is > 0 and < MinimumSplitMinutes
                && Options(free, ranked.Todo, minutes, end).FirstOrDefault() is { } last)
            {
                Place(last);
            }

            void Place(Slot slot)
            {
                var size = Math.Min(minutes, slot.Minutes);
                var finish = slot.Start.AddMinutes(size);
                added.Add(new(Guid.NewGuid(), ranked.Todo.Id, slot.Start, finish, false, false, 10));
                Consume(free, slot.Start, finish);
                minutes -= size;
            }

            if (minutes > 0)
            {
                var reason = ranked.Todo.Deadline <= now ? "已到截止时间"
                    : ranked.Todo.AllowSplit ? "工作时段内的可用时间不足" : "工作时段内没有足够长的连续空档";
                unscheduled.Add(new(ranked.Todo, minutes, reason));
            }
        }

        return new(revision, added.OrderBy(block => block.Start).ToArray(), removed.ToArray(), unscheduled.ToArray(),
            deadlineConflicts.OrderBy(item => item.Block.Start).ToArray());
    }

    private static int MinutesBeforeDeadline(TimeBlock block, DateTime? deadline, DateTime now)
    {
        if (block.Done) return (int)(block.End - block.Start).TotalMinutes;
        if (block.End <= now) return 0;
        var end = deadline is { } cutoff && cutoff < block.End ? cutoff : block.End;
        return Math.Max(0, (int)(end - block.Start).TotalMinutes);
    }

    private static List<Slot> FreeSlots(Preferences settings, DateTime now, DateTime horizon, Slot[] busy)
    {
        var free = new List<Slot>();
        var nextQuarter = new DateTime((now.Ticks + TimeSpan.TicksPerMinute * 15 - 1) / (TimeSpan.TicksPerMinute * 15)
            * (TimeSpan.TicksPerMinute * 15));
        var orderedBusy = busy.OrderBy(slot => slot.Start).ToArray();
        for (var day = now.Date; day < horizon; day = day.AddDays(1))
        {
            if (!settings.IncludeWeekends && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var cursor = Later(day.AddHours(settings.WorkStart), nextQuarter);
            var end = day.AddHours(settings.WorkEnd);
            foreach (var item in orderedBusy)
            {
                if (!CalendarDates.Overlaps(cursor, end, item.Start, item.End) || cursor >= end) continue;
                if (item.Start > cursor) free.Add(new(cursor, item.Start));
                cursor = Later(cursor, item.End);
            }
            if (cursor < end) free.Add(new(cursor, end));
        }
        return free;
    }

    private static List<Slot> Options(List<Slot> free, TodoItem todo, int minutes, DateTime horizon)
    {
        var cutoff = todo.Deadline is { } deadline && deadline < horizon ? deadline : horizon;
        return free.Where(slot => slot.Start < cutoff)
            .Select(slot => new Slot(slot.Start, slot.End < cutoff ? slot.End : cutoff))
            .Where(slot => slot.Minutes >= (todo.AllowSplit ? Math.Min(MinimumSplitMinutes, minutes) : minutes)).ToList();
    }

    private static void Consume(List<Slot> free, DateTime start, DateTime end)
    {
        var index = free.FindIndex(slot => slot.Start == start);
        var slot = free[index];
        if (end >= slot.End) free.RemoveAt(index);
        else free[index] = new(end, slot.End);
    }

    private static DateTime Later(DateTime left, DateTime right) => left > right ? left : right;
}
