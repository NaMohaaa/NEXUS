using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Integration;

namespace Nexus.App.Services;

/// <summary>Keeps the fire on the desktop as the settings want it. While it is switched off there is nothing.</summary>
internal sealed class DesktopFire : IDisposable
{
    private readonly AppHost _host;
    private DesktopFlame? _flame;

    public DesktopFire(AppHost host)
    {
        _host = host;
        _host.Settings.Changed += OnSettingsChanged;
        _host.AppearanceChanged += Apply;
        Apply();
    }

    public void Dispose()
    {
        _host.Settings.Changed -= OnSettingsChanged;
        _host.AppearanceChanged -= Apply;
        PutOut();
    }

    private void OnSettingsChanged(object? sender, NexusSettings settings) => _host.OnUi(Apply);

    private void Apply()
    {
        if (_host.IsQuitting) return;
        var s = _host.Settings.Current;
        // NaRa as the desktop fills the same place, and only one window can be the lowest.
        if (!s.FlameOnDesktop || s.DesktopMode == DesktopMode.Replace) PutOut();
        else if (_flame is null) Light(s);
        else _flame.Set(_host.Animate, s.FlameFollowsPc);
    }

    private void Light(NexusSettings s)
    {
        _flame = new DesktopFlame(Controls.Flame.Film, s.FlameSpot, _host.Animate, s.FlameFollowsPc)
        {
            Menu = [new("open", L.T("Open NaRa"), IsDefault: true), new("search", L.T("Quick search")), new("", "", IsSeparator: true), new("hide", L.T("Hide this fire"))],
        };
        // From the thread of the fire.
        _flame.Clicked += () => _host.OnUi(_host.ShowMain);
        _flame.Moved += spot => _host.Settings.Update(x => x with { FlameSpot = spot });
        _flame.MenuInvoked += id => _host.OnUi(() =>
        {
            switch (id)
            {
                case "open": _host.ShowMain(); break;
                case "search": _host.ShowQuickSearch(); break;
                case "hide": _host.Settings.Update(x => x with { FlameOnDesktop = false }); break;
            }
        });
    }

    private void PutOut()
    {
        _flame?.Dispose();
        _flame = null;
    }
}
