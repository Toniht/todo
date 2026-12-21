using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

internal static class Ui
{
    internal static Brush Brush(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    internal static Brush ThemeBrush(string key) => (Brush)Application.Current.FindResource(key);
    internal static Color ThemeColor(string role) => ((PlannerColors)Application.Current.FindResource("PlannerColors"))[role];

    internal static Brush TaskFill(TaskColor color)
    {
        if (SystemParameters.HighContrast || (Application.Current as App)?.Appearance?.Current == Appearance.HighContrast)
            return ThemeBrush("Surface");
        var surface = ThemeColor("Surface");
        var accent = (Color)ColorConverter.ConvertFromString(color.Swatch);
        static byte Mix(byte basis, byte tint) => (byte)Math.Round(basis * .82 + tint * .18);
        return new SolidColorBrush(Color.FromRgb(Mix(surface.R, accent.R), Mix(surface.G, accent.G), Mix(surface.B, accent.B)));
    }

    internal static TextBlock Text(string text, double size = 14, bool bold = false) => new()
    {
        Text = text, FontSize = size, Foreground = ThemeBrush("Ink"),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };

    internal static Border ColorDot(TaskColor color, double size = 9) => new()
    {
        Width = size, Height = size, CornerRadius = new(size / 2), Background = Brush(color.Swatch), VerticalAlignment = VerticalAlignment.Center
    };

    internal static bool Confirm(Window owner, string message, string title) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    internal static void OnBackgroundDoubleClick(FrameworkElement surface, Action<Point> create)
    {
        surface.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount != 2) return;
            for (var target = args.OriginalSource as DependencyObject; target != surface;)
            {
                if (target is null or ButtonBase or ScrollBar) return;
                target = target is Visual ? VisualTreeHelper.GetParent(target) : LogicalTreeHelper.GetParent(target);
            }
            var position = args.GetPosition(surface);
            args.Handled = true;
            surface.Dispatcher.InvokeAsync(() => create(position));
        };
    }

    internal static void BindDateButton(Button button, Action open, Action create)
    {
        DispatcherTimer? pendingClick = null;
        button.Click += (_, _) =>
        {
            // Opening the day can replace this button before the second mouse click arrives.
            if (pendingClick is null)
            {
                pendingClick = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime)
                };
                pendingClick.Tick += (_, _) =>
                {
                    pendingClick.Stop();
                    open();
                };
            }
            pendingClick.Stop();
            pendingClick.Start();
        };
        button.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount != 2 || pendingClick?.IsEnabled != true) return;
            pendingClick.Stop();
            args.Handled = true;
            button.Dispatcher.InvokeAsync(create);
        };
        button.Unloaded += (_, _) => pendingClick?.Stop();
    }

    internal static bool TryAction(Action action, Window? owner = null)
    {
        try { action(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (owner?.IsVisible == true) MessageBox.Show(owner, error.Message, "个人日程", MessageBoxButton.OK, MessageBoxImage.Error);
            else MessageBox.Show(error.Message, "个人日程", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }
}

internal static class Editors
{
    internal static void QuickCapture(Window? owner, bool addToMyDay, Func<string, bool> save)
    {
        var editor = new Editor(owner, addToMyDay ? "添加到我的一天" : "快速记一条");
        var title = editor.Input("任务标题", "", 120);
        editor.Show(() => string.IsNullOrWhiteSpace(title.Text) ? editor.Error("请输入待办标题。") : save(title.Text.Trim()),
            acceptLabel: "添加", focus: title);
    }

    internal static void NewDeadline(Window owner, DateTime day, Func<TodoItem, bool> save)
    {
        var editor = new Editor(owner, "新建截止待办");
        var title = editor.Input("标题", "", 120);
        var date = DateInput(day);
        editor.Add("截止日期", date);
        var readReminders = AddDeadlineReminders(editor, date, DeadlineReminders.None);
        editor.Show(() =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) return editor.Error("请输入待办标题。");
            if (date.SelectedDate is not DateTime selectedDay) return editor.Error("请选择有效的截止日期。");
            return save(new(Guid.NewGuid(), title.Text.Trim(), Due: DateOnly.FromDateTime(selectedDay), AutoSchedule: false,
                Reminders: readReminders()));
        }, focus: title);
    }

    internal static void RescheduleDeadline(Window owner, TodoItem item, Func<TodoItem, bool> save)
    {
        var editor = new Editor(owner, "改截止日期");
        var title = Ui.Text(item.Title, 14, bold: true);
        title.TextWrapping = TextWrapping.Wrap;
        title.Margin = new(0, 8, 0, 0);
        editor.ContentPanel.Children.Add(title);
        var date = DateInput(item.Due?.ToDateTime(TimeOnly.MinValue));
        editor.Add("截止日期", date);
        editor.Show(() =>
        {
            if (date.SelectedDate is not DateTime selectedDay) return editor.Error("请选择有效的截止日期。");
            var due = DateOnly.FromDateTime(selectedDay);
            return due == item.Due || save(item with { Due = due });
        }, focus: date);
    }

    internal static void Calendar(Window owner, CalendarEvent item, Func<CalendarEvent, bool> save, Action? delete)
    {
        var editor = new Editor(owner, delete is null ? "新建固定日程" : "编辑固定日程");
        var title = editor.Input("标题", item.Title, 120);
        var time = AddTime(editor, item.Start, item.End);
        var reminder = AddReminder(editor, item.ReminderMinutes);
        var notes = editor.Input("备注", item.Notes, 1000);
        notes.MinHeight = 52;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.AcceptsReturn = true;
        editor.Show(() =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) return editor.Error("请输入日程标题。");
            if (!time.TryRead(out var start, out var end)) return editor.Error("请输入有效的开始和结束时间，结束时间要晚于开始时间。");
            return save(item with { Title = title.Text.Trim(), Start = start, End = end, ReminderMinutes = ReadReminder(reminder), Notes = notes.Text.Trim() });
        }, delete, focus: title);
    }

    internal static void Todo(Window owner, TodoItem item, Func<TodoItem, bool> save, Action? delete, Action? createEvent = null)
    {
        var editor = new Editor(owner, delete is null ? "新建待办" : "编辑待办", 540);
        var title = editor.Input("标题", item.Title, 120);
        var due = DateInput(item.Due?.ToDateTime(TimeOnly.MinValue));
        var dueTime = Editor.CreateTextBox(item.DueTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", 5);
        editor.AddPair("截止日期（可选）", due, "截止时间 HH:mm（可选）", dueTime);
        var readReminders = AddDeadlineReminders(editor, due, item.Reminders);

        var quadrants = new ComboBox { ItemsSource = Enum.GetValues<TodoQuadrant>().Select(TodoQuadrants.Label).ToArray(),
            SelectedIndex = (int)item.Quadrant, MinHeight = 32 };
        var minutes = Editor.CreateTextBox(item.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "", 5);
        editor.AddPair("分类", quadrants, "预计耗时（分钟，可选）", minutes);
        var colors = TaskColorOptions(item);
        editor.Add("颜色标记", colors);

        var options = new WrapPanel { Margin = new(0, 9, 0, 2) };
        var autoSchedule = new CheckBox { Content = "加入自动排程", IsChecked = item.AutoSchedule, Margin = new(0, 0, 15, 4) };
        var split = new CheckBox { Content = "允许分多个时间块", IsChecked = item.AllowSplit, Margin = new(0, 0, 0, 4) };
        options.Children.Add(autoSchedule);
        options.Children.Add(split);
        editor.ContentPanel.Children.Add(options);
        void UpdateSplit() => split.IsEnabled = autoSchedule.IsChecked == true;
        autoSchedule.Checked += (_, _) => UpdateSplit();
        autoSchedule.Unchecked += (_, _) => UpdateSplit();
        UpdateSplit();

        var notes = editor.Input("备注", item.Notes, 4000);
        notes.MinHeight = 64;
        notes.MaxHeight = 130;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.AcceptsReturn = true;
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var checklist = new ChecklistEditor(item.Checklist);
        editor.Add("子任务", checklist);
        var done = editor.Check("待办已完成", item.Done);
        editor.Show(() =>
        {
            if (string.IsNullOrWhiteSpace(title.Text)) return editor.Error("请输入待办标题。");
            int? amount = null;
            if (!string.IsNullOrWhiteSpace(minutes.Text))
            {
                if (!int.TryParse(minutes.Text, out var entered) || entered is < 15 or > 10080)
                    return editor.Error("预计耗时请输入 15 至 10080 之间的分钟数。");
                amount = entered;
            }
            if (autoSchedule.IsChecked == true && amount is null) return editor.Error("加入自动排程时，请填写预计耗时。");
            if (!string.IsNullOrWhiteSpace(due.Text) && due.SelectedDate is null) return editor.Error("请输入有效的截止日期。");
            TimeOnly? deadlineTime = null;
            if (!string.IsNullOrWhiteSpace(dueTime.Text))
            {
                if (due.SelectedDate is null) return editor.Error("填写截止时间时，请一并选择截止日期。");
                if (!TimeOnly.TryParseExact(dueTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var enteredTime))
                    return editor.Error("请输入有效的截止时间，例如 17:30。");
                deadlineTime = enteredTime;
            }
            if (checklist.Read() is not Subtask[] subtasks) return editor.Error("请输入子任务标题，或移除空白的子任务。");
            return save(item with { Title = title.Text.Trim(), Minutes = amount,
                Due = due.SelectedDate is DateTime date ? DateOnly.FromDateTime(date) : null,
                DueTime = deadlineTime, Quadrant = (TodoQuadrant)quadrants.SelectedIndex,
                Color = colors.Children.OfType<RadioButton>().FirstOrDefault(option => option.IsChecked == true)?.Tag as string,
                Notes = notes.Text.Trim(), Subtasks = subtasks, AllowSplit = split.IsChecked == true, Done = done.IsChecked == true,
                AutoSchedule = autoSchedule.IsChecked == true, Reminders = readReminders() });
        }, delete, focus: title, alternativeLabel: "改建固定日程", alternative: createEvent);
    }

    private static Func<DeadlineReminders> AddDeadlineReminders(Editor editor, DatePicker due, DeadlineReminders selected)
    {
        var before = new CheckBox { Content = "提前一天 09:00", IsChecked = selected.HasFlag(DeadlineReminders.DayBefore), Margin = new(0, 0, 14, 2) };
        var sameDay = new CheckBox { Content = "当天早上", IsChecked = selected.HasFlag(DeadlineReminders.SameDay),
            ToolTip = "当天 09:00 提醒。截止时间早于 09:00 时，在截止时提醒。" };
        var choices = new WrapPanel { IsEnabled = due.SelectedDate.HasValue };
        choices.Children.Add(before);
        choices.Children.Add(sameDay);
        due.SelectedDateChanged += (_, _) => choices.IsEnabled = due.SelectedDate.HasValue;
        editor.Add("截止提醒（可选）", choices);
        return () => due.SelectedDate.HasValue
            ? (before.IsChecked == true ? DeadlineReminders.DayBefore : DeadlineReminders.None)
              | (sameDay.IsChecked == true ? DeadlineReminders.SameDay : DeadlineReminders.None)
            : DeadlineReminders.None;
    }

    private static StackPanel TaskColorOptions(TodoItem item)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var selected = TodoPalette.For(item)?.Key;
        row.Children.Add(ColorOption(null, selected, "清除颜色标记"));
        for (var index = 0; index < TodoPalette.Colors.Length; index++)
            row.Children.Add(ColorOption(TodoPalette.Colors[index], selected, $"颜色 {index + 1}"));
        return row;
    }

    private static RadioButton ColorOption(TaskColor? color, string? selected, string accessibleName)
    {
        FrameworkElement graphic;
        if (color is null)
        {
            graphic = new System.Windows.Shapes.Path { Data = Geometry.Parse("M10,1 A9,9 0 1 1 9.99,1 M4,16 L16,4"),
                Stroke = Ui.ThemeBrush("Muted"), StrokeThickness = 1.4, Width = 20, Height = 20 };
        }
        else graphic = Ui.ColorDot(color, 19);

        var option = new RadioButton { Style = (Style)Application.Current.FindResource("TaskColorSwatch"),
            Content = graphic, Tag = color?.Key, IsChecked = selected == color?.Key };
        System.Windows.Automation.AutomationProperties.SetName(option, accessibleName);
        return option;
    }

    private sealed class ChecklistEditor : StackPanel
    {
        private readonly StackPanel rows = new();
        private readonly List<(Guid Id, TextBox Title, CheckBox Done)> fields = [];
        private readonly TextBox draft = Editor.CreateTextBox("", 120);

        internal ChecklistEditor(Subtask[] items)
        {
            Children.Add(rows);
            foreach (var item in items) Append(item);
            var draftRow = new DockPanel { Margin = new(0, 4, 0, 0) };
            var add = new Button { Content = "添加子任务", IsEnabled = false, Margin = new(7, 0, 0, 0) };
            DockPanel.SetDock(add, Dock.Right);
            draftRow.Children.Add(add);
            draftRow.Children.Add(draft);
            System.Windows.Automation.AutomationProperties.SetName(draft, "新子任务标题");
            Children.Add(draftRow);
            add.Click += (_, _) => AddDraft();
            draft.TextChanged += (_, _) => add.IsEnabled = !string.IsNullOrWhiteSpace(draft.Text);
            draft.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                AddDraft();
            };
        }

        internal Subtask[]? Read()
        {
            if (fields.Any(field => string.IsNullOrWhiteSpace(field.Title.Text))) return null;
            var items = fields.Select(field => new Subtask(field.Id, field.Title.Text.Trim(), field.Done.IsChecked == true));
            return string.IsNullOrWhiteSpace(draft.Text) ? items.ToArray() : items.Append(new(Guid.NewGuid(), draft.Text.Trim(), false)).ToArray();
        }

        private void AddDraft()
        {
            if (string.IsNullOrWhiteSpace(draft.Text)) return;
            Append(new(Guid.NewGuid(), draft.Text.Trim(), false));
            draft.Clear();
            draft.Focus();
        }

        private void Append(Subtask item)
        {
            var row = new DockPanel { Margin = new(0, 0, 0, 5) };
            var done = new CheckBox { IsChecked = item.Done, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0),
                Style = (Style)FindResource("CompletionCheckBox") };
            var title = Editor.CreateTextBox(item.Title, 120);
            var remove = new Button { Content = "×", ToolTip = "移除子任务", Margin = new(7, 0, 0, 0), MinWidth = 32, Padding = new(5, 0, 5, 0) };
            System.Windows.Automation.AutomationProperties.SetName(done, $"完成子任务 {item.Title}");
            System.Windows.Automation.AutomationProperties.SetName(title, "子任务标题");
            System.Windows.Automation.AutomationProperties.SetName(remove, $"移除子任务 {item.Title}");
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(done);
            row.Children.Add(title);
            rows.Children.Add(row);
            var field = (item.Id, title, done);
            fields.Add(field);
            remove.Click += (_, _) => { fields.Remove(field); rows.Children.Remove(row); };
        }
    }

    internal static void Block(Window owner, TodoItem todo, TimeBlock block, Func<TimeBlock, bool> save, Action? delete)
    {
        var editor = new Editor(owner, delete is null ? "安排时间块" : "编辑时间块");
        var title = Ui.Text(todo.Title, 17, bold: true);
        title.TextWrapping = TextWrapping.Wrap;
        editor.ContentPanel.Children.Add(title);
        var time = AddTime(editor, block.Start, block.End);
        var reminder = AddReminder(editor, block.ReminderMinutes);
        var locked = editor.Check("锁定时间，自动排程时保留", block.Locked);
        var done = editor.Check("这段工作已完成", block.Done);
        editor.Show(() =>
        {
            if (!time.TryRead(out var start, out var end)) return editor.Error("请输入有效的开始和结束时间，结束时间要晚于开始时间。");
            return save(block with { Start = start, End = end, ReminderMinutes = ReadReminder(reminder),
                Locked = locked.IsChecked == true, Done = done.IsChecked == true });
        }, delete, deleteLabel: "移除时间块");
    }

    internal static Preferences? Settings(Window? owner, Preferences settings, Action<double> previewOpacity)
    {
        var editor = new Editor(owner, "日程与桌面设置");
        var start = editor.Input("自动排程开始时间（整点，0–23）", settings.WorkStart.ToString(), 2);
        var end = editor.Input("自动排程结束时间（整点，1–24）", settings.WorkEnd.ToString(), 2);
        var weekend = editor.Check("允许在周末自动排程", settings.IncludeWeekends);
        var shortcuts = new ComboBox { ItemsSource = new[] { "Ctrl + Alt + N", "Ctrl + Shift + F9", "关闭" },
            SelectedIndex = (int)settings.QuickCaptureShortcut, MinHeight = 32 };
        editor.Add("快速记录快捷键", shortcuts);
        var slider = new Slider { Minimum = 20, Maximum = 100, Value = Math.Round(settings.WidgetOpacity * 100), TickFrequency = 1,
            IsSnapToTickEnabled = true, AutoToolTipPlacement = System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft, Margin = new(0, 6, 0, 4) };
        var percentage = Ui.Text($"{slider.Value:0}%");
        percentage.Foreground = Ui.ThemeBrush("Muted");
        slider.ValueChanged += (_, _) =>
        {
            percentage.Text = $"{slider.Value:0}%";
            previewOpacity(slider.Value / 100);
        };
        editor.Add("桌面日历背景不透明度", slider);
        editor.ContentPanel.Children.Add(percentage);
        var topmost = editor.Check("桌面日历置顶", settings.WidgetTopmost);
        var passThrough = editor.Check("鼠标穿透（可从托盘关闭）", settings.WidgetPassThrough);
        Preferences? result = null;
        editor.Show(() =>
        {
            if (!int.TryParse(start.Text, out var first) || !int.TryParse(end.Text, out var last) || first < 0 || last > 24 || first >= last)
                return editor.Error("工作时段须在 0 至 24 点之间，结束时间要晚于开始时间。");
            result = settings with { WorkStart = first, WorkEnd = last, IncludeWeekends = weekend.IsChecked == true,
                WidgetOpacity = slider.Value / 100, WidgetTopmost = topmost.IsChecked == true,
                WidgetPassThrough = passThrough.IsChecked == true,
                QuickCaptureShortcut = shortcuts.SelectedIndex < 0 ? CaptureShortcut.Disabled : (CaptureShortcut)shortcuts.SelectedIndex };
            return true;
        });
        return result;
    }

    internal static void PlanPreview(Window owner, Plan plan, ScheduleState state, Func<bool> accept)
    {
        var editor = new Editor(owner, "未来七天的排程建议", 520);
        var titles = state.Todos.ToDictionary(item => item.Id, item => item.Title);
        var summary = plan.HasChanges || plan.Unscheduled.Length > 0 || plan.DeadlineConflicts.Length > 0
            ? $"新增 {plan.Added.Length} 个时间块 · 移除 {plan.Removed.Length} 个 · {plan.Unscheduled.Length} 项待办仍有未排时间"
            : "当前没有需要安排的时间块。填写耗时并选择加入自动排程后，待办会参与排程。";
        var summaryText = Ui.Text(summary, 13);
        summaryText.Foreground = Ui.ThemeBrush("Muted");
        summaryText.TextWrapping = TextWrapping.Wrap;
        editor.ContentPanel.Children.Add(summaryText);
        if (plan.Added.Length > 0)
            AddPreview(editor, "建议安排", plan.Added.Select(block => $"{CalendarDates.Interval(block.Start, block.End)}   {titles[block.TodoId]}"));
        if (plan.Removed.Length > 0)
            AddPreview(editor, "建议移除", plan.Removed.Select(item =>
                $"{CalendarDates.Interval(item.Block.Start, item.Block.End)}   {titles[item.Block.TodoId]} · {item.Reason}"));
        if (plan.DeadlineConflicts.Length > 0)
            AddPreview(editor, "超期时间块 · 需要手动调整", plan.DeadlineConflicts.Select(item =>
                $"{CalendarDates.Interval(item.Block.Start, item.Block.End)}   {item.Todo.Title} · {item.Todo.Due:M/d} {item.Todo.DeadlineLabel}"));
        if (plan.Unscheduled.Length > 0)
            AddPreview(editor, "未排完", plan.Unscheduled.Select(item => $"{item.Todo.Title}，剩余 {item.Minutes} 分钟 · {item.Reason}"));
        editor.Show(accept, acceptLabel: "应用建议", canAccept: plan.HasChanges);
    }

    private static void AddPreview(Editor editor, string label, IEnumerable<string> lines)
    {
        var stack = new StackPanel();
        foreach (var line in lines)
        {
            var text = Ui.Text(line);
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new(0, 3, 0, 3);
            stack.Children.Add(text);
        }
        editor.Add(label, stack);
    }

    private static TimeFields AddTime(Editor editor, DateTime start, DateTime end)
    {
        var fromDate = DateInput(start);
        var toDate = DateInput(end);
        var fromTime = new TextBox { Text = start.ToString("HH:mm"), MaxLength = 5, Padding = new(6), MinHeight = 32 };
        var toTime = new TextBox { Text = end.ToString("HH:mm"), MaxLength = 5, Padding = new(6), MinHeight = 32 };
        editor.Add("开始", TimeRow(fromDate, fromTime));
        editor.Add("结束", TimeRow(toDate, toTime));
        return new(fromDate, fromTime, toDate, toTime);
    }

    private static Grid TimeRow(DatePicker date, TextBox time)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = new(84) });
        time.Margin = new(8, 0, 0, 0);
        Grid.SetColumn(time, 1);
        row.Children.Add(date);
        row.Children.Add(time);
        return row;
    }

    private static DatePicker DateInput(DateTime? date)
    {
        var input = new DatePicker { SelectedDate = date, MinHeight = 32 };
        input.DateValidationError += (_, args) => args.ThrowException = false;
        return input;
    }

    private static readonly int[] ReminderValues = [-1, 0, 5, 10, 15, 30, 60];

    private static ComboBox AddReminder(Editor editor, int value)
    {
        var reminder = new ComboBox { ItemsSource = new[] { "关闭", "开始时", "提前 5 分钟", "提前 10 分钟", "提前 15 分钟", "提前 30 分钟", "提前 1 小时" },
            SelectedIndex = Math.Max(Array.IndexOf(ReminderValues, value), 0), MinHeight = 32 };
        editor.Add("提醒", reminder);
        return reminder;
    }

    private static int ReadReminder(ComboBox picker) => ReminderValues[Math.Max(0, picker.SelectedIndex)];

    private sealed record TimeFields(DatePicker StartDate, TextBox StartTime, DatePicker EndDate, TextBox EndTime)
    {
        internal bool TryRead(out DateTime start, out DateTime end)
        {
            start = end = default;
            if (StartDate.SelectedDate is not DateTime from || EndDate.SelectedDate is not DateTime to
                || !TimeOnly.TryParseExact(StartTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var fromTime)
                || !TimeOnly.TryParseExact(EndTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var toTime)) return false;
            start = from.Date + fromTime.ToTimeSpan();
            end = to.Date + toTime.ToTimeSpan();
            return end > start;
        }
    }

    private sealed class Editor : Window
    {
        private readonly TextBlock error = new() { Foreground = Ui.ThemeBrush("Danger"), FontSize = 13 };
        private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        internal StackPanel ContentPanel { get; } = new();

        internal Editor(Window? owner, string title, int width = 420)
        {
            if (owner?.IsVisible == true) Owner = owner;
            Title = title;
            Icon = Owner?.Icon;
            Width = width;
            SizeToContent = SizeToContent.Height;
            MaxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 64);
            WindowStartupLocation = Owner is MainWindow ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Background = Ui.ThemeBrush("Surface");
            Foreground = Ui.ThemeBrush("Ink");
            FontFamily = (FontFamily)FindResource("AppFont");
            FontSize = 14;
            UseLayoutRounding = true;
            var layout = new DockPanel { Margin = new(22, 16, 22, 16) };
            var heading = Ui.Text(title, 25, bold: true);
            var header = new Border { Child = heading, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new(0, 0, 0, 1),
                Padding = new(0, 3, 0, 13), Margin = new(0, 0, 0, 3) };
            DockPanel.SetDock(header, Dock.Top);
            var footer = new Border { Child = actions, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new(0, 1, 0, 0),
                Padding = new(0, 12, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            DockPanel.SetDock(error, Dock.Bottom);
            error.TextWrapping = TextWrapping.Wrap;
            error.Margin = new(0, 5, 0, 6);
            layout.Children.Add(header);
            layout.Children.Add(footer);
            layout.Children.Add(error);
            ContentPanel.Margin = new(0, 0, 3, 7);
            layout.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = ContentPanel });
            Content = layout;
        }

        internal TextBox Input(string label, string value, int maxLength)
        {
            var input = CreateTextBox(value, maxLength);
            Add(label, input);
            return input;
        }

        internal static TextBox CreateTextBox(string value, int maxLength) => new()
        { Text = value, Padding = new(8, 7, 8, 7), MinHeight = 36, MaxLength = maxLength };

        internal void Add(string label, FrameworkElement element)
        {
            AddField(ContentPanel, label, element);
        }

        internal void AddPair(string leftLabel, FrameworkElement left, string rightLabel, FrameworkElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new() { Width = new(12) });
            grid.ColumnDefinitions.Add(new());
            var leftField = new StackPanel();
            var rightField = new StackPanel();
            AddField(leftField, leftLabel, left);
            AddField(rightField, rightLabel, right);
            Grid.SetColumn(rightField, 2);
            grid.Children.Add(leftField);
            grid.Children.Add(rightField);
            ContentPanel.Children.Add(grid);
        }

        private static void AddField(Panel panel, string label, FrameworkElement element)
        {
            panel.Children.Add(new Label { Content = label, Target = element, Foreground = Ui.ThemeBrush("Muted"),
                FontSize = 13, FontWeight = FontWeights.SemiBold, Padding = new(0), Margin = new(0, 10, 0, 5) });
            panel.Children.Add(element);
        }

        internal CheckBox Check(string label, bool value)
        {
            var check = new CheckBox { Content = label, IsChecked = value, Margin = new(0, 12, 0, 0) };
            ContentPanel.Children.Add(check);
            return check;
        }

        internal bool Error(string message) { error.Text = message; return false; }

        internal void Show(Func<bool> accept, Action? delete = null, string acceptLabel = "保存", bool canAccept = true,
            Control? focus = null, string deleteLabel = "删除", string? alternativeLabel = null, Action? alternative = null)
        {
            if (delete is not null)
            {
                var remove = new Button { Content = deleteLabel, Foreground = Ui.ThemeBrush("Danger"), Margin = new(0, 0, 8, 0),
                    Style = (Style)FindResource("QuietButton") };
                remove.Click += (_, _) =>
                {
                    if (Ui.Confirm(this, "确定移除此项？你可以在主窗口撤销这次更改。", "确认移除") && Ui.TryAction(delete, this)) DialogResult = false;
                };
                actions.Children.Add(remove);
            }

            var useAlternative = false;
            if (alternative is not null)
            {
                var button = new Button { Content = alternativeLabel, Margin = new(0, 0, 8, 0) };
                button.Click += (_, _) => { useAlternative = true; DialogResult = false; };
                actions.Children.Add(button);
            }
            actions.Children.Add(new Button { Content = canAccept ? "取消" : "关闭", IsCancel = true });
            if (canAccept)
            {
                var save = new Button { Content = acceptLabel, IsDefault = true, Style = (Style)FindResource("PrimaryButton"), Margin = new(8, 0, 0, 0) };
                save.Click += (_, _) => { if (accept()) DialogResult = true; };
                actions.Children.Add(save);
            }
            if (focus is not null) Loaded += (_, _) => focus.Focus();
            ShowDialog();
            if (useAlternative) alternative?.Invoke();
        }
    }
}
