namespace PersonalPlanner;

// Smart lists are read-only views whose membership depends only on the local due date and completion state.
internal enum SmartList { All, Today, Tomorrow, Next7Days, Completed }

internal static class SmartLists
{
    internal static readonly SmartList[] Ordered = [SmartList.All, SmartList.Today, SmartList.Tomorrow, SmartList.Next7Days, SmartList.Completed];

    internal static string Label(SmartList list) => list switch
    {
        SmartList.Today => "今天",
        SmartList.Tomorrow => "明天",
        SmartList.Next7Days => "未来7天",
        SmartList.Completed => "已完成",
        _ => "全部"
    };

    // Shown under the list title so the boundary is visible where it is used.
    internal static string Description(SmartList list) => list switch
    {
        SmartList.Today => "截止日期是今天的未完成任务",
        SmartList.Tomorrow => "截止日期是明天的未完成任务",
        SmartList.Next7Days => "截止日期在今天起 7 天内（含今天）的未完成任务",
        SmartList.Completed => "所有已完成的任务，不论日期和清单",
        _ => "所有任务，包含没有日期的任务"
    };

    internal static string Glyph(SmartList list) => list switch
    {
        SmartList.Today => "\uE787",
        SmartList.Tomorrow => "\uE823",
        SmartList.Next7Days => "\uE81E",
        SmartList.Completed => "\uE81C",
        _ => "\uE73A"
    };

    // Boundaries, in local dates:
    //   All        every task regardless of list, date or origin; completed tasks count only when showCompleted is set.
    //   Today      not done and Due == today. Overdue tasks are intentionally not part of it.
    //   Tomorrow   not done and Due == today + 1.
    //   Next7Days  not done and today <= Due <= today + 6, which is seven natural days including today.
    //   Completed  done, whatever the due date. showCompleted does not apply.
    internal static bool Includes(SmartList list, TodoItem todo, DateOnly today, bool showCompleted) => list switch
    {
        SmartList.Today => !todo.Done && todo.Due == today,
        SmartList.Tomorrow => !todo.Done && todo.Due == today.AddDays(1),
        SmartList.Next7Days => !todo.Done && todo.Due is { } due && due.DayNumber - today.DayNumber is >= 0 and <= 6,
        SmartList.Completed => todo.Done,
        _ => showCompleted || !todo.Done
    };

    internal static IEnumerable<TodoItem> Filter(SmartList list, IEnumerable<TodoItem> todos, DateOnly today, bool showCompleted) =>
        todos.Where(todo => Includes(list, todo, today, showCompleted));

    // The date a task typed into a smart list gets when the text itself names no date.
    internal static DateOnly? DefaultDue(SmartList list, DateOnly today) => list switch
    {
        SmartList.Today => today,
        SmartList.Tomorrow => today.AddDays(1),
        _ => null
    };
}
