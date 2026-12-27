using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Windows.UI;

namespace Nexus.App.ViewModels;

/// <summary>One app as the UI shows it. One instance per app id for the life of the process, so bindings and icons are reused everywhere.</summary>
public sealed partial class AppItem : Observable
{
    public const string DragFormat = "NaRa.AppIds";
    private const int LaunchRingMs = 900;

    private readonly AppHost _host;
    private ImageSource? _icon;
    private ImageSource? _smallIcon;
    private string? _iconPath;
    private bool _iconRequested;
    private int _iconGeneration;
    private bool _isNew;
    private string _categoryName = "";
    private double _launchOpacity;
    private long _launchAsked = long.MinValue / 2;

    public AppItem(AppHost host, ResolvedApp app, string categoryName, bool isNew)
    {
        _host = host;
        App = app;
        _categoryName = categoryName;
        _isNew = isNew;
    }

    public ResolvedApp App { get; private set; }
    public string Id => App.Id;
    public string Name => App.Name;
    /// <summary>#RRGGBB, or null for the colour of the theme.</summary>
    public string? NameColor => App.User.NameColor;
    public bool IsFavorite => App.User.Favorite;
    public bool IsHidden => App.User.Hidden;
    public bool IsNew => _isNew;
    public string CategoryName => _categoryName;
    public string Publisher => App.Entry.Publisher ?? "";

    /// <summary>"Blackmagic Design · Creative": the line under a name in lists.</summary>
    public string Subtitle => Publisher.Length > 0 && !Publisher.Equals(Name, StringComparison.OrdinalIgnoreCase) ? L.T("{0} · {1}", Publisher, _categoryName) : _categoryName;

    public string LastUsed => App.User.LastLaunched is { } t ? RelativeTime(t, DateTimeOffset.Now) : "";
    public string Tooltip => App.Entry.Description is { Length: > 0 } d && !d.Equals(Name, StringComparison.OrdinalIgnoreCase) ? $"{Name}\n{d}" : Name;

    public Visibility FavoriteVisibility => IsFavorite ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NewVisibility => _isNew ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Asks for the icon first: most are in the cache, and then the letter is never needed.</summary>
    public bool HasMonogram { get { RequestIcon(); return _icon is null; } }
    public Visibility MonogramVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;
    public double Dim => IsHidden ? 0.55 : 1;
    /// <summary>Drives the ring around the icon right after a launch.</summary>
    public double LaunchOpacity { get => _launchOpacity; private set => Set(ref _launchOpacity, value); }

    public string Monogram => FirstLetter(Name);

    public static string FirstLetter(string name)
    {
        foreach (var c in name)
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        return "?";
    }

    public Brush MonogramBrush
    {
        get
        {
            uint hash = 2166136261;
            foreach (var c in Name) hash = (hash ^ c) * 16777619;
            return new SolidColorBrush(FromHue(hash % 360));
        }
    }

    public int IconSize => _host.TileIconSize;
    public ImageSource? Icon { get { RequestIcon(); return _icon; } }
    public ImageSource? SmallIcon { get { RequestIcon(); return _smallIcon; } }

    public void Update(ResolvedApp app, string categoryName, bool isNew)
    {
        var old = App;
        var iconChanged = old.User.IconPath != app.User.IconPath || old.Entry.IconPath != app.Entry.IconPath || old.Entry.IconIndex != app.Entry.IconIndex
                          || old.Entry.TargetPath != app.Entry.TargetPath || old.Entry.Version != app.Entry.Version;
        var changed = !old.Equals(app) || categoryName != _categoryName;
        App = app;
        _categoryName = categoryName;
        if (_isNew != isNew) { _isNew = isNew; Raise(nameof(IsNew)); Raise(nameof(NewVisibility)); }
        if (changed)
        {
            Raise(nameof(Name)); Raise(nameof(NameColor)); Raise(nameof(Subtitle)); Raise(nameof(Publisher)); Raise(nameof(CategoryName)); Raise(nameof(LastUsed));
            Raise(nameof(Tooltip)); Raise(nameof(IsFavorite)); Raise(nameof(FavoriteVisibility)); Raise(nameof(IsHidden)); Raise(nameof(Dim));
            Raise(nameof(Monogram)); Raise(nameof(MonogramBrush));
        }
        if (iconChanged) ReloadIcon();
    }

    /// <summary>True for the second half of a double-click where one click opens, and while Enter is held down: that is still one launch.</summary>
    public bool IsRepeatedLaunch()
    {
        var now = Environment.TickCount64;
        var repeated = now - _launchAsked < LaunchRingMs;
        _launchAsked = now;
        return repeated;
    }

    public async void ShowLaunching()
    {
        LaunchOpacity = 1;
        await Task.Delay(LaunchRingMs);
        LaunchOpacity = 0;
    }

    /// <summary>"Just now" does not stay true. Raising it also releases the listeners of tiles that are long gone.</summary>
    public void RefreshLastUsed() => Raise(nameof(LastUsed));

    /// <summary>Decode size follows the tile size setting; the file is the same.</summary>
    public void ReloadIcon()
    {
        _iconRequested = false;
        _iconGeneration++;
        _iconPath = null;
        Raise(nameof(IconSize)); Raise(nameof(Icon)); Raise(nameof(SmallIcon));
    }

    private void RequestIcon()
    {
        if (_iconRequested) return;
        _iconRequested = true;
        var custom = App.User.IconPath;
        if (_host.Icons.TryGetCached(App.Entry, custom) is { } cached) { SetIcon(cached, notify: false); return; }
        _ = LoadAsync(App.Entry, custom, _iconGeneration);
    }

    private async Task LoadAsync(AppEntry entry, string? custom, int generation)
    {
        try
        {
            var path = await _host.Icons.GetOrCreateAsync(entry, custom);
            if (path is not null) _host.OnUi(() => { if (generation == _iconGeneration && !_host.IsQuitting) SetIcon(path, notify: true); });
        }
        catch (Exception ex) { Log.Warn($"Icon for {entry.Name}", ex); }
    }

    private void SetIcon(string path, bool notify)
    {
        if (_iconPath == path) return;
        _iconPath = path;
        var uri = new Uri(path);
        _icon = new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = _host.TileIconSize };
        _smallIcon = new BitmapImage(uri) { DecodePixelType = DecodePixelType.Logical, DecodePixelWidth = 32 };
        if (!notify) { _host.Ui.TryEnqueue(() => { Raise(nameof(MonogramVisibility)); Raise(nameof(HasMonogram)); }); return; }
        Raise(nameof(Icon)); Raise(nameof(SmallIcon)); Raise(nameof(MonogramVisibility)); Raise(nameof(HasMonogram));
    }

    /// <summary>The file with its icon, once that is known.</summary>
    public string? IconFile => _iconPath;

    public static string RelativeTime(DateTimeOffset then, DateTimeOffset now)
    {
        var span = now - then;
        if (span.TotalMinutes < 1) return L.T("Just now");
        if (span.TotalMinutes < 60) return L.N((int)span.TotalMinutes, "{0} min ago", "{0} min ago");
        if (then.LocalDateTime.Date == now.LocalDateTime.Date) return L.T("Today, {0}", then.LocalDateTime.ToString("t"));
        if (then.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(-1)) return L.T("Yesterday, {0}", then.LocalDateTime.ToString("t"));
        // The clock is the user's, 12 or 24 hours. Words are in the language of NaRa, in the calendar that goes with it.
        return then.LocalDateTime.ToString(span.TotalDays < 7 ? "dddd" : "d MMM yyyy", L.Culture);
    }

    private static Color FromHue(uint hue)
    {
        // Fixed, muted saturation and lightness so monograms sit quietly next to real icons.
        const double s = 0.42, l = 0.46;
        double C(double n)
        {
            var k = (n + hue / 30.0) % 12;
            return l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        return Color.FromArgb(255, (byte)(C(0) * 255), (byte)(C(8) * 255), (byte)(C(4) * 255));
    }
}
