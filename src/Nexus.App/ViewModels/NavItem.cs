using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Nexus.App.ViewModels;

public enum ViewKind { Home, All, Favorites, Recent, Frequent, New, Hidden, Category, Collection, Settings, Store, Packs, Diary, Uninstall }

public readonly record struct ViewKey(ViewKind Kind, string? Id = null);

/// <summary>A sidebar row.</summary>
public sealed partial class NavItem(ViewKey key) : Observable
{
    private string _name = "";
    private string _glyph = "";
    private int _count;
    private bool _active;
    private Brush? _tint;

    public ViewKey Key { get; } = key;
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Glyph { get => _glyph; set => Set(ref _glyph, value); }
    public int Count { get => _count; set { if (Set(ref _count, value)) { Raise(nameof(CountText)); } } }
    public string CountText => _count > 0 ? _count.ToString() : "";
    public bool IsActive { get => _active; set => Set(ref _active, value); }
    /// <summary>Collections carry their own colour; everything else inherits the text colour.</summary>
    public Brush? Tint { get => _tint; set { if (Set(ref _tint, value)) { Raise(nameof(TintedVisibility)); Raise(nameof(PlainVisibility)); } } }
    public Visibility TintedVisibility => _tint is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility PlainVisibility => _tint is null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A collection on the home page, drawn as a folder with its first four icons.</summary>
public sealed partial class CollectionTile(string id) : Observable
{
    private string _name = "";
    private string _countText = "";
    private Brush? _tint;
    private IReadOnlyList<AppItem> _apps = [];

    public string Id { get; } = id;
    public string Name { get => _name; set => Set(ref _name, value); }
    public string CountText { get => _countText; set => Set(ref _countText, value); }
    public Brush? Tint { get => _tint; set => Set(ref _tint, value); }
    public IReadOnlyList<AppItem> Apps
    {
        get => _apps;
        set
        {
            if (_apps.SequenceEqual(value)) return;
            _apps = value;
            Raise(nameof(A)); Raise(nameof(B)); Raise(nameof(C)); Raise(nameof(D));
        }
    }
    public AppItem? A => At(0);
    public AppItem? B => At(1);
    public AppItem? C => At(2);
    public AppItem? D => At(3);
    private AppItem? At(int i) => i < _apps.Count ? _apps[i] : null;
}

/// <summary>One search result with the part of the name that matched.</summary>
public sealed record SearchResult(AppItem Item, IReadOnlyList<Core.TextRange> Matches);
