using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    private const double TimelineDayWidth = 96;
    private DateTime timelineStart = DateTime.Today;
    private Guid? timelineList;
    private string? timelineListsStamp;
    private bool renderingTimeline;

    // ---- Timeline: one row per task, days across, with the three kinds of time kept apart ----

    private void TimelineScope_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TimelineRows is null) return;
        // The index refers to the list items shown at the moment of the change.
        var lists = schedule.State.ListItems;
        timelineList = TimelineScope.SelectedIndex <= 0 || TimelineScope.SelectedIndex > lists.Length ? null : lists[TimelineScope.SelectedIndex - 1].Id;
        // Rebuilding the scope items inside a render raises this event again; that nested call must not re-render.
        if (workspace == Workspace.Timeline && !renderingTimeline) RenderTimeline();
    }

    private void TimelineDays_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (workspace == Workspace.Timeline) RenderTimeline();
    }

    private int TimelineDayCount => TimelineDays.SelectedIndex switch { 1 => 30, 2 => 60, _ => 14 };

    private void TimelinePrevious_Click(object sender, RoutedEventArgs e) { timelineStart = timelineStart.AddDays(-TimelineDayCount); RenderTimeline(); }
    private void TimelineNext_Click(object sender, RoutedEventArgs e) { timelineStart = timelineStart.AddDays(TimelineDayCount); RenderTimeline(); }
    private void TimelineToday_Click(object sender, RoutedEventArgs e) { timelineStart = DateTime.Today; RenderTimeline(); }

    private void SetTimeline(DateTime start, Guid? list)
    {
        timelineStart = start.Date;
        timelineList = list ?? timelineList;
        if (workspace == Workspace.Timeline) RenderTimeline();
    }

    private void RenderTimeline()
    {
        renderingTimeline = true;
        try { RenderTimelineCore(); } finally { renderingTimeline = false; }
    }

    private void RenderTimelineCore()
    {
        ViewTitle.Text = "时间轴";
        var days = TimelineDayCount;
        var end = timelineStart.AddDays(days);
        RangeTitle.Text = $"{timelineStart:M月d日} – {end.AddDays(-1):M月d日} · {schedule.State.ListItems.FirstOrDefault(list => list.Id == timelineList)?.Name ?? "全部清单"}";
        // Scope and length choices are rebuilt here so a deleted list falls back to 全部清单.
        TimelineDays.ItemsSource = new[] { "14", "30", "60" };
        // The scope list is rebuilt only when the set of lists changed, so the chosen scope survives a re-render.
        var lists = schedule.State.ListItems;
        var scopeIndex = timelineList is { } id ? Array.FindIndex(lists, list => list.Id == id) + 1 : 0;
        var stamp = string.Join("|", lists.Select(list => $"{list.Id}:{list.Name}"));
        if (stamp != timelineListsStamp)
        {
            timelineListsStamp = stamp;
            TimelineScope.ItemsSource = new[] { "全部清单" }.Concat(lists.Select(list => list.Name)).ToArray();
        }
        if (scopeIndex < 0) { timelineList = null; scopeIndex = 0; }
        if (TimelineScope.SelectedIndex != scopeIndex) TimelineScope.SelectedIndex = scopeIndex;
        if (TimelineDays.SelectedIndex < 0) TimelineDays.SelectedIndex = 0;

        TimelineRows.Children.Clear();
        var inScope = schedule.State.Todos.Where(todo => !todo.Done && (timelineList is null || todo.ListId == timelineList)).ToArray();
        var dated = inScope.Where(todo => todo.Due.HasValue || todo.PlannedDate.HasValue || todo.HasExec).ToArray();
        var undated = inScope.Except(dated).ToArray();
        var inside = dated.Where(todo => OverlapsTimeline(todo, timelineStart, end)).ToArray();
        var outside = dated.Except(inside).ToArray();

        // Date scale: one cell per day, weekends tinted, today highlighted.
        var scale = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        scale.ColumnDefinitions.Add(new() { Width = new(230) });
        for (var index = 0; index < days; index++) scale.ColumnDefinitions.Add(new() { Width = new(TimelineDayWidth) });
        var corner = Ui.Text("任务", 12, bold: true);
        corner.Foreground = Ui.ThemeBrush("Muted");
        corner.VerticalAlignment = VerticalAlignment.Bottom;
        corner.Margin = new Thickness(4, 0, 0, 4);
        scale.Children.Add(corner);
        for (var index = 0; index < days; index++)
        {
            var day = timelineStart.AddDays(index);
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var cell = new Border { Background = day == DateTime.Today ? Ui.ThemeBrush("SoftAccent") : weekend ? Ui.ThemeBrush("SubtleSurface") : Brushes.Transparent, BorderBrush = Ui.ThemeBrush("GridLine"), BorderThickness = new Thickness(1, 0, 0, 1), Padding = new Thickness(4, 4, 2, 4) };
            var label = new StackPanel();
            var number = Ui.Text($"{day.Day}", day == DateTime.Today ? 13 : 12, bold: day == DateTime.Today);
            number.Foreground = Ui.ThemeBrush(day == DateTime.Today ? "Accent" : "Ink");
            label.Children.Add(number);
            var weekday = Ui.Text(index == 0 || day.Day == 1 ? (day.Day == 1 ? $"{day:M月}" : CalendarDates.Day(day)) : CalendarDates.Day(day), 10);
            weekday.Foreground = Ui.ThemeBrush("Muted");
            label.Children.Add(weekday);
            cell.Child = label;
            System.Windows.Automation.AutomationProperties.SetName(cell, $"{day:M月d日} {CalendarDates.Day(day)}");
            Grid.SetColumn(cell, index + 1);
            scale.Children.Add(cell);
        }
        TimelineRows.Children.Add(scale);

        if (inside.Length == 0) TimelineRows.Children.Add(Section("这段时间内没有带日期的任务。"));
        foreach (var todo in inside.OrderBy(todo => Earliest(todo)).ThenBy(todo => todo.Title, StringComparer.CurrentCulture)) TimelineRows.Children.Add(TimelineRow(todo, timelineStart, end));

        // Tasks whose dates all lie outside the window stay reachable from the edge of the view.
        if (outside.Length > 0)
        {
            TimelineRows.Children.Add(Section($"范围外 · {outside.Length} 项"));
            foreach (var todo in outside.OrderBy(todo => Earliest(todo)))
            {
                var row = new Button { Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 30, Padding = new Thickness(8, 2, 8, 2), Content = DescribeDates(todo) };
                System.Windows.Automation.AutomationProperties.SetName(row, $"{todo.Title}，{DescribeDates(todo)}");
                row.Click += (_, _) => ShowDetail(todo.Id);
                TimelineRows.Children.Add(row);
            }
        }
        if (undated.Length > 0)
        {
            TimelineRows.Children.Add(Section($"未定日期 · {undated.Length} 项"));
            foreach (var todo in undated)
            {
                var row = new Button { Content = todo.Title, Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 30, Padding = new Thickness(8, 2, 8, 2), ToolTip = "点击设置截止、计划或执行时间" };
                System.Windows.Automation.AutomationProperties.SetName(row, todo.Title);
                row.Click += (_, _) => ShowDetail(todo.Id);
                TimelineRows.Children.Add(row);
            }
        }
    }

    private static DateTime Earliest(TodoItem todo)
    {
        var values = new[] { todo.Deadline ?? DateTime.MaxValue, todo.PlannedDate?.ToDateTime(TimeOnly.MinValue) ?? DateTime.MaxValue, todo.ExecStart ?? DateTime.MaxValue };
        return values.Min();
    }

    // Half-open window [start, end) applied to each kind of time on its own: a task is listed when its deadline or
    // planned day falls inside the window or its execution window overlaps it; nothing is faked at the edges.
    private static bool OverlapsTimeline(TodoItem todo, DateTime start, DateTime end)
    {
        var first = DateOnly.FromDateTime(start);
        var last = DateOnly.FromDateTime(end);
        return (todo.Due is { } due && due >= first && due < last)
            || (todo.PlannedDate is { } planned && planned >= first && planned < last)
            || (todo.HasExec && todo.ExecStart!.Value < end && todo.ExecEnd!.Value > start);
    }

    private static string DescribeDates(TodoItem todo)
    {
        var parts = new List<string>();
        if (todo.Due is { } due) parts.Add($"截止 {due:M/d}");
        if (todo.PlannedDate is { } planned && planned != todo.Due) parts.Add($"计划 {planned:M/d}");
        if (todo.HasExec) parts.Add($"执行 {todo.ExecStart!.Value:M/d HH:mm}–{todo.ExecEnd!.Value:M/d HH:mm}");
        return $"{todo.Title}  ({string.Join("，", parts)})";
    }

    private static Border Section(string text)
    {
        var label = Ui.Text(text, 12, bold: true);
        label.Foreground = Ui.ThemeBrush("Muted");
        label.Margin = new Thickness(4, 12, 4, 4);
        return new Border { Child = label };
    }

    // One task row: the name on the left, then a day track. The execution window is a bar over the days it touches
    // (clipped at the window edges, with 续 or an arrow when it continues outside); planned and due markers sit on
    // their own days. Elements that share a day are placed on separate lanes so none covers another.
    private Border TimelineRow(TodoItem todo, DateTime start, DateTime end)
    {
        var days = (end - start).Days;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        grid.ColumnDefinitions.Add(new() { Width = new(230) });
        for (var index = 0; index < days; index++) grid.ColumnDefinitions.Add(new() { Width = new(TimelineDayWidth) });
        var name = new Button { Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 34, Padding = new Thickness(4, 3, 4, 3), ToolTip = DescribeDates(todo), VerticalAlignment = VerticalAlignment.Top };
        var nameContent = new StackPanel { Orientation = Orientation.Horizontal };
        if (TodoPalette.For(todo) is { } color)
        {
            var dot = Ui.ColorDot(color, 8);
            dot.Margin = new Thickness(0, 0, 6, 0);
            dot.VerticalAlignment = VerticalAlignment.Center;
            nameContent.Children.Add(dot);
        }
        var title = Ui.Text(todo.Title, 13);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        nameContent.Children.Add(title);
        name.Content = nameContent;
        System.Windows.Automation.AutomationProperties.SetName(name, $"{todo.Title}，{DescribeDates(todo)}");
        name.Click += (_, _) => ShowDetail(todo.Id);
        grid.Children.Add(name);

        var track = new Grid();
        for (var index = 0; index < days; index++) track.ColumnDefinitions.Add(new() { Width = new(TimelineDayWidth) });
        for (var index = 0; index < days; index++)
        {
            var day = start.AddDays(index);
            var cell = new Border { Background = day == DateTime.Today ? Ui.ThemeBrush("SoftAccent") : day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Ui.ThemeBrush("SubtleSurface") : Brushes.Transparent, BorderBrush = Ui.ThemeBrush("GridLine"), BorderThickness = new Thickness(1, 0, 0, 1) };
            Grid.SetColumn(cell, index);
            track.Children.Add(cell);
        }

        // Collect the elements with their day columns, then give each the first lane where nothing overlaps it.
        var elements = new List<(int First, int Last, Func<FrameworkElement> Place)>();
        if (todo.HasExec && todo.ExecStart!.Value < end && todo.ExecEnd!.Value > start)
        {
            var barStart = todo.ExecStart!.Value < start ? start : todo.ExecStart!.Value;
            var barEnd = todo.ExecEnd!.Value > end ? end : todo.ExecEnd!.Value;
            // A window ending at midnight does not touch the next day.
            var lastTouched = barEnd.TimeOfDay == TimeSpan.Zero ? barEnd.Date.AddDays(-1) : barEnd.Date;
            var firstColumn = Math.Clamp((barStart.Date - start).Days, 0, days - 1);
            var lastColumn = Math.Clamp((lastTouched - start).Days, firstColumn, days - 1);
            var continuesBefore = todo.ExecStart!.Value < start;
            var continuesAfter = todo.ExecEnd!.Value > end;
            elements.Add((firstColumn, lastColumn, () =>
            {
                var bar = new Border { VerticalAlignment = VerticalAlignment.Top, Background = Ui.ThemeBrush("BlockSurface"), BorderBrush = Ui.ThemeBrush("Accent"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Height = 18, Margin = new Thickness(2, 3, 2, 3), ToolTip = $"执行 {CalendarDates.Interval(todo.ExecStart!.Value, todo.ExecEnd!.Value)}" };
                var sameDay = todo.ExecStart!.Value.Date == todo.ExecEnd!.Value.Date;
                var text = Ui.Text($"{(continuesBefore ? "续 " : "")}{(continuesBefore ? "" : todo.ExecStart!.Value.ToString("HH:mm") + "–")}{(continuesAfter ? "→" : (sameDay ? "" : todo.ExecEnd!.Value.ToString("M/d ")) + todo.ExecEnd!.Value.ToString("HH:mm"))}", 10);
                text.Foreground = Ui.ThemeBrush("Accent");
                text.HorizontalAlignment = HorizontalAlignment.Center;
                text.VerticalAlignment = VerticalAlignment.Center;
                bar.Child = text;
                System.Windows.Automation.AutomationProperties.SetName(bar, $"{todo.Title} 执行 {CalendarDates.Interval(todo.ExecStart!.Value, todo.ExecEnd!.Value)}");
                return bar;
            }));
        }
        foreach (var (date, label, brush, prefix) in new[]
        {
            (todo.PlannedDate, "计划", "Accent", "◆"),
            (todo.Due, todo.DueTime is { } t ? $"{t:HH:mm} 截止" : "截止", "Danger", "▼")
        })
        {
            if (date is not { } marker || marker.ToDateTime(TimeOnly.MinValue) < start || marker.ToDateTime(TimeOnly.MinValue) >= end) continue;
            var column = (marker.ToDateTime(TimeOnly.MinValue) - start).Days;
            elements.Add((column, column, () =>
            {
                var element = new Border { VerticalAlignment = VerticalAlignment.Top, Background = Ui.ThemeBrush("Surface"), BorderBrush = Ui.ThemeBrush(brush), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 1, 4, 1), Height = 18, Margin = new Thickness(2, 3, 2, 3), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = $"{label} {marker:M月d日}" };
                var text = Ui.Text($"{prefix} {label}", 10);
                text.Foreground = Ui.ThemeBrush(brush);
                element.Child = text;
                System.Windows.Automation.AutomationProperties.SetName(element, $"{todo.Title} {label} {marker:M月d日}");
                return element;
            }));
        }
        var lanes = new List<(int First, int Last)>();
        foreach (var (first, last, place) in elements.OrderBy(item => item.First))
        {
            var lane = lanes.FindIndex(item => !(item.First <= last && item.Last >= first));
            if (lane < 0) { lane = lanes.Count; lanes.Add((first, last)); }
            else lanes[lane] = (first, last);
            var element = place();
            var offset = lane * 20;
            element.Margin = new Thickness(2, 3 + offset, 2, 3);
            Grid.SetColumn(element, first);
            Grid.SetColumnSpan(element, Math.Max(1, last - first + 1));
            track.Children.Add(element);
        }
        var trackHost = new Grid { Height = Math.Max(34, 8 + Math.Max(1, lanes.Count) * 20) };
        trackHost.Children.Add(track);
        Grid.SetColumn(trackHost, 1);
        Grid.SetColumnSpan(trackHost, days);
        grid.Children.Add(trackHost);
        return new Border { Child = grid, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(0, 0, 0, 1) };
    }
}
