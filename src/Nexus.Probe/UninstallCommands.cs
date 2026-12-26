using Nexus.Core;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Uninstalling;

namespace Nexus.Probe;

/// <summary>"uninstall-plan" only prints. "uninstall" removes for real, and only on machines that are thrown away afterwards.</summary>
internal static class UninstallCommands
{
    public static async Task<int> PlanAsync(IReadOnlyList<AppEntry> all, string? name, NexusPaths paths)
    {
        var which = name is null ? all : [.. all.Where(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase))];
        var refused = 0;
        foreach (var (plan, left) in await new ForceUninstaller(paths).PreviewAsync(which, all))
        {
            if (plan.Refusal is { } why)
            {
                refused++;
                if (name is not null || !plan.Entry.IsHelper && plan.Entry.Kind != EntryKind.SystemTool) Console.WriteLine($"{plan.Name}\n    not offered: {why}{(LibraryQuery.IsNexus(plan.Entry) ? " (NEXUS itself)" : "")}\n");
                continue;
            }
            Print(plan, left);
        }
        Console.WriteLine($"{which.Count} apps, {refused} not offered. Nothing was changed.");
        return 0;
    }

    public static async Task<int> RemoveAsync(IReadOnlyList<AppEntry> all, string name, bool sure, NexusPaths paths)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
        {
            Console.Error.WriteLine("Refused: this removes programs without asking, so it only runs on build machines (environment variable CI).");
            return 3;
        }
        if (!sure) { Console.Error.WriteLine("Add --yes."); return 1; }
        var found = all.Where(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && UninstallPlanner.Offers(e)).ToList();
        if (found.Count != 1) { Console.Error.WriteLine($"{found.Count} apps are called \"{name}\"."); return 1; }

        var uninstaller = new ForceUninstaller(paths);
        var plan = await uninstaller.PlanAsync(found[0], found[0].Name, all);
        Print(plan, await uninstaller.LeftoversAsync(plan));
        if (plan.Refusal is not null) return 2;
        if (plan.PackageFamily is not null)
        {
            var error = await ForceUninstaller.RemoveStoreAppAsync(plan);
            Console.WriteLine(error ?? "Removed.");
            return error is null ? 0 : 2;
        }

        if (plan.Command is not null)
        {
            var started = await uninstaller.StartUninstallerAsync(plan, quiet: true);
            Console.WriteLine(started.Ok ? "Uninstaller started." : $"Uninstaller did not start: {started.Error}");
            for (var i = 0; started.Ok && i < 180 && await uninstaller.IsStillInstalledAsync(plan); i++) await Task.Delay(1000);
            await Task.Delay(3000); // the last files go after the record
        }
        Console.WriteLine($"Still installed: {await uninstaller.IsStillInstalledAsync(plan)}");
        var left = await uninstaller.LeftoversAsync(plan);
        Console.WriteLine("Left over:");
        Print(plan, left);

        var chosen = left.Items.Where(i => i.Ticked).ToList();
        foreach (var running in await uninstaller.CloseAsync(chosen)) Console.WriteLine($"Still running: {running.Path}");
        var report = await uninstaller.RemoveAsync(plan, chosen, attended: false);
        foreach (var item in report.Items) Console.WriteLine($"{(item.Error is null ? "removed" : "KEPT   ")}  {item.Item.Path} {item.Item.ValueName} {item.Error} {(item.InBin is null ? "" : "-> " + item.InBin)}");
        foreach (var mention in report.Mentions) Console.WriteLine($"Still points there: {mention}");
        if (report.BackupFolder is not null) Console.WriteLine($"Backup: {report.BackupFolder}");
        return report.Items.All(i => i.Error is null) ? 0 : 2;
    }

    private static void Print(UninstallPlan plan, LeftoverList left)
    {
        Console.WriteLine(plan.Name);
        Console.WriteLine($"    program      {plan.Program ?? "-"}{(plan.IsLoose ? "  (single file)" : "")}{(plan.IsHosted ? "  (runs inside another program)" : "")}");
        Console.WriteLine(plan.PackageFamily is { } family ? $"    uninstaller  Windows removes the Store app {family}" : $"    uninstaller  {(plan.Command is { } c ? $"{c.Target} {c.Arguments}" : "none")}");
        foreach (var record in plan.Records) Console.WriteLine($"    record       {record.Name}  {record.Key}");
        if (plan.Namesake is { } same) Console.WriteLine($"    same name    {same}");
        if (plan.Together.Count > 0) Console.WriteLine($"    also         {string.Join(", ", plan.Together)}");
        foreach (var item in left.Items) Console.WriteLine($"    {(item.Ticked ? "[x]" : "[ ]")} {item.Kind,-15} {item.Path}{(item.ValueName is null ? "" : "  value " + item.ValueName)}{(item.MayHoldUserData ? "  (may hold user data)" : "")}");
        foreach (var note in left.Notes) Console.WriteLine($"    note         {note}");
        Console.WriteLine();
    }
}
