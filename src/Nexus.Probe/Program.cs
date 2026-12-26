using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Core.Storage;
using Nexus.Probe;
using Nexus.Windows.Discovery;

Console.OutputEncoding = Encoding.UTF8;

// Its own data folder unless told otherwise: trying things out must not disturb the app's cache.
var paths = new NexusPaths(Environment.GetEnvironmentVariable("NEXUS_DATA") ?? Path.Combine(Path.GetTempPath(), "nexus-probe"));
paths.EnsureCreated();
Log.Init(paths.Logs);

var command = args.FirstOrDefault()?.ToLowerInvariant();
var flags = args.Where(a => a.StartsWith("--", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
var options = new ScanOptions
{
    Force = flags.Contains("--force"),
    ExtraFolders = [.. args.Where(a => a.StartsWith("--extra=", StringComparison.Ordinal)).Select(a => a["--extra=".Length..])],
    ShortcutArchive = paths.ShortcutArchive,
};

switch (command)
{
    case "scan": return await ScanAsync();
    case "dupes": return await DupesAsync();
    case "why" when args.Length > 1: return await WhyAsync(args[1]);
    case "watch": return Watch();
    case "store" when args.Length > 1: return await StoreAsync(args[1], flags.Contains("--install"));
    case "installed": return await InstalledAsync();
    case "uninstall-plan" when args.Length > 1: return await UninstallCommands.PlanAsync((await RunAsync()).Catalog.Entries, flags.Contains("--all") ? null : args[1], new NexusPaths());
    case "uninstall" when args.Length > 1: return await UninstallCommands.RemoveAsync((await RunAsync()).Catalog.Entries, args[1], flags.Contains("--yes"), new NexusPaths());
    default:
        Console.WriteLine("""
            nexus-probe scan [--force] [--all] [--json] [--extra=<folder>]
                               what NaRa finds on this PC (--all includes uninstallers, manuals, links)
            nexus-probe dupes  pairs that look alike and deserve a second look
            nexus-probe why <text>
                               every raw finding and the merged entry behind a name
            nexus-probe installed
                               what is installed and in WinGet too: "Add apps from this PC" in a pack offers it
            nexus-probe watch  change notifications until Enter is pressed
            nexus-probe uninstall-plan <app name> | --all
                               what "Force uninstall" would offer and tick; changes nothing
            nexus-probe uninstall <exact app name> --yes
                               does it, on build machines only (CI must be set)
            """);
        return 1;
}

async Task<CatalogChange> RunAsync()
{
    var service = new CatalogService(paths, WindowsDiscovery.CreateSources(), new ProbeCategorizer());
    service.LoadCache();
    return await service.RescanAsync(options);
}

async Task<int> ScanAsync()
{
    var change = await RunAsync();
    var shown = flags.Contains("--all") ? change.Catalog.Entries : [.. change.Catalog.Entries.Where(e => !e.IsHelper)];
    if (flags.Contains("--json"))
    {
        Console.WriteLine(JsonSerializer.Serialize(change.Catalog with { Entries = shown }, NexusJson.Default.Catalog));
        return 0;
    }

    Table(["Source", "Found", "ms", "Cached", "Error"], change.Reports.Select(r => new[] { r.Source.ToString(), r.Found.ToString(), r.DurationMs.ToString("0"), r.FromCache ? "yes" : "", r.Error ?? "" }));
    Console.WriteLine();
    Table(["Name", "Kind", "Category", "Publisher", "Sources", "Launch", "Target"], shown.Select(e => new[]
    {
        Cut(e.Name, 46), e.Kind + (e.KindReason is null ? "" : $" ({e.KindReason})"), e.AutoCategory, Cut(e.Publisher ?? "", 26), Short(e.Sources), e.Launch.Kind.ToString(),
        (e.TargetPath ?? e.Launch.Target) + (e.Arguments is null ? "" : "  " + Cut(e.Arguments, 50)),
    }));
    Console.WriteLine();
    foreach (var kind in change.Catalog.Entries.GroupBy(e => e.Kind).OrderBy(g => g.Key)) Console.WriteLine($"{kind.Key,-12} {kind.Count(),4}");
    Console.WriteLine($"{"Total",-12} {change.Catalog.Entries.Count,4}   scan {change.DurationMs:0} ms, +{change.Added.Count} -{change.Removed.Count} ~{change.Updated.Count}");
    foreach (var entry in change.Updated) Console.WriteLine($"  updated: {entry.Name}");
    return change.Reports.Any(r => r.Error is not null) ? 2 : 0;
}

async Task<int> DupesAsync()
{
    var entries = (await RunAsync()).Catalog.Entries.Where(e => !e.IsHelper).ToList();
    var pairs = 0;
    for (var i = 0; i < entries.Count; i++)
        for (var j = i + 1; j < entries.Count; j++)
        {
            var (a, b) = (entries[i], entries[j]);
            var sameName = AppNames.Key(a.Name).Base == AppNames.Key(b.Name).Base;
            var sameFile = a.TargetPath is not null && b.TargetPath is not null && PathRules.SamePath(a.TargetPath, b.TargetPath);
            if (!sameName && !sameFile) continue;
            pairs++;
            Console.WriteLine(sameName && sameFile ? "same name, same file" : sameName ? "same name" : "same file");
            foreach (var e in new[] { a, b }) Console.WriteLine($"    {e.Name}  [{Short(e.Sources)}]  {e.TargetPath ?? e.Launch.Target}  {e.Arguments}");
        }
    Console.WriteLine($"{pairs} pairs");
    return 0;
}

async Task<int> WhyAsync(string text)
{
    var change = await RunAsync();
    var cache = JsonFile.Load(paths.ScanCache, NexusJson.Default.ScanCache);
    Console.WriteLine("Findings:");
    foreach (var c in cache?.Snapshots.SelectMany(s => s.Candidates).Where(c => Mentions(c.Name, c.TargetPath, c.OriginPath, c.Aumid)) ?? [])
    {
        Console.WriteLine($"  [{c.Source}] {c.Name}  {c.Kind} {c.KindReason}{(c.EnrichOnly ? "  (details only)" : "")}");
        foreach (var (label, value) in new[] { ("found", c.OriginPath), ("target", c.TargetPath), ("args", c.Arguments), ("aumid", c.Aumid), ("publisher", c.Publisher), ("version", c.Version), ("folder", c.InstallLocation), ("icon", c.IconPath) })
            if (value is not null) Console.WriteLine($"      {label,-10}{value}");
        Console.WriteLine($"      {"keys",-10}{string.Join("  ", IdentityKeys.For(c))}");
    }
    Console.WriteLine("Entries:");
    foreach (var e in change.Catalog.Entries.Where(e => Mentions(e.Name, e.TargetPath, e.Aumid, string.Join('|', e.Keys))))
        Console.WriteLine(JsonSerializer.Serialize(e, NexusJson.Default.AppEntry));
    return 0;

    bool Mentions(params string?[] fields) => fields.Any(f => f is not null && f.Contains(text, StringComparison.OrdinalIgnoreCase));
}

int Watch()
{
    using var watcher = new ChangeWatcher();
    var clock = Stopwatch.StartNew();
    watcher.Changed += (_, sources) => Console.WriteLine($"{clock.Elapsed:mm\\:ss\\.fff}  {sources}");
    watcher.Start(options);
    Console.WriteLine("Watching. Press Enter to stop.");
    Console.ReadLine();
    return 0;
}

static string Short(AppSources sources) => string.Join('+', Enum.GetValues<AppSources>().Where(s => s is not (AppSources.None or AppSources.All) && sources.HasFlag(s))
    .Select(s => s switch { AppSources.AppsFolder => "AF", AppSources.StartMenu => "SM", AppSources.Desktop => "DT", AppSources.Registry => "RG", AppSources.AppPaths => "AP", AppSources.ProgramFolders => "PF", AppSources.Games => "GM", _ => "MN" }));

static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

static void Table(string[] header, IEnumerable<string[]> rows)
{
    var all = rows.Prepend(header).ToList();
    var widths = header.Select((_, i) => all.Max(r => r[i].Length)).ToArray();
    foreach (var row in all) Console.WriteLine(string.Join("  ", row.Select((cell, i) => i == row.Length - 1 ? cell : cell.PadRight(widths[i]))));
}

// What "Get apps" finds. With --install it installs the app with exactly this id, for trying it on a throwaway machine.
static async Task<int> StoreAsync(string text, bool install)
{
    var store = new Nexus.Windows.Store.WingetStore();
    var clock = Stopwatch.StartNew();
    Console.WriteLine($"{await store.OpenAsync()} after {clock.ElapsedMilliseconds} ms");
    if (!install)
    {
        foreach (var app in await store.SearchAsync(text)) Console.WriteLine($"  {app.Name,-40} {app.Id,-45} {(app.Installed is null ? "" : "here: " + app.Installed)}");
        Console.WriteLine($"{clock.ElapsedMilliseconds} ms");
    }
    var details = await store.GetDetailsAsync(text);
    if (details is null) return install ? 1 : 0;
    Console.WriteLine($"{details}\n{clock.ElapsedMilliseconds} ms");
    if (!install) return 0;
    var result = await store.InstallAsync(text, details.Terms.Count == 0, new Printer());
    Console.WriteLine($"{result}\n{clock.ElapsedMilliseconds} ms");
    return result.Ok ? 0 : 1;
}

static async Task<int> InstalledAsync()
{
    var clock = Stopwatch.StartNew();
    var apps = await new Nexus.Windows.Store.WingetStore().InstalledAsync();
    foreach (var app in apps) Console.WriteLine($"  {app.Name,-50} {app.Id,-45} {app.Installed,-20} {(Nexus.Core.Packs.PackRules.IsRuntime(app.Id) ? "left out" : "")}");
    Console.WriteLine($"{apps.Count} after {clock.ElapsedMilliseconds} ms");
    return 0;
}

file sealed class Printer : IProgress<Nexus.Core.Store.StoreProgress>
{
    public void Report(Nexus.Core.Store.StoreProgress value) => Console.WriteLine($"  {value}");
}
