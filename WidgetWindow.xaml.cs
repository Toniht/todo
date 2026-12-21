using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PersonalPlanner;

public partial class WidgetWindow : Window
{
    private const int ExtendedStyle = -20;
    private const int TransparentStyle = 0x20;
    private readonly ScheduleService schedule;
    private readonly Action hide;
    private readonly Action settings;
    private readonly Action<DateTime, EntryKey?> open;
    private readonly Action<Guid> openTodo;
    private readonly Action<DateTime?> addTodo;
    private readonly Action addMyDay;
    private readonly DispatcherTimer geometryTimer;
    private DateTime date = DateTime.Today;
    private ViewMode dateView = ViewMode.Day;
    private WidgetView view;
    private double backgroundOpacity;
    private bool closing;

    internal WidgetWindow(ScheduleService schedule, Action hide, Action settings, Action<DateTime, EntryKey?> open,
        Action<Guid> openTodo, Action<DateTime?> addTodo, Action addMyDay)
    {
        InitializeComponent();
        this.schedule = schedule;
        this.hide = hide;
        this.settings = settings;
        this.open = open;
        this.openTodo = openTodo;
        this.addTodo = addTodo;
        this.addMyDay = addMyDay;
        view = schedule.Settings.WidgetMode ?? WidgetView.Today;
        geometryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        geometryTimer.Tick += (_, _) =>
        {
            geometryTimer.Stop();
            if (IsVisible) Ui.TryAction(() => SaveGeometry(visible: true), this);
        };
        RestoreGeometry();
        PreviewOpacity(schedule.Settings.WidgetOpacity);
        SourceInitialized += (_, _) => SetPassThrough(schedule.Settings.WidgetPassThrough);
        LocationChanged += (_, _) => QueueGeometry();
        SizeChanged += (_, _) => QueueGeometry();
        schedule.Changed += RefreshCalendar;
        RefreshCalendar();
    }

    internal void ApplyPreferences()
    {
        var preferences = schedule.Settings;
        Topmost = preferences.WidgetTopmost;
        PreviewOpacity(preferences.WidgetOpacity);
        SetPassThrough(preferences.WidgetPassThrough);
    }

    internal void PreviewOpacity(double opacity)
    {
        backgroundOpacity = Math.Clamp(opacity, .2, 1);
        var allowTransparency = !SystemParameters.HighContrast && (Application.Current as App)?.Appearance?.TransparencyEnabled != false;
        var shell = Ui.ThemeColor("WidgetBase");
        shell.A = allowTransparency ? (byte)Math.Round(backgroundOpacity * 255) : byte.MaxValue;
        WidgetSurface.Background = new SolidColorBrush(shell);
    }

    internal void RefreshAppearance()
    {
        PreviewOpacity(backgroundOpacity);
        RefreshCalendar();
    }

    internal void OnDateChanged(DateTime previousToday, DateTime today)
    {
        date = CalendarDates.FollowToday(date, previousToday, today, dateView);
        RefreshCalendar();
    }

    private void RefreshCalendar()
    {
        UpdateModeButtons();
        DateNavigation.Visibility = view is WidgetView.Week or WidgetView.Month ? Visibility.Visible : Visibility.Collapsed;
        RangeDetail.Visibility = view is WidgetView.Week or WidgetView.Month ? Visibility.Collapsed : Visibility.Visible;
        var today = DateTime.Today;
        switch (view)
        {
            case WidgetView.MyDay:
                var selected = schedule.MyDayTodos(DateOnly.FromDateTime(today));
                RangeText.Text = "我的一天";
                RangeDetail.Text = $"已完成 {selected.Count(todo => todo.Done)}/{selected.Length} 项";
                CalendarContent.Content = MyDayAgenda(selected, today);
                break;
            case WidgetView.Important:
                var important = schedule.ImportantTodos();
                RangeText.Text = "重要任务";
                RangeDetail.Text = $"{important.Length} 项未完成";
                CalendarContent.Content = ImportantAgenda(important);
                break;
            case WidgetView.Week:
                dateView = ViewMode.Week;
                var start = CalendarDates.Monday(date);
                RangeText.Text = $"{start:M/d} – {start.AddDays(6):M/d}";
                CalendarContent.Content = WeekCalendar(start, today);
                break;
            case WidgetView.Month:
                dateView = ViewMode.Month;
                RangeText.Text = $"{date:yyyy年M月}";
                CalendarContent.Content = MonthCalendar();
                break;
            default:
                RangeText.Text = "今日任务";
                RangeDetail.Text = $"{today:M月d日} · {CalendarDates.Day(today)}";
                CalendarContent.Content = TodayAgenda(today);
                break;
        }
    }

    private void UpdateModeButtons()
    {
        TodayToggle.IsChecked = view == WidgetView.Today;
        MyDayToggle.IsChecked = view == WidgetView.MyDay;
        ImportantToggle.IsChecked = view == WidgetView.Important;
        WeekToggle.IsChecked = view == WidgetView.Week;
        MonthToggle.IsChecked = view == WidgetView.Month;
    }

    internal void SaveGeometry(bool visible)
    {
        geometryTimer.Stop();
        schedule.SavePreferences(schedule.Settings with { WidgetVisible = visible, WidgetMode = view, WidgetX = Left, WidgetY = Top,
            WidgetWidth = Width, WidgetHeight = Height });
    }

    internal void AllowClose() => closing = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!closing)
        {
            e.Cancel = true;
            hide();
        }
        else
        {
            geometryTimer.Stop();
            schedule.Changed -= RefreshCalendar;
        }
        base.OnClosing(e);
    }

    private void RestoreGeometry()
    {
        var preferences = schedule.Settings;
        var work = SystemParameters.WorkArea;
        Width = Math.Clamp(preferences.WidgetWidth, MinWidth, Math.Max(MinWidth, work.Width));
        Height = Math.Clamp(preferences.WidgetHeight, MinHeight, Math.Max(MinHeight, work.Height));
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (preferences.WidgetX is double x && preferences.WidgetY is double y &&
            screen.Contains(new Point(x + 25, y + 16)))
        {
            Left = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width));
            Top = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height));
        }
        else
        {
            Left = work.Right - Width - 24;
            Top = work.Top + 48;
        }
    }

    private void QueueGeometry()
    {
        if (!IsVisible || closing) return;
        geometryTimer.Stop();
        geometryTimer.Start();
    }

    private UIElement MonthCalendar()
    {
        var (start, rows) = CalendarDates.MonthGrid(date);
        var entries = schedule.Entries(start, start.AddDays(rows * 7));
        var deadlines = schedule.Deadlines(start, start.AddDays(rows * 7));
        var grid = new Grid();
        grid.RowDefinitions.Add(new() { Height = new(25) });
        for (var row = 0; row < rows; row++) grid.RowDefinitions.Add(new());
        for (var column = 0; column < 7; column++)
        {
            grid.ColumnDefinitions.Add(new());
            var heading = Ui.Text(CalendarDates.Days[column], 11);
            heading.Foreground = Ui.ThemeBrush("WidgetMuted");
            heading.HorizontalAlignment = HorizontalAlignment.Center;
            heading.VerticalAlignment = VerticalAlignment.Center;
            Add(grid, new Border { Child = heading, Background = Ui.ThemeBrush("WidgetCard"), CornerRadius = new(5), Margin = new(1, 0, 1, 2) }, 0, column);
        }
        for (var cell = 0; cell < rows * 7; cell++)
        {
            var day = start.AddDays(cell);
            var todaysEntries = ForDay(entries, deadlines, day);
            Add(grid, MonthCell(day, todaysEntries, day.Month == date.Month), cell / 7 + 1, cell % 7);
        }
        return grid;
    }

    private Button MonthCell(DateTime day, WidgetItem[] entries, bool currentMonth)
    {
        var today = day == DateTime.Today;
        var layout = new DockPanel { LastChildFill = true, ClipToBounds = true };
        var header = Ui.Text(day.Day.ToString(), 13, bold: today);
        header.Foreground = Ui.ThemeBrush(today || currentMonth ? "WidgetInk" : "WidgetMuted");
        var dayHeading = new DockPanel();
        if (entries.Length > 1)
        {
            var more = Ui.Text($"+{entries.Length - 1}", 10);
            more.Foreground = Ui.ThemeBrush("WidgetMuted");
            DockPanel.SetDock(more, Dock.Right);
            dayHeading.Children.Add(more);
        }
        dayHeading.Children.Add(header);
        DockPanel.SetDock(dayHeading, Dock.Top);
        layout.Children.Add(dayHeading);
        if (entries.Length > 0)
        {
            var first = Ui.Text(entries[0].Title, 10);
            first.Foreground = Ui.ThemeBrush("WidgetMuted");
            first.TextTrimming = TextTrimming.CharacterEllipsis;
            var item = new DockPanel();
            if (entries[0].Color is { } color)
            {
                var dot = Ui.ColorDot(color, 6);
                dot.Margin = new(0, 0, 3, 0);
                item.Children.Add(dot);
            }
            item.Children.Add(first);
            layout.Children.Add(item);
        }
        var button = new Button { Content = layout, Style = (Style)FindResource("WidgetButton"), Margin = new(1),
            Background = Ui.ThemeBrush(today ? "WidgetSelection" : currentMonth ? "WidgetCard" : "WidgetControl"),
            BorderBrush = Ui.ThemeBrush(today ? "Accent" : "WidgetLine"),
            Padding = new(4, 2, 4, 2), MinHeight = 0, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = entries.Length > 0
                ? string.Join("\n", entries.Select(item => $"{item.When} {item.Title}").Append("双击新建待办"))
                : $"{day:M月d日} · 双击新建待办" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{day:M月d日}，{entries.Length} 项日程或截止任务");
        Ui.BindDateButton(button, () => open(day, null), () => addTodo(day));
        return button;
    }

    private static void Add(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private void SetMode(WidgetView mode)
    {
        if (view == mode || !Ui.TryAction(() => schedule.SavePreferences(schedule.Settings with { WidgetMode = mode }), this))
        {
            UpdateModeButtons();
            return;
        }
        view = mode;
        RefreshCalendar();
    }

    private void SetPassThrough(bool enabled)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var styles = GetWindowLong(handle, ExtendedStyle);
        SetWindowLong(handle, ExtendedStyle, enabled ? styles | TransparentStyle : styles & ~TransparentStyle);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Resize_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Width = Math.Clamp(Width + e.HorizontalChange, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
        Height = Math.Clamp(Height + e.VerticalChange, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
    }

    private void Shift(int direction)
    {
        date = view == WidgetView.Month ? date.AddMonths(direction) : date.AddDays(direction * 7);
        RefreshCalendar();
    }

    private void ShowToday_Click(object sender, RoutedEventArgs e) => SetMode(WidgetView.Today);
    private void MyDay_Click(object sender, RoutedEventArgs e) => SetMode(WidgetView.MyDay);
    private void Important_Click(object sender, RoutedEventArgs e) => SetMode(WidgetView.Important);
    private void Week_Click(object sender, RoutedEventArgs e) => SetMode(WidgetView.Week);
    private void Month_Click(object sender, RoutedEventArgs e) => SetMode(WidgetView.Month);
    private void Settings_Click(object sender, RoutedEventArgs e) => settings();
    private void Hide_Click(object sender, RoutedEventArgs e) => hide();
    private void Previous_Click(object sender, RoutedEventArgs e) => Shift(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => Shift(1);
    private void GoToToday_Click(object sender, RoutedEventArgs e) { date = DateTime.Today; RefreshCalendar(); }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);
}
