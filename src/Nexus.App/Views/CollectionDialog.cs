using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nexus.App.Services;
using Nexus.App.Theming;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;
using Windows.UI;

namespace Nexus.App.Views;

/// <summary>Create, edit, reorder and delete collections; rename and delete the user's own categories.</summary>
public static class CollectionDialog
{
    private static readonly (string Glyph, string Name)[] Glyphs =
    [
        ("\uE8B7", "Folder"), ("\uE734", "Star"), ("\uE7FC", "Game"), ("\uE943", "Code"), ("\uE790", "Color"), ("\uE8D6", "Music"),
        ("\uE714", "Video"), ("\uE8BD", "Message"), ("\uE774", "Globe"), ("\uE8A5", "Document"), ("\uE821", "Work"), ("\uE7BE", "Education"),
        ("\uE90F", "Repair"), ("\uE945", "Lightning"), ("\uE80F", "Home"), ("\uEB51", "Heart"), ("\uE753", "Cloud"), ("\uE719", "Shop"),
    ];

    public static async Task CreateAsync(AppHost host, XamlRoot root, IReadOnlyList<string> appIds)
    {
        var used = host.Library.Data.Collections.Count;
        var color = Theme.Presets[used % Theme.Presets.Count].Hex;
        if (await AskAsync(root, L.T("New collection"), "", Glyphs[0].Glyph, color, L.T("Create")) is not { } result) return;
        var c = host.Library.CreateCollection(result.Name, result.Glyph, result.Color);
        if (appIds.Count > 0)
        {
            host.Library.AddToCollection(c.Id, appIds);
            return;
        }
        host.Apps.Refresh();
        host.Apps.Navigate(new ViewKey(ViewKind.Collection, c.Id));
    }

    public static MenuFlyout BuildMenu(AppHost host, string id, XamlRoot root)
    {
        var library = host.Library;
        var all = library.Data.Collections;
        var index = all.ToList().FindIndex(c => c.Id == id);
        var menu = new MenuFlyout();
        if (index < 0) return menu;
        var c = all[index];

        Add(L.T("Edit…"), "\uE70F", async () =>
        {
            if (await AskAsync(root, L.T("Edit collection"), c.Name, c.Glyph, c.Color, L.T("Save")) is { } r) library.UpdateCollection(id, r.Name, r.Glyph, r.Color);
        });
        Add(L.T("Move up"), "\uE74A", () => library.MoveCollection(id, index - 1)).IsEnabled = index > 0;
        Add(L.T("Move down"), "\uE74B", () => library.MoveCollection(id, index + 1)).IsEnabled = index < all.Count - 1;
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(L.T("Delete collection…"), "\uE74D", async () =>
        {
            var text = Dialogs.Text(L.T("The apps in it stay installed and stay in NaRa. Only the collection goes away."));
            if (await Dialogs.ShowAsync(Dialogs.Create(root, L.T("Delete “{0}”?", c.Name), text, L.T("Delete"))) == ContentDialogResult.Primary) library.DeleteCollection(id);
        });
        return menu;

        MenuFlyoutItem Add(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
    }

    public static MenuFlyout? BuildCategoryMenu(AppHost host, string id, XamlRoot root)
    {
        if (host.Library.Categories.FirstOrDefault(c => c.Id == id) is not { BuiltIn: false } category) return null;
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = L.T("Rename…"), Icon = new FontIcon { Glyph = "\uE70F" } };
        rename.Click += async (_, _) =>
        {
            if (await NameDialog.AskAsync(root, L.T("Rename category"), L.T("Name"), category.Name, L.T("Save")) is { } name) host.Library.RenameCategory(id, name, category.Glyph);
        };
        var delete = new MenuFlyoutItem { Text = L.T("Delete category"), Icon = new FontIcon { Glyph = "\uE74D" } };
        delete.Click += (_, _) => host.Library.DeleteCategory(id);
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        return menu;
    }

    private static async Task<(string Name, string Glyph, string Color)?> AskAsync(XamlRoot root, string title, string name, string glyph, string color, string confirm)
    {
        var box = new TextBox { Header = L.T("Name"), Text = name, MaxLength = 60, PlaceholderText = L.T("Work, Streaming, School…") };
        var colors = new GridView { SelectionMode = ListViewSelectionMode.Single, Margin = new Thickness(-4, 0, -4, 0), Header = Label(L.T("Color")) };
        foreach (var (presetName, hex) in Theme.Presets)
        {
            var swatch = new Border { Width = 28, Height = 28, Margin = new Thickness(4), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Theme.ParseHex(hex, default)), Tag = hex };
            AutomationProperties.SetName(swatch, L.T(presetName));
            ToolTipService.SetToolTip(swatch, L.T(presetName));
            colors.Items.Add(swatch);
        }
        colors.SelectedItem = colors.Items.OfType<Border>().FirstOrDefault(b => (string)b.Tag == color) ?? colors.Items[0];

        var glyphs = new GridView { SelectionMode = ListViewSelectionMode.Single, Margin = new Thickness(-4, 0, -4, 0), Header = Label(L.T("Icon")) };
        foreach (var (g, glyphName) in Glyphs.Any(x => x.Glyph == glyph) ? Glyphs : [(glyph, "Current icon"), .. Glyphs])
        {
            var icon = new FontIcon { Glyph = g, FontSize = 17, Width = 36, Height = 36 };
            AutomationProperties.SetName(icon, L.T(glyphName));
            glyphs.Items.Add(icon);
        }
        glyphs.SelectedItem = glyphs.Items.OfType<FontIcon>().First(i => i.Glyph == glyph);

        var panel = new StackPanel { Spacing = 16, Width = 436 };
        panel.Children.Add(box);
        panel.Children.Add(colors);
        panel.Children.Add(glyphs);

        var dialog = Dialogs.Create(root, title, panel, confirm);
        dialog.IsPrimaryButtonEnabled = name.Length > 0;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return null;
        // Ctrl+click takes a selection away again.
        return (box.Text.Trim(), (glyphs.SelectedItem as FontIcon)?.Glyph ?? glyph, (colors.SelectedItem as Border)?.Tag as string ?? color);

        static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(4, 0, 0, 4) };
    }
}
