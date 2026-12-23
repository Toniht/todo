using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

// The right-hand column. Every change is written to the data layer immediately; typing is saved after a short pause
// and always before the selection changes or the window closes.
internal sealed partial class DetailPane : Border
{
    private readonly ScheduleService schedule;
    private readonly Action<string> status;
    private readonly Action<TodoItem> scheduleBlock;
    private readonly Action<TimeBlock> editBlock;
    private readonly Action<TodoItem> confirmDelete;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private Guid? id;
    private TodoItem? saved;
    private bool dirty;
    private bool building;
    private bool applying;

    private TextBox? titleBox;
    private TextBox? notesBox;
    private TextBox? minutesBox;
    private TextBox? dueTimeBox;
    private CheckBox? doneBox;
    private CheckBox? autoBox;
    private CheckBox? splitBox;
    private CheckBox? beforeBox;
    private CheckBox? sameDayBox;
    private ComboBox? listBox;
    private ComboBox? quadrantBox;
    private DatePicker? duePicker;
    private WrapPanel? tagPanel;
    private WrapPanel? swatchPanel;
    private Editors.ChecklistEditor? checklist;
    private StackPanel? checklistHost;
    private StackPanel? blocksHost;
    private TextBlock? hint;
    private TextBlock? completionInfo;

    internal DetailPane(ScheduleService schedule, Action<string> status, Action<TodoItem> scheduleBlock, Action<TimeBlock> editBlock, Action<TodoItem> confirmDelete)
    {
        this.schedule = schedule;
        this.status = status;
        this.scheduleBlock = scheduleBlock;
        this.editBlock = editBlock;
        this.confirmDelete = confirmDelete;
        debounce.Tick += (_, _) => { debounce.Stop(); Flush(); };
        Clear();
    }

    internal bool HasPendingChanges => dirty;

    internal void Clear()
    {
        debounce.Stop();
        dirty = false;
        building = true;
        id = null;
        saved = null;
        titleBox = null;
        var placeholder = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(24) };
        var icon = new TextBlock { Text = "\uE8A5", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 34, Foreground = Ui.ThemeBrush("Muted"),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 0, 0, 10) };
        placeholder.Children.Add(icon);
        var title = Ui.Text("未选择任务", 16, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.Children.Add(title);
        var text = Ui.Text("在中间列表点击一个任务即可在这里查看和修改。改动会自动保存，切换任务或关闭窗口不会丢失。", 13);
        text.Foreground = Ui.ThemeBrush("Muted");
        text.TextWrapping = TextWrapping.Wrap;
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new(0, 6, 0, 0);
        placeholder.Children.Add(text);
        Child = placeholder;
        building = false;
    }

    internal void Discard()
    {
        debounce.Stop();
        dirty = false;
    }

    internal Guid? CurrentId => id;

    // The caller has already flushed the previous task; this only displays a fresh copy read from the data layer.
    internal void Show(TodoItem todo, bool focusTitle)
    {
        Discard();
        id = todo.Id;
        saved = todo;
        building = true;
        Child = Build();
        SyncBasis();
        building = false;
        if (focusTitle && titleBox is not null)
        {
            titleBox.Focus();
            titleBox.SelectAll();
        }
    }

    // Called after every data change. Pending edits stay in charge and are saved on top of the latest version.
    internal void Refresh(TodoItem? todo)
    {
        if (id is null) return;
        if (todo is null)
        {
            Clear();
            return;
        }
        saved = todo;
        if (dirty || building || applying || titleBox is null) return;
        building = true;
        UpdateValues();
        building = false;
    }

    // Text fields are compared with the values they showed when last synchronised, not with the data layer:
    // a click may have changed the model meanwhile, and text the user did not touch must not be treated as an edit.
    private string basisTitle = "", basisNotes = "", basisMinutes = "", basisDueTime = "";
    private Subtask[] basisSubtasks = [];

    private void SyncBasis()
    {
        basisTitle = titleBox!.Text;
        basisNotes = notesBox!.Text;
        basisMinutes = minutesBox!.Text;
        basisDueTime = dueTimeBox!.Text;
        basisSubtasks = checklist!.ReadForSave();
    }

    // Writes pending edits. Returns false, keeps every typed value and reports why when the edits cannot be saved yet,
    // so callers never switch tasks, run batch operations or close the window on top of unsaved work.
    internal bool Flush()
    {
        debounce.Stop();
        if (!dirty || saved is null || titleBox is null) return true;
        var titleEdited = titleBox.Text.Trim() != basisTitle.Trim();
        var title = titleEdited ? titleBox.Text.Trim() : saved.Title;
        if (title.Length == 0)
        {
            status("标题不能为空，请填写标题后再切换任务。");
            return false;
        }
        var minutes = saved.Minutes;
        var minutesEdited = minutesBox!.Text.Trim() != basisMinutes.Trim();
        if (minutesEdited)
        {
            if (string.IsNullOrWhiteSpace(minutesBox.Text)) minutes = null;
            else if (int.TryParse(minutesBox.Text.Trim(), out var entered) && entered is >= 15 and <= 10080) minutes = entered;
            else
            {
                status("预计耗时请输入 15 至 10080 之间的分钟数。");
                return false;
            }
            // Clearing the duration is only a problem when automatic scheduling is on; turning it on is validated by its own click.
            if (autoBox!.IsChecked == true && minutes is null)
            {
                status("加入自动排程时需要预计耗时，请填写耗时或取消勾选。");
                return false;
            }
        }
        var dueTime = saved.DueTime;
        if (dueTimeBox!.Text.Trim() != basisDueTime.Trim())
        {
            if (string.IsNullOrWhiteSpace(dueTimeBox.Text)) dueTime = null;
            else if (saved.Due is null)
            {
                status("填写截止时间前请先选择截止日期。");
                return false;
            }
            else if (TimeOnly.TryParseExact(dueTimeBox.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) dueTime = parsed;
            else
            {
                status("请输入有效的截止时间，例如 17:30。");
                return false;
            }
        }
        // Blank subtask rows and the unfinished draft are left alone in the editor and never block the other fields.
        var subtasks = checklist!.ReadForSave();
        if (SameSubtasks(subtasks, basisSubtasks)) subtasks = saved.Checklist;
        var notes = notesBox!.Text.Trim() != basisNotes.Trim() ? notesBox.Text.Trim() : saved.Notes;
        var updated = saved with { Title = title, Minutes = minutes, Notes = notes, DueTime = dueTime, Subtasks = subtasks };
        dirty = false;
        if (!Persist(updated))
        {
            dirty = true;
            return false;
        }
        return true;
    }

    // ---- Building ----

    private FrameworkElement Build()
    {
        var todo = saved!;
        var panel = new StackPanel { Margin = new(14, 12, 14, 24) };

        var header = new DockPanel { Margin = new(0, 0, 0, 4) };
        var remove = new Button { Content = "\uE74D", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 13, Style = (Style)FindResource("QuietButton"),
            Foreground = Ui.ThemeBrush("Muted"), MinHeight = 30, MinWidth = 30, Padding = new(4), ToolTip = "删除任务" };
        AutomationProperties.SetName(remove, "删除任务");
        remove.Click += (_, _) => confirmDelete(saved!);
        DockPanel.SetDock(remove, Dock.Right);
        header.Children.Add(remove);
        doneBox = new CheckBox { IsChecked = todo.Done, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 8, 8, 0), Style = (Style)FindResource("CompletionCheckBox") };
        AutomationProperties.SetName(doneBox, $"完成 {todo.Title}");
        doneBox.Click += (_, _) => Apply(item => item with { Done = doneBox.IsChecked == true });
        header.Children.Add(doneBox);
        titleBox = new TextBox { Text = todo.Title, Style = (Style)FindResource("BareTextBox"), FontSize = 18, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, MinHeight = 40, Padding = new(0, 4, 0, 4), MaxLength = 120, VerticalContentAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(titleBox, "任务标题");
        titleBox.TextChanged += (_, _) => MarkDirty();
        titleBox.KeyDown += (_, args) => { if (args.Key == Key.Enter) { args.Handled = true; Flush(); } };
        header.Children.Add(titleBox);
        panel.Children.Add(header);

        hint = new TextBlock { Foreground = Ui.ThemeBrush("Danger"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 4), Visibility = Visibility.Collapsed };
        panel.Children.Add(hint);
        completionInfo = new TextBlock { Foreground = Ui.ThemeBrush("Muted"), FontSize = 12, Margin = new(0, 0, 0, 4) };
        panel.Children.Add(completionInfo);

        listBox = new ComboBox { MinHeight = 32 };
        AutomationProperties.SetName(listBox, "所属清单");
        FillListBox(todo);
        listBox.SelectionChanged += (_, _) =>
        {
            if (building) return;
            var index = listBox.SelectedIndex - 1;
            var lists = schedule.State.ListItems;
            Apply(item => Organization.WithList(item, index >= 0 && index < lists.Length ? lists[index].Id : null));
        };
        panel.AddField("清单", listBox);

        duePicker = new DatePicker { SelectedDate = todo.Due?.ToDateTime(TimeOnly.MinValue), MinHeight = 32 };
        AutomationProperties.SetName(duePicker, "截止日期");
        duePicker.DateValidationError += (_, args) => args.ThrowException = false;
        duePicker.SelectedDateChanged += (_, _) =>
        {
            if (building) return;
            Apply(item => duePicker.SelectedDate is null ? ClearDue(item) : item with
            {
                Due = duePicker.SelectedDate is DateTime picked ? DateOnly.FromDateTime(picked) : null,
                DueTime = item.DueTime,
                Reminders = item.Reminders
            });
            UpdateSplit();
        };
        dueTimeBox = Editors.Editor.CreateTextBox(todo.DueTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", 5);
        dueTimeBox.Width = 62;
        dueTimeBox.ToolTip = "截止时间 HH:mm，可选";
        AutomationProperties.SetName(dueTimeBox, "截止时间");
        dueTimeBox.TextChanged += (_, _) => MarkDirty();
        var clearDue = new Button { Content = "清除", Style = (Style)FindResource("LinkButton"), MinHeight = 30, ToolTip = "清除截止日期和时间" };
        clearDue.Click += (_, _) => Apply(ClearDue);
        var dueRow = new Grid();
        dueRow.ColumnDefinitions.Add(new() { Width = new(138) });
        dueRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        dueRow.ColumnDefinitions.Add(new());
        dueRow.Children.Add(duePicker);
        dueTimeBox.Margin = new(8, 0, 0, 0);
        Grid.SetColumn(dueTimeBox, 1);
        dueRow.Children.Add(dueTimeBox);
        clearDue.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(clearDue, 2);
        dueRow.Children.Add(clearDue);
        panel.AddField("截止日期", dueRow);

        beforeBox = new CheckBox { Content = "提前一天 09:00", Margin = new(0, 4, 14, 0) };
        sameDayBox = new CheckBox { Content = "当天早上", Margin = new(0, 4, 0, 0), ToolTip = "当天 09:00 提醒。截止时间早于 09:00 时，在截止时提醒。" };
        beforeBox.IsChecked = todo.Reminders.HasFlag(DeadlineReminders.DayBefore);
        sameDayBox.IsChecked = todo.Reminders.HasFlag(DeadlineReminders.SameDay);
        beforeBox.Click += (_, _) => Apply(item => item with { Reminders = ReadReminders() });
        sameDayBox.Click += (_, _) => Apply(item => item with { Reminders = ReadReminders() });
        var reminders = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 0) };
        reminders.Children.Add(beforeBox);
        reminders.Children.Add(sameDayBox);
        panel.AddField("截止提醒", reminders);
        BuildScheduleSections(panel);

        tagPanel = new WrapPanel { Margin = new(0, 6, 0, 0) };
        panel.AddField("标签", tagPanel);
        RenderTags();

        swatchPanel = new WrapPanel { Margin = new(0, 4, 0, 0) };
        panel.AddField("颜色标记", swatchPanel);
        RenderSwatches();

        quadrantBox = new ComboBox { MinHeight = 32, ItemsSource = Enum.GetValues<TodoQuadrant>().Select(TodoQuadrants.Label).ToArray(), SelectedIndex = (int)todo.Quadrant };
        AutomationProperties.SetName(quadrantBox, "四象限分类");
        quadrantBox.SelectionChanged += (_, _) => Apply(item => item with { Quadrant = (TodoQuadrant)quadrantBox.SelectedIndex });
        minutesBox = Editors.Editor.CreateTextBox(todo.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "", 5);
        minutesBox.Width = 90;
        AutomationProperties.SetName(minutesBox, "预计耗时分钟数");
        minutesBox.TextChanged += (_, _) => MarkDirty();
        var effort = new Grid();
        effort.ColumnDefinitions.Add(new());
        effort.ColumnDefinitions.Add(new() { Width = new(14) });
        effort.ColumnDefinitions.Add(new());
        var quadrantField = new StackPanel();
        quadrantField.Children.Add(SmallCaption("四象限分类"));
        quadrantField.Children.Add(quadrantBox);
        var minutesField = new StackPanel();
        minutesField.Children.Add(SmallCaption("预计耗时（分钟）"));
        minutesField.Children.Add(minutesBox);
        Grid.SetColumn(minutesField, 2);
        effort.Children.Add(quadrantField);
        effort.Children.Add(minutesField);
        panel.Children.Add(effort);
        BuildStageSection(panel);

        autoBox = new CheckBox { Content = "加入自动排程", IsChecked = todo.AutoSchedule, Margin = new(0, 10, 15, 0) };
        splitBox = new CheckBox { Content = "允许分多个时间块", IsChecked = todo.AllowSplit, Margin = new(0, 10, 0, 0) };
        autoBox.Click += (_, _) =>
        {
            // Automatic scheduling needs a duration, exactly as in the task dialog.
            if (autoBox.IsChecked == true && ReadMinutes() is null)
            {
                autoBox.IsChecked = false;
                status("加入自动排程时，请先填写 15 至 10080 之间的预计耗时。");
                return;
            }
            Apply(item => item with { AutoSchedule = autoBox.IsChecked == true, AllowSplit = autoBox.IsChecked == true && splitBox.IsChecked == true });
        };
        splitBox.Click += (_, _) => Apply(item => item with { AllowSplit = splitBox.IsChecked == true });
        var options = new WrapPanel { Margin = new(0, 2, 0, 0) };
        options.Children.Add(autoBox);
        options.Children.Add(splitBox);
        panel.Children.Add(options);
        UpdateSplit();

        notesBox = new TextBox { Text = todo.Notes, Style = (Style)FindResource("NoteBox"), MaxLength = 4000 };
        AutomationProperties.SetName(notesBox, "备注");
        notesBox.TextChanged += (_, _) => MarkDirty();
        panel.AddField("备注", notesBox);

        checklistHost = new StackPanel();
        checklist = NewChecklist(todo.Checklist);
        checklistHost.Children.Add(checklist);
        checklistHost.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => MarkDirty()));
        checklistHost.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => MarkDirty()));
        panel.AddField("子任务", checklistHost);

        blocksHost = new StackPanel { Margin = new(0, 4, 0, 0) };
        var blocksHeader = new DockPanel { Margin = new(2, 14, 0, 2) };
        var addBlock = new Button { Content = "安排时间块", Style = (Style)FindResource("LinkButton"), MinHeight = 26, Margin = new(0, 0, 0, 0) };
        addBlock.Click += (_, _) => { if (Flush()) scheduleBlock(saved!); };
        DockPanel.SetDock(addBlock, Dock.Right);
        blocksHeader.Children.Add(addBlock);
        var blocksCaption = new TextBlock { Text = "时间块", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        blocksHeader.Children.Add(blocksCaption);
        panel.Children.Add(blocksHeader);
        panel.Children.Add(blocksHost);
        RenderBlocks();

        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private void FillListBox(TodoItem todo)
    {
        var lists = schedule.State.ListItems;
        listBox!.ItemsSource = new[] { "无清单" }.Concat(lists.Select(list => list.Name)).ToArray();
        var index = Array.FindIndex(lists, list => list.Id == todo.ListId);
        listBox.SelectedIndex = index < 0 ? 0 : index + 1;
    }

    private DeadlineReminders ReadReminders() => (beforeBox!.IsChecked == true ? DeadlineReminders.DayBefore : DeadlineReminders.None)
        | (sameDayBox!.IsChecked == true ? DeadlineReminders.SameDay : DeadlineReminders.None);

    private int? ReadMinutes() => int.TryParse(minutesBox!.Text.Trim(), out var minutes) && minutes is >= 15 and <= 10080 ? minutes : null;

    private void UpdateSplit()
    {
        if (splitBox is not null) splitBox.IsEnabled = autoBox?.IsChecked == true;
        if (beforeBox is not null && sameDayBox is not null)
        {
            var hasDue = duePicker?.SelectedDate is not null;
            beforeBox.IsEnabled = sameDayBox.IsEnabled = hasDue;
        }
    }

    private void RenderTags()
    {
        tagPanel!.Children.Clear();
        foreach (var tag in schedule.State.TagItems)
        {
            var chip = new ToggleButton { Content = tag.Name, Style = (Style)FindResource("TagChip"), IsChecked = saved!.HasTag(tag.Id) };
            var color = TodoPalette.Colors.FirstOrDefault(item => item.Key == tag.Color);
            if (color is not null) chip.Background = Ui.TaskFill(color);
            AutomationProperties.SetName(chip, $"标签 {tag.Name}");
            chip.Click += (_, _) => Apply(item => Organization.WithTag(item, tag.Id, chip.IsChecked == true));
            tagPanel.Children.Add(chip);
        }
        var add = new Button { Content = "＋ 新建标签", Style = (Style)FindResource("LinkButton"), MinHeight = 26, Margin = new(0, 0, 0, 6) };
        add.Click += (_, _) =>
        {
            if (Organizers.NewTag(Window.GetWindow(this), schedule) is { } created) Apply(item => Organization.WithTag(item, created.Id, true));
        };
        tagPanel.Children.Add(add);
    }

    private void RenderSwatches()
    {
        swatchPanel!.Children.Clear();
        var options = Editors.ColorOptions(saved!.Color);
        var buttons = options.Children.OfType<RadioButton>().ToArray();
        options.Children.Clear();
        foreach (var option in buttons)
        {
            option.Checked += (_, _) => Apply(item => item with { Color = option.Tag as string });
            swatchPanel.Children.Add(option);
        }
    }

    private void RenderBlocks()
    {
        blocksHost!.Children.Clear();
        var blocks = schedule.State.Blocks.Where(block => block.TodoId == id).OrderBy(block => block.Start).ToArray();
        if (blocks.Length == 0)
        {
            var none = Ui.Text("还没有安排时间块。", 12);
            none.Foreground = Ui.ThemeBrush("Muted");
            none.Margin = new(2, 0, 0, 4);
            blocksHost.Children.Add(none);
            return;
        }
        foreach (var block in blocks)
        {
            var caption = $"{CalendarDates.Interval(block.Start, block.End)}{(block.Locked ? " · 已锁定" : "")}{(block.Done ? " · 已完成" : "")}";
            var row = new Button { Content = caption, Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left,
                MinHeight = 30, Padding = new(8, 2, 8, 2), FontSize = 13, ToolTip = "点击编辑或移除这个时间块" };
            AutomationProperties.SetName(row, $"时间块 {caption}");
            row.Click += (_, _) => { if (Flush()) editBlock(block); };
            blocksHost.Children.Add(row);
        }
    }

    // Removing the deadline also removes a rule that depended on it when nothing else anchors the task.
    internal static TodoItem ClearDue(TodoItem item) => item with
    {
        Due = null, DueTime = null, Reminders = DeadlineReminders.None,
        Repeat = item.PlannedDate is null ? null : item.Repeat,
        ReminderList = item.PlannedDate is null || item.ExecStart is not null ? item.ReminderList : item.ReminderList
    };

    // The subtask editor reports every change (title, completion, removal, deadline dialog) so the pane saves it.
    private Editors.ChecklistEditor NewChecklist(Subtask[] items)
    {
        var editor = new Editors.ChecklistEditor(items, sub => Editors.SubtaskDeadline(Window.GetWindow(this), sub.Title, sub));
        editor.Edited += () => MarkDirty();
        return editor;
    }

    // ---- Applying changes ----

    private void MarkDirty()
    {
        if (building) return;
        dirty = true;
        debounce.Stop();
        debounce.Start();
    }

    // Clicks and typing are saved in the order they happened: pending typing goes first, so the click applies on top of it
    // and never writes a half-updated task (for example automatic scheduling without its duration).
    private bool Apply(Func<TodoItem, TodoItem> change)
    {
        if (building || saved is null) return false;
        // Controls keep the clicked state until the change is written: a refresh triggered by the flush in between
        // must not reset them before the change reads them.
        applying = true;
        try
        {
            if (dirty && !Flush()) { RevertImmediate(); return false; }
            if (!Persist(change(saved))) { RevertImmediate(); return false; }
            building = true;
            UpdateValues();
            building = false;
            return true;
        }
        finally
        {
            applying = false;
        }
    }

    // Puts the click-driven controls back in step with the data layer after a click could not be applied.
    private void RevertImmediate()
    {
        if (saved is null || doneBox is null) return;
        building = true;
        doneBox.IsChecked = saved.Done;
        FillListBox(saved);
        var due = saved.Due?.ToDateTime(TimeOnly.MinValue);
        if (duePicker!.SelectedDate != due) duePicker.SelectedDate = due;
        beforeBox!.IsChecked = saved.Reminders.HasFlag(DeadlineReminders.DayBefore);
        sameDayBox!.IsChecked = saved.Reminders.HasFlag(DeadlineReminders.SameDay);
        if (quadrantBox!.SelectedIndex != (int)saved.Quadrant) quadrantBox.SelectedIndex = (int)saved.Quadrant;
        autoBox!.IsChecked = saved.AutoSchedule;
        splitBox!.IsChecked = saved.AllowSplit;
        RenderTags();
        RenderSwatches();
        UpdateSplit();
        UpdateStage();
        building = false;
    }

    private bool Persist(TodoItem updated)
    {
        try
        {
            schedule.Save(updated);
            // The data layer may normalise the task (for example stamping the completion date), so keep what it stored.
            saved = schedule.Find(updated.Id) ?? updated;
            if (hint is not null) hint.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (hint is not null)
            {
                hint.Text = $"无法保存：{error.Message}";
                hint.Visibility = Visibility.Visible;
            }
            status($"无法保存：{error.Message}");
            return false;
        }
    }

    private static TextBlock SmallCaption(string text)
    {
        var caption = new TextBlock { Text = text, Style = (Style)Application.Current.FindResource("FieldLabel"), Margin = new(2, 12, 0, 5) };
        return caption;
    }

    private void UpdateValues()
    {
        var todo = saved!;
        if (titleBox!.Text != todo.Title) titleBox.Text = todo.Title;
        doneBox!.IsChecked = todo.Done;
        FillListBox(todo);
        var due = todo.Due?.ToDateTime(TimeOnly.MinValue);
        if (duePicker!.SelectedDate != due) duePicker.SelectedDate = due;
        var dueText = todo.DueTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
        if (dueTimeBox!.Text != dueText) dueTimeBox.Text = dueText;
        beforeBox!.IsChecked = todo.Reminders.HasFlag(DeadlineReminders.DayBefore);
        sameDayBox!.IsChecked = todo.Reminders.HasFlag(DeadlineReminders.SameDay);
        if (quadrantBox!.SelectedIndex != (int)todo.Quadrant) quadrantBox.SelectedIndex = (int)todo.Quadrant;
        var minutesText = todo.Minutes?.ToString(CultureInfo.InvariantCulture) ?? "";
        if (minutesBox!.Text != minutesText) minutesBox.Text = minutesText;
        autoBox!.IsChecked = todo.AutoSchedule;
        splitBox!.IsChecked = todo.AllowSplit;
        if (notesBox!.Text != todo.Notes) notesBox.Text = todo.Notes;
        if (checklistHost is not null && !SameSubtasks(checklist!.ReadForSave(), todo.Checklist))
        {
            checklistHost.Children.Clear();
            checklist = NewChecklist(todo.Checklist);
            checklistHost.Children.Add(checklist);
        }
        RenderTags();
        RenderSwatches();
        RenderBlocks();
        UpdateSplit();
        UpdateScheduleValues();
        completionInfo!.Text = todo.Done && todo.CompletedOn is { } completed ? $"完成于 {completed:yyyy年M月d日}" : "";
        completionInfo.Visibility = completionInfo.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateStage();
        SyncBasis();
    }

    private static bool SameSubtasks(Subtask[] left, Subtask[] right) =>
        left.Length == right.Length && left.Zip(right).All(pair => pair.First.Id == pair.Second.Id && pair.First.Title == pair.Second.Title && pair.First.Done == pair.Second.Done
            && pair.First.Due == pair.Second.Due && pair.First.DueTime == pair.Second.DueTime && pair.First.CompletedOn == pair.Second.CompletedOn
            && pair.First.ReminderItems.Length == pair.Second.ReminderItems.Length
            && pair.First.ReminderItems.Zip(pair.Second.ReminderItems).All(reminders => reminders.First == reminders.Second));
}

internal static class DetailPanelExtensions
{
    internal static void AddField(this Panel panel, string label, FrameworkElement element)
    {
        var caption = new TextBlock { Text = label, Style = (Style)panel.FindResource("FieldLabel") };
        panel.Children.Add(caption);
        panel.Children.Add(element);
    }
}
