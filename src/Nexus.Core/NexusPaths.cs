namespace Nexus.Core;

/// <summary>All files NEXUS writes. NEXUS_DATA redirects everything, which is how tests avoid touching real data.</summary>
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
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NEXUS");
            ShortcutArchive = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NEXUS", "Desktop shortcuts");
        }
    }

    public string Root { get; }
    public string Catalog => Path.Combine(Root, "catalog.json");
    public string ScanCache => Path.Combine(Root, "scan-cache.json");
    public string Library => Path.Combine(Root, "library.json");
    public string Settings => Path.Combine(Root, "settings.json");
    public string Icons => Path.Combine(Root, "icons");
    public string Logs => Path.Combine(Root, "logs");
    public string Backups => Path.Combine(Root, "backups");
    public string Updates => Path.Combine(Root, "updates");
    /// <summary>In Documents on purpose: the user's own shortcuts must stay findable without NEXUS.</summary>
    public string ShortcutArchive { get; }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Icons);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Backups);
    }
}
