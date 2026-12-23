using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    private Guid? filterTag;
    private int? filterQuadrant;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    // ---- Rendering ----

    private void RenderTaskList(bool scrollToTop)
    {
        var todos = query.Run(schedule.State, Today);
        // Ids that dropped out of the view are dropped from the batch selection as well.
        selected.IntersectWith(todos.Select(todo => todo.Id));
        RenderTaskTitle(todos);
        RenderTaskRows(todos);
        UpdateSelectionBar(todos);
        UpdateQuickEntryHint();
        if (scrollToTop) TaskScroll.ScrollToTop();
    }

    private void RenderTaskTitle(TodoItem[] todos)
    {
        var open = todos.Count(todo => !todo.Done);
        var done = todos.Length - open;
        if (query.IsSearch)
        {
            ViewTitle.Text = "搜索结果";
            RangeTitle.Text = $"「{query.Search}」· {todos.Length} 项";
        }
        else if (query.ListId is { } list)
        {
            ViewTitle.Text = Organization.ListName(schedule.State, list);
            RangeTitle.Text = todos.Length == 0 ? "清单" : done > 0 ? $"{open} 项未完成 · {done} 项已完成" : $"{open} 项未完成";
        }
        else if (query.TagId is { } tag)
        {
            ViewTitle.Text = Organization.TagName(schedule.State, tag);
            RangeTitle.Text = $"标签 · {todos.Length} 项任务";
        }
        else if (query.Smart is { } smart)
        {
            ViewTitle.Text = SmartLists.Label(smart);
            RangeTitle.Text = SmartLists.Description(smart) + (todos.Length > 0 ? $" · {todos.Length} 项" : "");
        }
        else
        {
            ViewTitle.Text = "任务";
            RangeTitle.Text = "";
        }
    }

    private void RenderTaskRows(TodoItem[] todos)
    {
        TaskRows.Children.Clear();
        if (todos.Length == 0)
        {
            var empty = Ui.Text(EmptyTaskMessage(), 13);
            empty.Foreground = Ui.ThemeBrush("Muted");
            empty.Margin = new(12, 12, 12, 12);
            empty.TextWrapping = TextWrapping.Wrap;
            TaskRows.Children.Add(empty);
        }
        foreach (var todo in todos) TaskRows.Children.Add(TaskRow(todo));
    }

    private string EmptyTaskMessage() => query.IsSearch ? "没有匹配的任务。可以试试清单名、标签名或备注中的词。"
        : query.ListId is not null ? "这个清单还没有任务。在上方输入标题并回车即可添加。"
        : query.TagId is not null ? "还没有任务带这个标签。"
        : query.Smart switch
        {
            SmartList.Completed => "还没有已完成的任务。",
            SmartList.Today => "今天没有截止的未完成任务。",
            SmartList.Tomorrow => "明天没有截止的未完成任务。",
            SmartList.Next7Days => "未来 7 天没有截止的未完成任务。",
            _ => "暂无任务。在上方输入标题并回车即可添加。"
        };

    private Border TaskRow(TodoItem todo)
    {
        var today = Today;
        var batchSelected = selected.Contains(todo.Id);
        var current = currentId == todo.Id;
        var row = new Grid { Margin = new(8, 4, 8, 4) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var select = new CheckBox { IsChecked = batchSelected, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0),
            Opacity = selected.Count > 0 ? 1 : 0, ToolTip = "选择以批量操作" };
        AutomationProperties.SetName(select, $"选择 {todo.Title}");
        select.Click += (_, _) =>
        {
            if (select.IsChecked == true) selected.Add(todo.Id);
            else selected.Remove(todo.Id);
            RefreshAll();
        };
        row.Children.Add(select);

        var completion = TodoCompletion(todo);
        completion.Margin = new(0, 0, 4, 0);
        Grid.SetColumn(completion, 1);
        row.Children.Add(completion);

        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var line = new DockPanel();
        if (TodoPalette.For(todo) is { } color)
        {
            var bar = new Border { Width = 3, Height = 15, CornerRadius = new(2), Background = Ui.Brush(color.Swatch), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0) };
            line.Children.Add(bar);
        }
        if (todo.Due is { } due)
        {
            var dueText = Ui.Text(Organization.DueLabel(todo, today) + (todo.DueTime is { } time ? $" {time:HH:mm}" : ""), 12);
            dueText.Foreground = Ui.ThemeBrush(due < today && !todo.Done ? "Danger" : due == today ? "Accent" : "Muted");
            dueText.VerticalAlignment = VerticalAlignment.Center;
            dueText.Margin = new(10, 0, 0, 0);
            DockPanel.SetDock(dueText, Dock.Right);
            line.Children.Add(dueText);
        }
        var title = Ui.Text(todo.Title, 14, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        if (todo.Done)
        {
            title.Foreground = Ui.ThemeBrush("Muted");
            title.TextDecorations = TextDecorations.Strikethrough;
        }
        line.Children.Add(title);
        content.Children.Add(line);

        var meta = new WrapPanel { Margin = new(0, 2, 0, 0) };
        // The list is shown everywhere except inside that same list; tags are hidden only inside their own tag view.
        if (todo.ListId is { } listId && (query.IsSearch || query.ListId is null))
        {
            var list = schedule.State.ListItems.FirstOrDefault(item => item.Id == listId);
            if (list is not null) meta.Children.Add(MetaChip(list.Name, TodoPalette.Colors.FirstOrDefault(item => item.Key == list.Color)));
        }
        if (query.TagId is null || query.IsSearch)
            foreach (var tagId in todo.Tags)
            {
                var tag = schedule.State.TagItems.FirstOrDefault(item => item.Id == tagId);
                if (tag is not null) meta.Children.Add(MetaChip(tag.Name, TodoPalette.Colors.FirstOrDefault(item => item.Key == tag.Color)));
            }
        if (todo.InInbox) meta.Children.Add(MetaChip("收件箱", null));
        if (todo.MyDayDate == today) meta.Children.Add(MetaChip("我的一天", null));
        if (todo.Repeat is { } repeat) meta.Children.Add(MetaChip(repeat.Summary + "重复", null));
        if (todo.PlannedDate is { } plannedDay && plannedDay != todo.Due) meta.Children.Add(MetaText($"计划 {Organization.DueLabel(todo with { Due = plannedDay }, today)}"));
        if (todo.HasExec) meta.Children.Add(MetaText($"执行 {todo.ExecStart!.Value:M/d HH:mm}–{todo.ExecEnd!.Value:HH:mm}"));
        if (todo.Checklist.Length > 0) meta.Children.Add(MetaText($"子任务 {todo.Checklist.Count(item => item.Done)}/{todo.Checklist.Length}"));
        if (todo.Minutes is int minutes) meta.Children.Add(MetaText($"{minutes} 分钟"));
        if (todo.Done && todo.CompletedOn is { } completed) meta.Children.Add(MetaText($"完成于 {completed:M月d日}"));
        if (meta.Children.Count > 0) content.Children.Add(meta);

        var open = new Button { Content = content, Style = (Style)FindResource("QuietButton"), Padding = new(2, 7, 6, 7),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 46, ToolTip = todo.Title };
        AutomationProperties.SetName(open, todo.Title);
        open.Click += (_, _) => ShowDetail(todo.Id);
        EnableTaskDrag(open, todo);
        // Double-clicking a row schedules a time block, as the status line says.
        if (!todo.Done) open.MouseDoubleClick += (_, _) => ScheduleBlock(todo);
        Grid.SetColumn(open, 2);
        row.Children.Add(open);

        Button? scheduleAction = null;
        if (!todo.Done)
        {
            scheduleAction = ScheduleButton(todo, VerticalAlignment.Center);
            scheduleAction.Opacity = 0;
            Grid.SetColumn(scheduleAction, 3);
            row.Children.Add(scheduleAction);
        }

        var border = new Border { Child = row, Background = Ui.ThemeBrush(current ? "SoftAccent" : batchSelected ? "ChipSurface" : "Surface"),
            BorderBrush = Ui.ThemeBrush(batchSelected || current ? "Accent" : "Line"),
            BorderThickness = new(1), CornerRadius = new(9), Margin = new(0, 0, 0, 4) };
        border.MouseEnter += (_, _) => { select.Opacity = 1; if (scheduleAction is not null) scheduleAction.Opacity = 1; };
        border.MouseLeave += (_, _) => { select.Opacity = selected.Count > 0 ? 1 : 0; if (scheduleAction is not null) scheduleAction.Opacity = 0; };
        return border;
    }

    private static TextBlock MetaText(string text)
    {
        var label = Ui.Text(text, 11);
        label.Foreground = Ui.ThemeBrush("Muted");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new(0, 0, 8, 0);
        return label;
    }

    private static FrameworkElement MetaChip(string text, TaskColor? color)
    {
        var chip = new Border { Background = Ui.ThemeBrush("ChipSurface"), CornerRadius = new(6), Padding = new(6, 1, 6, 1), Margin = new(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        var panel = new DockPanel();
        if (color is not null)
        {
            var dot = Ui.ColorDot(color, 7);
            dot.Margin = new(0, 0, 4, 0);
            panel.Children.Add(dot);
        }
        var label = Ui.Text(text, 11);
        label.Foreground = Ui.ThemeBrush("Muted");
        panel.Children.Add(label);
        chip.Child = panel;
        return chip;
    }

    // ---- Quick entry ----

    private void UpdateQuickEntryHint()
    {
        QuickEntryHint.Text = query.ListId is { } list ? $"添加到「{Organization.ListName(schedule.State, list)}」"
            : query.TagId is { } tag ? $"添加带「{Organization.TagName(schedule.State, tag)}」的任务"
            : query.Smart switch
            {
                SmartList.Today => "添加今天截止的任务，例如「买菜」或「周五交报告」",
                SmartList.Tomorrow => "添加明天截止的任务",
                SmartList.Completed => "添加任务",
                _ => "添加任务，例如「下周五交报告」"
            };
    }

    private void QuickEntry_TextChanged(object sender, TextChangedEventArgs e)
    {
        QuickEntryHint.Visibility = QuickEntry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickEntryAdd.IsEnabled = QuickEntry.Text.Trim().Length > 0;
    }

    private void QuickEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SubmitQuickEntry();
        }
        else if (e.Key == Key.Escape)
        {
            QuickEntry.Clear();
            e.Handled = true;
        }
    }

    private void QuickEntryAdd_Click(object sender, RoutedEventArgs e) => SubmitQuickEntry();

    private void SubmitQuickEntry()
    {
        var text = QuickEntry.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        var today = Today;
        var parsed = QuickEntryParser.Parse(text, today);
        // A view named after a date gives its date to tasks that name none; lists and tags are applied the same way.
        DateOnly? due = parsed.Due ?? (query.Smart is { } smart ? SmartLists.DefaultDue(smart, today) : null);
        var listId = query.ListId is { } list && schedule.State.ListItems.Any(item => item.Id == list) ? list : (Guid?)null;
        var tagId = query.TagId is { } tag && schedule.State.TagItems.Any(item => item.Id == tag) ? tag : (Guid?)null;
        TodoItem created;
        try
        {
            created = schedule.CaptureTodo(parsed.Title, due: due, dueTime: parsed.DueTime, listId: listId, tagId: tagId);
            if (parsed.Repeat is { } rule)
            {
                schedule.Save(created with { Repeat = rule });
                created = schedule.Find(created.Id)!;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus(error.Message);
            return;
        }
        SetStatus(parsed.Due is { } date
            ? $"已添加「{parsed.Title}」，截止 {QuickEntryParser.Describe(date, today)}（识别自「{parsed.Phrase}」）" + (parsed.Repeat is { } repeat ? $"，{repeat.Summary}重复" : "") + "。"
            : $"已添加「{parsed.Title}」。");
        QuickEntry.Clear();
        QuickEntry.Focus();
        ShowDetail(created.Id);
    }

    // ---- Sort, filter and batch operations ----

    private void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (detail is not null && workspace == Workspace.Tasks) RefreshOptions();
    }

    private void Reverse_Click(object sender, RoutedEventArgs e) => RefreshOptions();

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel { Margin = new(10) };
        panel.Children.Add(Caption("四象限"));
        var quadrants = new ComboBox { MinHeight = 32, MinWidth = 150,
            ItemsSource = new[] { "全部" }.Concat(Enum.GetValues<TodoQuadrant>().Select(TodoQuadrants.Label)).ToArray(),
            SelectedIndex = filterQuadrant is { } quadrant ? quadrant + 1 : 0 };
        panel.Children.Add(quadrants);
        panel.Children.Add(Caption("标签"));
        var tagItems = new List<string> { "全部标签" };
        tagItems.AddRange(schedule.State.TagItems.Select(tag => tag.Name));
        var tags = new ComboBox { MinHeight = 32, MinWidth = 150, ItemsSource = tagItems, IsEnabled = tagItems.Count > 1 };
        tags.SelectedIndex = Math.Max(0, tagItems.FindIndex(name => filterTag is { } id && name == Organization.TagName(schedule.State, id)));
        panel.Children.Add(tags);
        var clear = new Button { Content = "清除筛选", Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0), MinHeight = 30 };
        panel.Children.Add(clear);
        var popup = new Popup { Child = new Border { Child = panel, Background = Ui.ThemeBrush("Surface"), BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new(1), CornerRadius = new(10) },
            PlacementTarget = FilterButton, Placement = PlacementMode.Bottom, StaysOpen = false, IsOpen = true, AllowsTransparency = true };
        quadrants.SelectionChanged += (_, _) =>
        {
            filterQuadrant = quadrants.SelectedIndex <= 0 ? null : quadrants.SelectedIndex - 1;
            RefreshOptions();
        };
        tags.SelectionChanged += (_, _) =>
        {
            filterTag = tags.SelectedIndex <= 0 ? null : schedule.State.TagItems.ElementAtOrDefault(tags.SelectedIndex - 1)?.Id;
            RefreshOptions();
        };
        clear.Click += (_, _) =>
        {
            // Keep the popup's own controls in step with the cleared filters.
            ClearFilters();
            quadrants.SelectedIndex = 0;
            tags.SelectedIndex = 0;
        };
        popup.Closed += (_, _) => UpdateFilterLabel();
        UpdateFilterLabel();
        RefreshOptions();
    }

    private void ClearFilters()
    {
        filterQuadrant = null;
        filterTag = null;
        UpdateFilterLabel();
        RefreshOptions();
    }

    private static TextBlock Caption(string text)
    {
        var label = Ui.Text(text, 12, bold: true);
        label.Foreground = Ui.ThemeBrush("Muted");
        label.Margin = new(0, 4, 0, 5);
        return label;
    }

    private void UpdateFilterLabel()
    {
        // A filter tag that was deleted meanwhile no longer filters anything.
        if (filterTag is { } stale && !schedule.State.TagItems.Any(tag => tag.Id == stale)) filterTag = null;
        var active = (filterQuadrant is null ? 0 : 1) + (filterTag is null ? 0 : 1);
        FilterLabel.Text = active == 0 ? "筛选" : $"筛选 · {active}";
    }

    // Batch operations only ever touch tasks that are both selected and visible right now.
    private TodoItem[] VisibleSelection() => query.Run(schedule.State, Today).Where(todo => selected.Contains(todo.Id)).ToArray();

    private void UpdateSelectionBar(TodoItem[] todos)
    {
        var chosen = todos.Where(todo => selected.Contains(todo.Id)).ToArray();
        SelectionBar.Visibility = chosen.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectionCount.Text = $"已选 {chosen.Length} 项";
        SelectionDoneButton.Content = chosen.Length > 0 && chosen.All(todo => todo.Done) ? "取消完成" : "完成";
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var todo in query.Run(schedule.State, Today)) selected.Add(todo.Id);
        RefreshAll();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        selected.Clear();
        RefreshAll();
    }

    // Batch operations save pending edits first and resolve the selection only afterwards,
    // so only tasks that are still visible and selected at that moment are changed.
    private bool Batch(Func<TodoItem[], string> message, Action<TodoItem[]> action)
    {
        if (!FlushDetail("无法执行批量操作")) return false;
        var items = VisibleSelection();
        if (items.Length == 0)
        {
            SetStatus("当前视图中没有仍然可见的选中任务。");
            return false;
        }
        if (!Ui.TryAction(() => action(items), this)) return false;
        SetStatus(message(items));
        return true;
    }

    private static IEnumerable<Guid> Ids(TodoItem[] items) => items.Select(todo => todo.Id);

    private void SelectionComplete_Click(object sender, RoutedEventArgs e) => Batch(items =>
    {
        var done = items.All(todo => todo.Done);
        return done ? $"已将 {items.Length} 项任务恢复为未完成。" : $"已完成 {items.Length} 项任务。";
    }, items => schedule.Complete(Ids(items), !items.All(todo => todo.Done)));

    private void SelectionDelete_Click(object sender, RoutedEventArgs e)
    {
        // Save first so the confirmation names what will really be deleted; the detail pane is only
        // cleared by the data change itself when its task is gone, never by a cancelled or failed delete.
        if (!FlushDetail("无法删除")) return;
        var items = VisibleSelection();
        if (items.Length == 0) return;
        if (!Ui.Confirm(this, $"确定删除选中的 {items.Length} 项任务？关联的时间块会一并移除，可以在主窗口撤销。", "批量删除")) return;
        Batch(items => $"已删除 {items.Length} 项任务。", items => schedule.DeleteTodos(Ids(items)));
    }

    private ContextMenu Menu(object sender) => new() { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };

    private void SelectionDue_Click(object sender, RoutedEventArgs e)
    {
        var menu = Menu(sender);
        foreach (var option in Organization.QuickDates)
        {
            var item = new MenuItem { Header = option.Label };
            item.Click += (_, _) =>
            {
                var date = option.Resolve(Today);
                Batch(items => date is { } due ? $"已把 {items.Length} 项任务的截止日期改为 {QuickEntryParser.Describe(due, Today)}。" : $"已清除 {items.Length} 项任务的截止日期。",
                    items => schedule.SetDue(Ids(items), date));
            };
            menu.Items.Add(item);
        }
        var custom = new MenuItem { Header = "选择日期…" };
        custom.Click += (_, _) =>
        {
            var current = VisibleSelection();
            if (current.Length == 0 || Editors.PickDate(this, current[0].Due, "选择截止日期") is not { } due) return;
            Batch(items => $"已把 {items.Length} 项任务的截止日期改为 {QuickEntryParser.Describe(due, Today)}。", items => schedule.SetDue(Ids(items), due));
        };
        menu.Items.Add(custom);
        menu.IsOpen = true;
    }

    private void SelectionList_Click(object sender, RoutedEventArgs e)
    {
        var menu = Menu(sender);
        var none = new MenuItem { Header = "无清单" };
        none.Click += (_, _) => Batch(items => $"已把 {items.Length} 项任务移出清单。", items => schedule.MoveToList(Ids(items), null));
        menu.Items.Add(none);
        foreach (var list in Organization.SortedLists(schedule.State))
        {
            var item = new MenuItem { Header = list.Name };
            var id = list.Id;
            item.Click += (_, _) => Batch(items => $"已把 {items.Length} 项任务移到「{list.Name}」。", items => schedule.MoveToList(Ids(items), id));
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var create = new MenuItem { Header = "新建清单…" };
        create.Click += (_, _) =>
        {
            if (Organizers.NewList(this, schedule) is { } created)
                Batch(items => $"已新建清单「{created.Name}」并移入 {items.Length} 项任务。", items => schedule.MoveToList(Ids(items), created.Id));
        };
        menu.Items.Add(create);
        menu.IsOpen = true;
    }

    private void SelectionTag_Click(object sender, RoutedEventArgs e)
    {
        var menu = Menu(sender);
        foreach (var tag in schedule.State.TagItems)
        {
            var item = new MenuItem { Header = tag.Name, IsChecked = VisibleSelection().All(todo => todo.HasTag(tag.Id)) };
            var id = tag.Id;
            item.Click += (_, _) => Batch(items =>
            {
                var add = items.Any(todo => !todo.HasTag(id));
                return add ? $"已为 {items.Length} 项任务添加标签「{tag.Name}」。" : $"已从 {items.Length} 项任务移除标签「{tag.Name}」。";
            }, items => schedule.Tag(Ids(items), id, items.Any(todo => !todo.HasTag(id))));
            menu.Items.Add(item);
        }
        if (schedule.State.TagItems.Length > 0) menu.Items.Add(new Separator());
        var create = new MenuItem { Header = "新建标签…" };
        create.Click += (_, _) =>
        {
            if (Organizers.NewTag(this, schedule) is { } created)
                Batch(items => $"已新建标签「{created.Name}」并添加到 {items.Length} 项任务。", items => schedule.Tag(Ids(items), created.Id, true));
        };
        menu.Items.Add(create);
        menu.IsOpen = true;
    }

    private void SelectionColor_Click(object sender, RoutedEventArgs e)
    {
        var menu = Menu(sender);
        var clear = new MenuItem { Header = "清除颜色" };
        clear.Click += (_, _) => Batch(items => $"已清除 {items.Length} 项任务的颜色。", items => schedule.SetColor(Ids(items), null));
        menu.Items.Add(clear);
        foreach (var color in TodoPalette.Colors)
        {
            var item = new MenuItem { Header = color.Name, Icon = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = Ui.Brush(color.Swatch) } };
            var key = color.Key;
            item.Click += (_, _) => Batch(items => $"已把 {items.Length} 项任务标记为「{color.Name}」。", items => schedule.SetColor(Ids(items), key));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SelectionQuadrant_Click(object sender, RoutedEventArgs e)
    {
        var menu = Menu(sender);
        foreach (var quadrant in Enum.GetValues<TodoQuadrant>())
        {
            var item = new MenuItem { Header = TodoQuadrants.Label(quadrant) };
            item.Click += (_, _) => Batch(items => $"已把 {items.Length} 项任务归入「{TodoQuadrants.Label(quadrant)}」。", items => schedule.SetQuadrant(Ids(items), quadrant));
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
