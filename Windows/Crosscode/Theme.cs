using Microsoft.Win32;

namespace Crosscode;

public enum Appearance
{
    System,
    Light,
    Dark
}

public static class Appearances
{
    public static readonly Appearance[] All = Enum.GetValues<Appearance>();

    public static string Label(this Appearance appearance)
    {
        return appearance == Appearance.System ? "Match System" : appearance.ToString();
    }
}

/// <summary>
/// The name of a color. What it looks like depends on the color scheme and on light or dark,
/// so views keep the name, and get the new color when the user changes one of those.
/// </summary>
public sealed record ThemeColor(string Name, double Opacity = 1)
{
    public ThemeColor WithOpacity(double opacity) => this with { Opacity = opacity };

    /// <summary>Example: "Ink" or "Ink 0.17"</summary>
    internal string ResourceKey => Opacity == 1 ? Name : FormattableString.Invariant($"{Name} {Opacity}");
}

/// <summary>
/// The colors and fonts of the app. The colors come from the color scheme that the user chose.
/// See ColorSchemes.cs for their values.
/// </summary>
public static class Theme
{
    public static readonly ThemeColor Window = new(nameof(Window));
    public static readonly ThemeColor Sidebar = new(nameof(Sidebar));
    /// <summary>The green of the app icon in most schemes. Only used very faintly, behind everything else.</summary>
    public static readonly ThemeColor Tint = new(nameof(Tint));
    public static readonly ThemeColor Raised = new(nameof(Raised));
    public static readonly ThemeColor Bubble = new(nameof(Bubble));
    public static readonly ThemeColor Hover = new(nameof(Hover));
    public static readonly ThemeColor Selected = new(nameof(Selected));
    public static readonly ThemeColor CodeBlock = new(nameof(CodeBlock));
    public static readonly ThemeColor Ink = new(nameof(Ink));
    public static readonly ThemeColor Soft = new(nameof(Soft));
    public static readonly ThemeColor Faint = new(nameof(Faint));
    public static readonly ThemeColor OnInk = new(nameof(OnInk));
    public static readonly ThemeColor Line = new(nameof(Line));
    public static readonly ThemeColor Border = new(nameof(Border));
    /// <summary>Lines of code that the user selected.</summary>
    public static readonly ThemeColor SelectedCode = new(nameof(SelectedCode));
    public static readonly ThemeColor Track = new(nameof(Track));
    public static readonly ThemeColor RaisedChoice = new(nameof(RaisedChoice));
    public static readonly ThemeColor SwitchOff = new(nameof(SwitchOff));
    public static readonly ThemeColor SwitchKnob = new(nameof(SwitchKnob));
    public static readonly ThemeColor Accent = new(nameof(Accent));
    public static readonly ThemeColor OnAccent = new(nameof(OnAccent));
    public static readonly ThemeColor Note = new(nameof(Note));
    public static readonly ThemeColor NoteLine = new(nameof(NoteLine));
    public static readonly ThemeColor AddedRow = new(nameof(AddedRow));
    public static readonly ThemeColor RemovedRow = new(nameof(RemovedRow));
    public static readonly ThemeColor Good = new(nameof(Good));
    public static readonly ThemeColor Bad = new(nameof(Bad));
    public static readonly ThemeColor LineNumber = new(nameof(LineNumber));
    public static readonly ThemeColor Keyword = new(nameof(Keyword));
    public static readonly ThemeColor String = new(nameof(String));
    public static readonly ThemeColor Function = new(nameof(Function));
    public static readonly ThemeColor FolderIcon = new(nameof(FolderIcon));
    public static readonly ThemeColor BlueIcon = new(nameof(BlueIcon));
    public static readonly ThemeColor TealIcon = new(nameof(TealIcon));
    public static readonly ThemeColor GreenIcon = new(nameof(GreenIcon));
    public static readonly ThemeColor YellowIcon = new(nameof(YellowIcon));
    public static readonly ThemeColor OrangeIcon = new(nameof(OrangeIcon));
    public static readonly ThemeColor RedIcon = new(nameof(RedIcon));
    public static readonly ThemeColor PinkIcon = new(nameof(PinkIcon));
    public static readonly ThemeColor PurpleIcon = new(nameof(PurpleIcon));
    public static readonly ThemeColor TerminalBlack = new(nameof(TerminalBlack));
    public static readonly ThemeColor TerminalWhite = new(nameof(TerminalWhite));
    public static readonly ThemeColor TerminalBrightWhite = new(nameof(TerminalBrightWhite));
    public static readonly ThemeColor Clear = new(nameof(Clear));
    /// <summary>The names of files that open with a click.</summary>
    public static readonly ThemeColor Link = BlueIcon;

    /// <summary>For the parts of the context meter, in this order.</summary>
    public static readonly ThemeColor[] MeterColors =
    [
        new("Meter1"), new("Meter2"), new("Meter3"), new("Meter4"), new("Meter5"), new("Meter6")
    ];

    /// <summary>The normal font of Windows 11, and the one of Windows 10 when that is missing.</summary>
    public static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

    /// <summary>JetBrains Mono when it is installed, or else the code font that comes with Windows.</summary>
    public static readonly FontFamily CodeFont = new(
        "JetBrains Mono, JetBrainsMono Nerd Font Mono, JetBrainsMono Nerd Font, Cascadia Mono, Consolas");

    private static ResourceDictionary? shownColors;
    /// <summary>See-through versions of colors that views have asked for.</summary>
    private static readonly HashSet<ThemeColor> SeeThroughColors = [];

    /// <summary>Drawn views, such as the terminal, listen to this. Other views change by themselves.</summary>
    public static event Action? Changed;

    public static bool IsDark { get; private set; }

    /// <summary>Uses the colors that the user chose, and keeps following the choice.</summary>
    public static void Start()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, _) => WindowThread.Post(ApplyIfNeeded);
        AppSettings.WhenChanged(nameof(AppSettings.Appearance), Apply);
        AppSettings.WhenChanged(nameof(AppSettings.ColorScheme), Apply);
    }

    /// <summary>For views that draw themselves. It never changes, so ask again after Changed.</summary>
    public static SolidColorBrush Brush(ThemeColor color)
    {
        return (SolidColorBrush)Application.Current.FindResource(ResourceKey(color));
    }

    public static Color ColorOf(ThemeColor color) => Brush(color).Color;

    /// <summary>The name under which WPF finds the brush for this color.</summary>
    public static string ResourceKey(ThemeColor color)
    {
        if (color.Opacity != 1 && SeeThroughColors.Add(color) && shownColors is not null)
        {
            shownColors[color.ResourceKey] = MakeSeeThrough(color, shownColors);
        }
        return color.ResourceKey;
    }

    private static void ApplyIfNeeded()
    {
        if (IsDark != ShouldBeDark())
        {
            Apply();
        }
    }

    private static void Apply()
    {
        IsDark = ShouldBeDark();
        ThemeColors colors = AppSettings.ColorScheme.Colors();
        var newColors = new ResourceDictionary();
        foreach (System.Reflection.PropertyInfo property in typeof(ThemeColors).GetProperties())
        {
            // Each color of a scheme is a property. Its name is also the name of the brush.
            if (property.GetValue(colors) is ColorPair pair)
            {
                newColors[property.Name] = MakeBrush(IsDark ? pair.Dark : pair.Light);
            }
        }
        newColors[nameof(Clear)] = Brushes.Transparent;
        foreach (ThemeColor color in SeeThroughColors)
        {
            newColors[color.ResourceKey] = MakeSeeThrough(color, newColors);
        }

        var dictionaries = Application.Current.Resources.MergedDictionaries;
        if (shownColors is not null)
        {
            dictionaries.Remove(shownColors);
        }
        dictionaries.Add(newColors);
        shownColors = newColors;
        Changed?.Invoke();
    }

    private static bool ShouldBeDark()
    {
        if (AppSettings.Appearance != Appearance.System)
        {
            return AppSettings.Appearance == Appearance.Dark;
        }
        const string settingsKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        // Windows leaves this out until the user has made a choice, and is light until then.
        return Registry.GetValue(settingsKey, "AppsUseLightTheme", 1) is 0;
    }

    private static SolidColorBrush MakeBrush(int hex)
    {
        byte red = (byte)((hex >> 16) & 0xFF);
        byte green = (byte)((hex >> 8) & 0xFF);
        byte blue = (byte)(hex & 0xFF);
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush MakeSeeThrough(ThemeColor color, ResourceDictionary colors)
    {
        Color solid = ((SolidColorBrush)colors[color.Name]).Color;
        var brush = new SolidColorBrush(Color.FromArgb((byte)(color.Opacity * 255), solid.R, solid.G, solid.B));
        brush.Freeze();
        return brush;
    }
}
