namespace PersonalPlanner;

internal sealed record PendingReminder(string Key, DateTime SortTime, string Text);

internal sealed class ScheduleService
{
    private readonly SqliteStore store;
    private ScheduleState? undo;
    private int revision;

    internal ScheduleService(SqliteStore store)
    {
        this.store = store;
        State = store.Read("schedule", ScheduleState.Empty);
        Settings = store.Read("preferences", new Preferences());
    }

    internal event Action? Changed;
    internal ScheduleState State { get; private set; }
    internal Preferences Settings { get; private set; }
    internal bool CanUndo => undo is not null;
    internal ScheduleState? UndoState() => undo;

    internal IEnumerable<CalendarEntry> Entries()
    {
        foreach (var item in State.Events)
            yield return new(new(item.Id, false), item.Title, item.Start, item.End, item.ReminderMinutes);

        var todos = State.Todos.ToDictionary(todo => todo.Id);
        foreach (var item in State.Blocks)
        {
            if (todos.TryGetValue(item.TodoId, out var todo))
                yield return new(new(item.Id, true), todo.Title, item.Start, item.End, item.ReminderMinutes, item.Locked,
                    item.Done || todo.Done, TodoPalette.For(todo));
        }
        // Stage 2: a task's own execution window is a calendar entry of its own kind; it never replaces due or planned dates.
        foreach (var todo in State.Todos)
            if (todo.HasExec && !todo.Done)
                yield return new(new(todo.Id, false, true), todo.Title, todo.ExecStart!.Value, todo.ExecEnd!.Value, -1, false, false, TodoPalette.For(todo));
    }

    // Everything that occupies calendar time between two moments: fixed events, scheduled blocks and execution windows.
    internal BusySlot[] Busy(DateTime start, DateTime end) => Entries()
        .Where(item => !item.Done && item.End > start && item.Start < end)
        .Select(item => new BusySlot(item.Start, item.End)).ToArray();

    internal DayLoad Load(DateTime day) => Availability.Load(Settings, day, Busy(day.Date, day.Date.AddDays(1)));

    internal CalendarEntry[] Entries(DateTime start, DateTime end) => Entries()
        .Where(item => CalendarDates.Overlaps(start, end, item.Start, item.End))
        .OrderBy(item => item.Start).ThenBy(item => item.End).ToArray();

    internal ILookup<DateOnly, TodoItem> Deadlines(DateTime start, DateTime end)
    {
        var first = DateOnly.FromDateTime(start);
        var last = DateOnly.FromDateTime(end);
        return OpenTodosWithDueDate().Where(todo => todo.Due >= first && todo.Due < last)
            .OrderBy(todo => todo.DueTime ?? TimeOnly.MaxValue).ThenBy(todo => todo.Quadrant)
            .ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToLookup(todo => todo.Due!.Value);
    }

    internal ILookup<DateOnly, TodoItem> DeadlineAgenda() => OpenTodosWithDueDate()
        .OrderBy(todo => todo.Due).ThenBy(todo => todo.Quadrant)
        .ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToLookup(todo => todo.Due!.Value);

    private IEnumerable<TodoItem> OpenTodosWithDueDate() => State.Todos.Where(todo => !todo.Done && todo.Due.HasValue);

    internal TodoItem[] ImportantTodos() => State.Todos
        .Where(todo => !todo.Done && todo.Quadrant is (TodoQuadrant.ImportantUrgent or TodoQuadrant.Important))
        .OrderBy(todo => todo.Quadrant).ThenBy(todo => todo.Deadline ?? DateTime.MaxValue)
        .ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToArray();

    internal TodoItem[] InboxTodos() => State.Todos.Reverse().Where(todo => todo.InInbox && !todo.Done).ToArray();

    internal TodoItem[] MyDayTodos(DateOnly date) => State.Todos.Where(todo => todo.MyDayDate == date)
        .OrderBy(todo => todo.MyDayOrder).ToArray();

    internal TodoItem[] MyDaySuggestions(DateOnly date) => State.Todos.Where(todo => !todo.Done && todo.MyDayDate != date)
        .OrderBy(todo => todo.Due is { } due && due <= date ? 0
            : todo.MyDayDate is { } previous && date.DayNumber - previous.DayNumber == 1 ? 1
            : todo.Quadrant is TodoQuadrant.ImportantUrgent or TodoQuadrant.Important ? 2 : 3)
        .ThenBy(todo => todo.Deadline ?? DateTime.MaxValue).ThenBy(todo => todo.Quadrant)
        .ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToArray();

    internal TodoItem? Find(Guid id) => State.Todos.FirstOrDefault(todo => todo.Id == id);

    internal TodoItem CaptureTodo(string title, DateOnly? day = null, DateOnly? due = null, TimeOnly? dueTime = null,
        Guid? listId = null, Guid? tagId = null, bool inbox = false)
    {
        var tags = tagId is { } tag ? new[] { tag } : null;
        var todo = new TodoItem(Guid.NewGuid(), title, Due: due, DueTime: dueTime, AutoSchedule: false, InInbox: inbox && listId is null,
            MyDayDate: day, MyDayOrder: day is { } date ? NextMyDayOrder(date) : 0, ListId: listId, TagIds: tags);
        Save(todo);
        return todo;
    }

    private int NextMyDayOrder(DateOnly date) => MyDayTodos(date).Select(item => item.MyDayOrder).DefaultIfEmpty(-1).Max() + 1;

    internal IEnumerable<TaskList> Lists => State.ListItems;
    internal IEnumerable<ListFolder> Folders => State.FolderItems;
    internal IEnumerable<Tag> Tags => State.TagItems;

    internal void SaveList(TaskList list) => Commit(Organization.SaveList(State, list));
    internal void DeleteList(Guid id) => Commit(Organization.DeleteList(State, id));
    internal void SaveFolder(ListFolder folder) => Commit(Organization.SaveFolder(State, folder));
    internal void DeleteFolder(Guid id) => Commit(Organization.DeleteFolder(State, id));
    internal void SaveTag(Tag tag) => Commit(Organization.SaveTag(State, tag));
    internal void DeleteTag(Guid id) => Commit(Organization.DeleteTag(State, id));

    internal void SetTodoList(Guid id, Guid? listId)
    {
        if (Find(id) is { } todo) Save(Organization.WithList(todo, State.ListItems.Any(list => list.Id == listId) ? listId : null));
    }

    internal void SetTodoTag(Guid id, Guid tagId, bool added)
    {
        if (Find(id) is { } todo) Save(Organization.WithTag(todo, tagId, added));
    }

    // Batch operations apply to every id that still exists; ids from other views are ignored so nothing hidden is touched.
    // Batch operations apply to every id that still exists; ids from other views are ignored so nothing hidden is touched.
    internal void SaveTodos(IEnumerable<Guid> ids, Func<TodoItem, TodoItem> change)
    {
        var selected = ids.ToHashSet();
        var todos = State.Todos;
        var blocks = State.Blocks;
        foreach (var todo in State.Todos.Where(todo => selected.Contains(todo.Id)).ToArray())
            (todos, blocks) = Apply(todos, blocks, Normalize(change(todo)));
        if (ReferenceEquals(todos, State.Todos) && ReferenceEquals(blocks, State.Blocks)) return;
        Commit(State with { Todos = todos, Blocks = blocks });
    }

    internal void Complete(IEnumerable<Guid> ids, bool done) => SaveTodos(ids, todo => todo with { Done = done });
    // Removing the deadline also removes a rule that then has no date left to repeat from, exactly as the detail pane does.
    internal void SetDue(IEnumerable<Guid> ids, DateOnly? due) => SaveTodos(ids, todo => todo with
        { Due = due, DueTime = due is null ? null : todo.DueTime, Reminders = due is null ? DeadlineReminders.None : todo.Reminders,
          Repeat = due is null && todo.PlannedDate is null ? null : todo.Repeat });
    internal void MoveToList(IEnumerable<Guid> ids, Guid? listId) => SaveTodos(ids, todo => Organization.WithList(todo, listId));
    internal void Tag(IEnumerable<Guid> ids, Guid tagId, bool added) => SaveTodos(ids, todo => Organization.WithTag(todo, tagId, added));
    internal void SetColor(IEnumerable<Guid> ids, string? color) => SaveTodos(ids, todo => todo with { Color = color });
    internal void SetQuadrant(IEnumerable<Guid> ids, TodoQuadrant quadrant) => SaveTodos(ids, todo => todo with { Quadrant = quadrant });

    // Stage 3: board stage. Completed goes through the normal completion path (so a repeating task advances once),
    // the other two stages only reopen the task; dates and every other field stay untouched.
    internal void SetStage(IEnumerable<Guid> ids, TaskStage stage) => SaveTodos(ids, todo => stage switch
    {
        TaskStage.Completed => todo with { Done = true },
        TaskStage.InProgress => todo with { Done = false, InProgress = true },
        _ => todo with { Done = false, InProgress = false }
    });

    internal void DeleteTodos(IEnumerable<Guid> ids)
    {
        var selected = ids.ToHashSet();
        Commit(State with
        {
            Todos = State.Todos.Where(todo => !selected.Contains(todo.Id)).ToArray(),
            Blocks = State.Blocks.Where(block => !selected.Contains(block.TodoId)).ToArray()
        });
    }

    private TodoItem Normalize(TodoItem todo)
    {
        var normalized = Organization.NormalizeCompletion(todo, DateOnly.FromDateTime(DateTime.Today));
        // An execution window without both ends in order is not a window.
        if (normalized.ExecStart is null || normalized.ExecEnd is null || normalized.ExecEnd <= normalized.ExecStart)
            normalized = normalized with { ExecStart = null, ExecEnd = null };
        if (normalized.ReminderList is { Length: 0 }) normalized = normalized with { ReminderList = null };
        // A subtask that is not done never carries a completion date; completed subtasks without a date (older data)
        // are left alone and only receive a date when they are completed from now on.
        if (normalized.Subtasks is { } subtasks && subtasks.Any(item => !item.Done && item.CompletedOn is not null))
            normalized = normalized with { Subtasks = subtasks.Select(item => item.Done ? item : item with { CompletedOn = null }).ToArray() };
        // A rule without any date to repeat from would be dangling; it is dropped.
        if (normalized.Repeat is not null && normalized.RepeatAnchor is null) normalized = normalized with { Repeat = null };
        return normalized;
    }

    internal void FileInboxTodo(Guid id)
    {
        if (State.Todos.FirstOrDefault(todo => todo.Id == id) is { InInbox: true } todo) Save(todo with { InInbox = false });
    }

    internal void SetMyDay(Guid id, DateOnly date, bool selected)
    {
        var todo = State.Todos.FirstOrDefault(item => item.Id == id);
        if (todo is null || (todo.MyDayDate == date) == selected || (selected && todo.Done)) return;
        var order = selected ? NextMyDayOrder(date) : 0;
        Save(todo with { MyDayDate = selected ? date : null, MyDayOrder = order, InInbox = selected ? false : todo.InInbox });
    }

    internal void ShiftMyDay(Guid id, DateOnly date, int direction)
    {
        var items = MyDayTodos(date);
        var index = Array.FindIndex(items, item => item.Id == id);
        var destination = index + direction;
        if (index < 0 || destination < 0 || destination >= items.Length || destination == index) return;
        (items[index], items[destination]) = (items[destination], items[index]);
        var positions = items.Select((item, position) => (item.Id, position)).ToDictionary(item => item.Id, item => item.position);
        Commit(State with { Todos = State.Todos.Select(todo => positions.TryGetValue(todo.Id, out var order)
            ? todo with { MyDayOrder = order } : todo).ToArray() });
    }

    internal CalendarEntry[] Conflicts(EntryKey key, DateTime start, DateTime end) => Entries(start, end)
        .Where(item => item.Key != key && !item.Done).ToArray();

    internal void Save(CalendarEvent item) => Commit(State with { Events = Replace(State.Events, item, value => value.Id) });

    internal void Save(TodoItem item)
    {
        var (todos, blocks) = Apply(State.Todos, State.Blocks, Normalize(item));
        // A save that changes nothing (for example a stale completion snapshot) leaves the undo history untouched.
        if (ReferenceEquals(todos, State.Todos) && ReferenceEquals(blocks, State.Blocks)) return;
        Commit(State with { Todos = todos, Blocks = blocks });
    }

    internal void Save(TimeBlock item) => Commit(State with { Blocks = Replace(State.Blocks, item, value => value.Id) });

    // Applies one edited task. Completing the current occurrence of a repeating task keeps a finished copy and moves the
    // master to its next occurrence (or drops the rule when it ended) in the same step, so undoing restores both.
    // The time blocks of the finished occurrence move to the copy, so the next occurrence starts without old reservations.
    // A completion submitted for an occurrence that was already advanced (a stale snapshot) changes nothing, so repeating
    // the same submission never creates a second copy.
    private (TodoItem[] Todos, TimeBlock[] Blocks) Apply(TodoItem[] todos, TimeBlock[] blocks, TodoItem changed)
    {
        var previous = todos.FirstOrDefault(todo => todo.Id == changed.Id);
        var today = DateOnly.FromDateTime(DateTime.Today);
        // Parent and child completion: completing the task completes its subtasks, keeping their deadlines and reminders
        // (completed subtasks stay silent). This also applies to a task created as completed. Reopening a parent leaves
        // the subtasks exactly as they are. A subtask that turns completed without a date gets today's date; subtasks
        // that were already completed in older data keep their missing date instead of being stamped retroactively.
        if (changed.Done && changed.Subtasks is { } pending && (previous is null || !previous.Done))
            changed = changed with { Subtasks = pending.Select(item => item.Done ? item : item with { Done = true, CompletedOn = today }).ToArray() };
        else if (changed.Subtasks is { } edited && previous?.Subtasks is { } before)
            changed = changed with { Subtasks = edited.Select(item => item.Done && item.CompletedOn is null && before.FirstOrDefault(old => old.Id == item.Id) is { Done: false }
                ? item with { CompletedOn = today } : item).ToArray() };
        // Reopening leaves the stage to the caller: the completion circle and the board say explicitly where it goes.
        if (previous is not { Repeat: { } rule, Done: false } || !changed.Done) return (Replace(todos, changed, value => value.Id), blocks);
        if (changed.RepeatAnchor != previous.RepeatAnchor) return (todos, blocks);
        var next = Recurrence.Next(rule, previous);
        var master = Recurrence.Advanced(changed, next);
        // The last occurrence leaves the completed master itself; only a continuing rule produces a finished copy.
        if (next is null) return (Replace(todos, master, value => value.Id), blocks);
        var copy = Recurrence.FinishedCopy(changed, DateOnly.FromDateTime(DateTime.Today));
        return ([.. Replace(todos, master, value => value.Id), copy],
            [.. blocks.Select(block => block.TodoId == changed.Id ? block with { TodoId = copy.Id } : block)]);
    }

    internal void Delete(EntryKey key) => Commit(key.IsExec
        ? State with { Todos = State.Todos.Select(todo => todo.Id == key.Id ? todo with { ExecStart = null, ExecEnd = null } : todo).ToArray() }
        : key.IsBlock
        ? State with { Blocks = State.Blocks.Where(item => item.Id != key.Id).ToArray() }
        : State with { Events = State.Events.Where(item => item.Id != key.Id).ToArray() });

    internal void DeleteTodo(Guid id) => Commit(State with
    {
        Todos = State.Todos.Where(item => item.Id != id).ToArray(),
        Blocks = State.Blocks.Where(item => item.TodoId != id).ToArray()
    });

    internal void Move(EntryKey key, DateTime start, DateTime end)
    {
        if (key.IsExec)
        {
            // Dragging the execution window reschedules only that window; due and planned dates stay as they are.
            if (Find(key.Id) is { } exec) Save(exec with { ExecStart = start, ExecEnd = end });
        }
        else if (key.IsBlock)
        {
            var item = State.Blocks.First(block => block.Id == key.Id);
            Save(item with { Start = start, End = end, Locked = true });
        }
        else
        {
            var item = State.Events.First(calendarEvent => calendarEvent.Id == key.Id);
            Save(item with { Start = start, End = end });
        }
    }

    internal Plan BuildPlan(DateTime now) => Planner.Build(State, Settings, now, revision);

    internal void Accept(Plan plan)
    {
        if (plan.Revision != revision) throw new InvalidOperationException("日程已修改，请重新生成建议。");
        if (plan.SettingsStamp != Planner.Stamp(Settings)) throw new InvalidOperationException("工作时段设置已更改，请重新生成排程建议。");
        var removed = plan.Removed.Select(item => item.Block.Id).ToHashSet();
        Commit(State with { Blocks = State.Blocks.Where(block => !removed.Contains(block.Id)).Concat(plan.Added).ToArray() });
    }

    internal void Undo()
    {
        if (undo is null) return;
        // Reminder bookkeeping is runtime state: what was shown and what is postponed stays as it is now.
        var restored = undo with { SentReminders = State.SentReminders, Snoozes = State.Snoozes };
        Commit(restored, remember: false);
    }

    internal void SavePreferences(Preferences settings)
    {
        if (settings == Settings) return;
        store.Write("preferences", settings);
        Settings = settings;
    }

    // Reminders that should be shown now. A reminder fires once per anchor: keys carry the anchor moment, so changing a
    // date or time re-arms it, a completed or deleted task produces no candidates, and a snoozed reminder fires again
    // after its snooze even on the next day.
    internal PendingReminder[] DueReminders(DateTime now, IReadOnlySet<string> queued)
    {
        var candidates = CalendarReminderCandidates().Concat(TaskReminderCandidates()).ToArray();
        var sent = State.SentReminders.ToHashSet();
        var snoozed = State.SnoozeItems.ToDictionary(item => item.Key, item => item.Until);
        // Snoozes whose task no longer produces the reminder are dropped so nothing can fire from an old binding.
        var keys = candidates.Select(item => item.Key).ToHashSet();
        var stale = State.SnoozeItems.Where(item => !keys.Contains(item.Key)).ToArray();
        if (stale.Length > 0) PruneSnoozes(stale.Select(item => item.Key).ToArray());
        var result = new List<PendingReminder>();
        foreach (var item in candidates)
        {
            if (item.SortTime > now) continue;
            // Snoozed reminders are exempt from the same-day rule: one postponed past midnight still fires.
            if (snoozed.TryGetValue(item.Key, out var until))
            {
                if (until <= now) result.Add(item);
                continue;
            }
            if (sent.Contains(item.Key)) continue;
            // Anything from earlier today that was never shown (the program was closed, or the reminder was delayed)
            // is still delivered; older days are not replayed.
            if (item.SortTime.Date == now.Date || queued.Contains(item.Key)) result.Add(item);
        }
        return result.OrderBy(item => item.SortTime).ToArray();
    }

    // Reminder keys that are still relevant for an open reminder window: producible now and not postponed into the future.
    internal IEnumerable<string> PendingReminderKeys(DateTime now)
    {
        var postponed = State.SnoozeItems.Where(item => item.Until > now).Select(item => item.Key).ToHashSet();
        return ReminderKeys().Where(key => !postponed.Contains(key));
    }

    // Every reminder key the current data can still produce; used to retire reminder windows whose task changed.
    internal IEnumerable<string> ReminderKeys() => CalendarReminderCandidates().Concat(TaskReminderCandidates()).Select(item => item.Key);

    private IEnumerable<PendingReminder> CalendarReminderCandidates() => Entries()
        .Where(item => !item.Done && item.ReminderMinutes >= 0)
        .Select(item => new PendingReminder($"{item.Start.Ticks}:{item.Key.Id}:{item.ReminderMinutes}", item.Start.AddMinutes(-item.ReminderMinutes), $"{item.Start:HH:mm}  {item.Title}"));

    // Legacy deadline reminders (the two check boxes) plus stage 2 custom reminders and execution-start reminders.
    private IEnumerable<PendingReminder> TaskReminderCandidates()
    {
        var morning = new TimeOnly(9, 0);
        foreach (var todo in OpenTodosWithDueDate().Where(todo => todo.Reminders != DeadlineReminders.None))
        {
            var due = todo.Due!.Value;
            var text = $"{due:M/d} 截止  {todo.Title}";
            if (todo.Reminders.HasFlag(DeadlineReminders.DayBefore) && due > DateOnly.MinValue)
            {
                var time = due.AddDays(-1).ToDateTime(morning);
                yield return new($"{time.Ticks}:{todo.Id}:deadline-before", time, text);
            }
            if (todo.Reminders.HasFlag(DeadlineReminders.SameDay))
            {
                var time = due.ToDateTime(todo.DueTime is { } dueTime && dueTime < morning ? dueTime : morning);
                yield return new($"{time.Ticks}:{todo.Id}:deadline-day", time, text);
            }
        }
        foreach (var todo in State.Todos.Where(todo => !todo.Done))
        {
            if (todo.HasExec)
                yield return new($"{todo.ExecStart!.Value.Ticks}:{todo.Id}:exec", todo.ExecStart!.Value, $"{todo.ExecStart:M/d HH:mm} 开始执行  {todo.Title}");
            // Subtasks remind on their own: each carries its own deadline and reminder list, keyed by parent and subtask.
            foreach (var subtask in todo.Checklist.Where(item => !item.Done))
            {
                if (subtask.Due is not { } subDue) continue;
                var subAnchor = subDue.ToDateTime(subtask.DueTime ?? new TimeOnly(23, 59));
                foreach (var reminder in subtask.ReminderItems)
                {
                    var time = reminder.At is { } subAt ? subDue.ToDateTime(subAt) : subAnchor.AddMinutes(-Math.Clamp(reminder.MinutesBefore ?? 0, 0, 525600));
                    var detail = reminder.At is { } subClock ? $"{subClock:HH:mm}" : $"提前 {DescribeMinutes(reminder.MinutesBefore ?? 0)}";
                    yield return new($"{time.Ticks}:{todo.Id}:sub:{subtask.Id}:custom:{reminder.Id}", time, $"{time:M/d HH:mm}  子任务「{subtask.Title}」属于「{todo.Title}」（{detail}）");
                }
            }
            if (todo.ReminderAnchor is not { } anchor) continue;
            // A time of day refers to the task's date (due, else planned, else the execution day); a deadline without a
            // clock time ends at midnight, so using the deadline moment would push a 09:30 reminder to the next day.
            var date = todo.Due ?? todo.PlannedDate ?? DateOnly.FromDateTime(todo.ExecStart!.Value);
            foreach (var reminder in todo.RemindersCustom)
            {
                var time = reminder.At is { } at ? date.ToDateTime(at) : anchor.AddMinutes(-Math.Clamp(reminder.MinutesBefore ?? 0, 0, 525600));
                var detail = reminder.At is { } clock ? $"{clock:HH:mm}" : $"提前 {DescribeMinutes(reminder.MinutesBefore ?? 0)}";
                yield return new($"{time.Ticks}:{todo.Id}:custom:{reminder.Id}", time, $"{time:M/d HH:mm}  {todo.Title}（{detail}）");
            }
        }
    }

    internal static string DescribeMinutes(int minutes) => minutes >= 1440 ? $"{minutes / 1440} 天" : minutes >= 60 ? $"{minutes / 60} 小时" : $"{minutes} 分钟";

    private void PruneSnoozes(string[] keys)
    {
        var dropped = keys.ToHashSet();
        var updated = State with { Snoozes = State.SnoozeItems.Where(item => !dropped.Contains(item.Key)).ToArray() };
        store.Write("schedule", updated);
        State = updated;
    }

    // Postpones reminders that were already shown; they fire again once the snooze ends.
    internal void Snooze(IEnumerable<string> keys, DateTime until)
    {
        var postponed = keys.ToHashSet();
        if (postponed.Count == 0) return;
        var updated = State with
        {
            SentReminders = State.SentReminders.Where(key => !postponed.Contains(key)).ToArray(),
            Snoozes = [.. State.SnoozeItems.Where(item => !postponed.Contains(item.Key)), .. postponed.Select(key => new Snooze(key, until))]
        };
        store.Write("schedule", updated);
        State = updated;
    }

    internal void MarkRemindersSent(IEnumerable<PendingReminder> reminders, DateTime now)
    {
        var cutoff = now.AddDays(-2).Ticks;
        var shown = reminders.Select(item => item.Key).ToHashSet();
        var retained = State.SentReminders.Where(key => long.TryParse(key.Split(':', 2)[0], out var ticks) && ticks >= cutoff);
        var updated = State with
        {
            SentReminders = retained.Concat(shown).Distinct().ToArray(),
            // Only snoozes whose reminder was actually delivered now are cleared; snoozes still waiting keep waiting.
            Snoozes = State.SnoozeItems.Where(item => !shown.Contains(item.Key)).ToArray()
        };
        store.Write("schedule", updated);
        State = updated;
    }

    private void Commit(ScheduleState updated, bool remember = true)
    {
        store.Write("schedule", updated);
        undo = remember ? State : null;
        State = updated;
        revision++;
        Changed?.Invoke();
    }

    // Saving an existing item keeps its position in the array, so the "added order" sort is stable across edits.
    private static T[] Replace<T>(T[] values, T item, Func<T, Guid> id)
    {
        var idToReplace = id(item);
        var index = Array.FindIndex(values, value => id(value) == idToReplace);
        if (index < 0) return [.. values, item];
        var updated = (T[])values.Clone();
        updated[index] = item;
        return updated;
    }
}
