using Nexus.Core.Packs;

namespace Nexus.App.Services;

/// <summary>Command line, also forwarded to the running instance when NaRa is started twice.</summary>
public sealed record StartupOptions
{
    /// <summary>Started by Windows at sign-in, so "start minimized" applies.</summary>
    public bool Autostart { get; init; }
    public bool Minimized { get; init; }
    public bool Search { get; init; }
    public bool Settings { get; init; }
    public bool Rescan { get; init; }
    public bool Quit { get; init; }
    /// <summary>Started by the setup of a new version that was run from inside NaRa.</summary>
    public bool Updated { get; init; }
    /// <summary>A pack file that was double-clicked in Explorer.</summary>
    public string? Pack { get; init; }

    /// <summary>The running copy has another current folder, so it needs the whole path.</summary>
    public static string[] WithFullPaths(string[] args) => [.. args.Select(a => PackFile.IsPack(a) ? Path.GetFullPath(a) : a)];

    public static StartupOptions Parse(IEnumerable<string> args)
    {
        var o = new StartupOptions();
        foreach (var arg in args)
        {
            o = arg.TrimStart('-', '/').ToLowerInvariant() switch
            {
                "autostart" => o with { Autostart = true },
                "minimized" => o with { Minimized = true },
                "search" => o with { Search = true },
                "settings" => o with { Settings = true },
                "rescan" => o with { Rescan = true },
                "quit" => o with { Quit = true },
                "updated" => o with { Updated = true },
                _ when PackFile.IsPack(arg) => o with { Pack = arg },
                _ => o,
            };
        }
        return o;
    }
}
