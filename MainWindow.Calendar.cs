using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    private void RenderCalendar(bool scrollToMorning)
    {
        var (first, end) = ActiveRange();
        var month = view == ViewMode.Month;
        var year = view == ViewMode.Year;
        var agenda = view == ViewMode.Agenda;
        var grid = !(month || year || agenda);
        ViewTitle.Text = view switch
        {
            ViewMode.Month => "月计划", ViewMode.Year => $"{first:yyyy} 年", ViewMode.Agenda => "日程列表",
            ViewMode.Week => "周计划", _ => first == DateTime.Today ? "今天" : "日计划"
        };
        RangeTitle.Text = view switch
        {
            ViewMode.Month => $"{first:yyyy年M月}",
            ViewMode.Year => "点击日期进入日视图，双击新建待办",
            ViewMode.Agenda => $"{first:M月d日} 起的 {AgendaDays} 天",
            ViewMode.Week => $"{first:yyyy年M月d日} – {end.AddDays(-1):M月d日}",
            _ => $"{first:yyyy年M月d日}  {CalendarDates.Day(first)}"
        };
        TimelineHeader.Visibility = CalendarScroll.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        MonthScroll.Visibility = month ? Visibility.Visible : Visibility.Collapsed;
        YearScroll.Visibility = year ? Visibility.Visible : Visibility.Collapsed;
        AgendaScroll.Visibility = agenda ? Visibility.Visible : Visibility.Collapsed;
        var allEntries = schedule.Entries(first, end);

        if (agenda)
        {
            DeadlineStrip.Visibility = Visibility.Collapsed;
            RenderAgenda(first, end);
            if (scrollToMorning) AgendaScroll.ScrollToTop();
            RefreshTodoSideList();
            return;
        }
        if (year)
        {
            DeadlineStrip.Visibility = Visibility.Collapsed;
            RenderYearGrid(first, YearColumnCount());
            if (scrollToMorning) YearScroll.ScrollToTop();
            RefreshTodoSideList();
            return;
        }

        if (month)
        {
            DeadlineStrip.Visibility = Visibility.Collapsed;
            UpdateCaption(allEntries.Length, schedule.Deadlines(first, end).Sum(group => group.Count()), PlannedOnly(first, end).Sum(group => group.Count()));
            RenderMonth();
            if (scrollToMorning) MonthScroll.ScrollToTop();
            RefreshTodoSideList();
            return;
        }

        var days = (end - first).Days;
        var slices = Enumerable.Range(0, days).Select(index => DayEntries(first.AddDays(index), allEntries)).ToArray();
        var rendered = slices.SelectMany(items => items).ToArray();
        var firstHour = Math.Min(7, rendered.Length > 0 ? rendered.Min(item => item.Start.Hour) : 7);
        var lastHour = Math.Max(22, rendered.Length > 0 ? rendered.Max(item => item.End.TimeOfDay == TimeSpan.Zero ? 24
            : (int)Math.Ceiling(item.End.TimeOfDay.TotalHours)) : 22);
        var height = (lastHour - firstHour) * HourHeight;
        firstVisibleHour = firstHour;
        lastVisibleHour = lastHour;
        currentTimeLine = null;
        currentTimeCaption = null;
        RebuildColumns(DayHeadings, days);
        RebuildColumns(CalendarBody, days);
        var (deadlineCount, plannedCount) = RefreshDeadlines(first, days);
        UpdateCaption(allEntries.Length, deadlineCount, plannedCount);
        CalendarBody.Height = height;
        AddColumn(CalendarBody, Hours(firstHour, lastHour), 0);

        for (var index = 0; index < days; index++)
        {
            var currentDay = first.AddDays(index);
            AddColumn(DayHeadings, DayHeader(currentDay), index + 1);
            AddColumn(CalendarBody, DayCanvas(currentDay, firstHour, lastHour, slices[index], allEntries), index + 1);
        }
        UpdateCurrentTime(DateTime.Now);
        RefreshTodoSideList();
        if (scrollToMorning)
            Dispatcher.BeginInvoke(() => CalendarScroll.ScrollToVerticalOffset(Math.Max(0, 8 - firstHour) * HourHeight), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private (DateTime Start, DateTime End) ActiveRange()
    {
        var start = CalendarDates.PeriodStart(date, view);
        return (start, view switch
        {
            ViewMode.Month => start.AddMonths(1),
            ViewMode.Year => start.AddYears(1),
            ViewMode.Agenda => start.AddDays(AgendaDays),
            ViewMode.Week => start.AddDays(7),
            _ => start.AddDays(1)
        });
    }

    private const int AgendaDays = 14;

    // Deadlines and planned tasks are counted separately so a planned-only day is not reported as a deadline.
    private void UpdateCaption(int entries, int deadlines, int planned = 0) =>
        CalendarCaption.Text = $"{entries} 项日程" + (deadlines > 0 ? $" · {deadlines} 项截止" : "") + (planned > 0 ? $" · {planned} 项计划" : "");

    private void RenderMonth()
    {
        var (start, weeks) = CalendarDates.MonthGrid(date);
        var end = start.AddDays(weeks * 7);
        var entries = schedule.Entries(start, end);
        var deadlines = schedule.Deadlines(start, end);
        var planned = PlannedOnly(start, end);
        MonthBody.Children.Clear();
        MonthBody.RowDefinitions.Clear();
        MonthBody.ColumnDefinitions.Clear();
        MonthBody.MinHeight = 32 + weeks * 85;
        MonthBody.RowDefinitions.Add(new() { Height = new(32) });
        for (var index = 0; index < weeks; index++) MonthBody.RowDefinitions.Add(new());
        for (var column = 0; column < 7; column++)
        {
            MonthBody.ColumnDefinitions.Add(new());
            var caption = Ui.Text(CalendarDates.Days[column], 12, bold: true);
            caption.Foreground = Ui.ThemeBrush("Muted");
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            caption.VerticalAlignment = VerticalAlignment.Center;
            AddColumn(MonthBody, new Border { Child = caption, Background = Ui.ThemeBrush("SubtleSurface"),
                BorderBrush = Ui.ThemeBrush("GridLine"), BorderThickness = new(0, 1, 0, 1) }, column);
        }

        for (var cell = 0; cell < weeks * 7; cell++)
        {
            var day = start.AddDays(cell);
            var items = deadlines[DateOnly.FromDateTime(day)].Select(todo => new MonthItem(todo.Title, "截止", todo.DeadlineLabel,
                TodoPalette.For(todo), false, () => OpenTodo(todo.Id))).Concat(planned[DateOnly.FromDateTime(day)].Select(todo => new MonthItem(todo.Title, "计划", "计划执行",
                TodoPalette.For(todo), false, () => OpenTodo(todo.Id)))).Concat(DayEntries(day, entries).Select(item =>
                new MonthItem(item.Entry.Title, item.Entry.Start < day ? "续" : $"{item.Start:HH:mm}",
                    item.Entry.Key.IsExec ? $"执行 {CalendarDates.Interval(item.Entry.Start, item.Entry.End)}" : CalendarDates.Interval(item.Entry.Start, item.Entry.End), item.Entry.Color, item.Entry.Done,
                    () => EditEntry(item.Entry.Key)))).ToArray();
            var dayCell = MonthCell(day, items);
            Grid.SetRow(dayCell, cell / 7 + 1);
            AddColumn(MonthBody, dayCell, cell % 7);
        }
    }

    private Border MonthCell(DateTime day, MonthItem[] items)
    {
        var today = day == DateTime.Today;
        var currentMonth = day.Month == date.Month;
        var content = new DockPanel { Margin = new(3, 2, 3, 2) };
        var heading = new Button { Content = day.Day.ToString(), Width = 27, MinHeight = 25, Padding = new(2),
            HorizontalAlignment = HorizontalAlignment.Left, Foreground = Ui.ThemeBrush(today ? "Surface" : currentMonth ? "Ink" : "Muted"),
            Style = (Style)FindResource(today ? "PrimaryButton" : "QuietButton"), ToolTip = $"打开 {day:M月d日} 的日视图" };
        System.Windows.Automation.AutomationProperties.SetName(heading, $"打开 {day:M月d日} 日视图");
        Ui.BindDateButton(heading, () => OpenDate(day, null), () => AddTodo(day));
        DockPanel.SetDock(heading, Dock.Top);
        content.Children.Add(heading);

        var list = new StackPanel { Margin = new(1, 1, 1, 0) };
        const int maxPreview = 2;
        foreach (var item in items.Take(maxPreview))
        {
            var text = Ui.Text($"{item.Prefix} {item.Title}", 12);
            if (item.Done) text.TextDecorations = TextDecorations.Strikethrough;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            var button = new Button { Content = text, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new(0), Padding = new(3, 1, 3, 1), MinHeight = 18, Margin = new(0, 0, 0, 1),
                Background = item.Color is { } color ? Ui.TaskFill(color) : Ui.ThemeBrush("SubtleSurface"),
                ToolTip = $"{item.Title}\n{item.Detail}" };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{item.Title}，{item.Detail}");
            button.Click += (_, _) => item.Open();
            list.Children.Add(button);
        }

        if (items.Length > maxPreview)
        {
            var more = new Button { Content = $"+{items.Length - maxPreview} 项", MinHeight = 16, Padding = new(3, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Left, Foreground = Ui.ThemeBrush("Muted"), FontSize = 10,
                Style = (Style)FindResource("QuietButton"), ToolTip = "查看这一天的全部事项" };
            more.Click += (_, _) => OpenDate(day, null);
            list.Children.Add(more);
        }
        content.Children.Add(list);
        var surface = new Border { Child = content, Background = Ui.ThemeBrush(today ? "TodaySurface" : currentMonth ? "Surface" : "SubtleSurface"),
            BorderBrush = Ui.ThemeBrush("GridLine"), BorderThickness = new(0, 0, 1, 1), ClipToBounds = true };
        Ui.OnBackgroundDoubleClick(surface, _ => AddTodo(day));
        return surface;
    }

    internal void OpenDate(DateTime day, EntryKey? key)
    {
        date = day.Date;
        if (key is { } entry)
        {
            ShowWorkspace(Workspace.Calendar, "双击空白时段新建待办。拖动日程卡片可以改期。");
            RenderCalendar(scrollToMorning: true);
            EditEntry(entry);
        }
        else ChangeView(ViewMode.Day);
    }

    private (int Deadlines, int Planned) RefreshDeadlines(DateTime first, int days)
    {
        var deadlines = schedule.Deadlines(first, first.AddDays(days));
        var plannedOnly = PlannedOnly(first, first.AddDays(days));
        var hasItems = deadlines.Count > 0 || plannedOnly.Count > 0;
        DeadlineStrip.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        if (!hasItems) { DeadlineHeadings.Children.Clear(); return (0, 0); }
        RebuildColumns(DeadlineHeadings, days);
        var label = Ui.Text("截止", 11, bold: true);
        label.Foreground = Ui.ThemeBrush("Muted");
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        AddColumn(DeadlineHeadings, label, 0);
        for (var index = 0; index < days; index++)
        {
            var day = first.AddDays(index);
            var items = new StackPanel { Margin = new(3, 3, 3, 3) };
            // A task due and planned on the same day appears once, as a deadline.
            var columnItems = deadlines[DateOnly.FromDateTime(day)]
                .Select(todo => (Todo: todo, Prefix: "", Planned: false))
                .Concat(plannedOnly[DateOnly.FromDateTime(day)].Select(todo => (Todo: todo, Prefix: "计划 · ", Planned: true)));
            foreach (var (todo, prefix, planned) in columnItems)
            {
                var color = TodoPalette.For(todo);
                var caption = Ui.Text(prefix + (todo.DueTime is { } time && !planned ? $"{time:HH:mm} " : "") + todo.Title, 12, bold: true);
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                if (planned) caption.Foreground = Ui.ThemeBrush("Muted");
                var button = new Button { Content = caption, MinHeight = 22, Padding = new(4, 2, 4, 2), Margin = new(0, 0, 0, 2),
                    Background = color is null ? Ui.ThemeBrush(planned ? "ChipSurface" : "Surface") : Ui.TaskFill(color),
                    BorderThickness = color is null ? new(1) : new(2, 0, 0, 0), BorderBrush = planned ? Ui.ThemeBrush("Muted") : color is null ? Ui.ThemeBrush("Line") : Ui.Brush(color.Swatch),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    ToolTip = planned ? $"{todo.Title}\n计划在 {todo.PlannedDate:M/d} 执行" : $"{todo.Title}\n{todo.Due:M/d} {todo.DeadlineLabel}" };
                System.Windows.Automation.AutomationProperties.SetName(button, planned ? $"{todo.Title}，计划执行" : $"{todo.Title}，{todo.DeadlineLabel}");
                button.Click += (_, _) => OpenTodo(todo.Id);
                items.Children.Add(button);
            }
            var column = new ScrollViewer { MaxHeight = 84, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Brushes.Transparent, Content = items };
            Ui.OnBackgroundDoubleClick(column, _ => AddTodo(day));
            AddColumn(DeadlineHeadings, column, index + 1);
        }
        return (deadlines.Sum(group => group.Count()), plannedOnly.Sum(group => group.Count()));
    }

    // Open tasks planned on a day without a deadline on that same day.
    private ILookup<DateOnly, TodoItem> PlannedOnly(DateTime start, DateTime end) => schedule.State.Todos
        .Where(todo => !todo.Done && todo.PlannedDate is { } planned && planned >= DateOnly.FromDateTime(start) && planned < DateOnly.FromDateTime(end) && todo.Due != planned)
        .ToLookup(todo => todo.PlannedDate!.Value);

    private static void RebuildColumns(Grid grid, int days)
    {
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.ColumnDefinitions.Add(new() { Width = new(SidebarHourWidth) });
        for (var index = 0; index < days; index++) grid.ColumnDefinitions.Add(new());
    }

    private static void AddColumn(Grid grid, UIElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private Button DayHeader(DateTime day)
    {
        var today = day == DateTime.Today;
        var dayLabel = Ui.Text(CalendarDates.Day(day), 12);
        dayLabel.Foreground = Ui.ThemeBrush(today ? "Accent" : "Muted");
        dayLabel.HorizontalAlignment = HorizontalAlignment.Center;
        var number = Ui.Text(day.Day.ToString(), 17, bold: true);
        if (today) number.Foreground = Ui.ThemeBrush("OnAccent");
        number.HorizontalAlignment = HorizontalAlignment.Center;
        number.VerticalAlignment = VerticalAlignment.Center;
        var badge = new Border { Width = 29, Height = 29, CornerRadius = new(10), Child = number, Margin = new(0, 2, 0, 0),
            Background = today ? Ui.ThemeBrush("Accent") : Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Center };
        var title = new StackPanel();
        title.Children.Add(dayLabel);
        title.Children.Add(badge);
        title.Children.Add(WorkloadBar(day));
        var button = new Button { Content = title, Background = Ui.ThemeBrush(today ? "TodaySurface" : "SubtleSurface"),
            BorderThickness = new(0), Margin = new(2, 3, 2, 3), Padding = new(0, 4, 0, 4), MinHeight = 53,
            ToolTip = $"{day:M月d日} {CalendarDates.Day(day)}" + WorkloadToolTip(day) };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{(today ? "今天，" : "")}{CalendarDates.Day(day)} {day:M月d日}");
        Ui.BindDateButton(button, () => OpenDate(day, null), () => AddTodo(day));
        return button;
    }

    private static Canvas Hours(int from, int to)
    {
        var canvas = new Canvas { Background = Ui.ThemeBrush("SubtleSurface") };
        for (var hour = from; hour < to; hour++)
        {
            var label = Ui.Text($"{hour:00}:00", 11);
            label.Foreground = Ui.ThemeBrush("Muted");
            Canvas.SetLeft(label, 8);
            Canvas.SetTop(label, (hour - from) * HourHeight + 4);
            canvas.Children.Add(label);
        }
        return canvas;
    }

    private Canvas DayCanvas(DateTime day, int from, int to, DaySlice[] items, CalendarEntry[] allEntries)
    {
        var today = day == DateTime.Today;
        var canvas = new Canvas { AllowDrop = true, ClipToBounds = true, Background = Ui.ThemeBrush(today ? "TodaySurface" : "Surface") };
        Ui.OnBackgroundDoubleClick(canvas, point => AddTodo(day, eventStart: AtPosition(day, from, point.Y)));
        canvas.DragOver += (_, args) =>
        {
            // The effect must match the source: moving an existing card only allows Move, dropping a task allows Link.
            args.Effects = args.Data.GetDataPresent(typeof(DragEntry)) ? DragDropEffects.Move
                : args.Data.GetDataPresent(typeof(DragTodo)) ? DragDropEffects.Link : DragDropEffects.None;
            args.Handled = true;
        };
        canvas.Drop += (_, args) =>
        {
            var y = args.GetPosition(canvas).Y;
            // Dropping a task from a list gives it an execution window at the drop position; due and planned dates stay.
            if (args.Data.GetData(typeof(DragEntry)) is DragEntry drag)
                MoveEntry(drag.Entry, AtPosition(day, from, y - drag.OffsetHours * HourHeight));
            else if (args.Data.GetData(typeof(DragTodo)) is DragTodo todo) DropTodo(todo, day, AtPosition(day, from, y));
            args.Handled = true;
        };

        var vertical = new Border { Width = 1, Height = (to - from) * HourHeight, Background = Ui.ThemeBrush("GridLine"), IsHitTestVisible = false };
        canvas.Children.Add(vertical);
        var horizontal = new List<Border>();
        for (var hour = from; hour < to; hour++)
        {
            var line = new Border { Height = 1, Background = Ui.ThemeBrush("GridLine"), IsHitTestVisible = false };
            Canvas.SetTop(line, (hour - from) * HourHeight);
            canvas.Children.Add(line);
            horizontal.Add(line);
        }

        var indicator = today ? TimeIndicator() : null;
        if (indicator is not null)
        {
            currentTimeLine = indicator;
            Panel.SetZIndex(indicator, 1);
            canvas.Children.Add(indicator);
        }

        var cards = new List<(FrameworkElement Card, int Lane, int Count)>();
        var current = 0;
        while (current < items.Length)
        {
            var next = current;
            var groupEnd = items[current].End;
            var lanes = new List<DateTime>();
            var group = new List<(DaySlice Slice, int Lane)>();
            while (next < items.Length && items[next].Start < groupEnd)
            {
                var item = items[next++];
                var lane = lanes.FindIndex(time => time <= item.Start);
                if (lane < 0) { lane = lanes.Count; lanes.Add(item.End); }
                else lanes[lane] = item.End;
                if (item.End > groupEnd) groupEnd = item.End;
                group.Add((item, lane));
            }
            foreach (var (item, lane) in group)
            {
                var conflict = !item.Entry.Done && allEntries.Any(other => other.Key != item.Entry.Key && !other.Done
                    && CalendarDates.Overlaps(item.Entry.Start, item.Entry.End, other.Start, other.End));
                var card = EntryCard(item, conflict);
                Canvas.SetTop(card, (item.Start - day.AddHours(from)).TotalHours * HourHeight + 1);
                canvas.Children.Add(card);
                cards.Add((card, lane, lanes.Count));
            }
            current = next;
        }

        canvas.SizeChanged += (_, _) =>
        {
            foreach (var line in horizontal) line.Width = canvas.ActualWidth;
            if (indicator is not null) indicator.Width = canvas.ActualWidth;
            foreach (var (card, lane, count) in cards)
            {
                var width = canvas.ActualWidth / count;
                card.Width = Math.Max(0, width - 4);
                Canvas.SetLeft(card, width * lane + 2);
            }
        };
        return canvas;
    }

    private Grid TimeIndicator()
    {
        var grid = new Grid { Height = 20, IsHitTestVisible = false };
        grid.Children.Add(new Border { Height = 1.5, Background = Ui.ThemeBrush("Accent") });
        var caption = Ui.Text("", 11, bold: true);
        caption.Foreground = Ui.ThemeBrush("OnAccent");
        currentTimeCaption = caption;
        grid.Children.Add(new Border { Child = caption, CornerRadius = new(6), Background = Ui.ThemeBrush("Accent"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Padding = new(4, 1, 4, 1) });
        return grid;
    }

    private Button EntryCard(DaySlice item, bool conflict)
    {
        var entry = item.Entry;
        var duration = (item.End - item.Start).TotalHours * HourHeight;
        // Execution windows look like blocks but carry an accent stripe and a clock prefix so they are told apart from fixed events.
        var fill = entry.Color is { } color ? Ui.TaskFill(color) : Ui.ThemeBrush(entry.Key.IsBlock || entry.Key.IsExec ? "BlockSurface" : "EventSurface");
        var stripe = entry.Color is { } marked ? Ui.Brush(marked.Swatch) : Ui.ThemeBrush(entry.Key.IsBlock ? "ControlLine" : "Accent");
        var caption = Ui.Text((conflict ? "! " : entry.Key.IsExec ? "⏱ " : entry.Locked ? "· " : "") + entry.Title, 12, bold: true);
        if (entry.Done) caption.TextDecorations = TextDecorations.Strikethrough;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var content = new StackPanel { ClipToBounds = true };
        content.Children.Add(caption);
        var card = new Button { Content = content, Background = fill, BorderBrush = conflict ? Ui.ThemeBrush("Danger") : stripe,
            BorderThickness = new(3, 0, 0, 0), Padding = new(4, 0, 3, 0), MinHeight = 0, Height = Math.Max(14, duration - 2),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = $"{entry.Title}\n{CalendarDates.Interval(entry.Start, entry.End)}" + (conflict ? "\n与其他日程冲突" : "") };
        if (duration >= 34)
        {
            var time = Ui.Text($"{item.Start:HH:mm}", 11);
            content.Children.Add(time);
            card.SizeChanged += (_, args) => time.Text = args.NewSize.Width >= 80
                ? $"{item.Start:HH:mm}–{item.End:HH:mm}" : $"{item.Start:HH:mm}";
        }
        System.Windows.Automation.AutomationProperties.SetName(card, entry.Title);
        card.Click += (_, _) => EditEntry(entry.Key);
        Point? origin = null;
        card.PreviewMouseLeftButtonDown += (_, args) => origin = args.GetPosition(card);
        card.PreviewMouseLeftButtonUp += (_, _) => origin = null;
        card.PreviewMouseMove += (_, args) =>
        {
            if (args.LeftButton != MouseButtonState.Pressed || origin is not Point point) return;
            var vector = args.GetPosition(card) - point;
            if (Math.Abs(vector.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(vector.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            origin = null;
            DragDrop.DoDragDrop(card, new DragEntry(entry, (item.Start - entry.Start).TotalHours + point.Y / HourHeight), DragDropEffects.Move);
        };
        return card;
    }

    private static DaySlice[] DayEntries(DateTime day, IEnumerable<CalendarEntry> entries) => entries
        .Where(item => CalendarDates.Overlaps(day, day.AddDays(1), item.Start, item.End))
        .Select(item => new DaySlice(item, item.Start < day ? day : item.Start, item.End > day.AddDays(1) ? day.AddDays(1) : item.End))
        .OrderBy(item => item.Start).ThenByDescending(item => item.End).ToArray();

    private static DateTime AtPosition(DateTime day, int from, double y) =>
        day.AddMinutes(Math.Clamp((int)Math.Round((from + y / HourHeight) * 4) * 15, 0, 23 * 60 + 45));

    // The narrow list beside the calendar keeps its quadrant filter and schedules blocks with the + button.
    private void RefreshTodoSideList()
    {
        TodoList.Children.Clear();
        var filter = TodoFilter.SelectedIndex - 1;
        var todos = schedule.State.Todos.Where(item => !item.Done || ShowCompletedTodos.IsChecked == true)
            .Where(item => filter < 0 || (int)item.Quadrant == filter).OrderBy(item => item.Quadrant).ThenBy(item => item.Done)
            .ThenBy(item => item.Deadline ?? DateTime.MaxValue).ThenBy(item => item.Title, StringComparer.CurrentCulture).ToArray();
        if (todos.Length == 0)
        {
            var empty = Ui.Text(filter < 0 ? "暂无待办" : "此分类暂无待办", 13);
            empty.Foreground = Ui.ThemeBrush("Muted");
            empty.Margin = new(0, 10, 0, 0);
            TodoList.Children.Add(empty);
        }

        TodoQuadrant? previous = null;
        foreach (var todo in todos)
        {
            if (previous != todo.Quadrant)
            {
                var group = Ui.Text(TodoQuadrants.Label(todo.Quadrant), 12, bold: true);
                group.Foreground = Ui.ThemeBrush("Muted");
                group.Margin = new(1, previous is null ? 2 : 13, 0, 5);
                TodoList.Children.Add(group);
                previous = todo.Quadrant;
            }

            var color = TodoPalette.For(todo);
            var form = new Grid { Margin = new(2, 2, 4, 2) };
            form.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            form.ColumnDefinitions.Add(new());
            form.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            AddColumn(form, TodoCompletion(todo), 0);
            var title = Ui.Text(todo.Title, 13, bold: true);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            if (todo.Done)
            {
                title.Foreground = Ui.ThemeBrush("Muted");
                title.TextDecorations = TextDecorations.Strikethrough;
            }
            var caption = new StackPanel();
            caption.Children.Add(title);
            var details = new List<string>();
            if (todo.Due is { } due) details.Add($"{due:M/d} {todo.DeadlineLabel}");
            if (todo.Minutes is int minutes) details.Add($"{minutes} 分钟");
            if (todo.Checklist.Length > 0) details.Add($"子任务 {todo.Checklist.Count(item => item.Done)}/{todo.Checklist.Length}");
            if (details.Count > 0)
            {
                var detail = Ui.Text(string.Join(" · ", details), 11);
                detail.Foreground = Ui.ThemeBrush("Muted");
                detail.TextWrapping = TextWrapping.Wrap;
                caption.Children.Add(detail);
            }
            var edit = new Button { Content = caption, Padding = new(5, 5, 4, 5), ToolTip = string.IsNullOrWhiteSpace(todo.Notes)
                    ? todo.Title : $"{todo.Title}\n{todo.Notes}", Style = (Style)FindResource("QuietButton"),
                MinHeight = 46, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(edit, todo.Title);
            edit.Click += (_, _) => ShowDetail(todo.Id);
            EnableTaskDrag(edit, todo);
            AddColumn(form, edit, 1);
            if (!todo.Done)
            {
                var add = ScheduleButton(todo, vertical: VerticalAlignment.Center);
                AddColumn(form, add, 2);
            }
            var shell = new Grid();
            shell.Children.Add(form);
            if (color is not null) shell.Children.Add(new Border { Width = 3, Height = 21, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(2), Background = Ui.Brush(color.Swatch), IsHitTestVisible = false });
            TodoList.Children.Add(new Border { Background = Ui.ThemeBrush("Surface"), BorderBrush = Ui.ThemeBrush("Line"),
                BorderThickness = new(1), CornerRadius = new(8), Margin = new(0, 0, 0, 6), Child = shell });
        }
    }

    private Button ScheduleButton(TodoItem todo, VerticalAlignment vertical)
    {
        var add = new Button { Content = "\uE710", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 11,
            Foreground = Ui.ThemeBrush("Accent"), Style = (Style)FindResource("QuietButton"), MinHeight = 28, Width = 27,
            Padding = new(2), VerticalAlignment = vertical, ToolTip = "手动安排时间块" };
        System.Windows.Automation.AutomationProperties.SetName(add, $"安排 {todo.Title}");
        add.Click += (_, _) => ScheduleBlock(todo);
        return add;
    }

    private CheckBox TodoCompletion(TodoItem todo)
    {
        var done = new CheckBox { IsChecked = todo.Done, VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("CompletionCheckBox") };
        System.Windows.Automation.AutomationProperties.SetName(done, $"完成 {todo.Title}");
        done.Click += (_, _) =>
        {
            // Always toggle the copy that is in the data layer, never the snapshot used to draw this row.
            if (schedule.Find(todo.Id) is not { } current) return;
            if (!Ui.TryAction(() => schedule.Save(current with { Done = done.IsChecked == true }), this)) done.IsChecked = current.Done;
        };
        return done;
    }

    private DateTime DefaultStart(DateTime day)
    {
        if (day.Date != DateTime.Today) return day.Date.AddHours(schedule.Settings.WorkStart);
        var now = DateTime.Now;
        return now.Date.AddMinutes(Math.Min(23 * 60 + 45, (int)Math.Ceiling(now.TimeOfDay.TotalMinutes / 15) * 15));
    }

    private void ShiftDate(int direction)
    {
        date = view switch
        {
            ViewMode.Month => date.AddMonths(direction),
            ViewMode.Year => date.AddYears(direction),
            ViewMode.Agenda => date.AddDays(direction * AgendaDays),
            ViewMode.Week => date.AddDays(direction * 7),
            _ => date.AddDays(direction)
        };
        RenderCalendar(scrollToMorning: true);
    }

    private void Completed_Click(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ShowCompletedTodos)) ShowCompleted.IsChecked = ShowCompletedTodos.IsChecked;
        else ShowCompletedTodos.IsChecked = ShowCompleted.IsChecked;
        if (workspace == Workspace.Tasks) RefreshOptions();
        else RefreshTodoSideList();
    }

    private sealed record DaySlice(CalendarEntry Entry, DateTime Start, DateTime End);
    private sealed record DragEntry(CalendarEntry Entry, double OffsetHours);
    private sealed record MonthItem(string Title, string Prefix, string Detail, TaskColor? Color, bool Done, Action Open);
}
