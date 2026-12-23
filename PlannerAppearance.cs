using System.ComponentModel;
using System.Security;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace PersonalPlanner;

internal enum Appearance { Light, Dark, HighContrast }

public sealed class PlannerColors : INotifyPropertyChanged
{
    private ResourceDictionary palette = Load(Appearance.Light);
    public event PropertyChangedEventHandler? PropertyChanged;
    public Color this[string role] => (Color)palette[$"{role}Color"];

    internal void Update(ResourceDictionary colors)
    {
        palette = colors;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    internal static ResourceDictionary Load(Appearance appearance) => new()
    {
        Source = new Uri($"/PersonalPlanner;component/Palette.{appearance}.xaml", UriKind.Relative)
    };
}

internal sealed class PlannerAppearance
{
    private const string Personalization = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly PlannerColors colors;
    internal Appearance Current { get; private set; }
    internal bool TransparencyEnabled { get; private set; } = true;

    internal PlannerAppearance(ResourceDictionary resources)
    {
        colors = (PlannerColors)resources["PlannerColors"];
    }

    internal bool Refresh() => Apply(SystemParameters.HighContrast ? Appearance.HighContrast
        : ReadSetting("AppsUseLightTheme") == 0 ? Appearance.Dark : Appearance.Light, ReadSetting("EnableTransparency") != 0);

    internal bool Apply(Appearance appearance, bool transparency)
    {
        var allowTransparency = transparency && appearance != Appearance.HighContrast;
        var changed = Current != appearance || TransparencyEnabled != allowTransparency;
        if (!changed && appearance != Appearance.HighContrast) return false;

        if (Current != appearance || appearance == Appearance.HighContrast)
            colors.Update(appearance == Appearance.HighContrast ? ContrastPalette() : PlannerColors.Load(appearance));
        Current = appearance;
        TransparencyEnabled = allowTransparency;
        return true;
    }

    private static int ReadSetting(string name)
    {
        try { return Registry.GetValue(Personalization, name, 1) is int value ? value : 1; }
        catch (Exception error) when (error is IOException or SecurityException or UnauthorizedAccessException) { return 1; }
    }

    private static ResourceDictionary ContrastPalette()
    {
        var palette = new ResourceDictionary();
        void Set(Color color, params string[] roles)
        {
            foreach (var role in roles) palette.Add($"{role}Color", color);
        }
        Set(SystemColors.WindowColor, "Paper", "Navigation", "Surface", "SubtleSurface", "TodaySurface", "SoftAccent", "BlockSurface",
            "EventSurface", "WidgetBase", "WidgetCard", "WidgetControl", "WidgetSelection", "ChipSurface");
        Set(SystemColors.WindowTextColor, "Ink", "Muted", "WidgetInk", "WidgetMuted", "Line", "GridLine", "ControlLine", "WidgetLine", "Danger");
        Set(SystemColors.HighlightColor, "Accent", "FocusRing");
        Set(SystemColors.HighlightTextColor, "OnAccent");
        Set(Colors.Transparent, "Hover", "Pressed");
        return palette;
    }
}
