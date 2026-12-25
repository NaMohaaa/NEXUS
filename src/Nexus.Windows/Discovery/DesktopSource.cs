using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>Shortcuts and programs lying on the desktops, plus those "Tidy desktop" has put away. Folders and documents are not apps.</summary>
public sealed class DesktopSource : IAppSource
{
    public AppSources Kind => AppSources.Desktop;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        foreach (var folder in Folders(options)) digest.Add(folder, FolderListing.Files(folder, recurse: false, ShortcutCandidates.LaunchableExtensions));
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        foreach (var folder in Folders(options))
            foreach (var file in FolderListing.Files(folder, recurse: false, ShortcutCandidates.LaunchableExtensions))
            {
                ct.ThrowIfCancellationRequested();
                if (ShortcutCandidates.Read(file, Kind) is { } candidate) found.Add(candidate);
            }
        return found;
    }

    private static IEnumerable<string> Folders(ScanOptions options) =>
        new[] { KnownFolders.Desktop, KnownFolders.PublicDesktop, options.ShortcutArchive }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);
}
