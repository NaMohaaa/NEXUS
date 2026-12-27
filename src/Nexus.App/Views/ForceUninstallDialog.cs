using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Diary;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Uninstalling;

namespace Nexus.App.Views;

/// <summary>
/// Runs an app's own uninstaller, then shows what it left behind and removes what the user ticks. Each step is a dialog of its own,
/// and closing any of them stops there. Once the app itself goes, its icon burns: while things are removed, and down to ash in the
/// report. It never holds up the work, and what could not be removed is said first.
/// </summary>
public static class ForceUninstallDialog
{
    /// <summary>One uninstallation at a time, whether it is of one app or of several.</summary>
    public static bool IsBusy { get; private set; }
    /// <summary>From the user's yes until everything is done. What is only asked or reported can be broken off without harm.</summary>
    public static bool IsWorking { get; internal set; }

    internal static bool TryBegin(AppHost host)
    {
        // The setup of the update is going to close NaRa, and this with it.
        if (host.Updates.IsInstalling) { host.Updates.Show(); return false; }
        return !IsBusy && (IsBusy = true);
    }

    internal static void End() => IsBusy = IsWorking = false;

    public static async Task ShowAsync(AppHost host, AppItem item, XamlRoot root)
    {
        if (!TryBegin(host)) return;
        var changed = false;
        using var tooLate = new CancellationTokenSource();
        try
        {
            var all = host.Catalog.Current.Entries;
            // Even finding the places to stay away from reads several disks, one of which may be asleep.
            var (uninstaller, plan) = await Busy(root, L.T("Looking at {0}…", item.Name), Task.Run(async () =>
            {
                var engine = new ForceUninstaller(host.Paths);
                return (engine, await engine.PlanAsync(item.App.Entry, item.Name, all));
            }));
            if (plan.Refusal is { } why)
            {
                await Tell(root, L.T("{0} can't be uninstalled here", plan.Name), why);
                return;
            }
            // While the user reads the question. Afterwards its uninstaller takes things away, so what is not measured by then stays unknown.
            var measuring = SpaceMeter.StartAsync(uninstaller, plan, tooLate.Token);
            if (!await ConfirmAsync(root, plan)) return;
            await Task.WhenAny(measuring, Task.Delay(1000));
            var show = new Show(new BurningIcon(item, root.RasterizationScale), measuring.IsCompleted ? await measuring : null, () => host.Diary.NoteOwnWork(item.App.Entry.Name, DiaryKind.Removed));
            tooLate.Cancel();
            changed = IsWorking = true;
            if (plan.PackageFamily is not null) await RemoveStoreAppAsync(root, plan, show);
            else if (await RunUninstallerAsync(root, uninstaller, plan))
            {
                if (plan.Command is not null && !await uninstaller.IsStillInstalledAsync(plan)) show.Gone();
                await RemoveLeftoversAsync(host, root, uninstaller, plan, show);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Could not uninstall {item.Name}", ex);
            host.Post(new Notice(NoticeKind.Error, L.T("Something went wrong while uninstalling {0}. Files that NaRa removed are in the Recycle Bin.", item.Name)));
        }
        finally
        {
            tooLate.Cancel();
            End();
            if (changed) Refresh(host, [item]);
        }
    }

    /// <param name="Icon">Of the app, ready to burn.</param>
    /// <param name="Space">What the app took up before; null when that is not known.</param>
    /// <param name="Gone">To call as soon as the app is gone, for the PC diary. The report may stay open for long.</param>
    private sealed record Show(BurningIcon Icon, SpaceMeter? Space, Action Gone);

    // ---- 1. Ask ----------------------------------------------------------------------------------

    private static async Task<bool> ConfirmAsync(XamlRoot root, UninstallPlan plan)
    {
        var panel = Panel();
        var confirm = L.T("Uninstall");
        if (plan.PackageFamily is not null)
            panel.Children.Add(Dialogs.Text(L.T("Windows removes {0} from your account, together with its settings and data. This can't be undone, but you can install the app again.", plan.Name)));
        else if (plan.Command is not null)
            panel.Children.Add(Dialogs.Text(L.T("NaRa starts {0}'s own uninstaller first. After that it shows what was left behind, and removes only what you tick.", plan.Name)));
        else if (plan.IsHosted)
        {
            confirm = L.T("Look for its shortcuts");
            panel.Children.Add(Dialogs.Text(L.T("{0} is started by another program and has no uninstaller of its own. NaRa can remove its shortcuts and leaves the other program alone.", plan.Name)));
        }
        else
        {
            confirm = L.T("Look for its files");
            panel.Children.Add(Dialogs.Text(L.T("{0} has no working uninstaller. NaRa can look for its files and remove what you tick.", plan.Name)));
            if (UninstallBatch.SeenElsewhere(plan) is { } hint) panel.Children.Add(Dialogs.Text(hint));
        }
        // "Configure Java" is uninstalled by removing all of Java.
        if (plan.Records.Count > 0 && plan.Records[0].Name is { } listed && AppNames.Key(listed).Base != AppNames.Key(plan.Name).Base)
            panel.Children.Add(Dialogs.Text(L.T("In Windows it belongs to “{0}”. All of that is uninstalled.", listed)));
        if (plan.Together.Count > 0)
            panel.Children.Add(Dialogs.Text(plan.PackageFamily is null && plan.Command is null ? L.T("These belong to the same program: {0}.", Listed(plan.Together)) : L.T("These belong to it and go too: {0}.", Listed(plan.Together))));
        return await Ask(root, L.T("Uninstall {0}?", plan.Name), panel, confirm);
    }

    private static async Task RemoveStoreAppAsync(XamlRoot root, UninstallPlan plan, Show show)
    {
        var error = await Busy(root, L.T("Uninstalling {0}…", plan.Name), Task.Run(() => ForceUninstaller.RemoveStoreAppAsync(plan)), show.Icon);
        IsWorking = false;
        if (error is not null)
        {
            await Tell(root, L.T("{0} was not uninstalled", plan.Name), error);
            return;
        }
        show.Gone();
        var panel = Panel();
        panel.Children.Add(Ash(show, L.T("Windows removed it together with its settings and data."), []));
        await Dialogs.ShowAsync(Dialogs.Create(root, L.T("{0} is uninstalled", plan.Name), panel, null, L.T("Close")));
    }

    // ---- 2. The app's own uninstaller ------------------------------------------------------------

    /// <returns>Whether to go on and look for leftovers.</returns>
    private static async Task<bool> RunUninstallerAsync(XamlRoot root, ForceUninstaller uninstaller, UninstallPlan plan)
    {
        if (plan.Command is null) return true;
        // Of some games nothing is known that could disappear. Then only the user can tell when it is done.
        var visible = await uninstaller.IsStillInstalledAsync(plan);
        var started = await uninstaller.StartUninstallerAsync(plan);
        if (!started.Ok && !started.Cancelled)
            return await Ask(root, L.T("The uninstaller didn't start"), started.Error + " " + L.T("NaRa can still look for the files of {0} and remove what you tick.", plan.Name), L.T("Look for its files"));
        if (started.Ok && !await WaitAsync(root, uninstaller, plan, visible)) return false;
        if (!visible || !await uninstaller.IsStillInstalledAsync(plan)) return true;
        return await Ask(root, L.T("{0} is still installed", plan.Name), L.T("Its uninstaller was cancelled or didn't finish. You can stop here, or remove the app by force: NaRa then shows its files, and removes what you tick."), L.T("Remove by force"));
    }

    private static async Task<bool> WaitAsync(XamlRoot root, ForceUninstaller uninstaller, UninstallPlan plan, bool visible)
    {
        var text = visible ? L.T("Follow the steps in its window. NaRa notices when it is done.") : L.T("Follow the steps in its window, and come back when it is done.");
        var dialog = Dialogs.Create(root, L.T("Waiting for {0}'s uninstaller", plan.Name), Waiting(text), L.T("Look for leftovers"));
        dialog.DefaultButton = ContentDialogButton.None;
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var shown = Dialogs.ShowAsync(dialog);
        while (visible && !shown.IsCompleted)
        {
            await Task.WhenAny(shown, Task.Delay(1000));
            if (shown.IsCompleted || await uninstaller.IsStillInstalledAsync(plan)) continue;
            // The record goes before the last files do.
            await Task.WhenAny(shown, Task.Delay(2500));
            if (shown.IsCompleted) break;
            await opened.Task;
            dialog.Hide();
            await shown;
            return true;
        }
        return await shown == ContentDialogResult.Primary;
    }

    // ---- 3. Leftovers ----------------------------------------------------------------------------

    private static async Task RemoveLeftoversAsync(AppHost host, XamlRoot root, ForceUninstaller uninstaller, UninstallPlan plan, Show show)
    {
        var left = await Busy(root, L.T("Looking for what {0} left behind…", plan.Name), uninstaller.LeftoversAsync(plan));
        if (left.Items.Count == 0)
        {
            IsWorking = false;
            var clean = plan.Command is not null && !await uninstaller.IsStillInstalledAsync(plan) && !IsProgramThere(plan);
            var nothing = Panel();
            if (clean) nothing.Children.Add(Ash(show, L.T("{0} is uninstalled, and NaRa found nothing it left behind.", plan.Name), []));
            else nothing.Children.Add(Dialogs.Text(L.T("NaRa found nothing that certainly belongs to {0} alone, so it removed nothing.", plan.Name)));
            foreach (var note in left.Notes) nothing.Children.Add(Dialogs.Text(note, "NxCaption"));
            await Dialogs.ShowAsync(Dialogs.Create(root, clean ? L.T("Nothing is left") : L.T("Nothing to remove"), nothing, null, L.T("Close")));
            return;
        }

        if (await PickAsync(host, root, [(plan, left)]) is not [{ Count: > 0 } chosen]) return;
        if (!await CloseProgramsAsync(root, uninstaller, chosen)) return;
        var report = await Busy(root, L.N(chosen.Count, "Removing {0} item…", "Removing {0} items…"), uninstaller.RemoveAsync(plan, chosen, host.MainWindow?.Handle ?? 0), BurnRules.WillGo(plan, chosen, left.Items.Count, MayExist) ? show.Icon : null);
        var gone = BurnRules.IsGone(plan, report.Items.Count(i => i.Error is null), left.Items.Count, MayExist);
        if (gone) show.Gone();
        IsWorking = false;
        await ReportAsync(host, root, plan, report, gone ? show : null);
    }

    /// <summary>An uninstaller can take its entry from the list of Windows and still leave the program, such as when it is running.</summary>
    internal static bool IsProgramThere(UninstallPlan plan) => plan is { IsHosted: false, PackageFamily: null, Program: { } program } && Path.Exists(program);

    /// <returns>Whether nothing runs any more from what is about to be removed.</returns>
    internal static async Task<bool> CloseProgramsAsync(XamlRoot root, ForceUninstaller uninstaller, IReadOnlyList<Leftover> chosen)
    {
        var running = await uninstaller.RunningAsync(chosen);
        if (running.Count == 0) return true;
        {
            var names = Listed([.. running.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase)]);
            if (!await Ask(root, L.T("Close these programs first?"), L.T("They run from what you are about to remove: {0}. Save your work in them. NaRa asks them to close, and ends the ones that don't.", names), L.T("Close and remove"))) return false;
            var stubborn = await Busy(root, L.T("Closing programs…"), uninstaller.CloseAsync(chosen));
            if (stubborn.Count > 0)
            {
                IsWorking = false;
                await Tell(root, L.T("Nothing was removed"), L.T("{0} could not be closed. Restart Windows, then choose “Burn it (force uninstall)” again.", Listed([.. stubborn.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase)])));
                return false;
            }
            return true;
        }
    }

    /// <summary>Shows what is left of one app, or of several one below the other.</summary>
    /// <returns>What was ticked of each, in the same order. Null when the user wants nothing removed.</returns>
    internal static async Task<List<List<Leftover>>?> PickAsync(AppHost host, XamlRoot root, IReadOnlyList<(UninstallPlan Plan, LeftoverList Left)> apps)
    {
        using var closed = new CancellationTokenSource();
        ContentDialog? dialog = null;
        var lists = new List<List<CheckBox>>();
        var rows = new StackPanel { Padding = new Thickness(12, 6, 12, 6), Spacing = 6 };
        var boxes = new List<CheckBox>();
        foreach (var (app, found) in apps)
        {
            if (apps.Count > 1)
            {
                var heading = Dialogs.Text(app.Name, "NxSection");
                heading.Margin = new Thickness(0, rows.Children.Count == 0 ? 0 : 10, 0, 0);
                AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
                rows.Children.Add(heading);
            }
            AddRows(found);
            if (apps.Count > 1)
                foreach (var note in found.Notes) rows.Children.Add(Dialogs.Text(note, "NxCaption"));
        }

        void AddRows(LeftoverList found)
        {
            var own = new List<CheckBox>();
            foreach (var item in found.Items)
            {
                var title = Dialogs.Text(Label(item));
                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(title);
                text.Children.Add(Dialogs.PathText(Place(item)));
                var box = new CheckBox { Content = text, IsChecked = item.Ticked, Tag = item, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(box, L.T("{0}, {1}", Label(item), item.Path));
                own.Add(box);
                rows.Children.Add(box);
                if (item.IsFolder || item.Kind == LeftoverKind.ProgramFile) _ = SizeAsync(title, item, closed.Token);
            }
            foreach (var box in own)
            {
                box.Checked += (_, _) => Count();
                box.Unchecked += (_, _) => Count();
                // Shortcuts and entries are only of use as long as the program is there, so they go or stay with it.
                if (((Leftover)box.Tag).Kind is LeftoverKind.InstallFolder or LeftoverKind.ProgramFile)
                    box.Click += (_, _) =>
                    {
                        foreach (var other in own)
                            if ((Leftover)other.Tag is { IsFolder: false, MayHoldUserData: false } && other != box) other.IsChecked = box.IsChecked;
                    };
            }
            boxes.AddRange(own);
            lists.Add(own);
        }

        var panel = Panel();
        var saved = host.Paths.DocumentsName + @"\Removed apps";
        panel.Children.Add(Dialogs.Text(apps is [var only]
            ? L.T("This is what NaRa found of {0}. Files go to the Recycle Bin. Registry entries are saved in {1} before they are removed.", only.Plan.Name, saved)
            : L.T("This is what NaRa found of these apps. Files go to the Recycle Bin. Registry entries are saved in {0} before they are removed.", saved)));
        panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = rows, MaxHeight = Room(root, 440) } });
        if (apps.Any(a => a.Left.Items.Any(i => i.MayHoldUserData))) panel.Children.Add(Dialogs.Text(L.T("Tick what may hold your settings, saves or documents only if you no longer need them."), "NxCaption"));
        if (apps.Count == 1)
            foreach (var note in apps[0].Left.Notes) panel.Children.Add(Dialogs.Text(note, "NxCaption"));

        dialog = Dialogs.Create(root, apps.Count == 1 ? L.T("What is left of {0}", apps[0].Plan.Name) : L.T("What is left of them"), panel, L.T("Remove"));
        dialog.DefaultButton = ContentDialogButton.Close;
        void Count()
        {
            if (dialog is null) return;
            var n = boxes.Count(b => b.IsChecked == true);
            dialog.PrimaryButtonText = n == 0 ? L.T("Remove") : L.N(n, "Remove {0} item", "Remove {0} items");
            dialog.IsPrimaryButtonEnabled = n > 0;
        }
        Count();
        var answer = await Dialogs.ShowAsync(dialog);
        closed.Cancel();
        return answer == ContentDialogResult.Primary ? lists.ConvertAll(l => l.Where(b => b.IsChecked == true).Select(b => (Leftover)b.Tag).ToList()) : null;
    }

    private static async Task SizeAsync(TextBlock title, Leftover item, CancellationToken ct)
    {
        var (bytes, complete) = await Task.Run(() => FolderSize.Measure(item.Path, TimeSpan.FromSeconds(10), ct));
        if (!ct.IsCancellationRequested) title.Text = complete ? L.T("{0} · {1}", Label(item), ByteSize.Text(bytes)) : L.T("{0} · more than {1}", Label(item), ByteSize.Text(bytes));
    }

    // ---- 4. Report -------------------------------------------------------------------------------

    private static async Task ReportAsync(AppHost host, XamlRoot root, UninstallPlan plan, RemovalReport report, Show? show)
    {
        var kept = report.Items.Where(i => i.Error is not null).ToList();
        var gone = report.Items.Where(i => i.Error is null).ToList();
        var lines = new StackPanel { Padding = new Thickness(12, 10, 12, 10), Spacing = 6 };
        if (kept.Count > 0) lines.Children.Add(Dialogs.Text(L.T("Still there")));
        foreach (var k in kept) lines.Children.Add(Dialogs.Text(L.T("{0}: {1}.", Place(k.Item), k.Error), "NxCaption"));
        if (gone.Count > 0) lines.Children.Add(Dialogs.Text(L.T("Removed")));
        foreach (var g in gone) lines.Children.Add(Dialogs.PathText(Place(g.Item)));

        var panel = Panel();
        if (show is not null && kept.Count == 0) panel.Children.Add(Ash(show, L.T("{0} is gone.", plan.Name), report.Items));
        panel.Children.Add(new Border { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = lines, MaxHeight = show is null ? 280 : 150 } });
        // What is still there comes first.
        if (show is not null && kept.Count > 0) panel.Children.Add(Ash(show, L.T("{0} itself is gone, but not everything of it.", plan.Name), report.Items));
        // Windows asks before it deletes what is too big for the Recycle Bin, and the user may have said yes.
        var unsure = gone.Any(g => g is { InBin: null, Item.IsRegistry: false });
        if (gone.Any(g => g.InBin is not null))
            panel.Children.Add(Dialogs.Text(unsure
                ? L.T("Files are in the Recycle Bin, unless Windows asked you to delete something for good. You can restore them there until you empty it.")
                : L.T("Files are in the Recycle Bin. You can restore them there until you empty it.")));
        if (report.BackupFolder is { } backup) panel.Children.Add(Dialogs.Text(L.T("The registry entries are saved in {0}. Open a file there to put its entry back.", backup)));
        if (report.Mentions.Count > 0) panel.Children.Add(Dialogs.Text(L.T("Windows still has {0}, which starts something from the removed folder. NaRa leaves that alone.", Listed(report.Mentions)), "NxCaption"));

        var title = kept.Count == 0 ? L.N(gone.Count, "{0} item of {1} removed", "{0} items of {1} removed", plan.Name) : gone.Count == 0 ? L.T("Nothing was removed") : L.T("{0} of {1} things removed", gone.Count, report.Items.Count);
        var dialog = Dialogs.Create(root, title, panel, report.BackupFolder is null ? null : L.T("Open backup folder"), L.T("Close"));
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await host.Launcher.LaunchAsync(new LaunchSpec(LaunchKind.ShellItem, report.BackupFolder!));
    }

    /// <summary>The icon burns down next to the words, and when only ash is left, the space it gave back is written there.</summary>
    private static Grid Ash(Show show, string text, IReadOnlyList<RemovedItem> removed)
    {
        var words = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var space = Dialogs.Text("");
        AutomationProperties.SetLiveSetting(space, AutomationLiveSetting.Polite);
        words.Children.Add(Dialogs.Text(text));
        words.Children.Add(space);
        var closed = new CancellationTokenSource();
        words.Unloaded += (_, _) => closed.Cancel();
        _ = TellSpaceAsync();
        return Beside(show.Icon, words);

        async Task TellSpaceAsync()
        {
            var measured = show.Space?.FinishAsync(removed, closed.Token) ?? Task.FromResult<Reclaimed?>(null);
            await show.Icon.FinishAsync();
            if (await measured is not { Sentence: { } sentence }) return;
            space.Text = sentence;
            FrameworkElementAutomationPeer.FromElement(space)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    internal static void Refresh(AppHost host, IReadOnlyList<AppItem> items)
    {
        // Added by hand and gone now: nothing else would take it out of the list.
        foreach (var item in items)
            if (item.App.Entry.TargetPath is { } target && !MayExist(target))
                foreach (var manual in host.Library.Data.ManualApps.Where(m => item.App.Entry.Keys.Contains("manual:" + m.Id)).ToList()) host.Library.RemoveManual(manual.Id);
        _ = host.RescanAsync(force: false);
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    /// <summary>How high a list may get, so that nobody misses its end on a large screen and the buttons stay on a small one.</summary>
    internal static double Room(XamlRoot root, double most) => Math.Clamp(root.Size.Height - 440, 160, most);

    internal static StackPanel Panel() => new() { Spacing = 12, Width = 460 };

    internal static async Task<bool> Ask(XamlRoot root, string title, object content, string confirm)
    {
        var dialog = Dialogs.Create(root, title, content is string text ? Dialogs.Text(text) : content, confirm);
        dialog.DefaultButton = ContentDialogButton.Close;
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    internal static Task Tell(XamlRoot root, string title, string text) => Dialogs.ShowAsync(Dialogs.Create(root, title, Dialogs.Text(text), null, L.T("Close")));

    private static Grid Waiting(string text) => Waiting(text, new ProgressRing { Width = 24, Height = 24, IsActive = true });

    private static Grid Waiting(string text, FrameworkElement sign)
    {
        var label = Dialogs.Text(text);
        label.VerticalAlignment = VerticalAlignment.Center;
        var grid = Beside(sign, label);
        grid.Width = 420;
        return grid;
    }

    internal static Grid Beside(FrameworkElement picture, FrameworkElement words)
    {
        var grid = new Grid { ColumnSpacing = 14, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() } };
        grid.Children.Add(picture);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return grid;
    }

    /// <summary>Shows that something is going on while the work runs. Quick work shows nothing.</summary>
    /// <param name="burning">The icon to burn meanwhile. Only flames that move say that something is going on, so without animations there is a ring.</param>
    internal static async Task<T> Busy<T>(XamlRoot root, string text, Task<T> work, BurningIcon? burning = null)
    {
        await Task.WhenAny(work, Task.Delay(300));
        if (work.IsCompleted) return await work;
        if (!AppHost.Current.Animate) burning = null;
        burning?.Start();
        var content = burning is null ? Waiting(text) : Waiting(text, burning);
        var dialog = Dialogs.Create(root, L.T("One moment"), content, null, "");
        dialog.DefaultButton = ContentDialogButton.None;
        // Esc must not leave the window usable while files are on their way out.
        dialog.Closing += (_, e) => e.Cancel = !work.IsCompleted;
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var shown = Dialogs.ShowAsync(dialog);
        try { return await work; }
        finally
        {
            await Task.WhenAny(opened.Task, shown);
            dialog.Hide();
            await shown;
            content.Children.Clear(); // the icon burns on in the next dialog
        }
    }

    private static string Label(Leftover item)
    {
        var label = item.Kind switch
        {
            LeftoverKind.InstallFolder => L.T("Program folder"),
            LeftoverKind.ProgramFile => L.T("Program file"),
            LeftoverKind.Shortcut => L.T("Shortcut"),
            LeftoverKind.UninstallRecord => L.T("Entry in Windows' list of installed apps"),
            LeftoverKind.AppPath => L.T("Registry entry that lets Windows find the program"),
            LeftoverKind.RunEntry => L.T("Registry entry that starts it with Windows"),
            LeftoverKind.DataFolder => L.T("Data folder"),
            _ => L.T("Settings in the registry"),
        };
        return item.MayHoldUserData ? L.T("{0}, may contain your settings, saves or documents", label) : label;
    }

    /// <summary>What lies on a drive that is not connected is not gone.</summary>
    internal static bool MayExist(string path) => Path.Exists(path) || !Directory.Exists(Path.GetPathRoot(path));

    internal static string Place(Leftover item) => item.ValueName is null ? item.Path : $"{item.Path}\\{item.ValueName}";

    internal static string Listed(IReadOnlyList<string> names)
    {
        // Not joined: each name keeps its own direction in Arabic.
        var list = names.Take(8).Aggregate((all, name) => L.T("{0}, {1}", all, name));
        return names.Count <= 8 ? list : L.N(names.Count - 8, "{1} and {0} more", "{1} and {0} more", list);
    }
}
