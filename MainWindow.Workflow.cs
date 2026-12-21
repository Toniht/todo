using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PersonalPlanner;

public partial class MainWindow
{
    private void Inbox_Click(object sender, RoutedEventArgs e) => OpenWorkflow(Workspace.Inbox);
    private void MyDay_Click(object sender, RoutedEventArgs e) => OpenWorkflow(Workspace.MyDay);

    private void OpenWorkflow(Workspace selected)
    {
        workspace = selected;
        SetStatus(workspace == Workspace.Inbox ? "先记下任务，再决定什么时候做。" : "从建议中挑选想在今天推进的任务。");
        RefreshCalendar(scrollToMorning: true);
    }

    private void UpdateWorkspaceControls()
    {
        var calendar = workspace == Workspace.Calendar;
        var deadlines = workspace == Workspace.Deadlines;
        DayButton.IsChecked = calendar && view == ViewMode.Day;
        WeekButton.IsChecked = calendar && view == ViewMode.Week;
        MonthButton.IsChecked = calendar && view == ViewMode.Month;
        DeadlinesButton.IsChecked = deadlines;
        InboxButton.IsChecked = workspace == Workspace.Inbox;
        MyDayButton.IsChecked = workspace == Workspace.MyDay;
        CalendarWorkspace.Visibility = CalendarActions.Visibility = calendar ? Visibility.Visible : Visibility.Collapsed;
        DeadlinesWorkspace.Visibility = NewDeadlineButton.Visibility = deadlines ? Visibility.Visible : Visibility.Collapsed;
        WorkflowWorkspace.Visibility = WorkflowAddButton.Visibility = calendar || deadlines ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void CaptureInbox(Window? owner) => QuickCapture(owner, addToMyDay: false);
    internal void CaptureMyDay(Window? owner) => QuickCapture(owner, addToMyDay: true);

    private void WorkflowAdd_Click(object sender, RoutedEventArgs e) => AddWorkflowTask();
    private void AddWorkflowTask() => QuickCapture(this, addToMyDay: workspace == Workspace.MyDay);

    private void QuickCapture(Window? owner, bool addToMyDay) => Editors.QuickCapture(owner, addToMyDay, title =>
        Save(() => schedule.CaptureTodo(title, addToMyDay ? DateOnly.FromDateTime(DateTime.Today) : null),
            addToMyDay ? "已添加到我的一天。" : "已保存到收件箱。", owner));

    private void Suggestions_Click(object sender, RoutedEventArgs e) => RenderWorkflow(DateOnly.FromDateTime(DateTime.Today));

    private void RenderWorkflow(DateOnly today)
    {
        var inbox = workspace == Workspace.Inbox;
        var items = inbox ? schedule.InboxTodos() : schedule.MyDayTodos(today);
        ViewTitle.Text = inbox ? "收件箱" : "我的一天";
        RangeTitle.Text = inbox ? $"{items.Length} 项待整理" : $"{today:M月d日} · 已完成 {items.Count(todo => todo.Done)}/{items.Length} 项";
        WorkflowAddButton.Content = inbox ? "快速记录" : "新建今日任务";
        WorkflowRows.Children.Clear();
        for (var index = 0; index < items.Length; index++)
        {
            var todo = items[index];
            var actions = inbox
                ? new[] { AddToDayButton(todo, today), WorkflowAction("移出收件箱", todo, () => schedule.FileInboxTodo(todo.Id)) }
                : new[] { WorkflowAction("↑", todo, () => schedule.ShiftMyDay(todo.Id, today, -1), "上移", index > 0),
                    WorkflowAction("↓", todo, () => schedule.ShiftMyDay(todo.Id, today, 1), "下移", index < items.Length - 1),
                    WorkflowAction("移出今天", todo, () => schedule.SetMyDay(todo.Id, today, false)) };
            WorkflowRows.Children.Add(WorkflowRow(todo, actions));
        }
        WorkflowEmpty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        WorkflowEmpty.Text = inbox ? "收件箱为空。点击快速记录，或双击空白处添加任务。" : "今天还没有选入任务。";

        SuggestionRows.Children.Clear();
        var suggestions = inbox ? [] : schedule.MyDaySuggestions(today);
        SuggestionHeader.Visibility = suggestions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAllSuggestions.Visibility = suggestions.Length > 5 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var todo in suggestions.Take(ShowAllSuggestions.IsChecked == true ? suggestions.Length : 5))
            SuggestionRows.Children.Add(WorkflowRow(todo, [AddToDayButton(todo, today)], allowComplete: false));
    }

    private Button AddToDayButton(TodoItem todo, DateOnly today) => WorkflowAction("加入今天", todo,
        () => schedule.SetMyDay(todo.Id, today, true));

    private Button WorkflowAction(string text, TodoItem todo, Action action, string? accessibleName = null, bool enabled = true)
    {
        var button = new Button { Content = text, MinHeight = 29, Padding = new(8, 3, 8, 3), IsEnabled = enabled,
            Foreground = Ui.ThemeBrush("Accent"), Style = (Style)FindResource("QuietButton"), ToolTip = accessibleName ?? text };
        AutomationProperties.SetName(button, $"{accessibleName ?? text}：{todo.Title}");
        button.Click += (_, _) => Ui.TryAction(action, this);
        return button;
    }

    private Border WorkflowRow(TodoItem todo, Button[] actions, bool allowComplete = true)
    {
        var row = new DockPanel { Margin = new(7, 2, 7, 2) };
        if (allowComplete) row.Children.Add(TodoCompletion(todo));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var action in actions) panel.Children.Add(action);
        DockPanel.SetDock(panel, Dock.Right);
        row.Children.Add(panel);

        var caption = new DockPanel();
        if (TodoPalette.For(todo) is { } color)
        {
            var dot = Ui.ColorDot(color);
            dot.Margin = new(0, 0, 8, 0);
            caption.Children.Add(dot);
        }
        if (todo.Due is { } due)
        {
            var detail = Ui.Text($"{due:M/d} 截止", 12);
            detail.Margin = new(10, 0, 4, 0);
            detail.VerticalAlignment = VerticalAlignment.Center;
            detail.Foreground = Ui.ThemeBrush("Muted");
            DockPanel.SetDock(detail, Dock.Right);
            caption.Children.Add(detail);
        }
        var title = Ui.Text(todo.Title, 14);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        if (todo.Done)
        {
            title.TextDecorations = TextDecorations.Strikethrough;
            title.Foreground = Ui.ThemeBrush("Muted");
        }
        caption.Children.Add(title);
        var edit = new Button { Content = caption, MinHeight = 38, Padding = new(6, 4, 6, 4), ToolTip = todo.Title,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("QuietButton") };
        AutomationProperties.SetName(edit, todo.Title);
        edit.Click += (_, _) => OpenTodo(todo.Id);
        row.Children.Add(edit);
        return new Border { Child = row, BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new(1),
            CornerRadius = new(7), Margin = new(0, 0, 0, 5) };
    }
}
