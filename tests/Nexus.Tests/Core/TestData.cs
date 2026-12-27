using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Tests.CoreServices;

/// <summary>A private data folder that disappears after the test.</summary>
internal sealed class TestData : IDisposable
{
    public TestData()
    {
        var root = Environment.GetEnvironmentVariable("NEXUS_DATA");
        Folder = Path.Combine(Path.GetFullPath(string.IsNullOrWhiteSpace(root) ? Path.GetTempPath() : root), "nexus-core-tests", Guid.NewGuid().ToString("N"));
        Paths = new NexusPaths(Folder);
        Paths.EnsureCreated();
    }

    public string Folder { get; }
    public NexusPaths Paths { get; }

    public static AppEntry Entry(string id, string? name = null, params string[] keys) => new()
    {
        Id = id,
        Name = name ?? id,
        Launch = new LaunchSpec(LaunchKind.ShellItem, $@"C:\Apps\{id}.exe"),
        Keys = keys,
    };

    /// <summary>For work that happens on a timer. Generous, because build machines stall.</summary>
    public static bool Eventually(Func<bool> condition) => SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(15));

    public void Dispose()
    {
        try { Directory.Delete(Folder, recursive: true); }
        catch (IOException) { /* a virus scanner still looks at it; the folder is unique, so leaving it is harmless */ }
    }
}

/// <summary>Without looking at what would be started.</summary>
internal static class BackupShortcuts
{
    public static void Import(this BackupService backup, string path) => backup.Import(backup.Review(path, []));
    public static IReadOnlyList<ImportedCommand> Review(this BackupService backup, string path) => backup.Review(path, []).Commands;
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
