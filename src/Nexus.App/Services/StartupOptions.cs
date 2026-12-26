namespace Nexus.App.Services;

/// <summary>Command line, also forwarded to the running instance when NEXUS is started twice.</summary>
public sealed record StartupOptions
{
    /// <summary>Started by Windows at sign-in, so "start minimized" applies.</summary>
    public bool Autostart { get; init; }
    public bool Minimized { get; init; }
    public bool Search { get; init; }
    public bool Settings { get; init; }
    public bool Rescan { get; init; }
    public bool Quit { get; init; }
    /// <summary>Started by the setup of a new version that was run from inside NEXUS.</summary>
    public bool Updated { get; init; }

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
                _ => o,
            };
        }
        return o;
    }
}
