using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    private void NewDeadline_Click(object sender, RoutedEventArgs e) => AddDeadline(DateTime.Today);

    private void AddDeadline(DateTime day) => Editors.NewDeadline(this, day,
        todo => Save(() => schedule.Save(todo), "截止待办已保存。"));

    private void DeadlineRange_Click(object sender, RoutedEventArgs e)
    {
        RenderDeadlineAgenda(DateOnly.FromDateTime(DateTime.Today));
        DeadlinesScroll.ScrollToTop();
    }

    private void RenderDeadlineAgenda(DateOnly today)
    {
        var groups = schedule.DeadlineAgenda();
        var showAll = ShowAllDeadlineDates.IsChecked == true;
        var overdue = groups.Where(group => group.Key < today).ToArray();
        var upcoming = groups.Where(group => group.Key >= today && (showAll || group.Key.DayNumber - today.DayNumber <= 7)).ToArray();
        var overdueCount = overdue.Sum(group => group.Count());
        var upcomingCount = upcoming.Sum(group => group.Count());
        var count = groups.Sum(group => group.Count());
        var later = count - overdueCount - upcomingCount;
        RangeTitle.Text = later > 0 ? $"{count} 项待办 · {later} 项在 7 天后" : $"{count} 项待办";
        DeadlineRangeTitle.Text = showAll ? "全部截止日期" : "今天和未来 7 天";
        OverdueExpander.Visibility = overdueCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        OverdueExpander.Header = $"已逾期 · {overdueCount} 项";
        OverdueGroups.Children.Clear();
        foreach (var group in overdue) OverdueGroups.Children.Add(DeadlineGroup(group, today));
        DeadlineGroups.Children.Clear();
        foreach (var group in upcoming) DeadlineGroups.Children.Add(DeadlineGroup(group, today));
        DeadlineEmptyText.Visibility = upcomingCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeadlineEmptyText.Text = count == 0 ? "暂无有截止日期的待办。双击空白处可新建。"
            : showAll ? "暂无今天或之后截止的待办。" : "今天和未来 7 天暂无截止待办。";
    }

    private Border DeadlineGroup(IGrouping<DateOnly, TodoItem> group, DateOnly today)
    {
        var day = group.Key.ToDateTime(TimeOnly.MinValue);
        var heading = new DockPanel { Background = group.Key == today ? Ui.ThemeBrush("TodaySurface") : Ui.ThemeBrush("SubtleSurface") };
        var label = Ui.Text($"{day:yyyy年M月d日}  {CalendarDates.Day(day)}", 14, bold: true);
        label.Margin = new(13, 8, 13, 8);
        if (group.Key == today)
        {
            var status = Ui.Text("今天", 12, bold: true);
            status.Foreground = Ui.ThemeBrush("Accent");
            status.Margin = new(0, 0, 13, 0);
            status.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(status, Dock.Right);
            heading.Children.Add(status);
        }
        heading.Children.Add(label);
        heading.ToolTip = "双击新建该日的截止待办";
        Ui.OnBackgroundDoubleClick(heading, _ => AddDeadline(day));

        var rows = new StackPanel();
        rows.Children.Add(heading);
        foreach (var todo in group) rows.Children.Add(DeadlineRow(todo));
        return new Border { Child = rows, BorderBrush = Ui.ThemeBrush("Line"),
            BorderThickness = new(1), CornerRadius = new(8), Margin = new(0, 0, 0, 12) };
    }

    private Border DeadlineRow(TodoItem todo)
    {
        var row = new DockPanel { Margin = new(8, 1, 8, 1) };
        row.Children.Add(TodoCompletion(todo));
        var move = new Button { Content = "改截止日期", Padding = new(8, 3, 8, 3), MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.ThemeBrush("Accent"), Style = (Style)FindResource("QuietButton") };
        AutomationProperties.SetName(move, $"改截止日期：{todo.Title}");
        move.Click += (_, _) =>
        {
            // Save pending detail edits first and reschedule the current copy, not the snapshot drawn in this row.
            if (!FlushDetail("无法改期") || schedule.Find(todo.Id) is not { } current) return;
            Editors.RescheduleDeadline(this, current, updated => Save(() => schedule.Save(updated), "截止日期已更新。"));
        };
        DockPanel.SetDock(move, Dock.Right);
        row.Children.Add(move);
        var caption = new DockPanel();
        if (TodoPalette.For(todo) is { } color)
        {
            var dot = Ui.ColorDot(color);
            dot.Margin = new(0, 0, 8, 0);
            caption.Children.Add(dot);
        }
        var title = Ui.Text(todo.Title, 14);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        caption.Children.Add(title);
        var edit = new Button { Content = caption, Padding = new(5, 5, 5, 5), MinHeight = 36, ToolTip = todo.Title,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("QuietButton") };
        AutomationProperties.SetName(edit, todo.Title);
        edit.Click += (_, _) => ShowDetail(todo.Id);
        row.Children.Add(edit);
        return new Border { Child = row, BorderBrush = Ui.ThemeBrush("GridLine"), BorderThickness = new(0, 1, 0, 0) };
    }
}
