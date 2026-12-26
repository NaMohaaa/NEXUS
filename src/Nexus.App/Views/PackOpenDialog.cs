using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Packs;
using Nexus.Core.Store;

namespace Nexus.App.Views;

/// <summary>Shows what is in a pack file before it is kept. Installing is another step, with a question of its own.</summary>
public static class PackOpenDialog
{
    public static async Task ShowAsync(AppHost host, XamlRoot root, string path)
    {
        // Double-clicked in Explorer while NaRa is asking something else. Only one dialog can be open.
        if (Dialogs.IsOpen)
        {
            host.Post(new Notice(NoticeKind.Info, L.T("NaRa is still waiting for an answer. Open the pack again after that.")));
            return;
        }
        Pack pack;
        try { pack = await Task.Run(() => PackFile.Read(path)); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Warn("Opening a pack", ex);
            host.Post(new Notice(NoticeKind.Error, ex is InvalidDataException ? ex.Message : L.T("That file couldn't be read.")));
            return;
        }

        var unknown = pack.Apps.Where(a => StoreShelf.Find(a.StoreId) is null).ToList();
        var list = new StackPanel { Padding = new Thickness(14, 8, 14, 8), Spacing = 2 };
        // Those to look at first.
        foreach (var app in unknown.Concat(pack.Apps.Except(unknown))) list.Children.Add(new PackRow(app));
        var scroller = new ScrollViewer { Content = list, MaxHeight = 260, IsTabStop = true };
        AutomationProperties.SetName(scroller, L.N(pack.Apps.Count, "{0} app", "{0} apps"));

        var panel = new StackPanel { Width = 440, Spacing = 12 };
        if (pack.Description.Length > 0) panel.Children.Add(Dialogs.Text(pack.Description));
        panel.Children.Add(Dialogs.Text(L.N(pack.Apps.Count, "{0} app", "{0} apps"), "NxSection"));
        panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = scroller });
        if (unknown.Count > 0)
        {
            var warning = Dialogs.Text(L.N(unknown.Count, "NaRa does not know {0} app in it. Make sure it is the one you expect: anybody can use a similar name.", "NaRa does not know {0} apps in it. Make sure they are the ones you expect: anybody can use a similar name."), "NxCaption");
            warning.Foreground = Theming.Theme.Brush("NxDangerBrush");
            panel.Children.Add(warning);
        }
        panel.Children.Add(Dialogs.Text(L.T("It goes to your packs. Nothing is installed until you choose Install there."), "NxCaption"));

        if (await Dialogs.ShowAsync(Dialogs.Create(root, pack.Name, panel, L.T("Keep it"))) != ContentDialogResult.Primary) return;
        host.MainWindow?.ClearSearch();
        host.Packs.Save(pack);
        host.Post(new Notice(NoticeKind.Success, L.T("{0} was added.", pack.Name)));
    }
}
