using Microsoft.UI.Xaml.Media.Imaging;

namespace Nexus.App.Services;

/// <summary>
/// The icons of the apps on the shelf of "Get apps". They come with NaRa: WinGet has none, and asking the makers' servers would tell
/// them who looks at the page. Made by tools/make-app-icons.cs.
/// </summary>
public static class StoreLogos
{
    private const int Side = 40;
    private static readonly Dictionary<string, BitmapImage?> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when there is none. On the UI thread.</summary>
    public static BitmapImage? Find(string id)
    {
        if (Known.TryGetValue(id, out var known)) return known;
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", "apps", id + ".png");
        return Known[id] = File.Exists(file) ? new BitmapImage(new Uri(file)) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = Side } : null;
    }
}
