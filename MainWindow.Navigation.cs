using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PersonalPlanner;

public partial class MainWindow
{
    // Folders start expanded; this set holds the ones the user has collapsed.
    private readonly HashSet<Guid> collapsedFolders = [];

    // ---- Navigation rendering ----

    private void RenderNavigation()
    {
        NavigationSections.Children.Clear();
        var state = schedule.State;
        var today = Today;
        var tasks = workspace == Workspace.Tasks;

        NavigationSections.Children.Add(CaptionRow("任务"));
        foreach (var smart in SmartLists.Ordered)
        {
            var count = state.Todos.Count(todo => SmartLists.Includes(smart, todo, today, false));
            NavigationSections.Children.Add(NavRow(SmartLists.Label(smart), SmartLists.Glyph(smart), null, count,
                tasks && scope.Smart == smart, () => ShowScope(TaskQuery.ForSmart(smart)), null));
        }
        NavigationSections.Children.Add(NavRow("收件箱", "\uE715", null, schedule.InboxTodos().Length, workspace == Workspace.Inbox,
            () => ShowWorkspace(Workspace.Inbox, "先记下任务，再决定什么时候做。"), null));
        NavigationSections.Children.Add(NavRow("我的一天", "\uE706", null, schedule.MyDayTodos(today).Count(todo => !todo.Done), workspace == Workspace.MyDay,
            () => ShowWorkspace(Workspace.MyDay, "从建议中挑选想在今天推进的任务。"), null));

        NavigationSections.Children.Add(NavRow("四象限", "\uE8A5", null, null, workspace == Workspace.Quadrants, () => ShowWorkspace(Workspace.Quadrants, "按重要和紧急查看任务。点击任务打开详情，把任务拖到另一格可以改变它的象限。"), null));
        NavigationSections.Children.Add(NavRow("看板", "\uE8A5", null, null, workspace == Workspace.Kanban, () => ShowWorkspace(Workspace.Kanban, "按阶段推进任务：待开始、进行中、已完成。拖动卡片到另一列改变阶段。"), null));
        NavigationSections.Children.Add(NavRow("时间轴", "\uE8A5", null, null, workspace == Workspace.Timeline, () => ShowWorkspace(Workspace.Timeline, "按日期查看一个清单范围内的执行时段、计划日期和截止日期。点击任务打开详情。"), null));
        NavigationSections.Children.Add(CaptionRow("清单",
            AddButton("＋清单", () => NewListFromNavigation(), "新建清单"),
            AddButton("＋文件夹", () => Organizers.NewFolder(this, schedule), "新建文件夹")));
        var folders = state.FolderItems;
        var lists = Organization.SortedLists(state);
        foreach (var folder in folders)
        {
            var expanded = !collapsedFolders.Contains(folder.Id);
            NavigationSections.Children.Add(FolderRow(folder, expanded));
            if (!expanded) continue;
            foreach (var list in lists.Where(list => list.FolderId == folder.Id))
                NavigationSections.Children.Add(ListRow(list, indent: 16));
        }
        foreach (var list in lists.Where(list => list.FolderId is null))
            NavigationSections.Children.Add(ListRow(list, indent: 0));
        if (!state.ListItems.Any())
        {
            var hint = Ui.Text("清单用来归类任务。点击右侧 + 新建，文件夹可以收纳多个清单。", 12);
            hint.Foreground = Ui.ThemeBrush("Muted");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new(12, 4, 8, 6);
            NavigationSections.Children.Add(hint);
        }

        NavigationSections.Children.Add(CaptionRow("标签", AddButton("＋标签", () => Organizers.NewTag(this, schedule), "新建标签")));
        foreach (var tag in state.TagItems)
        {
            var id = tag.Id;
            var row = NavRow(tag.Name, null, TodoPalette.Colors.FirstOrDefault(color => color.Key == tag.Color), state.Todos.Count(todo => todo.HasTag(id)),
                tasks && scope.TagId == id, () => ShowScope(TaskQuery.ForTag(id)), menu =>
                {
                    menu.Items.Add(Item("重命名或更改颜色…", () => Organizers.EditTag(this, schedule, tag)));
                    menu.Items.Add(Item("删除标签…", () => Organizers.DeleteTag(this, schedule, tag)));
                });
            NavigationSections.Children.Add(row);
        }
        if (!state.TagItems.Any())
        {
            var hint = Ui.Text("标签可以跨清单标记任务，例如「紧急」或「等人回复」。", 12);
            hint.Foreground = Ui.ThemeBrush("Muted");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new(12, 4, 8, 6);
            NavigationSections.Children.Add(hint);
        }

        NavigationSections.Children.Add(CaptionRow("日历"));
        var calendar = workspace == Workspace.Calendar;
        NavigationSections.Children.Add(NavRow("日视图", "\uE787", null, null, calendar && view == ViewMode.Day, () => ChangeView(ViewMode.Day), null));
        NavigationSections.Children.Add(NavRow("周视图", "\uE81E", null, null, calendar && view == ViewMode.Week, () => ChangeView(ViewMode.Week), null));
        NavigationSections.Children.Add(NavRow("月视图", "\uE80A", null, null, calendar && view == ViewMode.Month, () => ChangeView(ViewMode.Month), null));
        NavigationSections.Children.Add(NavRow("年视图", "\uE8A5", null, null, calendar && view == ViewMode.Year, () => ChangeView(ViewMode.Year), null));
        NavigationSections.Children.Add(NavRow("日程列表", "\uE8FD", null, null, calendar && view == ViewMode.Agenda, () => ChangeView(ViewMode.Agenda), null));
        var openDeadlines = state.Todos.Count(todo => !todo.Done && todo.Due is { } due && due.DayNumber - today.DayNumber <= 7);
        NavigationSections.Children.Add(NavRow("截止待办", "\uE9D5", null, openDeadlines, workspace == Workspace.Deadlines, () => ShowWorkspace(Workspace.Deadlines,
            "双击日期标题添加待办，点击任务标题在右侧编辑。"), null));
    }

    private void NewListFromNavigation()
    {
        if (Organizers.NewList(this, schedule) is { } created) ShowScope(TaskQuery.ForList(created.Id));
    }

    private static Border CaptionRow(string text, params Button[] actions)
    {
        var panel = new DockPanel { Margin = new(11, actions.Length == 0 ? 16 : 12, 4, 5) };
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(label);
        // Keep the caption readable even when a wider scrollbar leaves too little room for both actions.
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var action in actions) buttons.Children.Add(action);
        panel.Children.Add(buttons);
        return new Border { Child = panel, Background = Brushes.Transparent };
    }

    // Text labels keep the two add buttons next to "清单" distinguishable at a glance.
    private static Button AddButton(string text, Action action, string accessibleName)
    {
        var button = new Button { Content = text, Style = (Style)Application.Current.FindResource("NavAdd"), ToolTip = accessibleName, FontSize = 12, Padding = new(6, 2, 6, 2) };
        AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => action();
        return button;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    // A navigation row: glyph or colour dot on the left, name, optional count on the right, and an optional context menu.
    private static ToggleButton NavRow(string text, string? glyph, TaskColor? color, int? count, bool isChecked, Action open, Action<ContextMenu>? menu)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new() { Width = new(24) });
        content.ColumnDefinitions.Add(new());
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        if (glyph is not null)
        {
            var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("SymbolFont"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(icon);
        }
        else if (color is not null)
        {
            var dot = Ui.ColorDot(color, 10);
            dot.HorizontalAlignment = HorizontalAlignment.Left;
            dot.Margin = new(5, 0, 0, 0);
            content.Children.Add(dot);
        }
        var label = new TextBlock { Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(4, 0, 6, 0) };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        if (count is { } number)
        {
            var counter = new TextBlock { Text = number.ToString(), FontSize = 12, Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(counter, 2);
            content.Children.Add(counter);
        }
        var row = new ToggleButton { Style = (Style)Application.Current.FindResource("NavRow"), Content = content, IsChecked = isChecked };
        AutomationProperties.SetName(row, count is { } n ? $"{text}，{n} 项" : text);
        // Reacting to the checked state means a click, the keyboard and UI Automation all open the view the same way.
        row.Checked += (_, _) => open();
        row.Unchecked += (_, _) => open();
        if (menu is not null)
        {
            var context = new ContextMenu();
            menu(context);
            if (context.Items.Count > 0) row.ContextMenu = context;
        }
        return row;
    }

    private ToggleButton ListRow(TaskList list, double indent)
    {
        var id = list.Id;
        var color = TodoPalette.Colors.FirstOrDefault(item => item.Key == list.Color);
        ToggleButton row = null!;
        row = NavRow(list.Name, null, color, Organization.OpenCount(schedule.State.Todos, id), workspace == Workspace.Tasks && scope.ListId == id,
            () => ShowScope(TaskQuery.ForList(id)), menu =>
            {
                menu.Items.Add(Item("重命名或更改颜色…", () => Organizers.EditList(this, schedule, list)));
                menu.Items.Add(Item("移入文件夹…", () => Organizers.MoveListToFolder(this, schedule, list, row)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("删除清单…", () => Organizers.DeleteList(this, schedule, list)));
            });
        row.Margin = new(indent, 1, 0, 1);
        return row;
    }

    private Button FolderRow(ListFolder folder, bool expanded)
    {
        var content = new Grid();
        content.ColumnDefinitions.Add(new() { Width = new(24) });
        content.ColumnDefinitions.Add(new() { Width = new(20) });
        content.ColumnDefinitions.Add(new());
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var chevron = new TextBlock { Text = expanded ? "\uE70D" : "\uE76B", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 10,
            Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new(2, 0, 0, 0) };
        content.Children.Add(chevron);
        var icon = new TextBlock { Text = expanded ? "\uE838" : "\uE8B7", FontFamily = (FontFamily)FindResource("SymbolFont"), FontSize = 13,
            Foreground = Ui.ThemeBrush("Accent"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 6, 0) };
        Grid.SetColumn(icon, 1);
        content.Children.Add(icon);
        var label = new TextBlock { Text = folder.Name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 2);
        content.Children.Add(label);
        var count = schedule.State.ListItems.Count(list => list.FolderId == folder.Id);
        if (count > 0)
        {
            var counter = new TextBlock { Text = count.ToString(), FontSize = 12, Foreground = Ui.ThemeBrush("Muted"), VerticalAlignment = VerticalAlignment.Center };
            counter.Margin = new(6, 0, 0, 0);
            Grid.SetColumn(counter, 3);
            content.Children.Add(counter);
        }
        var row = new Button { Style = (Style)FindResource("NavFolder"), Content = content, ToolTip = expanded ? "收起文件夹" : "展开文件夹" };
        AutomationProperties.SetName(row, $"{(expanded ? "收起" : "展开")}文件夹 {folder.Name}");
        row.Click += (_, _) =>
        {
            if (!collapsedFolders.Add(folder.Id)) collapsedFolders.Remove(folder.Id);
            RenderNavigation();
        };
        row.ContextMenu = new ContextMenu();
        row.ContextMenu.Items.Add(Item("重命名文件夹…", () => Organizers.EditFolder(this, schedule, folder)));
        row.ContextMenu.Items.Add(Item("删除文件夹…", () => Organizers.DeleteFolder(this, schedule, folder)));
        return row;
    }
}
