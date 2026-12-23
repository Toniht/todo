using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    // A card dragged on the quadrant page or the board. Kind says which property the drop changes; Stamp carries the
    // occurrence and stage the card was drawn from, so a payload dragged before its task changed is discarded.
    private sealed record DragCard(Guid Id, string Kind, string? Stamp);
    private static string CardStamp(ScheduleService schedule, Guid id) =>
        schedule.Find(id) is { } todo ? $"{todo.RepeatAnchor?.DayNumber}:{(int)todo.Stage}" : "";
    private const string DragQuadrant = "quadrant";
    private const string DragStage = "stage";

    // ---- Shared card dragging for the quadrant page and the board ----

    private static void EnableCardDrag(FrameworkElement element, DragCard payload)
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
            DragDrop.DoDragDrop(element, payload, DragDropEffects.Move);
        };
    }

    // Makes a container accept cards of one kind. Dropping outside any container (or pressing Esc) simply cancels.
    private void AcceptCards(Border cell, string kind, Action<Guid> drop)
    {
        cell.AllowDrop = true;
        cell.DragOver += (_, args) =>
        {
            args.Effects = args.Data.GetDataPresent(typeof(DragCard)) && args.Data.GetData(typeof(DragCard)) is DragCard card && card.Kind == kind && card.Stamp == CardStamp(schedule, card.Id)
                ? DragDropEffects.Move : DragDropEffects.None;
            args.Handled = true;
        };
        cell.DragLeave += (_, _) => cell.BorderBrush = (Brush)cell.FindResource("Line");
        cell.Drop += (_, args) =>
        {
            cell.BorderBrush = (Brush)cell.FindResource("Line");
            if (args.Data.GetData(typeof(DragCard)) is not DragCard card || card.Kind != kind) return;
            args.Handled = true;
            // A card dragged before its task changed (for example the previous occurrence of a repeating task) is stale.
            // A card dragged before its task changed (for example the previous occurrence of a repeating task) is stale.
            if (card.Stamp != CardStamp(schedule, card.Id)) { SetStatus("这张卡片对应的任务已经变化，请重新拖动。"); return; }
            drop(card.Id);
        };
    }

    // Highlights the container while a fitting card is dragged over it.
    private void HighlightOnDragOver(Border cell, string kind)
    {
        cell.DragEnter += (_, args) =>
        {
            if (args.Data.GetDataPresent(typeof(DragCard)) && args.Data.GetData(typeof(DragCard)) is DragCard card && card.Kind == kind && card.Stamp == CardStamp(schedule, card.Id))
                cell.BorderBrush = Ui.ThemeBrush("Accent");
        };
        cell.QueryContinueDrag += (_, args) =>
        {
            if (args.EscapePressed) args.Action = DragAction.Cancel;
        };
    }

    // A compact card used by both pages: completion circle, title, meta line, click opens the detail pane.
    private Border BoardCard(TodoItem todo, string kind, bool draggable)
    {
        var row = new Grid { Margin = new Thickness(6, 5, 4, 5) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var completion = TodoCompletion(todo);
        completion.Margin = new Thickness(0, 0, 6, 0);
        row.Children.Add(completion);
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Ui.Text(todo.Title, 13, bold: true);
        // Titles wrap instead of being trimmed so a narrow column still shows the whole name.
        title.TextWrapping = TextWrapping.Wrap;
        if (todo.Done)
        {
            title.Foreground = Ui.ThemeBrush("Muted");
            title.TextDecorations = TextDecorations.Strikethrough;
        }
        content.Children.Add(title);
        var meta = new List<string>();
        if (todo.Due is { } due) meta.Add(Organization.DueLabel(todo, Today) + " 截止");
        if (todo.PlannedDate is { } planned && planned != todo.Due) meta.Add($"计划 {Organization.DueLabel(todo with { Due = planned }, Today)}");
        if (todo.HasExec) meta.Add($"执行 {todo.ExecStart!.Value:M/d HH:mm}");
        if (todo.Repeat is { } repeat) meta.Add(repeat.Summary + "重复");
        if (todo.Checklist.Length > 0) meta.Add($"子任务 {todo.Checklist.Count(item => item.Done)}/{todo.Checklist.Length}");
        if (todo.ListId is { } listId && Organization.ListName(schedule.State, listId) is { Length: > 0 } listName) meta.Add(listName);
        if (meta.Count > 0)
        {
            var line = Ui.Text(string.Join(" · ", meta), 11);
            line.Foreground = Ui.ThemeBrush(todo.Due is { } d && d < Today && !todo.Done ? "Danger" : "Muted");
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            content.Children.Add(line);
        }
        var open = new Button { Content = content, Style = (Style)FindResource("QuietButton"), Padding = new Thickness(4, 5, 4, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 40, ToolTip = todo.Title };
        AutomationProperties.SetName(open, todo.Title);
        open.Click += (_, _) => ShowDetail(todo.Id);
        Grid.SetColumn(open, 1);
        row.Children.Add(open);
        if (draggable)
        {
            var grip = new TextBlock { Text = "\uE7C2", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 11, Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0) };
            var handle = new Border { Child = grip, Cursor = Cursors.SizeAll, ToolTip = "拖动到另一格" };
            Grid.SetColumn(handle, 2);
            row.Children.Add(handle);
        }
        var card = new Border { Child = row, Background = Ui.ThemeBrush("Surface"), BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 4) };
        if (TodoPalette.For(todo) is { } color)
            card.BorderBrush = Ui.Brush(color.Swatch);
        if (draggable) EnableCardDrag(card, new DragCard(todo.Id, kind, CardStamp(schedule, todo.Id)));
        return card;
    }

    private static TextBlock EmptyHint(string text)
    {
        var hint = Ui.Text(text, 12);
        hint.Foreground = Ui.ThemeBrush("Muted");
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(10, 8, 10, 8);
        return hint;
    }

    // ---- Four quadrants ----

    private static readonly (TodoQuadrant Quadrant, string Title, string Note)[] QuadrantCells =
    [
        (TodoQuadrant.ImportantUrgent, "重要且紧急", "马上做"),
        (TodoQuadrant.Important, "重要不紧急", "安排时间做"),
        (TodoQuadrant.Urgent, "不重要但紧急", "尽快处理或委托"),
        (TodoQuadrant.Neither, "不重要不紧急", "有空再做")
    ];

    private void RenderQuadrants()
    {
        ViewTitle.Text = "四象限";
        RangeTitle.Text = QuadrantShowCompleted.IsChecked == true ? "按重要和紧急程度分组，包含已完成" : "按重要和紧急程度分组，仅未完成";
        QuadrantGrid.Children.Clear();
        QuadrantGrid.RowDefinitions.Clear();
        QuadrantGrid.ColumnDefinitions.Clear();
        QuadrantGrid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        QuadrantGrid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        QuadrantGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        QuadrantGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var showCompleted = QuadrantShowCompleted.IsChecked == true;
        for (var index = 0; index < QuadrantCells.Length; index++)
        {
            var (quadrant, title, note) = QuadrantCells[index];
            var tasks = schedule.State.Todos.Where(todo => todo.Quadrant == quadrant && (showCompleted || !todo.Done))
                .OrderBy(todo => todo.Done).ThenBy(todo => todo.Deadline ?? DateTime.MaxValue).ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToArray();
            var header = new DockPanel { Margin = new Thickness(12, 10, 12, 4) };
            var count = Ui.Text($"{tasks.Count(todo => !todo.Done)} 项", 12);
            count.Foreground = Ui.ThemeBrush("Muted");
            count.VerticalAlignment = VerticalAlignment.Top;
            count.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Add(count);
            // The note wraps under the title so a narrow cell keeps the title and the count readable.
            var caption = new StackPanel();
            var heading = Ui.Text(title, 15, bold: true);
            heading.TextWrapping = TextWrapping.Wrap;
            caption.Children.Add(heading);
            var hint = Ui.Text(note, 11);
            hint.Foreground = Ui.ThemeBrush("Muted");
            hint.TextWrapping = TextWrapping.Wrap;
            caption.Children.Add(hint);
            header.Children.Add(caption);
            DockPanel.SetDock(header, Dock.Top);
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (tasks.Length == 0) list.Children.Add(EmptyHint("这一格还没有任务。可以把其他格的任务拖进来。"));
            foreach (var todo in tasks) list.Children.Add(BoardCard(todo, DragQuadrant, draggable: true));
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var panel = new DockPanel();
            panel.Children.Add(header);
            panel.Children.Add(scroll);
            var cell = new Border { Child = panel, Background = Ui.ThemeBrush(index % 2 == 0 ? "SubtleSurface" : "Surface"), BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Margin = new Thickness(3), AllowDrop = true };
            AcceptCards(cell, DragQuadrant, id => MoveQuadrant(id, quadrant));
            HighlightOnDragOver(cell, DragQuadrant);
            Grid.SetRow(cell, index / 2);
            Grid.SetColumn(cell, index % 2);
            QuadrantGrid.Children.Add(cell);
        }
    }

    // Moving between quadrants changes only the quadrant; unsaved detail edits are saved first and a failed save cancels the move.
    private void MoveQuadrant(Guid id, TodoQuadrant quadrant)
    {
        if (!FlushDetail("无法移动任务")) return;
        if (schedule.Find(id) is not { } todo || todo.Quadrant == quadrant) { RefreshAll(); return; }
        if (Save(() => schedule.SetQuadrant([id], quadrant), $"已把「{todo.Title}」移到「{TodoQuadrants.Label(quadrant)}」。")) ShowDetail(id);
    }

    private void QuadrantCompleted_Click(object sender, RoutedEventArgs e) => RenderQuadrants();

    // ---- Board ----

    private void RenderKanban()
    {
        ViewTitle.Text = "看板";
        var open = schedule.State.Todos.Count(todo => !todo.Done);
        RangeTitle.Text = $"{open} 项未完成 · {schedule.State.Todos.Count(todo => todo.InProgress && !todo.Done)} 项进行中";
        KanbanGrid.Children.Clear();
        KanbanGrid.RowDefinitions.Clear();
        KanbanGrid.ColumnDefinitions.Clear();
        for (var column = 0; column < 3; column++) KanbanGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        KanbanGrid.RowDefinitions.Add(new());
        var showAll = KanbanShowCompleted.IsChecked == true;
        for (var column = 0; column < 3; column++)
        {
            var stage = (TaskStage)column;
            var tasks = schedule.State.Todos.Where(todo => todo.Stage == stage)
                .OrderByDescending(todo => todo.CompletedOn ?? DateOnly.MinValue).ThenBy(todo => todo.Deadline ?? DateTime.MaxValue).ThenBy(todo => todo.Title, StringComparer.CurrentCulture).ToArray();
            if (stage == TaskStage.Completed && !showAll) tasks = tasks.Take(30).ToArray();
            var header = new DockPanel { Margin = new Thickness(10, 9, 10, 4) };
            var count = Ui.Text($"{tasks.Length} 项", 12);
            count.Foreground = Ui.ThemeBrush("Muted");
            count.VerticalAlignment = VerticalAlignment.Top;
            count.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(count, Dock.Right);
            header.Children.Add(count);
            var heading = Ui.Text(TodoItem.StageLabel(stage), 15, bold: true);
            heading.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(heading);
            DockPanel.SetDock(header, Dock.Top);
            var list = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (tasks.Length == 0) list.Children.Add(EmptyHint(stage == TaskStage.Completed ? "还没有完成的任务。" : "这一列是空的。把卡片拖到这里，或在详情里改变阶段。"));
            foreach (var todo in tasks) list.Children.Add(BoardCard(todo, DragStage, draggable: true));
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var panel = new DockPanel();
            panel.Children.Add(header);
            panel.Children.Add(scroll);
            var cell = new Border { Child = panel, Background = Ui.ThemeBrush(stage == TaskStage.Completed ? "SubtleSurface" : "Surface"), BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Margin = new Thickness(3), AllowDrop = true };
            AcceptCards(cell, DragStage, id => MoveStage(id, stage));
            HighlightOnDragOver(cell, DragStage);
            Grid.SetColumn(cell, column);
            KanbanGrid.Children.Add(cell);
        }
    }

    // Dropping on a column sets the stage: the completed column completes through the normal path (a repeating task
    // advances once and keeps one finished copy), the other columns only reopen the task.
    private void MoveStage(Guid id, TaskStage stage)
    {
        if (!FlushDetail("无法移动任务")) return;
        if (schedule.Find(id) is not { } todo || todo.Stage == stage) { RefreshAll(); return; }
        if (todo.Done && todo.Repeat is not null) { SetStatus("已完成的历史副本不能再改变阶段。"); return; }
        var message = stage == TaskStage.Completed ? $"已完成「{todo.Title}」。" : $"已把「{todo.Title}」移到「{TodoItem.StageLabel(stage)}」。";
        if (Save(() => schedule.SetStage([id], stage), message)) ShowDetail(id);
    }

    private void KanbanCompleted_Click(object sender, RoutedEventArgs e) => RenderKanban();
}
