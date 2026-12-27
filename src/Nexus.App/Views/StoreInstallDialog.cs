using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Store;

namespace Nexus.App.Views;

/// <summary>
/// Stands before every installation: who made the apps, which version, on what terms. Only what was shown here is installed, and only
/// after "Install" was pressed.
/// </summary>
public sealed class StoreInstallDialog
{
    private const int AtOnce = 4;

    private readonly AppHost _host;
    private readonly IReadOnlyList<StoreItem> _items;
    private readonly UIElement? _extra;
    private readonly StackPanel _list = new() { Padding = new Thickness(16, 12, 16, 14), Spacing = 16 };
    private readonly ScrollViewer _scroller;
    private readonly StackPanel _panel;
    private readonly ContentDialog _dialog;

    private StoreInstallDialog(AppHost host, XamlRoot root, IReadOnlyList<StoreItem> items, UIElement? extra)
    {
        (_host, _items, _extra) = (host, items, extra);
        var wait = Dialogs.Text(L.T("Getting the details…"));
        wait.VerticalAlignment = VerticalAlignment.Center;
        _scroller = new ScrollViewer { Content = _list, MaxHeight = 340, IsTabStop = true };
        AutomationProperties.SetName(_scroller, L.T("Details"));
        _panel = new StackPanel
        {
            Width = 440,
            Spacing = 12,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { new ProgressRing { Width = 24, Height = 24, IsActive = true }, wait } } },
        };
        _dialog = Dialogs.Create(root, Title([.. items.Select(i => i.IsKnown ? i.Name : null)]), _panel, L.T("Install"));
        _dialog.IsPrimaryButtonEnabled = false;
    }

    /// <param name="extra">Something to add below the apps, once their details are there.</param>
    /// <returns>Whether something was put into the queue.</returns>
    public static async Task<bool> ShowAsync(AppHost host, XamlRoot root, IReadOnlyList<StoreItem> items, UIElement? extra = null)
    {
        if (items.Count == 0 || Dialogs.IsOpen) return false;
        // The setup of the update is going to close NaRa, and an installation with it.
        if (host.Updates.IsInstalling) { host.Updates.Show(); return false; }
        return await new StoreInstallDialog(host, root, items, extra).AskAsync();
    }

    private async Task<bool> AskAsync()
    {
        using var closed = new CancellationTokenSource();
        var shown = Dialogs.ShowAsync(_dialog);
        var loading = LoadAsync(closed.Token);
        var answer = await shown;
        closed.Cancel();
        var ready = await loading;
        if (answer != ContentDialogResult.Primary) return false;
        if (_host.Updates.IsInstalling) { _host.Updates.Show(); return false; }
        // With the terms that were shown. Should there be others by then, the installation stops and says so.
        foreach (var (item, details) in ready) _host.Downloads.Add(item.Id, NameOf(item, details), details.Terms);
        return ready.Count > 0;
    }

    private async Task<IReadOnlyList<(StoreItem Item, StoreDetails Details)>> LoadAsync(CancellationToken ct)
    {
        var details = new StoreDetails?[_items.Count];
        var unanswered = new bool[_items.Count];
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, _items.Count), new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = ct }, async (i, stop) =>
            {
                try { details[i] = await _host.Store.GetDetailsAsync(_items[i].Id, stop); }
                catch (Exception ex) when (ex is not OperationCanceledException) { unanswered[i] = true; Log.Warn($"Details of {_items[i].Id}", ex); }
            });
        }
        catch (OperationCanceledException) { return []; }

        var ready = _items.Zip(details).Where(p => p.Second is not null).Select(p => (Item: p.First, Details: p.Second!)).ToList();
        foreach (var (item, about) in ready) _list.Children.Add(Describe(item, about));

        _panel.Children.Clear();
        if (ready.Count > 0) _panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = _scroller });
        string[] silent = [.. _items.Where((_, i) => unanswered[i]).Select(i => NameOf(i))];
        if (silent.Length > 0) _panel.Children.Add(Dialogs.Text(ready.Count == 0 ? StoreErrors.Unreachable : L.T("Left out for now, because there was no answer: {0}", string.Join(L.T(", "), silent))));
        foreach (var item in _items.Where((_, i) => details[i] is null && !unanswered[i])) _panel.Children.Add(Dialogs.Text(L.T("There are no details of {0} for this PC right now, so it is left out.", NameOf(item))));
        if (_extra is not null) _panel.Children.Add(_extra);
        if (ready.Count > 0)
        {
            _panel.Children.Add(Dialogs.Text(ready.Count == 1 ? L.T("By installing this app you accept the license terms of its maker.") : L.T("By installing these apps you accept the license terms of their makers.")));
            _dialog.Title = Title([.. ready.Select(r => NameOf(r.Item, r.Details))]);
            _dialog.IsPrimaryButtonEnabled = true;
            // Tells a screen reader that the details are there, and lets the arrow keys scroll them.
            _panel.UpdateLayout();
            _scroller.Focus(FocusState.Programmatic);
        }
        return ready;
    }

    private static string Title(IReadOnlyList<string?> names) => names is [{ } only] ? L.T("Install {0}?", only) : L.N(names.Count, "Install {0} app?", "Install {0} apps?");

    /// <summary>In a pack from somebody else, an app may go by any name. What WinGet calls it counts, or its id until that is known.</summary>
    private static string NameOf(StoreItem item, StoreDetails? details = null) => item.IsKnown ? item.Name : details?.Name ?? item.Id;

    private StackPanel Describe(StoreItem item, StoreDetails about)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(Dialogs.Text(about.Name, "NxSection"));
        panel.Children.Add(Dialogs.Text(L.T("{0} · {1}", about.Publisher, L.T("Version {0}", about.Version)), "NxCaption"));
        if (!item.IsKnown)
        {
            var warning = Dialogs.Text(L.T("Not one of the apps NaRa recommends. Make sure this is the maker you expect: anybody can use a similar name."), "NxCaption");
            warning.Foreground = Theming.Theme.Brush("NxDangerBrush");
            panel.Children.Add(warning);
        }
        if (about.NeedsAdmin) panel.Children.Add(Dialogs.Text(L.T("Windows will ask for permission."), "NxCaption"));

        var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        if (IsWeb(about.Website)) links.Children.Add(Link(L.T("Website"), about.Website!, about.Name));
        var license = about.License is { } named ? L.T("License: {0}", named) : L.T("License");
        if (IsWeb(about.LicenseUrl)) links.Children.Add(Link(license, about.LicenseUrl!, about.Name));
        if (links.Children.Count > 0) panel.Children.Add(links);
        if (about.License is not null && !IsWeb(about.LicenseUrl)) panel.Children.Add(Dialogs.Text(license, "NxCaption"));

        foreach (var terms in about.Terms)
        {
            panel.Children.Add(Dialogs.Text(terms.Title ?? L.T("Terms"), "NxSection"));
            if (terms.Text is not null)
            {
                var text = Dialogs.Text(terms.Text, "NxCaption");
                text.IsTextSelectionEnabled = true;
                panel.Children.Add(text);
            }
            if (IsWeb(terms.Url)) panel.Children.Add(Link(L.T("Read the terms"), terms.Url!, about.Name));
        }
        return panel;
    }

    private HyperlinkButton Link(string text, string url, string app)
    {
        var label = new TextBlock { Text = text, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 };
        var link = new HyperlinkButton { Content = label, Padding = new Thickness(0, 3, 0, 3) };
        AutomationProperties.SetName(link, L.T("{0}, {1}", text, app));
        ToolTipService.SetToolTip(link, url);
        link.Click += (_, _) => _ = _host.OpenLinkAsync(url);
        return link;
    }

    /// <summary>The addresses come from outside, and Windows would start a program for some of the others.</summary>
    private static bool IsWeb(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
