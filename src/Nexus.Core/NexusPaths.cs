namespace Nexus.Core;

/// <summary>All files NaRa writes. NEXUS_DATA redirects everything, which is how tests avoid touching real data.</summary>
public sealed class NexusPaths
{
    public NexusPaths(string? root = null)
    {
        var redirected = root ?? Environment.GetEnvironmentVariable("NEXUS_DATA");
        if (!string.IsNullOrWhiteSpace(redirected))
        {
            Root = redirected;
            ShortcutArchive = Path.Combine(Root, "Desktop shortcuts");
        }
        else
        {
            Root = OwnFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), 2, DataMarks);
            ShortcutArchive = Path.Combine(OwnFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), 1, "Desktop shortcuts", "Removed apps"), "Desktop shortcuts");
        }
    }

    /// <summary>Two of them make a folder ours. Not settings.json, which every other program has as well. nara.iss has the same list.</summary>
    internal static readonly string[] DataMarks = ["library.json", "catalog.json", "scan-cache.json", @"logs\nexus.log"];

    public string Root { get; }
    public string Catalog => Path.Combine(Root, "catalog.json");
    public string ScanCache => Path.Combine(Root, "scan-cache.json");
    public string Library => Path.Combine(Root, "library.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Packs => Path.Combine(Root, "packs.json");
    public string Diary => Path.Combine(Root, "diary.json");
    public string Icons => Path.Combine(Root, "icons");
    public string Logs => Path.Combine(Root, "logs");
    public string Backups => Path.Combine(Root, "backups");
    public string Updates => Path.Combine(Root, "updates");
    /// <summary>In Documents on purpose: the user's own shortcuts must stay findable without NaRa.</summary>
    public string ShortcutArchive { get; }
    /// <summary>The folder in Documents, the way it is shown to the user.</summary>
    public string DocumentsName => @"Documents\" + Path.GetFileName(Path.GetDirectoryName(ShortcutArchive));

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Icons);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Backups);
    }

    /// <summary>
    /// Whoever used NEXUS keeps that folder. Moving it could fail halfway, and the stored paths of tidied shortcuts point into it.
    /// Other programs are called Nexus too, so the folder only counts with enough of ours inside.
    /// </summary>
    internal static string OwnFolder(string parent, int needed, params ReadOnlySpan<string> marks)
    {
        var now = Path.Combine(parent, OwnName.Now);
        var before = Path.Combine(parent, OwnName.Before);
        return !IsOurs(now, needed, marks) && IsOurs(before, needed, marks) ? before : now;
    }

    private static bool IsOurs(string folder, int needed, ReadOnlySpan<string> marks)
    {
        foreach (var mark in marks)
            if (Path.Exists(Path.Combine(folder, mark))) needed--;
        return needed <= 0;
    }
}
