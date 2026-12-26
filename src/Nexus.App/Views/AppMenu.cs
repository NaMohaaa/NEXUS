using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Windows.System;
using Windows.UI;

namespace Nexus.App.Views;

/// <summary>The right-click menu of an app, the same everywhere an app appears.</summary>
public static class AppMenu
{
    public static MenuFlyout Build(AppHost host, IReadOnlyList<AppItem> items, XamlRoot root)
    {
        var menu = new MenuFlyout();
        var one = items.Count == 1 ? items[0] : null;
        var library = host.Library;
        var ids = items.Select(i => i.Id).ToList();

        if (one is not null)
        {
            var open = Item(L.T("Open"), "\uE8A7", () => _ = host.LaunchAsync(one));
            open.KeyboardAcceleratorTextOverride = "Enter";
            open.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            menu.Items.Add(open);
            var admin = Item(L.T("Run as administrator"), "\uE7EF", () => _ = host.LaunchAsync(one, asAdmin: true));
            admin.KeyboardAcceleratorTextOverride = "Ctrl+Enter";
            admin.IsEnabled = host.Launcher.CanRunAsAdmin(one.App.Entry);
            menu.Items.Add(admin);
            var location = Item(L.T("Open file location"), "\uE838", () => _ = host.OpenLocationAsync(one));
            location.IsEnabled = host.Launcher.CanOpenLocation(one.App.Entry);
            menu.Items.Add(location);
            menu.Items.Add(Item(L.T("Create desktop shortcut"), "\uE71B", () => _ = host.CreateShortcutAsync(one)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var allFavorite = items.All(i => i.IsFavorite);
        menu.Items.Add(Item(allFavorite ? L.T("Remove from favorites") : L.T("Add to favorites"), allFavorite ? "\uE8D9" : "\uE734", () =>
        {
            foreach (var id in ids) library.SetFavorite(id, !allFavorite);
        }));

        var collections = new MenuFlyoutSubItem { Text = L.T("Add to collection"), Icon = Glyph("\uE8B7") };
        foreach (var c in library.Data.Collections)
        {
            var inAll = ids.All(c.AppIds.Contains);
            var toggle = new ToggleMenuFlyoutItem
            {
                Text = c.Name,
                IsChecked = inAll,
                Icon = new FontIcon { Glyph = c.Glyph, Foreground = new SolidColorBrush(Theme.ParseHex(c.Color, Color.FromArgb(255, 0x7C, 0x8C, 0xFF))) },
            };
            toggle.Click += (_, _) => { if (inAll) library.RemoveFromCollection(c.Id, ids); else library.AddToCollection(c.Id, ids); };
            collections.Items.Add(toggle);
        }
        if (collections.Items.Count > 0) collections.Items.Add(new MenuFlyoutSeparator());
        collections.Items.Add(Item(L.T("New collection…"), "\uE710", () => _ = CollectionDialog.CreateAsync(host, root, ids)));
        menu.Items.Add(collections);

        var category = new MenuFlyoutSubItem { Text = L.T("Category"), Icon = Glyph("\uE8EC") };
        foreach (var c in library.Categories)
        {
            var radio = new RadioMenuFlyoutItem { Text = c.Name, GroupName = "category", IsChecked = items.All(i => i.App.CategoryId == c.Id), Icon = Glyph(c.Glyph) };
            radio.Click += (_, _) => library.SetCategory(ids, c.Id);
            category.Items.Add(radio);
        }
        category.Items.Add(new MenuFlyoutSeparator());
        if (items.Any(i => !string.IsNullOrEmpty(i.App.User.CategoryId)))
            category.Items.Add(Item(L.T("Back to automatic"), "\uE777", () => library.SetCategory(ids, null)));
        category.Items.Add(Item(L.T("New category…"), "\uE710", async () =>
        {
            if (await NameDialog.AskAsync(root, L.T("New category"), L.T("Name"), "", L.T("Create")) is { } name)
                library.SetCategory(ids, library.CreateCategory(name).Id);
        }));
        menu.Items.Add(category);

        var color = new MenuFlyoutSubItem { Text = L.T("Name color"), Icon = Glyph("\uE790") };
        var colors = items.Select(i => i.NameColor).Distinct().ToList();
        AddColor(L.T("Default"), null, "\uE8D2");
        foreach (var (name, hex) in Theme.Presets) AddColor(L.T(name), hex, "\uEA3B");
        color.Items.Add(new MenuFlyoutSeparator());
        color.Items.Add(Item(L.T("More colors…"), "\uE710", async () =>
        {
            var current = Theme.ParseHex(items[0].NameColor, Theme.ResolveAccent(host.Settings.Current));
            if (await ColorDialog.AskAsync(root, one is null ? L.T("Color of these names") : L.T("Color of “{0}”", one.Name), current) is { } hex) library.SetNameColor(ids, hex);
        }));
        menu.Items.Add(color);

        void AddColor(string text, string? hex, string glyph)
        {
            var icon = Glyph(glyph);
            if (hex is not null) icon.Foreground = new SolidColorBrush(Theme.ParseHex(hex, default));
            var radio = new RadioMenuFlyoutItem { Text = text, GroupName = "nameColor", IsChecked = colors.Count == 1 && colors[0] == hex, Icon = icon };
            radio.Click += (_, _) => library.SetNameColor(ids, hex);
            color.Items.Add(radio);
        }

        if (host.Apps.View is { Kind: ViewKind.Collection, Id: { } current })
            menu.Items.Add(Item(L.T("Take out of this collection"), "\uE738", () => library.RemoveFromCollection(current, ids)));

        menu.Items.Add(new MenuFlyoutSeparator());
        if (one is not null)
        {
            var edit = Item(L.T("Edit details…"), "\uE70F", () => _ = EditAppDialog.ShowAsync(host, one, root));
            edit.KeyboardAcceleratorTextOverride = "F2";
            menu.Items.Add(edit);
        }
        var hidden = items.All(i => i.IsHidden);
        menu.Items.Add(Item(hidden ? L.T("Show again") : L.T("Hide"), hidden ? "\uE7B3" : "\uED1A", () => host.SetHidden(items, !hidden)));
        menu.Items.Add(Item(L.T("Remove from launcher"), "\uE74D", () => host.Remove(items)));
        if (one is not null && UninstallPlanner.Offers(one.App.Entry))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(L.T("Burn it (force uninstall)…"), "\uECAD", () => _ = ForceUninstallDialog.ShowAsync(host, one, root)));
        }
        return menu;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Glyph(glyph) };
        item.Click += (_, _) => action();
        return item;
    }

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph };
}
