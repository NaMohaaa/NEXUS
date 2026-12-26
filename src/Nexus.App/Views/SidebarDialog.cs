using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Model;

namespace Nexus.App.Views;

/// <summary>Chooses which rows the sidebar and which sections the home page show. Takes effect at once, so it needs no "Save".</summary>
public static class SidebarDialog
{
    public static async Task ShowAsync(AppHost host, XamlRoot root)
    {
        var list = new StackPanel { Spacing = 2, Padding = new Thickness(0, 0, 14, 0) };
        list.Children.Add(Dialogs.Text(L.T("What is hidden here stays installed. You still find it under All apps and with the search."), "NxCaption"));

        Head(L.T("Sidebar"));
        foreach (var row in host.Apps.AllRows.Where(r => r.Key.Kind is not (ViewKind.Home or ViewKind.All or ViewKind.Hidden))) Add(row.Name, row.Glyph, LibraryViewModel.PartOf(row.Key));

        var collections = host.Library.Data.Collections;
        Head(L.T("Collections"));
        Add(L.T("The whole section"), "\uE8B7", ShownParts.Collections);
        foreach (var c in collections) Add(c.Name, c.Glyph, ShownParts.Collection(c.Id), indent: true);

        Head(L.T("Categories"));
        Add(L.T("The whole section"), "\uE8FD", ShownParts.Categories);
        foreach (var c in host.Library.Categories) Add(c.Name, c.Glyph, ShownParts.Category(c.Id), indent: true);

        Head(L.T("Home page"));
        foreach (var (name, glyph, part) in new[]
                 {
                     (L.T("Favorites"), "\uE734", ShownParts.HomeFavorites), (L.T("Recent"), "\uE81C", ShownParts.HomeRecent), (L.T("Most used"), "\uE9D9", ShownParts.HomeFrequent),
                     (L.T("Collections"), "\uE8B7", ShownParts.HomeCollections), (L.T("Applications"), "\uE71D", ShownParts.HomeApps),
                 })
            Add(name, glyph, part);

        var dialog = Dialogs.Create(root, L.T("Choose what to show"), new ScrollViewer { Content = list, MaxHeight = 440, Width = 400 }, null, L.T("Done"));
        dialog.SecondaryButtonText = L.T("Show everything");
        dialog.SecondaryButtonClick += (_, e) =>
        {
            e.Cancel = true; // it stays open and shows the result
            foreach (var box in list.Children.OfType<CheckBox>()) box.IsChecked = true;
        };
        await Dialogs.ShowAsync(dialog);

        void Head(string text)
        {
            var head = Dialogs.Text(text, "NxSection");
            head.Margin = new Thickness(0, 14, 0, 2);
            AutomationProperties.SetHeadingLevel(head, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            list.Children.Add(head);
        }

        void Add(string name, string glyph, string part, bool indent = false)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 } } };
            var box = new CheckBox { Content = label, IsChecked = host.Settings.Current.Shows(part), Margin = new Thickness(indent ? 22 : 0, 0, 0, 0) };
            AutomationProperties.SetName(box, name);
            box.Checked += (_, _) => host.Show(part, true);
            box.Unchecked += (_, _) => host.Show(part, false);
            list.Children.Add(box);
        }
    }
}
