using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

public partial class MainWindow : Window
{
    private const double HourHeight = 48;
    private const int SidebarHourWidth = 49;
    private readonly ScheduleService schedule;
    private readonly Action toggleWidget;
    private readonly Action showSettings;
    private DateTime date = DateTime.Today;
    private ViewMode view = ViewMode.Week;
    private enum Workspace { Calendar, Deadlines, Inbox, MyDay }
    private Workspace workspace;
    private FrameworkElement? currentTimeLine;
    private TextBlock? currentTimeCaption;
    private int firstVisibleHour;
    private int lastVisibleHour;

    internal MainWindow(ScheduleService schedule, Action toggleWidget, Action showSettings)
    {
        InitializeComponent();
        this.schedule = schedule;
        this.toggleWidget = toggleWidget;
        this.showSettings = showSettings;
        TodoFilter.ItemsSource = new[] { "全部分类" }.Concat(Enum.GetValues<TodoQuadrant>().Select(TodoQuadrants.Label));
        TodoFilter.SelectedIndex = 0;
        TodoFilter.SelectionChanged += (_, _) => RefreshTodos();
        CalendarBody.SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged) return;
            DayHeadings.Width = args.NewSize.Width;
            DeadlineHeadings.Width = args.NewSize.Width;
        };
        Ui.OnBackgroundDoubleClick(DeadlineEmptySpace, _ => AddDeadline(DateTime.Today));
        Ui.OnBackgroundDoubleClick(WorkflowEmptySpace, _ => AddWorkflowTask());
        schedule.Changed += RefreshCalendar;
        ChangeView(ViewMode.Week);
    }

    internal void OpenTodo(Guid id)
    {
        if (schedule.State.Todos.FirstOrDefault(todo => todo.Id == id) is { } item) EditTodo(item, existing: true);
    }

    internal void OpenDate(DateTime day, EntryKey? key)
    {
        date = day.Date;
        if (key is { } entry)
        {
            RefreshCalendar(scrollToMorning: true);
            EditEntry(entry);
        }
        else ChangeView(ViewMode.Day);
    }

    internal void SetStatus(string message) => StatusLine.Text = message;

    internal void OnDateChanged(DateTime previousToday, DateTime today)
    {
        date = CalendarDates.FollowToday(date, previousToday, today, view);
        RefreshCalendar();
    }

    private void RefreshCalendar() => RefreshCalendar(scrollToMorning: false);
    internal void RefreshAppearance() => RefreshCalendar();

    internal void UpdateCurrentTime(DateTime now)
    {
        if (currentTimeLine is null) return;
        var hour = now.TimeOfDay.TotalHours;
        currentTimeLine.Visibility = hour >= firstVisibleHour && hour < lastVisibleHour ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(currentTimeLine, (hour - firstVisibleHour) * HourHeight - 10);
        if (currentTimeCaption is not null) currentTimeCaption.Text = now.ToString("HH:mm");
    }

    private void RefreshCalendar(bool scrollToMorning)
    {
        UpdateWorkspaceControls();
        UndoButton.IsEnabled = schedule.CanUndo;
        currentTimeLine = null;
        currentTimeCaption = null;
        if (workspace == Workspace.Deadlines)
        {
            ViewTitle.Text = "截止待办";
            RenderDeadlineAgenda(DateOnly.FromDateTime(DateTime.Today));
            if (scrollToMorning) DeadlinesScroll.ScrollToTop();
            return;
        }
        if (workspace is Workspace.Inbox or Workspace.MyDay)
        {
            RenderWorkflow(DateOnly.FromDateTime(DateTime.Today));
            if (scrollToMorning) WorkflowScroll.ScrollToTop();
            return;
        }

        var (first, end) = ActiveRange();
        var month = view == ViewMode.Month;
        ViewTitle.Text = view switch { ViewMode.Month => "月计划", ViewMode.Week => "周计划", _ => first == DateTime.Today ? "今天" : "日计划" };
        RangeTitle.Text = view switch
        {
            ViewMode.Month => $"{first:yyyy年M月}",
            ViewMode.Week => $"{first:yyyy年M月d日} – {end.AddDays(-1):M月d日}",
            _ => $"{first:yyyy年M月d日}  {CalendarDates.Day(first)}"
        };
        TimelineHeader.Visibility = CalendarScroll.Visibility = month ? Visibility.Collapsed : Visibility.Visible;
        MonthScroll.Visibility = month ? Visibility.Visible : Visibility.Collapsed;
        var allEntries = schedule.Entries(first, end);

        if (month)
        {
            DeadlineStrip.Visibility = Visibility.Collapsed;
            UpdateCaption(allEntries.Length, schedule.Deadlines(first, end).Sum(group => group.Count()));
            RenderMonth();
            if (scrollToMorning) MonthScroll.ScrollToTop();
            RefreshTodos();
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
        RebuildColumns(DayHeadings, days);
        RebuildColumns(CalendarBody, days);
        var deadlineCount = RefreshDeadlines(first, days);
        UpdateCaption(allEntries.Length, deadlineCount);
        CalendarBody.Height = height;
        AddColumn(CalendarBody, Hours(firstHour, lastHour), 0);

        for (var index = 0; index < days; index++)
        {
            var currentDay = first.AddDays(index);
            AddColumn(DayHeadings, DayHeader(currentDay), index + 1);
            AddColumn(CalendarBody, DayCanvas(currentDay, firstHour, lastHour, slices[index], allEntries), index + 1);
        }
        UpdateCurrentTime(DateTime.Now);
        RefreshTodos();
        if (scrollToMorning)
            Dispatcher.BeginInvoke(() => CalendarScroll.ScrollToVerticalOffset(Math.Max(0, 8 - firstHour) * HourHeight), DispatcherPriority.Loaded);
    }

    private (DateTime Start, DateTime End) ActiveRange()
    {
        var start = CalendarDates.PeriodStart(date, view);
        return (start, view switch
        {
            ViewMode.Month => start.AddMonths(1),
            ViewMode.Week => start.AddDays(7),
            _ => start.AddDays(1)
        });
    }

    private void UpdateCaption(int entries, int deadlines) =>
        CalendarCaption.Text = $"{entries} 项日程" + (deadlines > 0 ? $" · {deadlines} 项截止" : "");

    private void RenderMonth()
    {
        var (start, weeks) = CalendarDates.MonthGrid(date);
        var end = start.AddDays(weeks * 7);
        var entries = schedule.Entries(start, end);
        var deadlines = schedule.Deadlines(start, end);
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
                TodoPalette.For(todo), false, () => OpenTodo(todo.Id))).Concat(DayEntries(day, entries).Select(item =>
                new MonthItem(item.Entry.Title, item.Entry.Start < day ? "续" : $"{item.Start:HH:mm}",
                    CalendarDates.Interval(item.Entry.Start, item.Entry.End), item.Entry.Color, item.Entry.Done,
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

    private int RefreshDeadlines(DateTime first, int days)
    {
        var deadlines = schedule.Deadlines(first, first.AddDays(days));
        DeadlineStrip.Visibility = deadlines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (deadlines.Count == 0) { DeadlineHeadings.Children.Clear(); return 0; }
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
            foreach (var todo in deadlines[DateOnly.FromDateTime(day)])
            {
                var color = TodoPalette.For(todo);
                var caption = Ui.Text((todo.DueTime is { } time ? $"{time:HH:mm} " : "") + todo.Title, 12, bold: true);
                caption.TextTrimming = TextTrimming.CharacterEllipsis;
                var button = new Button { Content = caption, MinHeight = 22, Padding = new(4, 2, 4, 2), Margin = new(0, 0, 0, 2),
                    Background = color is null ? Ui.ThemeBrush("Surface") : Ui.TaskFill(color),
                    BorderThickness = color is null ? new(1) : new(2, 0, 0, 0), BorderBrush = color is null ? Ui.ThemeBrush("Line") : Ui.Brush(color.Swatch),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = $"{todo.Title}\n{todo.Due:M/d} {todo.DeadlineLabel}" };
                System.Windows.Automation.AutomationProperties.SetName(button, $"{todo.Title}，{todo.DeadlineLabel}");
                button.Click += (_, _) => OpenTodo(todo.Id);
                items.Children.Add(button);
            }
            var column = new ScrollViewer { MaxHeight = 84, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Brushes.Transparent, Content = items };
            Ui.OnBackgroundDoubleClick(column, _ => AddTodo(day));
            AddColumn(DeadlineHeadings, column, index + 1);
        }
        return deadlines.Sum(group => group.Count());
    }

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
        var button = new Button { Content = title, Background = Ui.ThemeBrush(today ? "TodaySurface" : "SubtleSurface"),
            BorderThickness = new(0), Margin = new(2, 3, 2, 3), Padding = new(0, 4, 0, 4), MinHeight = 53,
            ToolTip = $"{day:M月d日} {CalendarDates.Day(day)}" };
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
            args.Effects = args.Data.GetDataPresent(typeof(DragEntry)) ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
        };
        canvas.Drop += (_, args) =>
        {
            if (args.Data.GetData(typeof(DragEntry)) is not DragEntry drag) return;
            var start = AtPosition(day, from, args.GetPosition(canvas).Y - drag.OffsetHours * HourHeight);
            MoveEntry(drag.Entry, start);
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
        var fill = entry.Color is { } color ? Ui.TaskFill(color) : Ui.ThemeBrush(entry.Key.IsBlock ? "BlockSurface" : "EventSurface");
        var stripe = entry.Color is { } marked ? Ui.Brush(marked.Swatch) : Ui.ThemeBrush(entry.Key.IsBlock ? "ControlLine" : "Accent");
        var caption = Ui.Text((conflict ? "! " : entry.Locked ? "· " : "") + entry.Title, 12, bold: true);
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

    private void RefreshTodos()
    {
        TodoList.Children.Clear();
        var filter = TodoFilter.SelectedIndex - 1;
        var todos = schedule.State.Todos.Where(item => !item.Done || ShowCompleted.IsChecked == true)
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
            edit.Click += (_, _) => EditTodo(todo, existing: true);
            AddColumn(form, edit, 1);
            if (!todo.Done)
            {
                var add = new Button { Content = "\uE710", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 11,
                    Foreground = Ui.ThemeBrush("Accent"), Style = (Style)FindResource("QuietButton"), MinHeight = 28, Width = 27,
                    Padding = new(2), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "手动安排时间块" };
                System.Windows.Automation.AutomationProperties.SetName(add, $"安排 {todo.Title}");
                add.Click += (_, _) =>
                {
                    var start = DefaultStart(date);
                    EditBlock(todo, new(Guid.NewGuid(), todo.Id, start, start.AddMinutes(todo.Minutes ?? 30), true, false, 10), existing: false);
                };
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

    private CheckBox TodoCompletion(TodoItem todo)
    {
        var done = new CheckBox { IsChecked = todo.Done, VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("CompletionCheckBox") };
        System.Windows.Automation.AutomationProperties.SetName(done, $"完成 {todo.Title}");
        done.Click += (_, _) =>
        {
            if (!Ui.TryAction(() => schedule.Save(todo with { Done = done.IsChecked == true }), this)) done.IsChecked = todo.Done;
        };
        return done;
    }

    private DateTime DefaultStart(DateTime day)
    {
        if (day.Date != DateTime.Today) return day.Date.AddHours(schedule.Settings.WorkStart);
        var now = DateTime.Now;
        return now.Date.AddMinutes(Math.Min(23 * 60 + 45, (int)Math.Ceiling(now.TimeOfDay.TotalMinutes / 15) * 15));
    }

    private void AddEvent(DateTime start) => EditEvent(new(Guid.NewGuid(), "", start, start.AddHours(1), "", 15), existing: false);

    internal void AddTodo(DateTime? day = null, Window? owner = null, DateTime? eventStart = null)
    {
        DateOnly? due = day is { } selectedDay ? DateOnly.FromDateTime(selectedDay) : null;
        EditTodo(new(Guid.NewGuid(), "", Due: due, AutoSchedule: false), existing: false, owner: owner,
            createEvent: eventStart is { } start ? () => AddEvent(start) : null);
    }

    private void EditEvent(CalendarEvent item, bool existing) => Editors.Calendar(this, item,
        updated => CheckConflict(new(updated.Id, false), updated.Start, updated.End) && Save(() => schedule.Save(updated), "固定日程已保存。"),
        existing ? () => { schedule.Delete(new(item.Id, false)); SetStatus("已移除固定日程。"); } : null);

    private void EditTodo(TodoItem item, bool existing, Window? owner = null, Action? createEvent = null) => Editors.Todo(owner ?? this, item,
        updated => Save(() => schedule.Save(updated), "待办已保存。", owner),
        existing ? () => { schedule.DeleteTodo(item.Id); SetStatus("已移除待办和关联时间块。"); } : null, createEvent);

    private void EditBlock(TodoItem todo, TimeBlock block, bool existing) => Editors.Block(this, todo, block,
        updated => (updated.Done || CheckConflict(new(updated.Id, true), updated.Start, updated.End)) && Save(() => schedule.Save(updated), "时间块已保存。"),
        existing ? () => { schedule.Delete(new(block.Id, true)); SetStatus("已移除时间块。"); } : null);

    private void EditEntry(EntryKey key)
    {
        if (key.IsBlock)
        {
            var block = schedule.State.Blocks.FirstOrDefault(item => item.Id == key.Id);
            if (block is not null) EditBlock(schedule.State.Todos.First(item => item.Id == block.TodoId), block, existing: true);
        }
        else if (schedule.State.Events.FirstOrDefault(item => item.Id == key.Id) is { } item) EditEvent(item, existing: true);
    }

    private bool CheckConflict(EntryKey key, DateTime start, DateTime end)
    {
        var conflicts = schedule.Conflicts(key, start, end);
        if (conflicts.Length == 0) return true;
        var names = string.Join("、", conflicts.Take(3).Select(item => item.Title));
        if (conflicts.Length > 3) names += $"等 {conflicts.Length} 项";
        return Ui.Confirm(this, $"此时段与「{names}」重叠。仍然保存吗？", "日程冲突");
    }

    private void MoveEntry(CalendarEntry entry, DateTime start)
    {
        if (entry.Start == start) return;
        var end = start + (entry.End - entry.Start);
        if (!entry.Done && !CheckConflict(entry.Key, start, end)) return;
        Save(() => schedule.Move(entry.Key, start, end), entry.Key.IsBlock ? "时间块已改期并锁定。" : "固定日程已改期。");
    }

    private bool Save(Action action, string message, Window? owner = null)
    {
        if (!Ui.TryAction(action, owner ?? this)) return false;
        SetStatus(message);
        return true;
    }

    private void ShiftDate(int direction)
    {
        date = view == ViewMode.Month ? date.AddMonths(direction) : date.AddDays(direction * (view == ViewMode.Week ? 7 : 1));
        RefreshCalendar(scrollToMorning: true);
    }

    private void ToggleWidget_Click(object sender, RoutedEventArgs e) => toggleWidget();
    private void Settings_Click(object sender, RoutedEventArgs e) => showSettings();
    private void Undo_Click(object sender, RoutedEventArgs e) => Save(schedule.Undo, "已撤销上一次日程更改。");
    private void Day_Click(object sender, RoutedEventArgs e) => ChangeView(ViewMode.Day);
    private void Week_Click(object sender, RoutedEventArgs e) => ChangeView(ViewMode.Week);
    private void Month_Click(object sender, RoutedEventArgs e) => ChangeView(ViewMode.Month);
    private void Previous_Click(object sender, RoutedEventArgs e) => ShiftDate(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => ShiftDate(1);
    private void Today_Click(object sender, RoutedEventArgs e)
    {
        date = DateTime.Today;
        ChangeView(view == ViewMode.Month ? ViewMode.Month : ViewMode.Day);
    }

    private void ChangeView(ViewMode mode)
    {
        workspace = Workspace.Calendar;
        view = mode;
        SetStatus(view == ViewMode.Month ? "双击日期格新建待办。单击日期查看当天。" : "双击空白时段新建待办。拖动日程卡片可以改期。");
        RefreshCalendar(scrollToMorning: true);
    }
    private void NewEvent_Click(object sender, RoutedEventArgs e) => AddEvent(DefaultStart(date));
    private void NewTodo_Click(object sender, RoutedEventArgs e) => AddTodo();
    private void Completed_Click(object sender, RoutedEventArgs e) => RefreshTodos();

    private void Plan_Click(object sender, RoutedEventArgs e)
    {
        var plan = schedule.BuildPlan(DateTime.Now);
        Editors.PlanPreview(this, plan, schedule.State, () =>
        {
            if (!Save(() => schedule.Accept(plan), "排程建议已保存。")) return false;
            if (plan.Added.FirstOrDefault() is { } first)
            {
                var (viewStart, viewEnd) = ActiveRange();
                if (first.Start < viewStart || first.Start >= viewEnd)
                {
                    date = first.Start.Date;
                    RefreshCalendar(scrollToMorning: true);
                }
            }
            return true;
        });
    }

    private sealed record DaySlice(CalendarEntry Entry, DateTime Start, DateTime End);
    private sealed record DragEntry(CalendarEntry Entry, double OffsetHours);
    private sealed record MonthItem(string Title, string Prefix, string Detail, TaskColor? Color, bool Done, Action Open);
}
