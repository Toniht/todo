using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace PersonalPlanner;

public partial class App : Application
{
    private SqliteStore? store;
    private ScheduleService? schedule;
    private MainWindow? main;
    private WidgetWindow? widget;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private ReminderQueue? reminderQueue;
    private InboxHotkey? inboxHotkey;
    private DispatcherTimer? reminders;
    private Mutex? instance;
    private bool ownsInstance;
    private bool exiting;
    private DateTime displayDate = DateTime.Today;
    internal PlannerAppearance? Appearance { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var culture = CultureInfo.GetCultureInfo("zh-CN");
        CultureInfo.CurrentCulture = culture;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
        try
        {
            var directory = ResolveDataDirectory(e.Args);
            var directoryKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
            instance = new Mutex(true, $@"Local\PersonalPlanner-{directoryKey}", out ownsInstance);
            if (!ownsInstance)
            {
                MessageBox.Show("日程应用已在运行，可以从任务栏通知区域打开。", "个人日程", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            store = new SqliteStore(Path.Combine(directory, "planner.db"));
            schedule = new ScheduleService(store);
            Appearance = new PlannerAppearance(Resources);
            Appearance.Refresh();
            SystemEvents.UserPreferenceChanged += SystemAppearanceChanged;
            SystemParameters.StaticPropertyChanged += SystemParametersChanged;
            reminderQueue = new ReminderQueue(schedule, TimeProvider.System);
            main = new MainWindow(schedule, ToggleWidget, ShowSettings);
            MainWindow = main;
            main.Closing += (_, args) =>
            {
                if (exiting) return;
                args.Cancel = true;
                main.Hide();
            };
            CreateTray();
            main.Show();
            if (PresentationSource.FromVisual(main) is HwndSource source)
            {
                inboxHotkey = new InboxHotkey(source, CaptureInbox);
                if (!inboxHotkey.TrySet(schedule.Settings.QuickCaptureShortcut))
                    main.SetStatus("快速记录快捷键已被占用，可以在设置中更换。");
            }
            if (schedule.Settings.WidgetVisible) ShowWidget();

            reminders = new DispatcherTimer { Interval = ReminderQueue.CheckInterval };
            reminders.Tick += (_, _) => CheckReminders();
            reminders.Start();
            SystemEvents.PowerModeChanged += PowerModeChanged;
            schedule.Changed += CheckReminders;
            CheckReminders();
        }
        catch (Exception error)
        {
            MessageBox.Show($"无法启动个人日程。\n\n{error.Message}", "个人日程", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string ResolveDataDirectory(string[] args)
    {
        var index = Array.IndexOf(args, "--data-dir");
        if (index >= 0)
        {
            if (index + 1 >= args.Length) throw new ArgumentException("--data-dir 需要指定一个目录。");
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[index + 1]));
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PersonalPlanner");
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开个人日程", null, (_, _) => ShowMain());
        menu.Items.Add("快速记录到收件箱", null, (_, _) => CaptureInbox());
        menu.Items.Add("显示 / 隐藏桌面日历", null, (_, _) => ToggleWidget());
        menu.Items.Add("桌面日历设置…", null, (_, _) => ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        using var stream = GetResourceStream(new Uri("/Assets/TonihtTodo.ico", UriKind.Relative))!.Stream;
        using var icon = new System.Drawing.Icon(stream, 32, 32);
        trayIcon = (System.Drawing.Icon)icon.Clone();
        tray = new Forms.NotifyIcon { Text = "个人日程", Icon = trayIcon, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowMain();
        tray.BalloonTipClicked += (_, _) => ShowMain();
    }

    private void ShowMain()
    {
        if (main is null) return;
        main.Show();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
    }

    private void CaptureInbox()
    {
        if (exiting || main is null || Windows.OfType<Window>().Any(window => window.IsVisible && window != main && window != widget)) return;
        var owner = main.IsActive && main.WindowState != WindowState.Minimized ? (Window?)main : widget?.IsActive == true ? widget : null;
        main.CaptureInbox(owner);
    }

    private Window? WidgetEditorOwner() => main?.IsVisible == true && main.WindowState != WindowState.Minimized ? main : widget;

    private void ToggleWidget()
    {
        if (widget?.IsVisible == true) HideWidget();
        else ShowWidgetWithPreference();
    }

    private void ShowWidgetWithPreference()
    {
        if (!Ui.TryAction(() => schedule!.SavePreferences(schedule.Settings with { WidgetVisible = true }))) return;
        ShowWidget();
    }

    private void ShowWidget()
    {
        widget ??= new WidgetWindow(schedule!, HideWidget, ShowSettings, (day, key) =>
        {
            ShowMain();
            main!.OpenDate(day, key);
        }, id =>
        {
            ShowMain();
            main!.OpenTodo(id);
        }, day => main!.AddTodo(day, WidgetEditorOwner()), () => main!.CaptureMyDay(WidgetEditorOwner()));
        widget.ApplyPreferences();
        widget.Show();
    }

    private void HideWidget()
    {
        if (widget is null) return;
        if (!Ui.TryAction(() => widget.SaveGeometry(visible: false))) return;
        widget.Hide();
    }

    private void ShowSettings()
    {
        if (schedule is null) return;
        var owner = widget?.IsActive == true ? (Window?)widget : main?.IsVisible == true ? main : widget?.IsVisible == true ? widget : null;
        var updated = Editors.Settings(owner, schedule.Settings, value => widget?.PreviewOpacity(value));
        if (updated is not null)
        {
            var previous = schedule.Settings;
            if (updated.QuickCaptureShortcut != previous.QuickCaptureShortcut && inboxHotkey?.TrySet(updated.QuickCaptureShortcut) != true)
            {
                MessageBox.Show("此快捷键不可用，请在设置中选择另一组。", "快速记录", MessageBoxButton.OK, MessageBoxImage.Information);
                updated = updated with { QuickCaptureShortcut = previous.QuickCaptureShortcut };
            }
            if (!Ui.TryAction(() => schedule.SavePreferences(updated with
            {
                WidgetX = previous.WidgetX,
                WidgetY = previous.WidgetY,
                WidgetWidth = previous.WidgetWidth,
                WidgetHeight = previous.WidgetHeight,
                WidgetMode = previous.WidgetMode,
                WidgetVisible = previous.WidgetVisible
            }), owner)) inboxHotkey?.TrySet(previous.QuickCaptureShortcut);
        }
        widget?.ApplyPreferences();
    }

    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && !Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(CheckReminders);
    }

    private void SystemAppearanceChanged(object sender, UserPreferenceChangedEventArgs e) => RefreshSystemAppearance();

    private void SystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast)) RefreshSystemAppearance();
    }

    private void RefreshSystemAppearance()
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (Appearance?.Refresh() != true) return;
            main?.RefreshAppearance();
            widget?.RefreshAppearance();
        });
    }

    private void CheckReminders()
    {
        if (reminderQueue is null || tray is null || exiting) return;
        var now = DateTime.Now;
        if (now.Date != displayDate)
        {
            var previousDate = displayDate;
            displayDate = now.Date;
            main?.OnDateChanged(previousDate, displayDate);
            widget?.OnDateChanged(previousDate, displayDate);
        }
        main?.UpdateCurrentTime(now);
        try
        {
            reminderQueue.Check(now, (title, text, entries) => Ui.TryAction(() =>
                ReminderToast.Show(title, entries,
                    keys => { schedule!.Snooze(keys, DateTime.Now.AddMinutes(10)); reminderQueue.Forget(keys); },
                    () => schedule!.PendingReminderKeys(DateTime.Now), ShowMain), main));
        }
        catch (IOException error)
        {
            main?.SetStatus($"无法记录提醒状态。{error.Message}");
        }
    }

    private void ExitApp()
    {
        if (widget?.IsVisible == true && !Ui.TryAction(() => widget.SaveGeometry(visible: true))) return;
        // Unsaved detail edits block quitting until they are fixed; the main window is brought forward with the reason.
        if (main?.FlushDetail() == false)
        {
            ShowMain();
            return;
        }
        exiting = true;
        widget?.AllowClose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
        SystemEvents.UserPreferenceChanged -= SystemAppearanceChanged;
        inboxHotkey?.Dispose();
        if (reminders is not null)
        {
            reminders.Stop();
            SystemEvents.PowerModeChanged -= PowerModeChanged;
        }
        if (tray is not null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        trayIcon?.Dispose();
        store?.Dispose();
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
