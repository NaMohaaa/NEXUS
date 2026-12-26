using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Nexus.App.Services;
using Nexus.Core.Model;

namespace Nexus.App.Controls;

/// <summary>The picture of NaRa. It burns only while it can be seen and animations are wanted, so it costs nothing in the tray.</summary>
public sealed partial class Flame : Grid
{
    private readonly AppHost _host = AppHost.Current;
    private readonly BitmapImage _fire = new() { AutoPlay = false };
    private XamlRoot? _root;
    private bool _opened;

    public Flame()
    {
        _fire.ImageOpened += (_, _) => { _opened = true; Sync(); };
        _fire.UriSource = new Uri("ms-appx:///Assets/nara.gif");
        var image = new Image { Source = _fire };
        AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
        Children.Add(image);
        SizeChanged += (_, e) => CornerRadius = new CornerRadius(e.NewSize.Width * 0.23);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_root is not null) return;
        _root = XamlRoot;
        _root.Changed += OnRootChanged;
        _host.Settings.Changed += OnSettingsChanged;
        _host.AppearanceChanged += Sync;
        Sync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_root is null) return;
        _root.Changed -= OnRootChanged;
        _host.Settings.Changed -= OnSettingsChanged;
        _host.AppearanceChanged -= Sync;
        _root = null;
        Sync();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Sync();
    private void OnSettingsChanged(object? sender, NexusSettings settings) => _host.OnUi(Sync);

    private void Sync()
    {
        if (!_opened) return;
        var burn = _root is { IsHostVisible: true } && _host.Animate;
        if (burn == _fire.IsPlaying) return;
        if (burn) _fire.Play();
        else _fire.Stop();
    }
}
