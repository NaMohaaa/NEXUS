using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Nexus.App.Controls;
using Nexus.App.Services;
using Nexus.App.ViewModels;
using Nexus.Core;
using Nexus.Core.Diary;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Uninstalling;
using static Nexus.App.Views.ForceUninstallDialog;

namespace Nexus.App.Views;

/// <summary>
/// Uninstalls several apps, one after the other, each with its own uninstaller and without questions where the app allows that.
/// "Burn" also shows what all of them left behind, in one list, and removes what is ticked there. It asks once before it begins, and
/// what was cancelled or did not work stays as it is and is named in the end.
/// </summary>
public static class UninstallManyDialog
{
    /// <summary>An uninstaller that runs by itself and is still not done after this time waits for something nobody sees.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);
    /// <summary>The record goes before the last files do.</summary>
    private static readonly TimeSpan LastFiles = TimeSpan.FromMilliseconds(2500);
    private const int MostFires = 5;
    private const double SmallFire = 56;

    public static async Task ShowAsync(AppHost host, IReadOnlyList<AppItem> items, bool burn, XamlRoot root)
    {
        if (items.Count == 0) return;
        if (burn && items.Count == 1) { await ForceUninstallDialog.ShowAsync(host, items[0], root); return; }
        if (!TryBegin(host)) return;
        var changed = false;
        using var tooLate = new CancellationTokenSource();
        try
        {
            var all = host.Catalog.Current.Entries;
            List<(AppEntry, string)> which = [.. items.Select(i => (i.App.Entry, i.Name))];
            var (uninstaller, batch) = await Busy(root, items.Count == 1 ? L.T("Looking at {0}…", items[0].Name) : L.N(items.Count, "Looking at {0} app…", "Looking at {0} apps…"), Task.Run(async () =>
            {
                var engine = new ForceUninstaller(host.Paths);
                return (engine, UninstallBatch.From(await engine.PlanAsync(which, all), burn));
            }));
            if (batch.Plans.Count == 0)
            {
                var stays = Panel();
                foreach (var kept in batch.Kept) stays.Children.Add(Dialogs.Text(L.T("{0}: {1}", kept.Name, kept.Why)));
                await Dialogs.ShowAsync(Dialogs.Create(root, L.T("Nothing can be uninstalled here"), stays, null, L.T("Close")));
                return;
            }
            List<Line> lines = [.. batch.Plans.Select(p => new Line(p, items.First(i => ReferenceEquals(i.App.Entry, p.Entry) || i.Id == p.Entry.Id)))];
            // While the user reads the question: afterwards the apps take their icons and their size along.
            if (burn)
                foreach (var line in lines) line.Measuring = SpaceMeter.StartAsync(uninstaller, line.Plan, tooLate.Token);
            if (!await ConfirmAsync(root, lines, batch.Kept, burn)) return;
            if (burn)
            {
                foreach (var line in lines) line.Fire = new BurningIcon(line.App, root.RasterizationScale, SmallFire);
                await Task.WhenAny(Task.WhenAll(lines.Select(l => l.Measuring!)), Task.Delay(1500));
            }
            tooLate.Cancel();
            changed = IsWorking = true;
            await RunAsync(host, root, uninstaller, lines, burn);
            if (burn) await RemoveLeftoversAsync(host, root, uninstaller, lines);
            await LookAgainAsync(lines);
            IsWorking = false;
            await ReportAsync(host, root, lines, burn);
        }
        catch (Exception ex)
        {
            Log.Error("Could not uninstall several apps", ex);
            host.Post(new Notice(NoticeKind.Error, L.T("Something went wrong while uninstalling. Files that NaRa removed are in the Recycle Bin.")));
        }
        finally
        {
            tooLate.Cancel();
            End();
            if (changed) Refresh(host, items);
        }
    }

    private enum Outcome
    {
        /// <summary>Its turn has not come, and will not if the user stopped.</summary>
        Untouched,
        Gone,
        /// <summary>Windows no longer lists it, but it can still be started.</summary>
        ProgramStays,
        /// <summary>It has no uninstaller, or nothing on this PC tells whether it worked.</summary>
        Unknown,
        StillThere,
        Failed,
    }

    /// <summary>One of the apps, on its way through all steps.</summary>
    private sealed class Line(UninstallPlan plan, AppItem app)
    {
        public UninstallPlan Plan => plan;
        public AppItem App => app;
        public Outcome Outcome { get; set; }
        public string? Error { get; set; }
        /// <summary>The removal of a Store app, which says what went wrong or null.</summary>
        public Task<string?>? Removing { get; set; }
        public Task<SpaceMeter?>? Measuring { get; set; }
        public BurningIcon? Fire { get; set; }
        public LeftoverList Left { get; set; } = new([], []);
        /// <summary>Its program was there when the leftovers were looked for.</summary>
        public bool WasThere { get; set; }
        public RemovalReport? Removal { get; set; }
        /// <summary>The line below its name, in the window that is open.</summary>
        public TextBlock State { get; private set; } = new();

        /// <summary>New for every window: what was in one that closed cannot be shown again.</summary>
        public Grid Row(string state)
        {
            State = Dialogs.Text(state, "NxCaption");
            State.Visibility = state.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var name = Dialogs.Text(plan.Name);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            var row = Beside(new AppIcon(app, 28) { VerticalAlignment = VerticalAlignment.Top }, new StackPanel { Children = { name, State } });
            row.MinHeight = 40;
            return row;
        }
    }

    // ---- 1. Ask ----------------------------------------------------------------------------------

    private static async Task<bool> ConfirmAsync(XamlRoot root, List<Line> lines, IReadOnlyList<KeptApp> kept, bool burn)
    {
        var panel = Panel();
        panel.Children.Add(Dialogs.Text(L.T("NaRa starts their own uninstallers one after the other. Those that can do it alone do; the others open their window. Windows may ask for permission each time.")));
        if (burn) panel.Children.Add(Dialogs.Text(L.T("After that it shows what they left behind, and removes only what you tick.")));

        var rows = new StackPanel { Padding = new Thickness(12, 10, 12, 10), Spacing = 8 };
        foreach (var line in lines) rows.Children.Add(line.Row(About(line.Plan)));
        panel.Children.Add(Card(root, rows));
        if (lines.Any(l => l.Plan.PackageFamily is not null)) panel.Children.Add(Dialogs.Text(L.T("Apps from the Microsoft Store lose their settings and data for good."), "NxCaption"));
        foreach (var one in kept) panel.Children.Add(Dialogs.Text(L.T("{0} stays: {1}", one.Name, one.Why), "NxCaption"));

        var title = (burn, lines.Count) switch
        {
            (false, 1) => L.T("Uninstall {0}?", lines[0].Plan.Name),
            (false, _) => L.N(lines.Count, "Uninstall {0} app?", "Uninstall {0} apps?"),
            _ => L.N(lines.Count, "Burn {0} app?", "Burn {0} apps?"),
        };
        return await Ask(root, title, panel, burn ? L.T("Burn") : L.T("Uninstall"));
    }

    /// <summary>What the user may not expect from its name.</summary>
    private static string About(UninstallPlan plan)
    {
        var parts = new List<string>();
        if (plan.Records is [{ Name: { } listed }, ..] && Core.Discovery.AppNames.Key(listed).Base != Core.Discovery.AppNames.Key(plan.Name).Base) parts.Add(L.T("In Windows it belongs to “{0}”. All of that is uninstalled.", listed));
        if (plan.Together.Count > 0) parts.Add(L.T("These belong to it and go too: {0}.", Listed(plan.Together)));
        if (plan.PackageFamily is null && plan.Command is null) parts.Add(plan.IsHosted ? L.T("Another program starts it. Only its shortcuts can go.") : L.T("No working uninstaller. NaRa looks for its files."));
        if (UninstallBatch.SeenElsewhere(plan) is { } hint) parts.Add(hint);
        return string.Join(' ', parts);
    }

    // ---- 2. One after the other ------------------------------------------------------------------

    private static async Task RunAsync(AppHost host, XamlRoot root, ForceUninstaller uninstaller, List<Line> lines, bool burn)
    {
        var now = Dialogs.Text("");
        AutomationProperties.SetLiveSetting(now, AutomationLiveSetting.Polite);
        var bar = new ProgressBar { Maximum = lines.Count, Margin = new Thickness(0, 2, 0, 0) };
        var rows = new StackPanel { Padding = new Thickness(12, 10, 12, 10), Spacing = 8 };
        foreach (var line in lines) rows.Children.Add(line.Row(L.T("Waiting")));
        var panel = Panel();
        panel.Children.Add(now);
        panel.Children.Add(bar);
        panel.Children.Add(Card(root, rows));

        using var stop = new CancellationTokenSource();
        // "Next app" ends the turn of the one that is running, "Stop" ends all.
        CancellationTokenSource? turn = null;
        long turnBegan = 0;
        var done = false;
        var dialog = Dialogs.Create(root, burn ? L.T("Burning your apps") : L.T("Uninstalling your apps"), panel, L.T("Next app"), L.T("Stop"));
        // "Next app" is never switched off: that would hand the keyboard to the button beside it, and that is "Stop".
        dialog.DefaultButton = ContentDialogButton.None;
        // At once, not when the window is gone: the next uninstaller could start in between.
        dialog.Closing += (_, e) => { if (!done && !e.Cancel) stop.Cancel(); };
        dialog.PrimaryButtonClick += (_, e) => 
        {
            e.Cancel = !done;
            // The second half of a double click was meant for the app before.
            if (Environment.TickCount64 - turnBegan > 700) turn?.Cancel();
        };
        var opened = new TaskCompletionSource();
        dialog.Opened += (_, _) => opened.TrySetResult();
        var shown = Dialogs.ShowAsync(dialog);
        await Task.WhenAny(opened.Task, shown);
        // Another window of NaRa was open, so this one never was: nothing may run that the user can neither see nor stop.
        if (!opened.Task.IsCompleted)
        {
            stop.Cancel();
            host.Post(new Notice(NoticeKind.Info, L.T("No app was uninstalled")));
        }
        try
        {
            // Known before anything starts: one of them may take another along.
            var visible = await Task.WhenAll(lines.Select(l => uninstaller.IsStillInstalledAsync(l.Plan)));
            for (var i = 0; i < lines.Count && !stop.IsCancellationRequested; i++)
            {
                var line = lines[i];
                bar.Value = i;
                now.Text = L.T("{0} of {1}: {2}", i + 1, lines.Count, line.Plan.Name);
                FrameworkElementAutomationPeer.FromElement(now)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                ((FrameworkElement)rows.Children[i]).StartBringIntoView();
                using (turn = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    turnBegan = Environment.TickCount64;
                    try { await UninstallAsync(line, visible[i], turn.Token); }
                    finally { turn = null; }
                }
                line.State.Text = Say(line, burn);
            }
            // Some needed longer than the user or NaRa waited, and one may have taken another along.
            foreach (var line in lines.Where(l => l.Outcome == Outcome.StillThere)) TakeResult(line);
            for (var i = 0; i < lines.Count; i++)
            {
                if (!visible[i] || lines[i].Outcome == Outcome.Gone || await uninstaller.IsStillInstalledAsync(lines[i].Plan)) continue;
                lines[i].Outcome = Outcome.Gone;
                Note(lines[i]);
            }
        }
        finally
        {
            done = true;
            if (!shown.IsCompleted) dialog.Hide();
            await shown;
        }

        // Windows can't be stopped halfway, so the removal of a Store app may outlast its turn.
        static void TakeResult(Line line)
        {
            if (line.Removing is not { IsCompletedSuccessfully: true } removal) return;
            line.Error = removal.Result;
            line.Outcome = line.Error is null ? Outcome.Gone : Outcome.Failed;
        }

        // As soon as it starts: it may be gone long after its turn, and the diary looks by itself meanwhile. What stays is never noted there.
        void Note(Line line) => host.Diary.NoteOwnWork(line.App.App.Entry.Name, DiaryKind.Removed);

        async Task UninstallAsync(Line line, bool visible, CancellationToken ended)
        {
            var plan = line.Plan;
            line.State.Text = L.T("Uninstalling…");
            if (plan.PackageFamily is not null)
            {
                if (stop.IsCancellationRequested) return;
                Note(line);
                var removal = Task.Run(() => ForceUninstaller.RemoveStoreAppAsync(plan));
                await Task.WhenAny(removal, Task.Delay(Timeout.Infinite, ended));
                line.Outcome = Outcome.StillThere;
                line.Removing = removal;
                TakeResult(line);
                return;
            }
            if (plan.Command is null) { line.Outcome = Outcome.Unknown; return; }
            if (visible && !await uninstaller.IsStillInstalledAsync(plan)) { line.Outcome = Outcome.Gone; Note(line); return; }

            var alone = uninstaller.RunsByItself(plan);
            try { if (alone) await ForceUninstaller.WaitForWindowsInstallerAsync(ended); }
            catch (OperationCanceledException) { return; }
            if (ended.IsCancellationRequested) return;
            var started = await uninstaller.StartUninstallerAsync(plan, quiet: true);
            if (!started.Ok)
            {
                (line.Outcome, line.Error) = started.Cancelled ? (Outcome.StillThere, null) : (Outcome.Failed, started.Error);
                return;
            }
            Note(line);
            line.State.Text = alone ? L.T("Uninstalling… If nothing happens, choose “Next app”.") : visible ? L.T("Follow the steps in its window.") : L.T("Follow the steps in its window, then choose “Next app”.");
            var skipped = Task.Delay(Timeout.Infinite, ended);
            var gone = false;
            for (var until = Environment.TickCount64 + (long)Patience.TotalMilliseconds; !skipped.IsCompleted && !(alone && Environment.TickCount64 > until);)
            {
                await Task.WhenAny(skipped, Task.Delay(1000));
                if (!visible || await uninstaller.IsStillInstalledAsync(plan)) continue;
                gone = true;
                await Task.WhenAny(skipped, Task.Delay(LastFiles));
                break;
            }
            line.Outcome = gone ? Outcome.Gone : !visible ? Outcome.Unknown : await uninstaller.IsStillInstalledAsync(plan) ? Outcome.StillThere : Outcome.Gone;
        }
    }

    private static string Say(Line line, bool burn) => line.Outcome switch
    {
        Outcome.Gone => L.T("Uninstalled"),
        Outcome.ProgramStays => L.T("Windows no longer lists it, but its program is still there"),
        Outcome.Unknown => burn ? L.T("NaRa looks for its files afterwards") : L.T("NaRa can't tell whether it is gone"),
        Outcome.StillThere => L.T("Still installed: its uninstaller was cancelled or didn't finish"),
        Outcome.Failed => line.Error ?? L.T("Its uninstaller didn't start"),
        _ => L.T("Not touched"),
    };

    // ---- 3. Leftovers ----------------------------------------------------------------------------

    private static async Task RemoveLeftoversAsync(AppHost host, XamlRoot root, ForceUninstaller uninstaller, List<Line> lines)
    {
        // By force only what the user has been asked about by itself: whoever cancelled an uninstaller may have changed their mind.
        List<Line> through = [.. lines.Where(l => l.Outcome is Outcome.Gone or Outcome.Unknown && l.Plan.PackageFamily is null)];
        if (through.Count == 0) return;
        await Busy(root, L.T("Looking for what they left behind…"), LookAsync());
        List<Line> some = [.. through.Where(l => l.Left.Items.Count > 0)];
        if (some.Count == 0 || await PickAsync(host, root, [.. some.Select(l => (l.Plan, l.Left))]) is not { } chosen || chosen.TrueForAll(c => c.Count == 0)) return;

        List<Leftover> together = [.. chosen.SelectMany(c => c)];
        if (!await CloseProgramsAsync(root, uninstaller, together)) return;
        await Busy(root, L.N(together.Count, "Removing {0} item…", "Removing {0} items…"), RemoveAsync());

        async Task<bool> LookAsync()
        {
            var seen = new List<Leftover>();
            foreach (var line in through)
            {
                var left = await uninstaller.LeftoversAsync(line.Plan);
                // Two apps of one maker can share a folder of settings. It is offered once.
                line.WasThere = IsProgramThere(line.Plan);
                line.Left = left with { Items = [.. left.Items.Where(i => !seen.Exists(s => s.SameThing(i)))] };
                seen.AddRange(line.Left.Items);
            }
            return true;
        }

        async Task<bool> RemoveAsync()
        {
            for (var i = 0; i < some.Count; i++)
            {
                if (chosen[i].Count == 0) continue;
                var line = some[i];
                line.Removal = await uninstaller.RemoveAsync(line.Plan, chosen[i], host.MainWindow?.Handle ?? 0);
            }
            foreach (var line in through.Where(l => l.Outcome == Outcome.Unknown))
            {
                // The second way is for one whose folder was listed under another app that shares it.
                if (!BurnRules.IsGone(line.Plan, line.Removal?.Items.Count(r => r.Error is null) ?? 0, line.Left.Items.Count, MayExist) && !(line.WasThere && !MayExist(line.Plan.Program!))) continue;
                line.Outcome = Outcome.Gone;
                host.Diary.NoteOwnWork(line.App.App.Entry.Name, DiaryKind.Removed);
            }
            return true;
        }
    }

    /// <summary>The last files may go a little after the entry does.</summary>
    private static async Task LookAgainAsync(List<Line> lines)
    {
        List<Line> Doubtful() => [.. lines.Where(l => l.Outcome == Outcome.Gone && l.Plan.Command is not null && IsProgramThere(l.Plan))];
        for (var i = 0; i < 12 && Doubtful().Count > 0; i++) await Task.Delay(250);
        foreach (var line in Doubtful()) line.Outcome = Outcome.ProgramStays;
    }

    // ---- 4. Report -------------------------------------------------------------------------------

    private static async Task ReportAsync(AppHost host, XamlRoot root, List<Line> lines, bool burn)
    {
        List<Line> gone = [.. lines.Where(l => l.Outcome == Outcome.Gone)];
        var removed = lines.SelectMany(l => l.Removal?.Items ?? []).ToList();
        var panel = Panel();
        List<Line> burning = burn ? [.. gone.Where(l => l.Fire is not null).Take(MostFires)] : [];
        if (burning.Count > 0) panel.Children.Add(Ashes(burning, gone));

        var rows = new StackPanel { Padding = new Thickness(12, 10, 12, 10), Spacing = 6 };
        // What is still there comes first.
        foreach (var line in lines.OrderBy(l => l.Outcome == Outcome.Gone))
        {
            rows.Children.Add(Dialogs.Text(line.Plan.Name));
            var kept = line.Removal?.Items.Where(i => i.Error is not null).ToList() ?? [];
            rows.Children.Add(Dialogs.Text(line.Outcome == Outcome.Unknown ? L.T("NaRa can't tell whether it is gone") : Say(line, burn), "NxCaption"));
            foreach (var one in kept) rows.Children.Add(Dialogs.Text(L.T("Still there: {0}", L.T("{0}: {1}.", Place(one.Item), one.Error)), "NxCaption"));
            foreach (var one in line.Removal?.Items.Where(i => i.Error is null) ?? []) rows.Children.Add(Dialogs.PathText(Place(one.Item)));
            if (line.Removal?.Mentions is { Count: > 0 } mentions) rows.Children.Add(Dialogs.Text(L.T("Windows still has {0}, which starts something from the removed folder. NaRa leaves that alone.", Listed(mentions)), "NxCaption"));
        }
        panel.Children.Add(Card(root, rows));
        if (!burn && gone.Count > 0) panel.Children.Add(Dialogs.Text(L.T("Some apps leave files behind. “Burn” finds those too, as long as the app is still there."), "NxCaption"));
        if (burn && lines.Any(l => l.Outcome is Outcome.StillThere or Outcome.Failed)) panel.Children.Add(Dialogs.Text(L.T("To remove one by force, burn it alone.")));
        if (removed.Any(r => r is { Error: null, Item.IsRegistry: false }))
            panel.Children.Add(Dialogs.Text(removed.Any(r => r is { Error: null, InBin: null, Item.IsRegistry: false })
                ? L.T("Files are in the Recycle Bin, unless Windows asked you to delete something for good. You can restore them there until you empty it.")
                : L.T("Files are in the Recycle Bin. You can restore them there until you empty it.")));
        var backups = lines.Select(l => l.Removal?.BackupFolder).OfType<string>().ToList();
        var backup = backups.Count > 1 ? Path.GetDirectoryName(backups[0]) : backups.FirstOrDefault();
        if (backup is not null) panel.Children.Add(Dialogs.Text(L.T("The registry entries are saved in {0}. Open a file there to put its entry back.", backup)));

        var title = gone.Count == lines.Count ? L.N(gone.Count, "{0} app is gone", "{0} apps are gone") : gone.Count == 0 ? L.T("No app was uninstalled") : L.T("{0} of {1} apps are gone", gone.Count, lines.Count);
        var dialog = Dialogs.Create(root, title, panel, backup is null ? null : L.T("Open backup folder"), L.T("Close"));
        dialog.DefaultButton = ContentDialogButton.Close;
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await host.Launcher.LaunchAsync(new LaunchSpec(LaunchKind.ShellItem, backup!));
    }

    /// <summary>The icons burn down side by side, and when only ash is left, the space they gave back is written below.</summary>
    private static StackPanel Ashes(List<Line> burning, List<Line> gone)
    {
        var fires = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var line in burning) fires.Children.Add(line.Fire!);
        var space = Dialogs.Text("");
        space.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetLiveSetting(space, AutomationLiveSetting.Polite);
        var closed = new CancellationTokenSource();
        var panel = new StackPanel { Spacing = 6, Children = { fires, space } };
        panel.Unloaded += (_, _) => closed.Cancel();
        _ = TellSpaceAsync();
        return panel;

        async Task TellSpaceAsync()
        {
            var measured = Task.WhenAll(gone.Select(MeasureAsync));
            await Task.WhenAll(burning.Select(l => l.Fire!.FinishAsync()));
            if (Reclaimed.Sum(await measured) is not { Sentence: { } sentence }) return;
            space.Text = sentence;
            FrameworkElementAutomationPeer.FromElement(space)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        async Task<Reclaimed?> MeasureAsync(Line line) =>
            line.Measuring is { IsCompletedSuccessfully: true, Result: { } meter } ? await meter.FinishAsync(line.Removal?.Items ?? [], closed.Token) : null;
    }

    private static Border Card(XamlRoot root, StackPanel rows) => new() { Style = (Style)Application.Current.Resources["NxCard"], Child = new ScrollViewer { Content = rows, MaxHeight = Room(root, 330) } };
}
