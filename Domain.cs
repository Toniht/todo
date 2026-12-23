using System.Text.Json.Serialization;

namespace PersonalPlanner;

internal sealed record CalendarEvent(Guid Id, string Title, DateTime Start, DateTime End, string Notes, int ReminderMinutes);

internal enum TodoQuadrant { ImportantUrgent, Important, Urgent, Neither }

[Flags]
internal enum DeadlineReminders { None = 0, DayBefore = 1, SameDay = 2 }

// Stage 3: a subtask carries its own optional deadline, clock time, reminders and completion date. Earlier files
// only have Id, Title and Done, which still load unchanged.
internal sealed record Subtask(Guid Id, string Title, bool Done, DateOnly? Due = null, TimeOnly? DueTime = null,
    TaskReminder[]? Reminders = null, DateOnly? CompletedOn = null)
{
    internal TaskReminder[] ReminderItems => Reminders ?? [];
    internal string DeadlineLabel => Due is not { } date ? "" : DueTime is { } time ? $"{date:M/d} {time:HH:mm}" : $"{date:M/d}";
}

// Stage 3: where a task stands on the board. Done keeps its original meaning (completed); a task that is not done is
// either not started or in progress. Older data without the field is "not started" unless it is done.
internal enum TaskStage { NotStarted, InProgress, Completed }


// Stage 2: repeating tasks. The rule is stored on the master task; the current occurrence is its Due (or PlannedDate).
internal enum RepeatFrequency { Daily, Weekly, Monthly, Yearly }

internal sealed record RepeatRule(RepeatFrequency Frequency, int Interval = 1, DayOfWeek[]? Days = null, int? AnchorDay = null, DateOnly? Until = null)
{
    internal string Summary => Recurrence.Describe(this);
}

// Stage 2: one custom reminder. Either a time of day on the anchor date (At) or a number of minutes before the anchor moment.
// The anchor moment is the deadline, else the execution start, else 09:00 on the planned date.
internal sealed record TaskReminder(Guid Id, TimeOnly? At, int? MinutesBefore);

internal sealed record Snooze(string Key, DateTime Until);

internal sealed record TodoItem(Guid Id, string Title, DateOnly? Due = null, int? Minutes = null, bool AllowSplit = false,
    bool Done = false, TodoQuadrant Quadrant = TodoQuadrant.Important, string? Color = null, string Notes = "",
    Subtask[]? Subtasks = null, bool AutoSchedule = true, TimeOnly? DueTime = null, DeadlineReminders Reminders = DeadlineReminders.None,
    bool InInbox = false, DateOnly? MyDayDate = null, int MyDayOrder = 0, Guid? ListId = null, Guid[]? TagIds = null,
    DateOnly? CompletedOn = null, DateOnly? PlannedDate = null, DateTime? ExecStart = null, DateTime? ExecEnd = null,
    RepeatRule? Repeat = null, TaskReminder[]? ReminderList = null, bool InProgress = false)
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
    // Databases written before lists and tags existed simply omit both fields.
    internal Guid[] Tags => TagIds ?? [];
    internal bool HasTag(Guid id) => TagIds is not null && Array.IndexOf(TagIds, id) >= 0;
    // Stage 2 fields are optional as well, so earlier files load unchanged.
    internal TaskReminder[] RemindersCustom => ReminderList ?? [];
    internal bool HasExec => ExecStart is { } start && ExecEnd is { } end && end > start;
    internal TaskStage Stage => Done ? TaskStage.Completed : InProgress ? TaskStage.InProgress : TaskStage.NotStarted;
    internal static string StageLabel(TaskStage stage) => stage switch { TaskStage.InProgress => "进行中", TaskStage.Completed => "已完成", _ => "待开始" };
    internal DateTime? Deadline => Due is not DateOnly date ? null
        : DueTime is TimeOnly time ? date.ToDateTime(time)
        : date == DateOnly.MaxValue ? DateTime.MaxValue : date.AddDays(1).ToDateTime(TimeOnly.MinValue);

    internal string DeadlineLabel => DueTime is TimeOnly time ? $"{time:HH:mm} 截止" : "截止";

    // The moment custom reminders refer to.
    internal DateTime? ReminderAnchor => Deadline ?? (HasExec ? ExecStart : null)
        ?? (PlannedDate is { } planned ? planned.ToDateTime(new TimeOnly(9, 0)) : null);

    // The date a repeating task advances from: the due date, else the planned date.
    internal DateOnly? RepeatAnchor => Due ?? PlannedDate;
}

internal sealed record TaskColor(string Key, string Swatch)
{
    // Shown in color menus; the key is what the database stores.
    internal string Name => Key switch
    {
        "rose" => "玫红", "orange" => "橙色", "gold" => "金黄", "green" => "绿色",
        "teal" => "青色", "blue" => "蓝色", "violet" => "紫色", _ => "灰蓝"
    };
}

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

internal sealed record ScheduleState(CalendarEvent[] Events, TodoItem[] Todos, TimeBlock[] Blocks, string[] SentReminders,
    TaskList[]? Lists = null, ListFolder[]? Folders = null, Tag[]? Tags = null, Snooze[]? Snoozes = null)
{
    // Earlier databases have no organization rows, so these JSON fields are absent rather than empty.
    internal TaskList[] ListItems => Lists ?? [];
    internal ListFolder[] FolderItems => Folders ?? [];
    internal Tag[] TagItems => Tags ?? [];
    internal Snooze[] SnoozeItems => Snoozes ?? [];

    internal static ScheduleState Empty => new([], [], [], []);
}

internal enum ViewMode { Day, Week, Month, Year, Agenda }
internal enum WidgetView { Today, Important, Week, Month, MyDay }
internal enum CaptureShortcut { ControlAltN, ControlShiftF9, Disabled }
internal enum TaskSort { Due, Title, Quadrant, Completed, Added }

// Stage 2: working hours per weekday. Index 0 is Monday. Breaks is "12:00-13:00;17:30-18:00" style text.
internal sealed record WorkdaySpec(bool Working, TimeOnly Start, TimeOnly End, string Breaks = "");

internal sealed record Preferences(int WorkStart = 9, int WorkEnd = 18, bool IncludeWeekends = false,
    bool WidgetVisible = false, double WidgetOpacity = .88, bool WidgetTopmost = false,
    bool WidgetPassThrough = false, double? WidgetX = null, double? WidgetY = null, double WidgetWidth = 436,
    double WidgetHeight = 528, WidgetView? WidgetMode = null, CaptureShortcut QuickCaptureShortcut = CaptureShortcut.ControlAltN,
    double SidebarWidth = 236, double DetailWidth = 348, bool SidebarCollapsed = false, bool DetailCollapsed = false,
    TaskSort TaskSortOrder = TaskSort.Due, bool TaskSortDescending = false, bool ShowCompletedTasks = false, bool CalendarTodoPanel = false,
    WorkdaySpec[]? WorkWeek = null)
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

    // The per-day table, derived from the original WorkStart/WorkEnd/IncludeWeekends fields when it was never edited.
    internal WorkdaySpec[] Workdays => WorkWeek is { Length: 7 } week ? week : Availability.LegacyWorkdays(WorkStart, WorkEnd, IncludeWeekends);
}

internal readonly record struct EntryKey(Guid Id, bool IsBlock, bool IsExec = false);

internal sealed record CalendarEntry(EntryKey Key, string Title, DateTime Start, DateTime End, int ReminderMinutes,
    bool Locked = false, bool Done = false, TaskColor? Color = null);

internal static class CalendarDates
{
    internal static readonly string[] Days = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];

    internal static DateTime Monday(DateTime date) => date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);

    internal static DateOnly Monday(DateOnly date) => DateOnly.FromDateTime(Monday(date.ToDateTime(TimeOnly.MinValue)));

    internal static DateTime MonthStart(DateTime date) => new(date.Year, date.Month, 1);
    internal static DateTime PeriodStart(DateTime date, ViewMode view) => view switch
    {
        ViewMode.Week => Monday(date),
        ViewMode.Month => MonthStart(date),
        ViewMode.Year => new DateTime(date.Year, 1, 1),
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
