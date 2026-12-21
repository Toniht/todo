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
    }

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

    internal void CaptureTodo(string title, DateOnly? day = null) => Save(new TodoItem(Guid.NewGuid(), title, AutoSchedule: false,
        InInbox: day is null, MyDayDate: day, MyDayOrder: day is { } date ? NextMyDayOrder(date) : 0));

    private int NextMyDayOrder(DateOnly date) => MyDayTodos(date).Select(item => item.MyDayOrder).DefaultIfEmpty(-1).Max() + 1;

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
    internal void Save(TodoItem item) => Commit(State with { Todos = Replace(State.Todos, item, value => value.Id) });
    internal void Save(TimeBlock item) => Commit(State with { Blocks = Replace(State.Blocks, item, value => value.Id) });

    internal void Delete(EntryKey key) => Commit(key.IsBlock
        ? State with { Blocks = State.Blocks.Where(item => item.Id != key.Id).ToArray() }
        : State with { Events = State.Events.Where(item => item.Id != key.Id).ToArray() });

    internal void DeleteTodo(Guid id) => Commit(State with
    {
        Todos = State.Todos.Where(item => item.Id != id).ToArray(),
        Blocks = State.Blocks.Where(item => item.TodoId != id).ToArray()
    });

    internal void Move(EntryKey key, DateTime start, DateTime end)
    {
        if (key.IsBlock)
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
        var removed = plan.Removed.Select(item => item.Block.Id).ToHashSet();
        Commit(State with { Blocks = State.Blocks.Where(block => !removed.Contains(block.Id)).Concat(plan.Added).ToArray() });
    }

    internal void Undo()
    {
        if (undo is null) return;
        var restored = undo with { SentReminders = State.SentReminders };
        Commit(restored, remember: false);
    }

    internal void SavePreferences(Preferences settings)
    {
        if (settings == Settings) return;
        store.Write("preferences", settings);
        Settings = settings;
    }

    internal PendingReminder[] DueReminders(DateTime now, IReadOnlySet<string> queued)
    {
        var sent = State.SentReminders.ToHashSet();
        var cutoff = now.AddMinutes(-5);
        var calendar = Entries().Where(item => !item.Done && item.ReminderMinutes >= 0
                && item.Start.AddMinutes(-item.ReminderMinutes) <= now)
            .Select(item => new PendingReminder($"{item.Start.Ticks}:{item.Key.Id}:{item.ReminderMinutes}",
                item.Start, $"{item.Start:HH:mm}  {item.Title}"))
            .Where(item => item.SortTime >= cutoff || queued.Contains(item.Key));
        var deadlines = DeadlineReminderCandidates().Where(item => item.SortTime <= now
            && (item.SortTime.Date == now.Date || queued.Contains(item.Key)));
        return calendar.Concat(deadlines).Where(item => !sent.Contains(item.Key)).OrderBy(item => item.SortTime).ToArray();
    }

    private IEnumerable<PendingReminder> DeadlineReminderCandidates()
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
    }

    internal void MarkRemindersSent(IEnumerable<PendingReminder> reminders, DateTime now)
    {
        var cutoff = now.AddDays(-2).Ticks;
        var retained = State.SentReminders.Where(key => long.TryParse(key.Split(':', 2)[0], out var ticks) && ticks >= cutoff);
        var updated = State with { SentReminders = retained.Concat(reminders.Select(item => item.Key)).Distinct().ToArray() };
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

    private static T[] Replace<T>(T[] values, T item, Func<T, Guid> id)
    {
        var idToReplace = id(item);
        return values.Where(value => id(value) != idToReplace).Append(item).ToArray();
    }
}
