using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Integration;
using Windows.UI;

namespace Nexus.App.Theming;

/// <summary>Accent colour, light/dark and backdrop, applied live without restarting or re-creating windows.</summary>
public static class Theme
{
    /// <summary>NaRa's own colour.</summary>
    public const string FirePurple = "#A855F7";

    public static readonly IReadOnlyList<(string Name, string Hex)> Presets =
    [
        ("Blue", "#5B8CFF"), ("Cyan", "#22B8DB"), ("Mint", "#2FBF93"), ("Lime", "#8DB83A"),
        ("Amber", "#E9A23B"), ("Coral", "#F2705C"), ("Rose", "#E86AA6"), ("Violet", "#9A7BF5"), ("Graphite", "#8D97A8"),
    ];

    // Built-in brushes that controls such as ToggleSwitch, Slider and the accent button share.
    private static readonly string[] FillBrushes = ["AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush"];
    private static readonly string[] TextBrushes = ["AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush", "AccentTextFillColorTertiaryBrush"];

    private static readonly Dictionary<string, SolidColorBrush> LabelBrushes = [];

    // How bright the panels of the light theme are, and how bright its sidebar is, where nothing lies over Mica. Labels stand on both.
    private const double LightPanel = 0.93, LightSidebar = 0.70;

    private static ElementTheme _shown = ElementTheme.Dark;

    public static ElementTheme ToElementTheme(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => ElementTheme.Light,
        ThemeMode.System => SystemAppearance.AppsUseDarkTheme() ? ElementTheme.Dark : ElementTheme.Light,
        _ => ElementTheme.Dark,
    };

    public static Color ParseHex(string? hex, Color fallback)
    {
        if (hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return fallback;
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color ResolveAccent(NexusSettings settings)
    {
        var blue = Color.FromArgb(255, 0x5B, 0x8C, 0xFF);
        return ParseHex(settings.Accent == "system" ? SystemAppearance.AccentHex() : settings.Accent, blue);
    }

    public static void ApplyAccent(Color accent)
    {
        var res = Application.Current.Resources;
        // Dark surfaces need a lighter accent for text, light surfaces a darker one.
        var onDark = EnsureContrast(accent, dark: true);
        var onLight = EnsureContrast(accent, dark: false);

        res["SystemAccentColor"] = accent;
        res["SystemAccentColorLight1"] = Mix(accent, 255, 0.15);
        res["SystemAccentColorLight2"] = Mix(accent, 255, 0.28);
        res["SystemAccentColorLight3"] = Mix(accent, 255, 0.5);
        res["SystemAccentColorDark1"] = Mix(accent, 0, 0.12);
        res["SystemAccentColorDark2"] = Mix(accent, 0, 0.25);
        res["SystemAccentColorDark3"] = Mix(accent, 0, 0.4);

        foreach (var (key, dictionary) in ThemeDictionaries(res))
        {
            var dark = key != "Light";
            if (key == "HighContrast") continue;
            Paint(dictionary, "NxAccentBrush", accent);
            Paint(dictionary, "NxAccentTextBrush", dark ? onDark : onLight);
            Paint(dictionary, "NxAccentSoftBrush", accent with { A = dark ? (byte)0x33 : (byte)0x2B });
            Paint(dictionary, "NxOnAccentBrush", OnAccent(accent));

            for (var i = 0; i < FillBrushes.Length; i++) Paint(dictionary, FillBrushes[i], accent with { A = (byte)(255 - i * 26) });
            foreach (var name in TextBrushes) Paint(dictionary, name, dark ? onDark : onLight);
            Paint(dictionary, "TextOnAccentFillColorPrimaryBrush", OnAccent(accent));
            Paint(dictionary, "TextOnAccentFillColorSecondaryBrush", OnAccent(accent) with { A = 0xC8 });
        }
    }

    /// <summary>The colours the user chose for headings and the sidebar, or the ones of the theme. A contrast theme keeps its own.</summary>
    public static void ApplyLabels(NexusSettings settings)
    {
        foreach (var (key, dictionary) in ThemeDictionaries(Application.Current.Resources))
        {
            if (key == "HighContrast") continue;
            Label("NxHeadingBrush", settings.HeadingColor, "NxTextBrush");
            Label("NxSidebarBrush", settings.SidebarColor, "NxTextMutedBrush");
            Label("NxSidebarActiveBrush", settings.SidebarColor, "NxTextBrush");

            void Label(string brush, string? hex, string standard)
            {
                if (!dictionary.TryGetValue(standard, out var value) || value is not SolidColorBrush own) return;
                Paint(dictionary, brush, hex is null ? own.Color : EnsureContrast(ParseHex(hex, own.Color), dark: key != "Light", LightSidebar));
            }
        }
    }

    /// <summary>One brush per colour, shared by every name that has it and repainted when the theme changes.</summary>
    public static SolidColorBrush LabelBrush(string hex)
    {
        if (!LabelBrushes.TryGetValue(hex, out var brush)) LabelBrushes[hex] = brush = new SolidColorBrush(LabelColor(hex));
        return brush;
    }

    private static Color LabelColor(string hex)
    {
        var standard = ((SolidColorBrush)Brush("NxTextBrush")).Color;
        return SystemAppearance.IsHighContrast() ? standard : EnsureContrast(ParseHex(hex, standard), _shown != ElementTheme.Light, LightSidebar);
    }

    public static Color OnAccent(Color accent) =>
        Luminance(accent) > 0.3 ? Color.FromArgb(255, 0x10, 0x13, 0x1A) : Color.FromArgb(255, 255, 255, 255);

    /// <summary>Mica came with Windows 11.</summary>
    public static bool HasMica => MicaController.IsSupported();

    /// <summary>Null when the window has to paint its own background, by choice or because this PC has no such material.</summary>
    public static SystemBackdrop? CreateBackdrop(BackdropMode mode) => mode switch
    {
        BackdropMode.Mica when HasMica => new MicaBackdrop { Kind = MicaKind.BaseAlt },
        BackdropMode.Acrylic when DesktopAcrylicController.IsSupported() => new DesktopAcrylicBackdrop(),
        _ => null,
    };

    public static void ApplyToWindow(Window window, NexusSettings settings)
    {
        if (window.Content is not FrameworkElement root) return;
        var theme = ToElementTheme(settings.Theme);
        root.RequestedTheme = _shown = theme;
        foreach (var (hex, brush) in LabelBrushes) brush.Color = LabelColor(hex);
        DressTitleBar(window, tries: 5);
    }

    /// <summary>
    /// Windows refuses this while it is drawing the title bar itself, as it does when it changes its own colours at that moment.
    /// Everything else must not fail along with it, and a moment later it works.
    /// </summary>
    private static void DressTitleBar(Window window, int tries)
    {
        try
        {
            ColorTitleBar(window.AppWindow.TitleBar);
        }
        catch (COMException ex)
        {
            if (tries <= 1)
            {
                Log.Warn($"The title bar keeps its colors: {ex.Message.Trim()}");
                return;
            }
            var again = window.DispatcherQueue.CreateTimer();
            again.Interval = TimeSpan.FromMilliseconds(200);
            again.IsRepeating = false;
            again.Tick += (_, _) => DressTitleBar(window, tries - 1);
            again.Start();
        }
    }

    private static void ColorTitleBar(AppWindowTitleBar bar)
    {
        bar.PreferredTheme = _shown == ElementTheme.Dark
            ? TitleBarTheme.Dark
            : TitleBarTheme.Light;
        // From the tokens, which know the contrast themes as well: the buttons lie on our background, not on a title bar of their own.
        var ink = ((SolidColorBrush)Brush("NxTextBrush")).Color;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Color.FromArgb(0, 0, 0, 0);
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = ink;
        bar.ButtonInactiveForegroundColor = ((SolidColorBrush)Brush("NxTextFaintBrush")).Color;
        bar.ButtonHoverBackgroundColor = ink with { A = 0x18 };
        bar.ButtonPressedBackgroundColor = ink with { A = 0x10 };
    }

    /// <summary>
    /// A brush for the theme NaRa shows. Application.Resources alone would answer for Windows' theme, not ours, and so does
    /// ActualTheme of an element that is not in a window yet.
    /// </summary>
    public static Brush Brush(string key)
    {
        var name = SystemAppearance.IsHighContrast() ? "HighContrast" : _shown == ElementTheme.Light ? "Light" : "Default";
        foreach (var (theme, dictionary) in ThemeDictionaries(Application.Current.Resources))
            if (theme == name && dictionary.TryGetValue(key, out var value) && value is Brush brush) return brush;
        return (Brush)Application.Current.Resources[key];
    }

    private static IEnumerable<(string Key, ResourceDictionary Dictionary)> ThemeDictionaries(ResourceDictionary root)
    {
        foreach (var (key, value) in root.ThemeDictionaries)
            if (key is string name && value is ResourceDictionary themed)
                yield return (name, themed);
        foreach (var merged in root.MergedDictionaries)
            foreach (var pair in ThemeDictionaries(merged))
                yield return pair;
    }

    private static void Paint(ResourceDictionary dictionary, string key, Color color)
    {
        // Mutating the shared brush instance repaints everything that uses it, immediately.
        if (dictionary.TryGetValue(key, out var value) && value is SolidColorBrush brush) brush.Color = color;
    }

    private static Color EnsureContrast(Color c, bool dark, double light = LightPanel)
    {
        for (var i = 0; i < 12; i++)
        {
            var l = Luminance(c);
            // 4.5:1 against the background of each theme.
            if (dark ? (l + 0.05) / (0.018 + 0.05) >= 4.5 : (light + 0.05) / (l + 0.05) >= 4.5) break;
            c = Mix(c, dark ? (byte)255 : (byte)0, 0.12);
        }
        return c;
    }

    private static Color Mix(Color c, byte toward, double amount) => Color.FromArgb(255,
        (byte)(c.R + (toward - c.R) * amount), (byte)(c.G + (toward - c.G) * amount), (byte)(c.B + (toward - c.B) * amount));

    private static double Luminance(Color c)
    {
        static double Channel(byte b) { var v = b / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }
}
