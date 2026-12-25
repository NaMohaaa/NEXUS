using System.Globalization;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>Shortcuts of the user's and the machine's Start Menu.</summary>
public sealed class StartMenuSource : IAppSource
{
    public AppSources Kind => AppSources.StartMenu;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        digest.Add(CultureInfo.CurrentUICulture.Name); // names of Windows' own tools follow the display language
        foreach (var folder in KnownFolders.StartMenus) digest.Add(folder, FolderListing.Files(folder, recurse: true, [.. ShortcutCandidates.ShortcutExtensions, "desktop.ini"]));
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        var names = new LocalizedNames();
        // Programs that merely start with Windows are not Start Menu entries, although their folder is inside.
        string?[] startup = [KnownFolders.Startup, KnownFolders.CommonStartup];
        foreach (var folder in KnownFolders.StartMenus)
            foreach (var file in FolderListing.Files(folder, recurse: true, ShortcutCandidates.ShortcutExtensions))
            {
                ct.ThrowIfCancellationRequested();
                if (Array.Exists(startup, s => s is not null && PathRules.IsUnder(file.Path, s))) continue;
                if (ShortcutCandidates.Read(file, Kind, names.For(file.Path)) is { } candidate) found.Add(candidate);
            }
        return found;
    }
}
