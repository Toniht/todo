using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    private sealed record DragTodo(Guid Id);

    // ---- Dragging a task into the calendar ----

    // Lets the user drag a task row into a day column to give it an execution window.
    private static void EnableTaskDrag(FrameworkElement element, TodoItem todo)
    {
        Point? origin = null;
        element.PreviewMouseLeftButtonDown += (_, args) => origin = args.GetPosition(element);
        element.PreviewMouseLeftButtonUp += (_, _) => origin = null;
        element.PreviewMouseMove += (_, args) =>
        {
            if (args.LeftButton != MouseButtonState.Pressed || origin is not Point point) return;
            var vector = args.GetPosition(element) - point;
            if (Math.Abs(vector.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(vector.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            origin = null;
            DragDrop.DoDragDrop(element, new DragTodo(todo.Id), DragDropEffects.Link);
        };
    }

    // The window lasts the task's estimated duration (or 30 minutes) and is checked against other entries like a move.
    private void DropTodo(DragTodo drag, DateTime day, DateTime start)
    {
        // Pending detail edits are saved first so the drop uses the latest estimate; an unsavable edit blocks the drop.
        if (!FlushDetail("无法设置执行时段")) return;
        if (schedule.Find(drag.Id) is not { } todo) return;
        if (todo.Done) { SetStatus("已完成的任务不能再安排执行时段。"); return; }
        // The window lasts the task's estimated duration, else its previous window's length, else 30 minutes.
        var duration = todo.Minutes is { } minutes ? TimeSpan.FromMinutes(Math.Max(15, minutes))
            : todo.HasExec ? todo.ExecEnd!.Value - todo.ExecStart!.Value : TimeSpan.FromMinutes(30);
        var end = start.Add(duration);
        var key = new EntryKey(todo.Id, false, true);
        if (!CheckConflict(key, start, end)) return;
        if (Save(() => schedule.Save(todo with { ExecStart = start, ExecEnd = end }), $"已把「{todo.Title}」的执行时段设为 {CalendarDates.Interval(start, end)}。"))
            ShowDetail(todo.Id);
    }

    // ---- Daily load ----

    private string WorkloadToolTip(DateTime day)
    {
        var load = schedule.Load(day);
        // Total occupation, occupation inside working hours, capacity and what is left are reported separately.
        return "\n" + (load.WorkingDay
            ? $"总占用 {Hours(load.Used)} · 工作内 {Hours(load.WithinHours)} / 容量 {Hours(load.Available)} · 剩余 {Hours(load.Remaining)}" + (load.Overloaded ? "（工作内占用已超出容量）" : "")
            : load.Used > TimeSpan.Zero ? $"休息日，已占用 {Hours(load.Used)}" : "休息日");
    }

    // A thin bar under the day number: filled in proportion to the working time that is already taken.
    private FrameworkElement WorkloadBar(DateTime day)
    {
        var load = schedule.Load(day);
        var bar = new Grid { Width = 56, Height = 4, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        if (!load.WorkingDay) return bar;
        bar.Children.Add(new Border { Background = Ui.ThemeBrush("GridLine"), CornerRadius = new CornerRadius(2) });
        var ratio = load.Available > TimeSpan.Zero ? Math.Min(1, load.WithinHours / load.Available) : 1;
        var fill = new Border { Background = Ui.ThemeBrush(load.Overloaded ? "Danger" : "Accent"), CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        fill.Width = 56 * ratio;
        bar.Children.Add(fill);
        System.Windows.Automation.AutomationProperties.SetName(bar, $"{day:M月d日} 负载 {(int)(ratio * 100)}%");
        return bar;
    }

    private static string Hours(TimeSpan span) => $"{(int)span.TotalHours}h{span.Minutes % 60:00}";

    private int yearColumns;

    // Number of month columns that keep every month readable in the width the year view actually has:
    // three columns need 780 px, two need 520 px, otherwise a single column scrolls vertically.
    private int YearColumnCount()
    {
        var width = YearScroll.ActualWidth > 0 ? YearScroll.ActualWidth : YearBody.ActualWidth;
        return width >= 780 ? 3 : width >= 520 ? 2 : 1;
    }

    // Re-lays the year grid out when resizing the window changes how many columns fit.
    private void YearScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (view != ViewMode.Year || workspace != Workspace.Calendar) return;
        var columns = YearColumnCount();
        if (columns != yearColumns) RenderCalendar(scrollToMorning: false);
    }

    private void RenderYearGrid(DateTime first, int columns)
    {
        yearColumns = columns;
        YearBody.Children.Clear();
        YearBody.RowDefinitions.Clear();
        YearBody.ColumnDefinitions.Clear();
        var rows = (12 + columns - 1) / columns;
        for (var row = 0; row < rows; row++) YearBody.RowDefinitions.Add(new());
        for (var column = 0; column < columns; column++) YearBody.ColumnDefinitions.Add(new());
        var end = first.AddYears(1);
        var entries = schedule.Entries(first, end);
        var deadlines = schedule.Deadlines(first, end);
        // Only planned tasks inside the shown year count, and a task due the same day is a deadline, not a plan.
        var planned = PlannedOnly(first, end);
        for (var month = 0; month < 12; month++)
        {
            var cell = MonthMini(first.AddMonths(month), entries, deadlines, planned);
            Grid.SetRow(cell, month / columns);
            Grid.SetColumn(cell, month % columns);
            YearBody.Children.Add(cell);
        }
        // Leap years have 366 days; the load total must not drop December 31.
        var loads = Enumerable.Range(0, (end - first).Days).Select(offset => first.AddDays(offset)).Select(day => schedule.Load(day)).ToArray();
        UpdateCaption(entries.Length, deadlines.Sum(group => group.Count()), planned.Sum(group => group.Count()));
        CalendarCaption.Text += $" · 全年占用 {Hours(TimeSpan.FromMinutes(loads.Sum(load => load.Used.TotalMinutes)))}";
    }


    private Border MonthMini(DateTime month, CalendarEntry[] entries, ILookup<DateOnly, TodoItem> deadlines, ILookup<DateOnly, TodoItem> planned)
    {
        var panel = new DockPanel { Margin = new Thickness(4) };
        var heading = new Button { Content = $"{month:M月}", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 28, Padding = new Thickness(6, 2, 6, 2), FontWeight = FontWeights.SemiBold };
        System.Windows.Automation.AutomationProperties.SetName(heading, $"打开 {month:yyyy年M月} 的月视图");
        heading.Click += (_, _) => { date = month; ChangeView(ViewMode.Month); };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var grid = new Grid();
        for (var column = 0; column < 7; column++) grid.ColumnDefinitions.Add(new());
        grid.RowDefinitions.Add(new() { Height = new(18) });
        for (var column = 0; column < 7; column++)
        {
            var label = Ui.Text(CalendarDates.Days[column][1].ToString(), 10);
            label.Foreground = Ui.ThemeBrush("Muted");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(label, column);
            grid.Children.Add(label);
        }
        var (start, weeks) = CalendarDates.MonthGrid(month);
        for (var row = 0; row < weeks; row++) grid.RowDefinitions.Add(new() { Height = new(22) });
        for (var cell = 0; cell < weeks * 7; cell++)
        {
            var day = start.AddDays(cell);
            var dayOnly = DateOnly.FromDateTime(day);
            var inMonth = day.Month == month.Month;
            var hasItems = entries.Any(item => CalendarDates.Overlaps(day, day.AddDays(1), item.Start, item.End)) || deadlines[dayOnly].Any() || planned[dayOnly].Any();
            var number = new TextBlock { Text = day.Day.ToString(), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = Ui.ThemeBrush(!inMonth ? "Muted" : day == DateTime.Today ? "OnAccent" : "Ink"), Margin = new Thickness(0, 0, 0, hasItems ? 4 : 0) };
            var badge = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            if (day == DateTime.Today) badge.Children.Add(new Border { Background = Ui.ThemeBrush("Accent"), CornerRadius = new CornerRadius(5) });
            badge.Children.Add(number);
            var content = new Grid();
            content.Children.Add(badge);
            if (hasItems)
            {
                var dot = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.ThemeBrush("Accent"), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
                Panel.SetZIndex(dot, 1);
                content.Children.Add(dot);
            }
            var button = new Button { Content = content, Style = (Style)FindResource("QuietButton"), Padding = new Thickness(0), MinHeight = 22, Margin = new Thickness(0, 0, 0, 1), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = $"{day:M月d日}" + WorkloadToolTip(day) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{day:M月d日}{(hasItems ? "，有安排" : "")}");
            Ui.BindDateButton(button, () => OpenDate(day, null), () => AddTodo(day));
            Grid.SetRow(button, cell / 7 + 1);
            Grid.SetColumn(button, cell % 7);
            grid.Children.Add(button);
        }
        panel.Children.Add(grid);
        return new Border { Child = panel, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(3), Background = Ui.ThemeBrush("Surface") };
    }

    // ---- Agenda view ----

    // Chronological list of everything from the selected date: timed entries first, then deadlines and planned tasks.
    private void RenderAgenda(DateTime first, DateTime end)
    {
        AgendaRows.Children.Clear();
        var entries = schedule.Entries(first, end);
        var deadlines = schedule.Deadlines(first, end);
        // Only planned tasks inside the listed days count; same-day deadlines are already listed as deadlines.
        var planned = PlannedOnly(first, end);
        UpdateCaption(entries.Length, deadlines.Sum(group => group.Count()), planned.Sum(group => group.Count()));
        for (var day = first.Date; day < end; day = day.AddDays(1))
        {
            var current = day;
            var load = schedule.Load(current);
            var header = new DockPanel { Margin = new Thickness(2, 12, 2, 4) };
            var loadText = Ui.Text(load.Summary, 12);
            loadText.Foreground = Ui.ThemeBrush(load.Overloaded ? "Danger" : "Muted");
            loadText.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(loadText, Dock.Right);
            header.Children.Add(loadText);
            var title = new Button { Content = $"{current:M月d日}  {CalendarDates.Day(current)}{(current == DateTime.Today ? " · 今天" : "")}", Style = (Style)FindResource("QuietButton"),
                HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 28, Padding = new Thickness(4, 2, 4, 2), FontWeight = FontWeights.SemiBold };
            System.Windows.Automation.AutomationProperties.SetName(title, $"打开 {current:M月d日} 日视图");
            Ui.BindDateButton(title, () => OpenDate(current, null), () => AddTodo(current));
            header.Children.Add(title);
            AgendaRows.Children.Add(header);

            var rows = new List<FrameworkElement>();
            foreach (var item in entries.Where(item => CalendarDates.Overlaps(current, current.AddDays(1), item.Start, item.End)).OrderBy(item => item.Start))
            {
                var prefix = item.Key.IsExec ? "执行 " : item.Key.IsBlock ? "时间块 " : "";
                var when = item.Start < current ? "续" : $"{item.Start:HH:mm}";
                var text = Ui.Text($"{prefix}{when}–{(item.End >= current.AddDays(1) ? "24:00" : item.End.ToString("HH:mm"))}  {item.Title}", 13);
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                if (item.Color is { } color) text.Foreground = Ui.Brush(color.Swatch);
                var button = new Button { Content = text, Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 26, Padding = new Thickness(8, 1, 8, 1) };
                System.Windows.Automation.AutomationProperties.SetName(button, text.Text);
                button.Click += (_, _) => EditEntry(item.Key);
                rows.Add(button);
            }
            foreach (var todo in deadlines[DateOnly.FromDateTime(current)])
                rows.Add(AgendaTask($"截止 {(todo.DueTime is { } time ? $"{time:HH:mm} " : "")}{todo.Title}", todo));
            foreach (var todo in planned[DateOnly.FromDateTime(current)])
                rows.Add(AgendaTask($"计划 {todo.Title}", todo));
            if (rows.Count == 0)
            {
                var empty = Ui.Text("无安排", 12);
                empty.Foreground = Ui.ThemeBrush("Muted");
                empty.Margin = new Thickness(8, 2, 8, 2);
                AgendaRows.Children.Add(empty);
                continue;
            }
            var stack = new StackPanel();
            foreach (var row in rows) stack.Children.Add(row);
            var group = new Border { Child = stack, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 2) };
            AgendaRows.Children.Add(group);
        }
    }

    private Button AgendaTask(string text, TodoItem todo)
    {
        var label = Ui.Text(text, 13);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        if (TodoPalette.For(todo) is { } color) label.Foreground = Ui.Brush(color.Swatch);
        var button = new Button { Content = label, Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 26, Padding = new Thickness(8, 1, 8, 1), ToolTip = todo.Title };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => OpenTodo(todo.Id);
        return button;
    }
}
