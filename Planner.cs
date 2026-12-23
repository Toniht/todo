namespace PersonalPlanner;

internal sealed record Unscheduled(TodoItem Todo, int Minutes, string Reason);
internal sealed record PlanRemoval(TimeBlock Block, string Reason);
internal sealed record DeadlineConflict(TodoItem Todo, TimeBlock Block, string Reason = "");
internal sealed record Plan(int Revision, TimeBlock[] Added, PlanRemoval[] Removed, Unscheduled[] Unscheduled,
    DeadlineConflict[] DeadlineConflicts, string SettingsStamp = "")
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

    // Identifies the working hours a preview was built with; applying a preview after they changed is rejected.
    internal static string Stamp(Preferences settings) => string.Join("|", settings.Workdays.Select(day =>
        $"{day.Working}:{day.Start:HH:mm}-{day.End:HH:mm}:{day.Breaks}"));

    internal static Plan Build(ScheduleState state, Preferences settings, DateTime now, int revision)
    {
        var end = now.Date.AddDays(7);
        var activeTodos = state.Todos.Where(todo => !todo.Done).ToDictionary(todo => todo.Id);
        var autoTodos = activeTodos.Values.Where(todo => todo.AutoSchedule && todo.Minutes is >= MinimumSplitMinutes).ToDictionary(todo => todo.Id);
        var removed = new List<PlanRemoval>();
        var conflicts = new List<DeadlineConflict>();
        var lockedBlocks = state.Blocks.Where(block => block.Locked && !block.Done && block.End > now && activeTodos.ContainsKey(block.TodoId)).ToArray();
        var execWindows = activeTodos.Values.Where(todo => todo.HasExec).ToArray();
        foreach (var block in state.Blocks)
        {
            if (block.Done || block.End <= now || !activeTodos.TryGetValue(block.TodoId, out var todo)) continue;
            // Fixed and locked blocks stay where they are; movable ones are removed and rescheduled when they no longer fit.
            var movable = !block.Locked && block.Start >= now && autoTodos.ContainsKey(todo.Id);
            var problem = BlockProblem(block, todo, settings, state.Events, lockedBlocks, execWindows, end);
            if (problem is null) continue;
            if (movable) removed.Add(new(block, problem));
            else conflicts.Add(new(todo, block, problem));
        }
        var removedIds = removed.Select(item => item.Block.Id).ToHashSet();
        var retained = state.Blocks.Where(block => !removedIds.Contains(block.Id)).ToArray();
        // Fixed events, remaining blocks and tasks' own execution windows all occupy time the planner must respect.
        var busy = state.Events.Select(item => new BusySlot(item.Start, item.End))
            .Concat(retained.Where(block => !block.Done && activeTodos.ContainsKey(block.TodoId))
                .Select(block => new BusySlot(block.Start, block.End)))
            .Concat(execWindows.Select(todo => new BusySlot(todo.ExecStart!.Value, todo.ExecEnd!.Value)))
            .ToArray();
        var free = Availability.FreeSlots(settings, now, end, busy).Select(slot => new Slot(slot.Start, slot.End)).ToList();
        var added = new List<TimeBlock>();
        var unscheduled = new List<Unscheduled>();
        var blockedTodos = conflicts.Select(item => item.Todo.Id).ToHashSet();
        var retainedByTodo = retained.ToLookup(block => block.TodoId);
        var remaining = new List<(TodoItem Todo, int Minutes)>();
        foreach (var todo in autoTodos.Values)
        {
            // Time already reserved for this task counts once: its remaining blocks and its own execution window are
            // merged before the deadline, so overlapping reservations are not subtracted twice.
            var minutes = todo.Minutes!.Value - CoveredMinutes(todo, retainedByTodo[todo.Id], now);
            if (minutes <= 0) continue;
            if (blockedTodos.Contains(todo.Id)) unscheduled.Add(new(todo, minutes, "请先处理需要手动调整的时间块"));
            else if (todo.PlannedDate is { } past && past < DateOnly.FromDateTime(now))
                unscheduled.Add(new(todo, minutes, "计划执行日期已经过去，请修改计划日期"));
            else if (todo.PlannedDate is { } distant && distant >= DateOnly.FromDateTime(end))
                unscheduled.Add(new(todo, minutes, "计划执行日期在排程范围（未来 7 天）之外"));
            else if (todo.PlannedDate is { } day && !Availability.IsWorkingDay(settings, day))
                unscheduled.Add(new(todo, minutes, "计划执行日期不是工作日"));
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
                    : ranked.Todo.PlannedDate is not null ? "计划执行日期当天的可用时间不足"
                    : ranked.Todo.AllowSplit ? "工作时段内的可用时间不足" : "工作时段内没有足够长的连续空档";
                unscheduled.Add(new(ranked.Todo, minutes, reason));
            }
        }

        return new(revision, added.OrderBy(block => block.Start).ToArray(), removed.ToArray(), unscheduled.ToArray(),
            conflicts.OrderBy(item => item.Block.Start).ToArray(), Stamp(settings));
    }

    // Why a block no longer fits, or null when it can stay. Fixed events and locked blocks are never moved themselves.
    private static string? BlockProblem(TimeBlock block, TodoItem todo, Preferences settings, CalendarEvent[] events,
        TimeBlock[] lockedBlocks, TodoItem[] execWindows, DateTime horizon)
    {
        if (todo.Deadline is { } deadline && block.End > deadline) return "超过待办截止时间";
        if (todo.PlannedDate is { } planned && DateOnly.FromDateTime(block.Start) != planned) return "不在计划执行日期";
        if (block.Start >= horizon) return "在排程范围（未来 7 天）之外";
        if (events.Any(item => CalendarDates.Overlaps(block.Start, block.End, item.Start, item.End))) return "与固定日程冲突";
        // Overlapping any execution window, including the task's own, double-books the same time.
        var window = execWindows.FirstOrDefault(item => CalendarDates.Overlaps(block.Start, block.End, item.ExecStart!.Value, item.ExecEnd!.Value));
        if (window is not null) return window.Id == todo.Id ? "与执行时段重叠" : $"与「{window.Title}」的执行时段重叠";
        if (lockedBlocks.Any(item => item.Id != block.Id && CalendarDates.Overlaps(block.Start, block.End, item.Start, item.End))) return "与锁定的时间块重叠";
        if (!Availability.FitsWorkingHours(settings, block.Start, block.End)) return "不在工作时段内（休息时间或非工作日）";
        return null;
    }

    // Minutes of a task that are already reserved before its deadline: its remaining blocks and its own execution
    // window, merged so an overlap between them counts once.
    private static int CoveredMinutes(TodoItem todo, IEnumerable<TimeBlock> blocks, DateTime now)
    {
        var intervals = blocks.Where(block => block.End > now)
            .Select(block => (Start: block.Start < now ? now : block.Start, End: block.End)).ToList();
        if (todo.HasExec) intervals.Add((todo.ExecStart!.Value, todo.ExecEnd!.Value));
        if (todo.Deadline is { } deadline) intervals = intervals.Select(item => (Start: item.Start, End: item.End > deadline ? deadline : item.End)).Where(item => item.End > item.Start).ToList();
        var ordered = intervals.OrderBy(item => item.Start).ToList();
        double minutes = 0;
        DateTime? cursor = null;
        var cursorEnd = DateTime.MinValue;
        foreach (var (start, end) in ordered)
        {
            if (cursor is null) { cursor = start; cursorEnd = end; continue; }
            if (start <= cursorEnd) { if (end > cursorEnd) cursorEnd = end; continue; }
            minutes += (cursorEnd - cursor.Value).TotalMinutes;
            cursor = start;
            cursorEnd = end;
        }
        if (cursor is not null) minutes += (cursorEnd - cursor.Value).TotalMinutes;
        return (int)minutes;
    }

    // Candidates for one task: before its deadline, and on its planned date when it has one.
    private static List<Slot> Options(List<Slot> free, TodoItem todo, int minutes, DateTime horizon)
    {
        var cutoff = todo.Deadline is { } deadline && deadline < horizon ? deadline : horizon;
        IEnumerable<Slot> slots = free.Where(slot => slot.Start < cutoff)
            .Select(slot => new Slot(slot.Start, slot.End < cutoff ? slot.End : cutoff));
        if (todo.PlannedDate is { } planned)
        {
            var day = planned.ToDateTime(TimeOnly.MinValue);
            slots = slots.Where(slot => slot.Start >= day && slot.End <= day.AddDays(1));
        }
        return slots.Where(slot => slot.Minutes >= (todo.AllowSplit ? Math.Min(MinimumSplitMinutes, minutes) : minutes)).ToList();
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
