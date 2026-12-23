using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

// A small reminder window near the tray. Every reminder in it has its own postpone button; the window keeps the
// remaining reminders when one of them is postponed, drops rows whose reminder is no longer relevant (completed,
// deleted, rescheduled or undone) and closes itself when nothing is left. It never takes the foreground.
internal sealed class ReminderToast : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Action<IEnumerable<string>> snooze;
    private readonly Func<IEnumerable<string>> pendingKeys;
    private readonly Dictionary<string, DockPanel> rows = [];
    private readonly StackPanel list = new();
    private readonly Border surface;
    private readonly TextBlock heading;
    private bool closing;

    private ReminderToast(PendingReminder[] entries, Action<IEnumerable<string>> snooze, Func<IEnumerable<string>> pendingKeys, Action open)
    {
        this.snooze = snooze;
        this.pendingKeys = pendingKeys;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.Height;
        Width = 340;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("AppFont");
        // Never taller than the work area allows, so the buttons at the bottom always stay reachable.
        MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 80);
        surface = new Border { Background = Ui.ThemeBrush("Surface"), BorderBrush = Ui.ThemeBrush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12) };
        var layout = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var all = new Button { Content = "全部 10 分钟后提醒", Style = (Style)FindResource("PrimaryButton"), MinHeight = 30, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 10, 6, 0) };
        all.Click += (_, _) => { snooze(rows.Keys.ToArray()); Close(); };
        var dismiss = new Button { Content = "关闭", Style = (Style)FindResource("QuietButton"), MinHeight = 30, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 10, 0, 0) };
        dismiss.Click += (_, _) => Close();
        actions.Children.Add(all);
        actions.Children.Add(dismiss);
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var content = new StackPanel();
        heading = Ui.Text("", 12, bold: true);
        heading.Foreground = Ui.ThemeBrush("Accent");
        content.Children.Add(heading);
        list.Cursor = Cursors.Hand;
        list.MouseLeftButtonUp += (_, args) =>
        {
            // Clicking the text opens the main window; the buttons handle their own clicks.
            if (args.OriginalSource is ButtonBase) return;
            open();
            Close();
        };
        content.Children.Add(list);
        layout.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(60, MaxHeight - 110) });
        surface.Child = layout;
        Content = surface;
        foreach (var entry in entries) AddRow(entry);
        UpdateHeading();
        var work = SystemParameters.WorkArea;
        Left = work.Right - Width - 14;
        Top = work.Bottom - 180;
        // Sit just above the taskbar once the final height is known.
        SizeChanged += (_, _) => Top = Math.Max(work.Top, work.Bottom - ActualHeight - 12);
        refresh.Tick += (_, _) => Reconcile();
        Loaded += (_, _) => { refresh.Start(); Reconcile(); };
        Closing += (_, _) => { closing = true; refresh.Stop(); };
    }

    private void AddRow(PendingReminder entry)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var later = new Button { Content = "10 分钟后", Style = (Style)FindResource("QuietButton"), MinHeight = 26, Padding = new Thickness(8, 1, 8, 1), FontSize = 12, Foreground = Ui.ThemeBrush("Accent"), ToolTip = "只推迟这一条提醒" };
        System.Windows.Automation.AutomationProperties.SetName(later, $"10 分钟后提醒：{entry.Text}");
        later.Click += (_, _) => snooze([entry.Key]);
        DockPanel.SetDock(later, Dock.Right);
        row.Children.Add(later);
        var text = Ui.Text(entry.Text, 13);
        text.TextWrapping = TextWrapping.Wrap;
        row.Children.Add(text);
        rows[entry.Key] = row;
        list.Children.Add(row);
    }

    private void UpdateHeading()
    {
        heading.Text = rows.Count switch { 0 => "日程提醒", 1 => "日程提醒", _ => $"{rows.Count} 项日程提醒" };
    }

    // Rows whose reminder is postponed or no longer relevant disappear; the window closes when none remains.
    private void Reconcile()
    {
        if (closing || !IsVisible) return;
        var pending = pendingKeys().ToHashSet();
        foreach (var key in rows.Keys.ToArray())
            if (!pending.Contains(key))
            {
                list.Children.Remove(rows[key]);
                rows.Remove(key);
            }
        UpdateHeading();
        if (rows.Count == 0) Close();
    }

    internal static void Show(string title, PendingReminder[] entries, Action<IEnumerable<string>> snooze, Func<IEnumerable<string>> pendingKeys, Action open) =>
        new ReminderToast(entries, snooze, pendingKeys, open).Show();
}
