using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalPlanner;

internal sealed partial class DetailPane
{
    private DatePicker? plannedPicker;
    private Button? execButton;
    private ComboBox? repeatBox;
    private TextBox? repeatInterval;
    private WrapPanel? repeatDays;
    private DatePicker? repeatUntil;
    private StackPanel? repeatOptions;
    private StackPanel? reminderList;
    private TextBlock? intervalUnit;
    private ComboBox? stageBox;

    private static readonly string[] RepeatLabels = ["不重复", "每天", "每周", "每月", "每年"];
    private static readonly string[] IntervalLabels = ["天", "周", "月", "年"];

    // ---- Building ----

    // Stage 2 sections: planned date, execution window, recurrence and custom reminders.
    private void BuildScheduleSections(StackPanel panel)
    {
        var todo = saved!;

        plannedPicker = new DatePicker { MinHeight = 32 };
        AutomationProperties.SetName(plannedPicker, "计划执行日期");
        plannedPicker.DateValidationError += (_, args) => args.ThrowException = false;
        plannedPicker.SelectedDateChanged += (_, _) =>
        {
            if (building) return;
            var date = plannedPicker.SelectedDate is DateTime picked ? DateOnly.FromDateTime(picked) : (DateOnly?)null;
            if (date is null && todo.Repeat is not null && saved!.Due is null) { status("重复任务需要一个截止日期或计划日期。"); UpdateScheduleValues(); return; }
            Apply(item => item with { PlannedDate = date });
        };
        var plannedRow = new Grid();
        plannedRow.ColumnDefinitions.Add(new() { Width = new(138) });
        plannedRow.ColumnDefinitions.Add(new());
        plannedRow.Children.Add(plannedPicker);
        var clearPlanned = new Button { Content = "清除", Style = (Style)FindResource("LinkButton"), MinHeight = 30, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "清除计划执行日期" };
        AutomationProperties.SetName(clearPlanned, "清除计划执行日期");
        clearPlanned.Click += (_, _) => Apply(item => item with { PlannedDate = null, Repeat = item.Due is null ? null : item.Repeat });
        Grid.SetColumn(clearPlanned, 1);
        plannedRow.Children.Add(clearPlanned);
        panel.AddField("计划执行日期（可选）", plannedRow);

        execButton = new Button { Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, MinHeight = 30, Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(execButton, "设置执行时段");
        execButton.Click += (_, _) => EditExecution();
        var execRow = new DockPanel();
        var clearExec = new Button { Content = "清除", Style = (Style)FindResource("LinkButton"), MinHeight = 30, ToolTip = "清除执行时段" };
        AutomationProperties.SetName(clearExec, "清除执行时段");
        clearExec.Click += (_, _) => Apply(item => item with { ExecStart = null, ExecEnd = null });
        DockPanel.SetDock(clearExec, Dock.Right);
        execRow.Children.Add(clearExec);
        execRow.Children.Add(execButton);
        panel.AddField("执行时段（可选）", execRow);

        repeatBox = new ComboBox { MinHeight = 32, ItemsSource = RepeatLabels, SelectedIndex = todo.Repeat is { } rule ? (int)rule.Frequency + 1 : 0 };
        AutomationProperties.SetName(repeatBox, "重复");
        repeatBox.SelectionChanged += (_, _) =>
        {
            if (building) return;
            if (repeatBox.SelectedIndex <= 0) { Apply(item => item with { Repeat = null }); return; }
            if (saved!.Due is null && saved!.PlannedDate is null)
            {
                status("重复任务需要一个截止日期或计划日期，请先填写。");
                UpdateScheduleValues();
                return;
            }
            var frequency = (RepeatFrequency)(repeatBox.SelectedIndex - 1);
            var existing = saved!.Repeat;
            // Weekly rules start on the weekday of the anchor date (due, else planned), not on today.
            var anchor = saved!.RepeatAnchor!.Value;
            var rule = new RepeatRule(frequency, existing?.Interval ?? 1,
                frequency == RepeatFrequency.Weekly ? existing?.Days ?? [anchor.DayOfWeek] : existing?.Days,
                anchor.Day, existing?.Until);
            Apply(item => item with { Repeat = rule });
            UpdateScheduleValues();
        };
        panel.AddField("重复", repeatBox);
        repeatOptions = new StackPanel { Orientation = Orientation.Horizontal, Visibility = todo.Repeat is null ? Visibility.Collapsed : Visibility.Visible };
        repeatOptions.Children.Add(new TextBlock { Text = "每", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 8, 6, 0), Foreground = Ui.ThemeBrush("Muted") });
        repeatInterval = new TextBox { Width = 48, MinHeight = 32, Padding = new Thickness(6, 4, 6, 4), MaxLength = 4, Text = (todo.Repeat?.Interval ?? 1).ToString() };
        AutomationProperties.SetName(repeatInterval, "重复间隔");
        repeatInterval.LostFocus += (_, _) => ApplyRepeatInterval();
        repeatInterval.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; ApplyRepeatInterval(); } };
        repeatOptions.Children.Add(repeatInterval);
        intervalUnit = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 8, 12, 0), Foreground = Ui.ThemeBrush("Muted") };
        repeatOptions.Children.Add(intervalUnit);
        repeatUntil = new DatePicker { MinHeight = 32, Width = 138, SelectedDate = todo.Repeat?.Until?.ToDateTime(TimeOnly.MinValue) };
        AutomationProperties.SetName(repeatUntil, "重复截止日期");
        repeatUntil.DateValidationError += (_, args) => args.ThrowException = false;
        repeatUntil.SelectedDateChanged += (_, _) =>
        {
            if (building) return;
            var until = repeatUntil.SelectedDate is DateTime picked ? DateOnly.FromDateTime(picked) : (DateOnly?)null;
            if (saved!.Repeat is not { } rule) return;
            Apply(item => item with { Repeat = rule with { Until = until } });
        };
        var untilCaption = new TextBlock { Text = "直到", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 6, 0), Foreground = Ui.ThemeBrush("Muted") };
        repeatOptions.Children.Add(untilCaption);
        repeatOptions.Children.Add(repeatUntil);
        panel.Children.Add(repeatOptions);
        repeatDays = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        panel.Children.Add(repeatDays);
        RenderRepeatDays();

        reminderList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        panel.AddField("自定义提醒", reminderList);
        RenderReminderList();
    }

    // Stage 3: board stage of the task. Completed is the task's Done flag; the other two only reopen it.
    private void BuildStageSection(StackPanel panel)
    {
        stageBox = new ComboBox { MinHeight = 32, ItemsSource = Enum.GetValues<TaskStage>().Select(TodoItem.StageLabel).ToArray(), SelectedIndex = (int)saved!.Stage };
        System.Windows.Automation.AutomationProperties.SetName(stageBox, "任务阶段");
        stageBox.SelectionChanged += (_, _) =>
        {
            if (building || saved!.Stage == (TaskStage)stageBox.SelectedIndex) return;
            Apply(item => (TaskStage)stageBox.SelectedIndex switch
            {
                TaskStage.Completed => item with { Done = true },
                TaskStage.InProgress => item with { Done = false, InProgress = true },
                _ => item with { Done = false, InProgress = false }
            });
        };
        panel.AddField("阶段（看板）", stageBox);
    }

    private void UpdateStage()
    {
        if (stageBox is null) return;
        var index = (int)saved!.Stage;
        if (stageBox.SelectedIndex != index) stageBox.SelectedIndex = index;
    }

    private string IntervalUnit()
    {
        var frequency = saved?.Repeat?.Frequency ?? (repeatBox?.SelectedIndex > 0 ? (RepeatFrequency)(repeatBox.SelectedIndex - 1) : RepeatFrequency.Daily);
        return IntervalLabels[(int)frequency];
    }

    private void RenderRepeatDays()
    {
        repeatDays!.Children.Clear();
        var weekly = saved!.Repeat is { Frequency: RepeatFrequency.Weekly };
        repeatDays.Visibility = weekly ? Visibility.Visible : Visibility.Collapsed;
        if (!weekly) return;
        var chosen = saved.Repeat?.Days ?? [];
        repeatDays.Children.Add(new TextBlock { Text = "在", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 0), Foreground = Ui.ThemeBrush("Muted") });
        for (var index = 0; index < 7; index++)
        {
            var day = (DayOfWeek)((index + 1) % 7);
            var check = new CheckBox { Content = CalendarDates.Days[index], IsChecked = chosen.Contains(day), Margin = new Thickness(0, 0, 10, 0), Tag = day };
            check.Click += (_, _) =>
            {
                if (building || saved!.Repeat is not { } rule) return;
                var days = repeatDays.Children.OfType<CheckBox>().Where(box => box.IsChecked == true).Select(box => (DayOfWeek)box.Tag).ToArray();
                Apply(item => item with { Repeat = rule with { Days = days.Length == 0 ? null : days } });
            };
            repeatDays.Children.Add(check);
        }
    }

    private void ApplyRepeatInterval()
    {
        if (building || saved!.Repeat is not { } rule) return;
        if (!int.TryParse(repeatInterval!.Text.Trim(), out var interval) || interval < 1)
        {
            status("重复间隔请输入 1 或更大的整数。");
            repeatInterval.Text = rule.Interval.ToString();
            return;
        }
        if (interval == rule.Interval) return;
        Apply(item => item with { Repeat = rule with { Interval = interval } });
    }

    private void RenderReminderList()
    {
        reminderList!.Children.Clear();
        foreach (var reminder in saved!.RemindersCustom)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var remove = new Button { Content = "×", Style = (Style)FindResource("QuietButton"), MinWidth = 26, MinHeight = 24, Padding = new Thickness(4, 0, 4, 0), ToolTip = "移除此提醒" };
            AutomationProperties.SetName(remove, $"移除提醒 {DescribeReminder(reminder)}");
            remove.Click += (_, _) => Apply(item => item with { ReminderList = item.RemindersCustom.Where(other => other.Id != reminder.Id).ToArray() });
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(Ui.Text(DescribeReminder(reminder), 13));
            reminderList.Children.Add(row);
        }
        var add = new Button { Content = "＋ 添加提醒", Style = (Style)FindResource("LinkButton"), MinHeight = 26, HorizontalAlignment = HorizontalAlignment.Left };
        add.Click += (_, _) => AddReminderMenu(add);
        reminderList.Children.Add(add);
    }

    private static string DescribeReminder(TaskReminder reminder) => reminder.At is { } at
        ? $"当天 {at:HH:mm}"
        : reminder.MinutesBefore is >= 1440 ? $"提前 {reminder.MinutesBefore / 1440} 天"
        : reminder.MinutesBefore is >= 60 ? $"提前 {reminder.MinutesBefore / 60} 小时" : $"提前 {reminder.MinutesBefore} 分钟";

    private void AddReminderMenu(Button target)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        foreach (var (label, minutes) in new[] { ("截止前 10 分钟", 10), ("截止前 30 分钟", 30), ("截止前 1 小时", 60), ("截止前 1 天", 1440) })
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => AddReminder(new TaskReminder(Guid.NewGuid(), null, minutes));
            menu.Items.Add(item);
        }
        var custom = new MenuItem { Header = "当天指定时间…" };
        custom.Click += (_, _) =>
        {
            if (Editors.PickTime(Window.GetWindow(this), "提醒时间", "HH:mm") is { } at) AddReminder(new TaskReminder(Guid.NewGuid(), at, null));
        };
        menu.Items.Add(custom);
        menu.IsOpen = true;
    }

    private void AddReminder(TaskReminder reminder)
    {
        if (saved!.ReminderAnchor is null)
        {
            status("请先填写截止日期、计划日期或执行时段，提醒需要一个参照时间。");
            return;
        }
        Apply(item => item with { ReminderList = [.. item.RemindersCustom, reminder] });
    }

    private void EditExecution()
    {
        if (!Flush()) return;
        var current = schedule.Find(saved!.Id);
        if (current is null) return;
        var start = current.ExecStart ?? DefaultExecStart(current);
        if (Editors.ExecutionWindow(Window.GetWindow(this), current.Title, start, current.ExecEnd ?? start.AddMinutes(current.Minutes ?? 30)) is not { } window) return;
        if (window.End <= window.Start) { status("执行时段的结束时间需要晚于开始时间。"); return; }
        var key = new EntryKey(current.Id, false, true);
        if (!current.Done && schedule.Conflicts(key, window.Start, window.End).Length > 0
            && !Ui.Confirm(Window.GetWindow(this), $"执行时段与「{string.Join("、", schedule.Conflicts(key, window.Start, window.End).Take(3).Select(item => item.Title))}」重叠。仍然保存吗？", "时段冲突")) return;
        Apply(item => item with { ExecStart = window.Start, ExecEnd = window.End });
    }

    private DateTime DefaultExecStart(TodoItem todo)
    {
        var day = todo.PlannedDate?.ToDateTime(TimeOnly.MinValue) ?? todo.Due?.ToDateTime(TimeOnly.MinValue) ?? DateTime.Today;
        if (day.Date != DateTime.Today) return day.Date.AddHours(schedule.Settings.Workdays[((int)day.DayOfWeek + 6) % 7].Start.Hour);
        var now = DateTime.Now;
        return now.Date.AddMinutes(Math.Min(23 * 60 + 45, (int)Math.Ceiling(now.TimeOfDay.TotalMinutes / 30) * 30));
    }

    // ---- Refreshing ----

    private void UpdateScheduleValues()
    {
        var todo = saved!;
        var planned = todo.PlannedDate?.ToDateTime(TimeOnly.MinValue);
        if (plannedPicker!.SelectedDate != planned) plannedPicker.SelectedDate = planned;
        execButton!.Content = todo.HasExec ? $"{todo.ExecStart!.Value:M/d HH:mm}–{todo.ExecEnd!.Value:HH:mm}" : "设置执行时段…";
        execButton.ToolTip = todo.HasExec ? $"{todo.ExecStart:M/d HH:mm} – {todo.ExecEnd:M/d HH:mm}，点击修改" : "为这个任务安排实际执行的时间段，也可以把它拖进日历";
        execButton.Foreground = Ui.ThemeBrush(todo.HasExec ? "Accent" : "Muted");
        var index = todo.Repeat is { } rule ? (int)rule.Frequency + 1 : 0;
        if (repeatBox!.SelectedIndex != index) repeatBox.SelectedIndex = index;
        repeatInterval!.Text = (todo.Repeat?.Interval ?? 1).ToString();
        repeatOptions!.Visibility = todo.Repeat is null ? Visibility.Collapsed : Visibility.Visible;
        intervalUnit!.Text = IntervalUnit();
        repeatUntil!.SelectedDate = todo.Repeat?.Until?.ToDateTime(TimeOnly.MinValue);
        RenderRepeatDays();
        RenderReminderList();
    }
}
