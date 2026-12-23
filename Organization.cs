using System.Text.RegularExpressions;

namespace PersonalPlanner;

internal interface IIdentified { Guid Id { get; } }

// Custom lists group tasks; folders only group lists. Tags are many-to-many and are stored on each task.
internal sealed record ListFolder(Guid Id, string Name) : IIdentified;
internal sealed record TaskList(Guid Id, string Name, Guid? FolderId = null, string? Color = null) : IIdentified;
internal sealed record Tag(Guid Id, string Name, string? Color = null) : IIdentified;

// Pure state transforms for lists, folders and tags. Every deletion keeps the tasks and only removes the relationship.
internal static class Organization
{
    internal static string NormalizeName(string? name) => string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Names identify lists and tags in menus and pickers, so they must be unique ignoring case and spacing.
    internal static bool NameTaken(IEnumerable<string> names, string candidate, string? current = null)
    {
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var wanted = NormalizeName(candidate);
        return names.Any(name => comparer.Equals(NormalizeName(name), wanted) && (current is null || !comparer.Equals(NormalizeName(name), NormalizeName(current))));
    }

    internal static string ListName(ScheduleState state, Guid? listId) =>
        listId is { } id ? state.ListItems.FirstOrDefault(list => list.Id == id)?.Name ?? "已删除的清单" : "";

    internal static string TagName(ScheduleState state, Guid tagId) => state.TagItems.FirstOrDefault(tag => tag.Id == tagId)?.Name ?? "";

    internal static int OpenCount(IEnumerable<TodoItem> todos, Guid? listId) =>
        todos.Count(todo => !todo.Done && todo.ListId == listId);

    // Folders first in their own order, then top-level lists by name.
    internal static IEnumerable<TaskList> SortedLists(ScheduleState state) => state.ListItems
        .OrderBy(list => list.FolderId is null ? 1 : 0)
        .ThenBy(list => Array.FindIndex(state.FolderItems, folder => folder.Id == list.FolderId))
        .ThenBy(list => list.Name, StringComparer.CurrentCulture);

    internal static ScheduleState SaveList(ScheduleState state, TaskList list)
    {
        list = list with { Name = NormalizeName(list.Name) };
        if (list.FolderId is { } folder && state.FolderItems.All(item => item.Id != folder)) list = list with { FolderId = null };
        return state with { Lists = Replace(state.ListItems, list) };
    }

    // Tasks stay; they simply lose their list.
    internal static ScheduleState DeleteList(ScheduleState state, Guid id) => state with
    {
        Lists = state.ListItems.Where(list => list.Id != id).ToArray(),
        Todos = state.Todos.Select(todo => todo.ListId == id ? todo with { ListId = null } : todo).ToArray()
    };

    internal static ScheduleState SaveFolder(ScheduleState state, ListFolder folder) =>
        state with { Folders = Replace(state.FolderItems, folder with { Name = NormalizeName(folder.Name) }) };

    // Lists inside the folder move to the top level; tasks are untouched.
    internal static ScheduleState DeleteFolder(ScheduleState state, Guid id) => state with
    {
        Folders = state.FolderItems.Where(folder => folder.Id != id).ToArray(),
        Lists = state.ListItems.Select(list => list.FolderId == id ? list with { FolderId = null } : list).ToArray()
    };

    internal static ScheduleState SaveTag(ScheduleState state, Tag tag) =>
        state with { Tags = Replace(state.TagItems, tag with { Name = NormalizeName(tag.Name) }) };

    // Tasks keep everything else; the tag is just removed from them.
    internal static ScheduleState DeleteTag(ScheduleState state, Guid id) => state with
    {
        Tags = state.TagItems.Where(tag => tag.Id != id).ToArray(),
        Todos = state.Todos.Select(todo => todo.HasTag(id) ? todo with { TagIds = todo.Tags.Where(tag => tag != id).ToArray() } : todo).ToArray()
    };

    // Filing a task into a list takes it out of the inbox, because it has then been organized.
    internal static TodoItem WithList(TodoItem todo, Guid? listId) => todo.ListId == listId ? todo
        : todo with { ListId = listId, InInbox = listId is null ? todo.InInbox : false };

    internal static TodoItem WithTag(TodoItem todo, Guid tagId, bool added)
    {
        if (added == todo.HasTag(tagId)) return todo;
        return todo with { TagIds = added ? todo.Tags.Append(tagId).ToArray() : todo.Tags.Where(id => id != tagId).ToArray() };
    }

    // Completion is stamped when it happens so the Completed smart list can be ordered by it.
    internal static TodoItem NormalizeCompletion(TodoItem todo, DateOnly today) => todo.Done switch
    {
        true when todo.CompletedOn is null => todo with { CompletedOn = today },
        false when todo.CompletedOn is not null => todo with { CompletedOn = null },
        _ => todo
    };

    private static T[] Replace<T>(T[] items, T item) where T : IIdentified
    {
        var index = Array.FindIndex(items, other => other.Id == item.Id);
        if (index < 0) return [.. items, item];
        var updated = (T[])items.Clone();
        updated[index] = item;
        return updated;
    }

    internal sealed record QuickDate(string Label, Func<DateOnly, DateOnly?> Resolve);

    // Dates offered by batch and detail pickers; a null result clears the due date.
    internal static readonly QuickDate[] QuickDates =
    [
        new("今天", today => today),
        new("明天", today => today.AddDays(1)),
        new("本周末", today => CalendarDates.Monday(today).AddDays(5)),
        new("下周一", today => CalendarDates.Monday(today).AddDays(7)),
        new("清除日期", _ => null)
    ];

    internal static string DueLabel(TodoItem todo, DateOnly today)
    {
        if (todo.Due is not { } due) return "";
        var offset = due.DayNumber - today.DayNumber;
        var weekday = CalendarDates.Day(due.ToDateTime(TimeOnly.MinValue));
        var date = due.Year == today.Year ? $"{due:M月d日}" : $"{due:yyyy年M月d日}";
        var relative = offset switch { 0 => "今天", 1 => "明天", 2 => "后天", -1 => "昨天", > 0 and <= 7 => weekday, _ => "" };
        if (relative.Length == 0) return offset < 0 ? $"逾期 · {date}" : $"{date} {weekday}";
        return offset < 0 ? $"逾期 · {relative}" : relative;
    }
}
