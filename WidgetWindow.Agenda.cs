using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class WidgetWindow
{
    private UIElement TodayAgenda(DateTime today)
    {
        var tomorrow = today.AddDays(1);
        var entries = schedule.Entries(today, tomorrow).Where(entry => !entry.Done).Select(entry => TimedItem(entry, today)).ToArray();
        var deadlines = schedule.Deadlines(today, tomorrow)[DateOnly.FromDateTime(today)].Select(DeadlineItem).ToArray();
        var list = new StackPanel();
        if (entries.Length > 0) list.Children.Add(AgendaSection("今日安排", entries, today));
        if (deadlines.Length > 0) list.Children.Add(AgendaSection("今日截止", deadlines, today));
        if (list.Children.Count == 0) list.Children.Add(EmptyAgenda("今天暂无安排或截止任务"));
        return AgendaScroll(list, () => addTodo(today));
    }

    private UIElement ImportantAgenda(TodoItem[] todos)
    {
        var list = new StackPanel();
        foreach (var group in todos.GroupBy(todo => todo.Quadrant))
        {
            var items = group.Select(todo => new WidgetItem(todo.Title,
                todo.Due is { } due ? $"{due:M/d} {todo.DeadlineLabel}" : "无截止日期", TodoPalette.For(todo), false, TodoId: todo.Id));
            list.Children.Add(AgendaSection(TodoQuadrants.Label(group.Key), items, DateTime.Today));
        }
        if (list.Children.Count == 0) list.Children.Add(EmptyAgenda("暂无未完成的重要任务"));
        return AgendaScroll(list, () => addTodo(null));
    }

    private UIElement MyDayAgenda(TodoItem[] todos, DateTime today)
    {
        var items = todos.Select(todo => new WidgetItem(todo.Title, todo.Done ? "已完成"
            : todo.Due is { } due ? $"{due:M/d} 截止" : "", TodoPalette.For(todo), todo.Done, TodoId: todo.Id)).ToArray();
        var list = new StackPanel();
        list.Children.Add(items.Length == 0 ? EmptyAgenda("今天还没有选入任务。双击空白处可添加。")
            : AgendaSection($"{today:M月d日} · {CalendarDates.Day(today)}", items, today));
        return AgendaScroll(list, addMyDay);
    }

    private UIElement WeekCalendar(DateTime first, DateTime today)
    {
        var end = first.AddDays(7);
        var entries = schedule.Entries(first, end);
        var deadlines = schedule.Deadlines(first, end);
        var overview = new UniformGrid { Rows = 1, Columns = 7, Margin = new(0, 0, 0, 9) };
        var list = new StackPanel();
        for (var index = 0; index < 7; index++)
        {
            var day = first.AddDays(index);
            var isToday = day == today;
            var items = ForDay(entries, deadlines, day);
            FrameworkElement? section = null;
            if (items.Length > 0)
            {
                var heading = $"{day:M月d日}  {CalendarDates.Day(day)}" + (isToday ? " · 今天" : "");
                section = AgendaSection(heading, items, day, openDay: true, highlight: isToday);
                list.Children.Add(section);
            }

            var chip = WeekChip(day, items.Length, isToday);
            Ui.BindDateButton(chip, () =>
            {
                if (section is null) open(day, null);
                else section.BringIntoView();
            }, () => addTodo(day));
            overview.Children.Add(chip);
        }
        if (list.Children.Count == 0) list.Children.Add(EmptyAgenda("本周暂无日程或截止任务"));
        var layout = new DockPanel();
        DockPanel.SetDock(overview, Dock.Top);
        layout.Children.Add(overview);
        var defaultDay = today >= first && today < end ? today : first;
        layout.Children.Add(AgendaScroll(list, () => addTodo(defaultDay)));
        return layout;
    }

    private Button WeekChip(DateTime day, int count, bool today)
    {
        var detail = count > 0 ? $"{count} 项" : "–";
        var lines = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        lines.Children.Add(CenteredLabel(CalendarDates.Day(day), 10, "WidgetMuted"));
        lines.Children.Add(CenteredLabel(day.Day.ToString(), 19, "WidgetInk", bold: true));
        lines.Children.Add(CenteredLabel(detail, 10, "WidgetMuted"));
        var button = new Button { Content = lines, Style = (Style)FindResource("WidgetButton"), Margin = new(1.5, 0, 1.5, 0),
            Padding = new(1, 4, 1, 4), MinHeight = 57,
            Background = Ui.ThemeBrush(today ? "WidgetSelection" : "WidgetCard"),
            BorderBrush = Ui.ThemeBrush(today ? "Accent" : "WidgetLine"),
            ToolTip = $"{day:M月d日} · 单击查看，双击新建待办" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{day:M月d日}，{count} 项安排");
        return button;
    }

    private Border AgendaSection(string heading, IEnumerable<WidgetItem> items, DateTime day, bool openDay = false, bool highlight = false)
    {
        var title = Ui.Text(heading, 12, bold: true);
        title.Foreground = Ui.ThemeBrush(highlight ? "WidgetInk" : "WidgetMuted");
        var rows = new StackPanel();
        if (openDay)
        {
            var button = new Button { Content = title, Style = (Style)FindResource("WidgetButton"),
                Background = Brushes.Transparent, BorderThickness = new(0), MinHeight = 25, Padding = new(4, 2, 4, 3),
                HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "单击打开日视图，双击新建待办" };
            Ui.BindDateButton(button, () => open(day, null), () => addTodo(day));
            rows.Children.Add(button);
        }
        else
        {
            title.Margin = new(4, 3, 4, 5);
            rows.Children.Add(title);
        }

        foreach (var item in items) rows.Children.Add(AgendaRow(item, day));
        return new Border { Child = rows, CornerRadius = new(8), Padding = new(5, 3, 5, 4), Margin = new(0, 0, 0, 7),
            Background = Ui.ThemeBrush("WidgetCard"), BorderThickness = new(1),
            BorderBrush = Ui.ThemeBrush(highlight ? "Accent" : "WidgetLine") };
    }

    private Button AgendaRow(WidgetItem item, DateTime day)
    {
        var line = new DockPanel { LastChildFill = true };
        var metadata = Ui.Text(item.When, 11);
        metadata.Foreground = Ui.ThemeBrush("WidgetMuted");
        metadata.Margin = new(9, 0, 0, 0);
        metadata.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(metadata, Dock.Right);
        line.Children.Add(metadata);
        if (item.Color is { } color)
        {
            var dot = Ui.ColorDot(color, 7);
            dot.Margin = new(0, 0, 7, 0);
            line.Children.Add(dot);
        }

        var title = Ui.Text(item.Title, 13);
        title.Foreground = Ui.ThemeBrush(item.Done ? "WidgetMuted" : "WidgetInk");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(title);
        var button = new Button { Content = line, Style = (Style)FindResource("WidgetButton"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent,
            BorderThickness = new(0), Padding = new(6, 3, 6, 3), MinHeight = 28, ToolTip = $"{item.Title}\n{item.When}" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{item.Title}，{item.When}");
        button.Click += (_, _) =>
        {
            if (item.TodoId is Guid id) openTodo(id);
            else open(day, item.Entry);
        };
        return button;
    }

    private static Border AgendaScroll(FrameworkElement content, Action create)
    {
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var surface = new Border { Child = scroll, Background = Brushes.Transparent, ToolTip = "双击空白处新建待办" };
        Ui.OnBackgroundDoubleClick(surface, _ => create());
        return surface;
    }

    private static Border EmptyAgenda(string message)
    {
        var text = Ui.Text(message, 13);
        text.Foreground = Ui.ThemeBrush("WidgetMuted");
        return new Border { Child = text, CornerRadius = new(8), Padding = new(13, 13, 13, 13),
            Background = Ui.ThemeBrush("WidgetCard"), BorderBrush = Ui.ThemeBrush("WidgetLine"), BorderThickness = new(1) };
    }

    private static TextBlock CenteredLabel(string text, double size, string brush, bool bold = false)
    {
        var label = Ui.Text(text, size, bold: bold);
        label.Foreground = Ui.ThemeBrush(brush);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        return label;
    }

    private static WidgetItem[] ForDay(IEnumerable<CalendarEntry> entries, ILookup<DateOnly, TodoItem> deadlines, DateTime day) =>
        deadlines[DateOnly.FromDateTime(day)].Select(DeadlineItem).Concat(entries
            .Where(item => CalendarDates.Overlaps(day, day.AddDays(1), item.Start, item.End))
            .Select(item => TimedItem(item, day))).ToArray();

    private static WidgetItem DeadlineItem(TodoItem todo) => new(todo.Title, todo.DeadlineLabel, TodoPalette.For(todo), false, TodoId: todo.Id);

    private static WidgetItem TimedItem(CalendarEntry item, DateTime day)
    {
        var nextDay = day.AddDays(1);
        var end = item.End == nextDay ? "24:00" : item.End.ToString("HH:mm");
        var when = (item.Start < day, item.End > nextDay) switch
        {
            (true, true) => "跨日进行中",
            (true, false) => $"续至 {end}",
            (false, true) => $"{item.Start:HH:mm} 起",
            _ => $"{item.Start:HH:mm}–{end}"
        };
        return new(item.Title, when, item.Color, item.Done, Entry: item.Key);
    }

    private sealed record WidgetItem(string Title, string When, TaskColor? Color, bool Done, EntryKey? Entry = null, Guid? TodoId = null);
}
