using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Services;
using Nexus.Core;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Windows.Integration;

namespace Nexus.App.Views;

/// <summary>Moves app shortcuts off the desktop into a folder in Documents, and back. The user picks which; nothing is deleted.</summary>
public static class TidyDialog
{
    public static async Task ShowAsync(AppHost host, XamlRoot root)
    {
        var known = host.Catalog.Current.Entries.Where(e => !LibraryQuery.IsNexus(e)).SelectMany(e => e.OriginPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tidy = new DesktopTidy();
        var found = await Task.Run(() => tidy.Find(known.Contains));
        if (found.Count == 0)
        {
            await Dialogs.ShowAsync(Dialogs.Create(root, "Your desktop is already tidy", Dialogs.Text("There are no app shortcuts on it that NEXUS could take over."), null, "Close"));
            return;
        }

        var boxes = found.Select(s => new CheckBox { Content = s.Name, IsChecked = true, Tag = s, MinHeight = 30 }).ToList();
        var all = new CheckBox { Content = $"All {found.Count} shortcuts", IsChecked = true, IsThreeState = false };
        var list = new StackPanel { Padding = new Thickness(12, 6, 12, 6) };
        foreach (var b in boxes) list.Children.Add(b);
        var panel = new StackPanel { Spacing = 12, Width = 440 };
        panel.Children.Add(Dialogs.Text($"NEXUS already opens these apps, so their desktop shortcuts can go. They move to Documents\\NEXUS\\Desktop shortcuts, and you can put them back from Settings at any time. Your files and folders stay where they are."));
        if (found.Any(s => s.IsPublic)) panel.Children.Add(Dialogs.Text("Some belong to all users of this PC, so Windows may ask for permission once.", "NxCaption"));
        panel.Children.Add(all);
        panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = list, MaxHeight = 280 } });

        var dialog = Dialogs.Create(root, "Tidy your desktop", panel, $"Move {found.Count} shortcuts");
        var bulk = false;
        void Count()
        {
            if (bulk) return;
            var n = boxes.Count(b => b.IsChecked == true);
            dialog.PrimaryButtonText = n == 1 ? "Move 1 shortcut" : $"Move {n} shortcuts";
            dialog.IsPrimaryButtonEnabled = n > 0;
            bulk = true;
            all.IsChecked = n == boxes.Count ? true : n == 0 ? false : null;
            bulk = false;
        }
        foreach (var b in boxes) { b.Checked += (_, _) => Count(); b.Unchecked += (_, _) => Count(); }
        all.Click += (_, _) =>
        {
            var on = all.IsChecked == true;
            bulk = true;
            foreach (var b in boxes) b.IsChecked = on;
            bulk = false;
            Count();
        };

        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        var chosen = boxes.Where(b => b.IsChecked == true).Select(b => (DesktopShortcut)b.Tag).ToList();
        var result = await tidy.ArchiveAsync(chosen, host.Paths.ShortcutArchive, host.MainWindow?.Handle ?? 0);
        if (result.Moved.Count > 0)
        {
            host.Library.SetArchivedShortcuts([.. host.Library.Data.ArchivedShortcuts, .. result.Moved]);
            _ = host.RescanAsync(force: false);
        }
        Log.Info($"Tidy desktop: moved {result.Moved.Count}, failed {result.Failed.Count}, cancelled {result.Cancelled}");
        host.Post(result.Failed.Count == 0 && !result.Cancelled
            ? new Notice(NoticeKind.Success, $"{Shortcuts(result.Moved.Count)} moved off your desktop.", "Undo", () => _ = RestoreAsync(host, result.Moved))
            : new Notice(NoticeKind.Info, $"{Shortcuts(result.Moved.Count)} moved. {chosen.Count - result.Moved.Count} stayed where they are: they are in use, or Windows didn't get permission to move them."));

        static string Shortcuts(int n) => n == 1 ? "1 shortcut" : $"{n} shortcuts";
    }

    public static async Task RestoreAsync(AppHost host, IReadOnlyList<ArchivedShortcut> items)
    {
        if (items.Count == 0) return;
        // Asked for anew: Documents may have moved since NEXUS started.
        var archive = new NexusPaths().ShortcutArchive;
        var result = await new DesktopTidy().RestoreAsync(items, archive, host.MainWindow?.Handle ?? 0);
        // Restored ones and ones whose file is gone from the archive no longer need remembering, unless its drive is only away.
        host.Library.SetArchivedShortcuts(host.Library.Data.ArchivedShortcuts
            .Where(a => DesktopTidy.FindArchived(a, archive) is not null || !Directory.Exists(Path.GetPathRoot(a.ArchivedPath))).ToList());
        _ = host.RescanAsync(force: false);
        host.Post(result.Failed.Count == 0 && !result.Cancelled
            ? new Notice(NoticeKind.Success, result.Moved.Count == 1 ? "1 shortcut is back on your desktop." : $"{result.Moved.Count} shortcuts are back on your desktop.")
            : new Notice(NoticeKind.Error, $"{result.Moved.Count} of {items.Count} shortcuts were put back. The rest are still in Documents\\NEXUS."));
    }
}
