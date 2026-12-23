namespace PersonalPlanner;

// Describes what the centre task list shows: one smart list, one custom list, one tag, or search results.
internal sealed record TaskQuery(SmartList? Smart = null, Guid? ListId = null, Guid? TagId = null, string? Search = null,
    TaskSort Sort = TaskSort.Due, bool Descending = false, bool ShowCompleted = false, Guid? FilterTag = null, int? Quadrant = null)
{
    internal static TaskQuery ForSmart(SmartList list) => new(Smart: list);
    internal static TaskQuery ForList(Guid id) => new(ListId: id);
    internal static TaskQuery ForTag(Guid id) => new(TagId: id);
    internal static TaskQuery ForSearch(string text) => new(Search: text);

    internal bool IsSearch => !string.IsNullOrWhiteSpace(Search);

    // Membership is re-evaluated on every data change, so batch operations can be limited to tasks that are still shown.
    internal bool Includes(TodoItem todo, ScheduleState state, DateOnly today)
    {
        if (Smart is { } smart)
        {
            if (!SmartLists.Includes(smart, todo, today, ShowCompleted)) return false;
        }
        else
        {
            // A query with no scope is never a view of everything; the All smart list is.
            if (ListId is null && TagId is null && !IsSearch) return false;
            if (ListId is { } list && todo.ListId != list) return false;
            if (TagId is { } tag && !todo.HasTag(tag)) return false;
            if (IsSearch && !MatchesSearch(todo, state, Search!.Trim())) return false;
            if (!ShowCompleted && todo.Done) return false;
        }
        if (Quadrant is { } quadrant && (int)todo.Quadrant != quadrant) return false;
        if (FilterTag is { } filterTag && !todo.HasTag(filterTag)) return false;
        return true;
    }

    internal TodoItem[] Run(ScheduleState state, DateOnly today) =>
        SortTasks(state.Todos.Where(todo => Includes(todo, state, today)), this, state);

    internal static IEnumerable<string> Terms(string search) =>
        System.Text.RegularExpressions.Regex.Split(search.Trim(), @"\s+").Where(term => term.Length > 0);

    // Every word of the query must appear in the title, notes, subtasks, list name or tag names.
    internal static bool MatchesSearch(TodoItem todo, ScheduleState state, string search)
    {
        var haystack = string.Join("\n", new[] { todo.Title, todo.Notes, Organization.ListName(state, todo.ListId) }
            .Concat(todo.Checklist.Select(item => item.Title))
            .Concat(todo.Tags.Select(id => Organization.TagName(state, id))));
        foreach (var term in Terms(search))
            if (!haystack.Contains(term, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    // Open tasks always come before completed ones; the direction applies inside each group and undated tasks stay last.
    internal static TodoItem[] SortTasks(IEnumerable<TodoItem> items, TaskQuery query, ScheduleState state)
    {
        var position = state.Todos.Select((todo, index) => (todo.Id, index)).ToDictionary(item => item.Id, item => item.index);
        var open = Order(items.Where(todo => !todo.Done), query, position);
        var done = Order(items.Where(todo => todo.Done), query, position);
        if (query.Descending)
        {
            // Only the due-date sort pins undated tasks last; every other sort is simply reversed.
            if (query.Sort == TaskSort.Due)
            {
                open = [.. open.Where(todo => todo.Due is not null).Reverse(), .. open.Where(todo => todo.Due is null)];
                done = [.. done.Where(todo => todo.Due is not null).Reverse(), .. done.Where(todo => todo.Due is null)];
            }
            else
            {
                Array.Reverse(open);
                Array.Reverse(done);
            }
        }
        return [.. open, .. done];

        static TodoItem[] Order(IEnumerable<TodoItem> group, TaskQuery query, Dictionary<Guid, int> position)
        {
            IEnumerable<TodoItem> ordered = query.Sort switch
            {
                TaskSort.Title => group.OrderBy(todo => todo.Title, StringComparer.CurrentCulture).ThenBy(todo => todo.Due ?? DateOnly.MaxValue),
                TaskSort.Quadrant => group.OrderBy(todo => todo.Quadrant).ThenBy(todo => todo.Due ?? DateOnly.MaxValue).ThenBy(todo => todo.Title, StringComparer.CurrentCulture),
                TaskSort.Completed => group.OrderBy(todo => todo.CompletedOn ?? DateOnly.MinValue).ThenBy(todo => todo.Due ?? DateOnly.MaxValue).ThenBy(todo => todo.Title, StringComparer.CurrentCulture),
                TaskSort.Added => group.OrderBy(todo => position.GetValueOrDefault(todo.Id, int.MaxValue)),
                _ => group.OrderBy(todo => todo.Due ?? DateOnly.MaxValue).ThenBy(todo => todo.DueTime ?? TimeOnly.MinValue).ThenBy(todo => todo.Quadrant).ThenBy(todo => todo.Title, StringComparer.CurrentCulture)
            };
            return ordered.ToArray();
        }
    }

    internal static string SortLabel(TaskSort sort) => sort switch
    {
        TaskSort.Title => "按标题",
        TaskSort.Quadrant => "按四象限",
        TaskSort.Completed => "按完成时间",
        TaskSort.Added => "按添加顺序",
        _ => "按截止日期"
    };
}
