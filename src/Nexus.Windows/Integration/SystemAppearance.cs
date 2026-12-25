using Microsoft.Win32;
using Nexus.Core;
using global::Windows.UI.ViewManagement;
using static Nexus.Windows.Integration.WindowInterop;

namespace Nexus.Windows.Integration;

/// <summary>What the user chose under Settings > Personalisation > Colours.</summary>
public static class SystemAppearance
{
    private const string DefaultAccent = "#0078D4";

    /// <summary>"#RRGGBB"</summary>
    public static string AccentHex()
    {
        try
        {
            var colour = new UISettings().GetColorValue(UIColorType.Accent);
            return $"#{colour.R:X2}{colour.G:X2}{colour.B:X2}";
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read the accent colour", ex);
            return DefaultAccent;
        }
    }

    public static bool AppsUseDarkTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    /// <summary>Settings > Accessibility > Contrast themes.</summary>
    public static unsafe bool IsHighContrast()
    {
        var info = new HIGHCONTRAST { Size = (uint)sizeof(HIGHCONTRAST) };
        return SystemParametersInfoW(SPI_GETHIGHCONTRAST, info.Size, &info, 0) && (info.Flags & HCF_HIGHCONTRASTON) != 0;
    }

    /// <summary>Settings > Accessibility > Visual effects > Animation effects.</summary>
    public static unsafe bool AnimationsEnabled()
    {
        var on = 1;
        return !SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &on, 0) || on != 0;
    }
}
