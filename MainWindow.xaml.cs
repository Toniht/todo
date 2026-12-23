using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

public partial class MainWindow : Window
{
    private const double HourHeight = 48;
    private const int SidebarHourWidth = 49;
    private const double SidebarMin = 180, SidebarMax = 380, DetailMin = 300, DetailMax = 520, CenterMin = 480;
    private readonly ScheduleService schedule;
    private readonly Action toggleWidget;
    private readonly Action showSettings;
    private readonly DetailPane detail;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTime date = DateTime.Today;
    private ViewMode view = ViewMode.Week;
    private enum Workspace { Calendar, Deadlines, Inbox, MyDay, Tasks, Quadrants, Kanban, Timeline }
    private Workspace workspace;
    // The scope is what the navigation selected; the query adds the sort and filter options that apply to every scope.
    private TaskQuery scope = TaskQuery.ForSmart(SmartList.All);
    private TaskQuery query = TaskQuery.ForSmart(SmartList.All);
    private TaskQuery previousScope = TaskQuery.ForSmart(SmartList.All);
    private readonly HashSet<Guid> selected = [];
    private Guid? currentId;
    private bool sidebarCollapsed, detailCollapsed;
    private double sidebarWidth, detailWidth;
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
        sidebarWidth = Math.Clamp(schedule.Settings.SidebarWidth, SidebarMin, SidebarMax);
        detailPreferredCollapsed = schedule.Settings.DetailCollapsed;
        detailWidth = Math.Clamp(schedule.Settings.DetailWidth, DetailMin, DetailMax);
        query = scope with { Sort = schedule.Settings.TaskSortOrder, Descending = schedule.Settings.TaskSortDescending,
            ShowCompleted = schedule.Settings.ShowCompletedTasks };
        SortBox.ItemsSource = Enum.GetValues<TaskSort>().Select(TaskQuery.SortLabel).ToArray();
        SortBox.SelectedIndex = (int)query.Sort;
        ReverseButton.IsChecked = query.Descending;
        ShowCompleted.IsChecked = ShowCompletedTodos.IsChecked = query.ShowCompleted;
        TodoFilter.ItemsSource = new[] { "全部分类" }.Concat(Enum.GetValues<TodoQuadrant>().Select(TodoQuadrants.Label));
        TodoFilter.SelectedIndex = 0;
        TodoFilter.SelectionChanged += (_, _) => RefreshTodoSideList();
        CalendarBody.SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged) return;
            DayHeadings.Width = args.NewSize.Width;
            DeadlineHeadings.Width = args.NewSize.Width;
        };
        Ui.OnBackgroundDoubleClick(DeadlineEmptySpace, _ => AddDeadline(DateTime.Today));
        Ui.OnBackgroundDoubleClick(WorkflowEmptySpace, _ => AddWorkflowTask());
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); ApplySearch(); };
        SearchHint.Visibility = Visibility.Visible;
        detail = new DetailPane(schedule, SetStatus, ScheduleBlock, block =>
        {
            if (schedule.State.Todos.FirstOrDefault(todo => todo.Id == block.TodoId) is { } owner) EditBlock(owner, block, existing: true);
        }, ConfirmDelete);
        DetailHost.Content = detail;
        SetTodoPanel(false);
        // The saved preference is applied once the window has a size, because the list needs room beside the calendar.
        Loaded += (_, _) => SetTodoPanel(schedule.Settings.CalendarTodoPanel);
        ApplyLayout();
        SizeChanged += (_, _) => ConstrainColumns();
        // Splitter drags change the centre width before they complete, so the calendar list follows continuously.
        CalendarWorkspace.SizeChanged += (_, _) => UpdateTodoPanelLayout();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (sidebarCollapsed) SetSidebar(false);
            SearchBox.Focus();
            SearchBox.SelectAll();
            args.Handled = true;
        };
        schedule.Changed += RefreshAll;
        ShowScope(TaskQuery.ForSmart(SmartList.All));
    }

    internal void OpenTodo(Guid id) => ShowDetail(id);

    // Opening a task always saves pending edits first and then re-reads the task, so the pane never shows a stale snapshot.
    private void ShowDetail(Guid id, bool focusTitle = false)
    {
        if (!FlushDetail("无法切换任务")) return;
        if (schedule.Find(id) is not { } todo) return;
        currentId = id;
        ReclaimDetailPane();
        if (detailCollapsed) SetDetailPane(false);
        if (detail.CurrentId == id) detail.Refresh(todo);
        else detail.Show(todo, focusTitle);
        if (workspace == Workspace.Tasks) RenderTaskList(scrollToTop: false);
    }

    internal void SetStatus(string message) => StatusLine.Text = message;

    internal void OnDateChanged(DateTime previousToday, DateTime today)
    {
        date = CalendarDates.FollowToday(date, previousToday, today, view);
        RefreshAll();
    }

    internal void RefreshAppearance() => RefreshAll();

    internal bool FlushDetail() => detail.Flush();

    // Pending edits block navigation, batch operations, undoing and closing until they can be saved.
    private bool FlushDetail(string message)
    {
        if (detail.Flush()) return true;
        SetStatus(message + "：详情中的修改尚未保存，请先修正提示的问题。");
        return false;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!detail.Flush())
        {
            e.Cancel = true;
            SetStatus("详情中的修改尚未保存，请先修正提示的问题再关闭窗口。");
            return;
        }
        SaveLayout();
        base.OnClosing(e);
    }

    internal void UpdateCurrentTime(DateTime now)
    {
        if (currentTimeLine is null) return;
        var hour = now.TimeOfDay.TotalHours;
        currentTimeLine.Visibility = hour >= firstVisibleHour && hour < lastVisibleHour ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetTop(currentTimeLine, (hour - firstVisibleHour) * HourHeight - 10);
        if (currentTimeCaption is not null) currentTimeCaption.Text = now.ToString("HH:mm");
    }

    // Every data change re-renders the navigation counts, the centre and the detail pane.
    private void RefreshAll()
    {
        ValidateScope();
        UpdateTodoPanelLayout();
        UpdateWorkspaceControls();
        RenderNavigation();
        UndoButton.IsEnabled = schedule.CanUndo;
        RefreshCenter(scrollToMorning: false);
        detail.Refresh(currentId is { } id ? schedule.Find(id) : null);
        if (currentId is { } current && schedule.Find(current) is null) currentId = null;
    }

    private void RefreshCenter(bool scrollToMorning)
    {
        switch (workspace)
        {
            case Workspace.Deadlines:
                ViewTitle.Text = "截止待办";
                RenderDeadlineAgenda(DateOnly.FromDateTime(DateTime.Today));
                if (scrollToMorning) DeadlinesScroll.ScrollToTop();
                break;
            case Workspace.Inbox or Workspace.MyDay:
                RenderWorkflow(DateOnly.FromDateTime(DateTime.Today));
                if (scrollToMorning) WorkflowScroll.ScrollToTop();
                break;
            case Workspace.Tasks:
                RenderTaskList(scrollToMorning);
                break;
            case Workspace.Quadrants:
                RenderQuadrants();
                break;
            case Workspace.Kanban:
                RenderKanban();
                break;
            case Workspace.Timeline:
                RenderTimeline();
                break;
            default:
                RenderCalendar(scrollToMorning);
                break;
        }
    }

    private void UpdateWorkspaceControls()
    {
        var calendar = workspace == Workspace.Calendar;
        var deadlines = workspace == Workspace.Deadlines;
        var tasks = workspace == Workspace.Tasks;
        CalendarWorkspace.Visibility = CalendarActions.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        DeadlinesWorkspace.Visibility = NewDeadlineButton.Visibility = deadlines ? Visibility.Visible : Visibility.Collapsed;
        WorkflowWorkspace.Visibility = WorkflowAddButton.Visibility = calendar || deadlines || tasks || workspace == Workspace.Quadrants || workspace == Workspace.Kanban || workspace == Workspace.Timeline ? Visibility.Collapsed : Visibility.Visible;
        TaskWorkspace.Visibility = tasks ? Visibility.Visible : Visibility.Collapsed;
        QuadrantWorkspace.Visibility = workspace == Workspace.Quadrants ? Visibility.Visible : Visibility.Collapsed;
        KanbanWorkspace.Visibility = workspace == Workspace.Kanban ? Visibility.Visible : Visibility.Collapsed;
        TimelineWorkspace.Visibility = workspace == Workspace.Timeline ? Visibility.Visible : Visibility.Collapsed;
    }

    // Switching views saves pending edits, clears the search and the batch selection so nothing hidden can be changed by accident.
    private void ShowScope(TaskQuery next, bool fromSearch = false)
    {
        if (!FlushDetail("无法切换视图")) { RenderNavigation(); return; }
        if (!fromSearch) ClearSearch();
        searchTimer.Stop();        selected.Clear();
        scope = next;
        query = next with { Sort = (TaskSort)Math.Max(0, SortBox.SelectedIndex), Descending = ReverseButton.IsChecked == true,
            ShowCompleted = ShowCompleted.IsChecked == true, FilterTag = filterTag, Quadrant = filterQuadrant };
        if (!query.IsSearch) previousScope = next;
        workspace = Workspace.Tasks;
        SetStatus(query.IsSearch ? $"搜索「{query.Search}」：标题、备注、子任务、清单名或标签匹配的任务。"
            : query.ListId is { } list ? $"清单「{Organization.ListName(schedule.State, list)}」。点击任务在右侧编辑，双击行可安排时间块。"
            : "点击任务在右侧查看和编辑，改动会自动保存。勾选左侧方框可批量操作。");
        RefreshAll();
    }

    private void ShowWorkspace(Workspace next, string status)
    {
        if (!FlushDetail("无法切换视图")) { RenderNavigation(); return; }
        ClearSearch();
        // Leaving the search results for a calendar or workflow view also drops the search scope itself, so a late
        // timer tick or an emptied search box cannot pull the user back to the results or to the previous list.
        scope = previousScope;
        selected.Clear();
        workspace = next;
        SetStatus(status);
        RefreshAll();
    }

    // A list, tag or filter tag that no longer exists falls back to a view that still shows tasks.
    // Stale filters are dropped before the query is rebuilt so the rebuilt query never carries them.
    private void ValidateScope()
    {
        var lists = schedule.State.ListItems.Select(list => list.Id).ToHashSet();
        var tags = schedule.State.TagItems.Select(tag => tag.Id).ToHashSet();
        scope = Repair(scope, lists, tags);
        previousScope = Repair(previousScope, lists, tags);
        if (filterTag is { } filter && !tags.Contains(filter)) filterTag = null;
        UpdateFilterLabel();
        RebuildQuery();

        static TaskQuery Repair(TaskQuery query, HashSet<Guid> lists, HashSet<Guid> tags) => query switch
        {
            { ListId: { } list } when !lists.Contains(list) => TaskQuery.ForSmart(SmartList.All),
            { TagId: { } tag } when !tags.Contains(tag) => TaskQuery.ForSmart(SmartList.All),
            _ => query
        };
    }

    private void RebuildQuery() =>
        query = scope with { Sort = (TaskSort)Math.Max(0, SortBox.SelectedIndex), Descending = ReverseButton.IsChecked == true,
            ShowCompleted = ShowCompleted.IsChecked == true, FilterTag = filterTag, Quadrant = filterQuadrant };

    internal void RefreshOptions()
    {
        ValidateScope();
        Ui.TryAction(() => schedule.SavePreferences(schedule.Settings with
        {
            TaskSortOrder = query.Sort, TaskSortDescending = query.Descending, ShowCompletedTasks = query.ShowCompleted
        }), this);
        if (workspace == Workspace.Tasks) RenderTaskList(scrollToTop: false);
    }

    // ---- Search ----

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        searchTimer.Stop();
        searchTimer.Start();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SearchBox.Clear();
        e.Handled = true;
    }

    // Explicit navigation drops a pending search so a timer firing later cannot pull the user back.
    private void ClearSearch()
    {
        SearchBox.Clear();
        // Clearing raises TextChanged, which restarts the search timer; cancel it afterwards.
        searchTimer.Stop();
        SearchHint.Visibility = Visibility.Visible;
    }

    private void ApplySearch()
    {
        var text = SearchBox.Text.Trim();
        if (text.Length == 0)
        {
            if (workspace == Workspace.Tasks && scope.IsSearch) ShowScope(previousScope, fromSearch: true);
            return;
        }
        ShowScope(TaskQuery.ForSearch(text), fromSearch: true);
    }

    // ---- Layout ----

    private void ApplyLayout()
    {
        SetSidebar(schedule.Settings.SidebarCollapsed);
        SetDetailPane(schedule.Settings.DetailCollapsed);
    }

    // Both side columns are capped so the centre keeps room for its controls at the minimum window width.
    private void ConstrainColumns()
    {
        if (ActualWidth <= 0) return;
        var available = ActualWidth - 14;
        var detail = detailCollapsed ? 0 : Math.Max(DetailMin, DetailColumn.Width.Value);
        var nav = sidebarCollapsed ? 0 : Math.Max(SidebarMin, NavColumn.Width.Value);
        NavColumn.MaxWidth = Math.Min(SidebarMax, Math.Max(SidebarMin, available - detail - CenterMin));
        DetailColumn.MaxWidth = Math.Min(DetailMax, Math.Max(DetailMin, available - nav - CenterMin));
        // Follow the preferred widths whenever the window offers room for them.
        if (!sidebarCollapsed) NavColumn.Width = new GridLength(Math.Min(sidebarWidth, NavColumn.MaxWidth));
        if (!detailCollapsed) DetailColumn.Width = new GridLength(Math.Min(detailWidth, DetailColumn.MaxWidth));
        UpdateTodoPanelLayout();
    }

    private void SetSidebar(bool collapsed)
    {
        sidebarCollapsed = collapsed;
        NavColumn.MinWidth = collapsed ? 0 : SidebarMin;
        NavColumn.Width = new GridLength(collapsed ? 0 : sidebarWidth);
        NavigationPanel.Visibility = NavSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpandSidebarButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        ConstrainColumns();
    }

    private void SetDetailPane(bool collapsed)
    {
        detailCollapsed = collapsed;
        DetailColumn.MinWidth = collapsed ? 0 : DetailMin;
        DetailColumn.Width = new GridLength(collapsed ? 0 : detailWidth);
        DetailPanel.Visibility = DetailSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        ConstrainColumns();
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        SetSidebar(!sidebarCollapsed);
        SaveLayout();
    }

    // The narrow list beside the calendar is optional. The user's choice is remembered, but the list is only shown while
    // the centre column has room for seven readable day columns next to it. When there is less, the detail pane may give
    // way temporarily, but only inside the calendar view: the saved preference is untouched, the pane returns when the
    // list closes, when the user leaves the calendar view or opens a task, and if even that is not enough the list stays
    // hidden until the window offers room again.
    private bool todoPanelWanted;
    private bool todoPanelShown;
    private bool todoPanelHidesDetail;
    // Set when the user explicitly opened the detail pane; the calendar list must not hide it again until the user leaves
    // the calendar view or turns the list off.
    private bool detailPinnedByUser;
    private bool updatingTodoPanel;
    // The detail pane's state as the user chose it; the temporary yield above never changes it.
    private bool detailPreferredCollapsed;
    private const double TodoPanelCentreMin = 780;

    // Width the centre column has with the given side columns shown, using the widths the user chose for them
    // (the current widths may be zero because a column is collapsed right now).
    private double CentreWidth(bool sidebar, bool detail) =>
        ActualWidth - (sidebar ? Math.Max(SidebarMin, sidebarWidth) : 0) - (detail ? Math.Max(DetailMin, detailWidth) : 0) - 14 - 36;

    private void SetTodoPanel(bool wanted)
    {
        var changed = todoPanelWanted != wanted;
        todoPanelWanted = wanted;
        if (!wanted) detailPinnedByUser = false;
        // The toggle shows the user's choice even while the list itself is temporarily hidden.
        if (TodoPanelToggle.IsChecked != wanted) TodoPanelToggle.IsChecked = wanted;
        UpdateTodoPanelLayout();
        if (wanted && !todoPanelShown)
            SetStatus(changed
                ? "窗口较窄，暂时无法在日历旁显示待办列表。加宽窗口、收起导航栏或详情栏后会自动显示。"
                : "空间不足，待办列表暂时隐藏。加宽窗口、收起导航栏或详情栏后会自动显示。");
    }

    // Re-evaluated after every change that can alter the centre width or the view: window resize, splitter drags,
    // collapsing or expanding the side columns, opening a task and switching views.
    private void UpdateTodoPanelLayout()
    {
        if (updatingTodoPanel) return;
        updatingTodoPanel = true;
        try
        {
            var sidebar = !sidebarCollapsed;
            var inCalendar = todoPanelWanted && workspace == Workspace.Calendar;
            if (!inCalendar) detailPinnedByUser = false;
            var show = inCalendar && CentreWidth(sidebar, !detailCollapsed) >= TodoPanelCentreMin;
            // Keep an existing yield only while the detail pane still would not fit; otherwise the pane comes back.
            var yieldDetail = show && todoPanelHidesDetail && CentreWidth(sidebar, true) < TodoPanelCentreMin;
            if (inCalendar && !show && !detailPinnedByUser && !detailCollapsed && CentreWidth(sidebar, false) >= TodoPanelCentreMin)
            {
                show = true;
                yieldDetail = true;
            }
            if (!show) yieldDetail = false;
            if (yieldDetail && !detailCollapsed)
            {
                todoPanelHidesDetail = true;
                SetDetailPane(true);
            }
            else if (!yieldDetail && todoPanelHidesDetail)
            {
                todoPanelHidesDetail = false;
                SetDetailPane(false);
            }
            if (show == todoPanelShown) return;
            todoPanelShown = show;
            TodoPanelColumn.MinWidth = show ? 228 : 0;
            TodoPanelColumn.Width = show ? new GridLength(0.34, GridUnitType.Star) : new GridLength(0);
            TodoPanelGap.Width = show ? new GridLength(16) : new GridLength(0);
            TodoSidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            TodoPanelToggle.ToolTip = todoPanelWanted && !show ? "空间不足，待办列表暂时隐藏。加宽窗口、收起导航栏或详情栏后会自动显示" : "显示或隐藏日历旁的待办列表";
        }
        finally
        {
            updatingTodoPanel = false;
        }
    }

    // An explicit request to show the detail pane (opening a task or the toggle) always wins over the calendar list.
    private void ReclaimDetailPane()
    {
        todoPanelHidesDetail = false;
        detailPinnedByUser = true;
    }

    private void TodoPanelToggle_Changed(object sender, RoutedEventArgs e)
    {
        SetTodoPanel(TodoPanelToggle.IsChecked == true);
        Ui.TryAction(() => schedule.SavePreferences(schedule.Settings with { CalendarTodoPanel = TodoPanelToggle.IsChecked == true }), this);
    }

    private void ToggleDetail_Click(object sender, RoutedEventArgs e)
    {
        ReclaimDetailPane();
        SetDetailPane(!detailCollapsed);
        detailPreferredCollapsed = detailCollapsed;
        SaveLayout();
    }

    private void NavSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        sidebarWidth = Math.Clamp(NavColumn.ActualWidth, SidebarMin, SidebarMax);
        SaveLayout();
    }

    private void DetailSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        detailWidth = Math.Clamp(DetailColumn.ActualWidth, DetailMin, DetailMax);
        SaveLayout();
    }

    private void SaveLayout() => Ui.TryAction(() => schedule.SavePreferences(schedule.Settings with
    {
        SidebarWidth = sidebarWidth, SidebarCollapsed = sidebarCollapsed, DetailWidth = detailWidth, DetailCollapsed = detailPreferredCollapsed
    }), this);

    // ---- Task entry points ----

    internal void AddTodo(DateTime? day = null, Window? owner = null, DateTime? eventStart = null)
    {
        DateOnly? due = day is { } selectedDay ? DateOnly.FromDateTime(selectedDay) : null;
        EditTodo(new(Guid.NewGuid(), "", Due: due, AutoSchedule: false), existing: false, owner: owner,
            createEvent: eventStart is { } start ? () => AddEvent(start) : null);
    }

    private void AddEvent(DateTime start) => EditEvent(new(Guid.NewGuid(), "", start, start.AddHours(1), "", 15), existing: false);

    private void EditEvent(CalendarEvent item, bool existing) => Editors.Calendar(this, item,
        updated => CheckConflict(new(updated.Id, false), updated.Start, updated.End) && Save(() => schedule.Save(updated), "固定日程已保存。"),
        existing ? () => { schedule.Delete(new(item.Id, false)); SetStatus("已移除固定日程。"); } : null);

    private void EditTodo(TodoItem item, bool existing, Window? owner = null, Action? createEvent = null) => Editors.Todo(owner ?? this, schedule, item,
        updated => Save(() => schedule.Save(updated), "待办已保存。", owner),
        existing ? () => { schedule.DeleteTodo(item.Id); SetStatus("已移除待办和关联时间块。"); } : null, createEvent);

    private void ScheduleBlock(TodoItem todo)
    {
        // Re-read after saving pending edits so the block dialog sees the current duration.
        if (!FlushDetail("无法安排时间块") || schedule.Find(todo.Id) is not { } current) return;
        var start = DefaultStart(date);
        EditBlock(current, new(Guid.NewGuid(), current.Id, start, start.AddMinutes(current.Minutes ?? 30), true, false, 10), existing: false);
    }

    private void EditBlock(TodoItem todo, TimeBlock block, bool existing)
    {
        if (!FlushDetail("无法打开时间块")) return;
        var owner = schedule.Find(todo.Id) ?? todo;
        Editors.Block(this, owner, block,
            updated => (updated.Done || CheckConflict(new(updated.Id, true), updated.Start, updated.End)) && Save(() => schedule.Save(updated), "时间块已保存。"),
            existing ? () => { schedule.Delete(new(block.Id, true)); SetStatus("已移除时间块。"); } : null);
    }

    private void EditEntry(EntryKey key)
    {
        if (key.IsExec)
        {
            if (schedule.Find(key.Id) is { } task) ShowDetail(task.Id);
        }
        else if (key.IsBlock)
        {
            var block = schedule.State.Blocks.FirstOrDefault(item => item.Id == key.Id);
            if (block is not null && schedule.Find(block.TodoId) is { } owner) EditBlock(owner, block, existing: true);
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
        // Save pending detail edits first so the move works on the latest saved data and never loses typed input.
        if (!FlushDetail("无法改期")) return;
        if (entry.Key.IsExec)
        {
            // The execution window may have changed since the card was drawn; use its current length.
            if (schedule.Find(entry.Key.Id) is not { HasExec: true } current) return;
            entry = new(entry.Key, current.Title, current.ExecStart!.Value, current.ExecEnd!.Value, -1);
        }
        if (entry.Start == start) return;
        var end = start + (entry.End - entry.Start);
        if (!entry.Done && !CheckConflict(entry.Key, start, end)) return;
        Save(() => schedule.Move(entry.Key, start, end), entry.Key.IsExec ? "执行时段已改期。" : entry.Key.IsBlock ? "时间块已改期并锁定。" : "固定日程已改期。");
    }

    private bool Save(Action action, string message, Window? owner = null)
    {
        if (!Ui.TryAction(action, owner ?? this)) return false;
        SetStatus(message);
        return true;
    }

    private void ConfirmDelete(TodoItem todo)
    {
        if (!FlushDetail("无法删除")) return;
        if (schedule.Find(todo.Id) is not { } current) return;
        if (!Ui.Confirm(this, $"确定删除「{current.Title}」？关联的时间块会一并移除，可以在主窗口撤销。", "删除任务")) return;
        detail.Discard();
        if (Save(() => schedule.DeleteTodo(current.Id), "已删除任务。")) ShowDetailPlaceholder();
    }

    private void ShowDetailPlaceholder()
    {
        currentId = null;
        detail.Clear();
        if (workspace == Workspace.Tasks) RenderTaskList(scrollToTop: false);
    }

    // ---- Header buttons ----

    private void ToggleWidget_Click(object sender, RoutedEventArgs e) => toggleWidget();
    private void Settings_Click(object sender, RoutedEventArgs e) => showSettings();
    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!FlushDetail("无法撤销")) return;
        Save(schedule.Undo, "已撤销上一次更改。");
    }
    private void Previous_Click(object sender, RoutedEventArgs e) => ShiftDate(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => ShiftDate(1);
    private void Today_Click(object sender, RoutedEventArgs e)
    {
        date = DateTime.Today;
        ChangeView(view == ViewMode.Month ? ViewMode.Month : ViewMode.Day);
    }

    private void ChangeView(ViewMode mode)
    {
        view = mode;
        ShowWorkspace(Workspace.Calendar, mode switch
        {
            ViewMode.Month => "双击日期格新建待办。单击日期查看当天；「截止」行同时标出当天截止和计划执行的任务。",
            ViewMode.Year => "点击日期进入日视图，双击日期新建待办；有安排的日期下方有圆点。",
            ViewMode.Agenda => $"从选中日期起列出 {AgendaDays} 天的执行时段、日程、截止和计划任务，每天显示工作负载。",
            ViewMode.Day => "双击空白时段新建待办，也可以把任务从列表拖进来设置执行时段。拖动卡片可以改期。",
            _ => "双击空白时段新建待办，也可以把任务从列表拖进来设置执行时段。拖动卡片可以改期；日期下方的细线是当天负载。"
        });
    }

    private void NewEvent_Click(object sender, RoutedEventArgs e) => AddEvent(DefaultStart(date));
    private void NewTodo_Click(object sender, RoutedEventArgs e) => AddTodo();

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
                    RefreshCenter(scrollToMorning: true);
                }
            }
            return true;
        });
    }
}
