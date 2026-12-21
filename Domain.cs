using System.Text.Json.Serialization;

namespace PersonalPlanner;

internal sealed record CalendarEvent(Guid Id, string Title, DateTime Start, DateTime End, string Notes, int ReminderMinutes);

internal enum TodoQuadrant { ImportantUrgent, Important, Urgent, Neither }

[Flags]
internal enum DeadlineReminders { None = 0, DayBefore = 1, SameDay = 2 }

internal sealed record Subtask(Guid Id, string Title, bool Done);

internal sealed record TodoItem(Guid Id, string Title, DateOnly? Due = null, int? Minutes = null, bool AllowSplit = false,
    bool Done = false, TodoQuadrant Quadrant = TodoQuadrant.Important, string? Color = null, string Notes = "",
    Subtask[]? Subtasks = null, bool AutoSchedule = true, TimeOnly? DueTime = null, DeadlineReminders Reminders = DeadlineReminders.None,
    bool InInbox = false, DateOnly? MyDayDate = null, int MyDayOrder = 0)
{
    // Existing databases store the original three-level priority under this name.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Priority
    {
        get => null;
        init
        {
            if (value is int priority)
                Quadrant = priority switch { 2 => TodoQuadrant.ImportantUrgent, 0 => TodoQuadrant.Neither, _ => TodoQuadrant.Important };
        }
    }

    internal Subtask[] Checklist => Subtasks ?? [];
    internal DateTime? Deadline => Due is not DateOnly date ? null
        : DueTime is TimeOnly time ? date.ToDateTime(time)
        : date == DateOnly.MaxValue ? DateTime.MaxValue : date.AddDays(1).ToDateTime(TimeOnly.MinValue);

    internal string DeadlineLabel => DueTime is TimeOnly time ? $"{time:HH:mm} 截止" : "截止";
}

internal sealed record TaskColor(string Key, string Swatch);

internal static class TodoPalette
{
    internal static readonly TaskColor[] Colors =
    [
        new("rose", "#D7547D"),
        new("orange", "#D88740"),
        new("gold", "#C5A332"),
        new("green", "#439968"),
        new("teal", "#3E9F9A"),
        new("blue", "#468EC5"),
        new("violet", "#936EC8"),
        new("slate", "#7789AA")
    ];

    internal static TaskColor? For(TodoItem todo) => Colors.FirstOrDefault(color => color.Key == todo.Color);
}

internal static class TodoQuadrants
{
    internal static string Label(TodoQuadrant quadrant) => quadrant switch
    {
        TodoQuadrant.ImportantUrgent => "重要且紧急",
        TodoQuadrant.Important => "重要不紧急",
        TodoQuadrant.Urgent => "不重要但紧急",
        _ => "不重要不紧急"
    };
}

internal sealed record TimeBlock(Guid Id, Guid TodoId, DateTime Start, DateTime End, bool Locked, bool Done, int ReminderMinutes);

internal sealed record ScheduleState(CalendarEvent[] Events, TodoItem[] Todos, TimeBlock[] Blocks, string[] SentReminders)
{
    internal static ScheduleState Empty => new([], [], [], []);
}

internal enum ViewMode { Day, Week, Month }
internal enum WidgetView { Today, Important, Week, Month, MyDay }
internal enum CaptureShortcut { ControlAltN, ControlShiftF9, Disabled }

internal sealed record Preferences(int WorkStart = 9, int WorkEnd = 18, bool IncludeWeekends = false,
    bool WidgetVisible = false, double WidgetOpacity = .88, bool WidgetTopmost = false,
    bool WidgetPassThrough = false, double? WidgetX = null, double? WidgetY = null, double WidgetWidth = 436,
    double WidgetHeight = 528, WidgetView? WidgetMode = null, CaptureShortcut QuickCaptureShortcut = CaptureShortcut.ControlAltN)
{
    // Earlier releases saved the two desktop views as a month flag.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WidgetMonth
    {
        get => null;
        init
        {
            if (WidgetMode is null && value is bool month) WidgetMode = month ? WidgetView.Month : WidgetView.Week;
        }
    }
}

internal readonly record struct EntryKey(Guid Id, bool IsBlock);

internal sealed record CalendarEntry(EntryKey Key, string Title, DateTime Start, DateTime End, int ReminderMinutes,
    bool Locked = false, bool Done = false, TaskColor? Color = null);

internal static class CalendarDates
{
    internal static readonly string[] Days = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];

    internal static DateTime Monday(DateTime date) => date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);

    internal static DateTime MonthStart(DateTime date) => new(date.Year, date.Month, 1);
    internal static DateTime PeriodStart(DateTime date, ViewMode view) => view switch
    {
        ViewMode.Week => Monday(date),
        ViewMode.Month => MonthStart(date),
        _ => date.Date
    };

    internal static DateTime FollowToday(DateTime date, DateTime previousToday, DateTime today, ViewMode view) =>
        PeriodStart(date, view) == PeriodStart(previousToday, view) ? today : date;


    internal static (DateTime Start, int Weeks) MonthGrid(DateTime date)
    {
        var first = MonthStart(date);
        var start = Monday(first);
        var last = first.AddMonths(1).AddDays(-1);
        return (start, (last - start).Days / 7 + 1);
    }

    internal static string Day(DateTime date) => Days[((int)date.DayOfWeek + 6) % 7];

    internal static bool Overlaps(DateTime start, DateTime end, DateTime otherStart, DateTime otherEnd) =>
        start < otherEnd && otherStart < end;

    internal static string Interval(DateTime start, DateTime end) => start.Date == end.Date
        ? $"{start:M/d} {start:HH:mm}–{end:HH:mm}"
        : $"{start:M/d HH:mm}–{end:M/d HH:mm}";
}
