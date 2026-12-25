using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>
/// Programs without any shortcut: one best guess per folder of Program Files and AppData, and everything startable
/// in the folders the user added.
/// </summary>
public sealed class ProgramFoldersSource : IAppSource
{
    // Parts of Windows, shared components and stores with their own source.
    private static readonly HashSet<string> SkippedInProgramFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Common Files", "dotnet", "InstallShield Installation Information", "Internet Explorer", "Microsoft.NET", "ModifiableWindowsApps", "MSBuild",
        "Reference Assemblies", "Uninstall Information", "Windows Defender", "Windows Defender Advanced Threat Protection", "Windows Kits", "Windows Mail",
        "Windows Media Player", "Windows Multimedia Platform", "Windows NT", "Windows Photo Viewer", "Windows Portable Devices", "Windows Security",
        "Windows Sidebar", "WindowsApps", "WindowsPowerShell", "Package Cache",
    };

    private static readonly HashSet<string> SkippedInAppData = new(StringComparer.OrdinalIgnoreCase)
    {
        "Programs", "Temp", "Microsoft", "Packages", "Package Cache", "CrashDumps", "D3DSCache", "NuGet", "npm-cache", "npm", "pip", "NVIDIA", "Publishers",
        "ConnectedDevicesPlatform", "Comms", "VirtualStore", "Downloaded Installations", "SquirrelTemp", "Google", "assembly", "Apps",
    };

    private sealed record Root(string? Folder, bool IsAppData)
    {
        public double Threshold => IsAppData ? ExeRules.AppDataThreshold : ExeRules.ProgramFilesThreshold;
        public HashSet<string> Skipped => IsAppData ? SkippedInAppData : SkippedInProgramFiles;
        public List<FoundExe> List(string folder, CancellationToken ct) => ExeFolderScanner.List(folder, ct, IsAppData ? ExeFolderScanner.Brief : ExeFolderScanner.Thorough);
    }

    public AppSources Kind => AppSources.ProgramFolders;

    /// <summary>The programs themselves are the fingerprint: AppData folders change constantly for reasons that do not matter here.</summary>
    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        foreach (var (_, _, programs) in Walk(ct))
            foreach (var exe in programs) Add(exe);

        foreach (var extra in options.ExtraFolders)
        {
            digest.Add(extra, FolderListing.Files(extra, recurse: false, ShortcutCandidates.LaunchableExtensions));
            foreach (var folder in ExeFolderScanner.SubFolders(extra))
                foreach (var exe in ExeFolderScanner.List(folder, ct)) Add(exe);
        }
        return digest.Finish();

        void Add(FoundExe exe) => digest.Add(exe.Path).Add(exe.Size).Add(exe.Written);
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        foreach (var (root, folder, programs) in Walk(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (ExeFolderScanner.PickBest(programs, root.Threshold, needNameMatch: root.IsAppData) is { } best) found.Add(Candidate(best, folder));
        }

        foreach (var extra in options.ExtraFolders) ScanExtra(extra, found, ct);
        return found;
    }

    /// <summary>
    /// All install folders with their programs, in a fixed order. This is most of the work of a scan that finds nothing new
    /// and it is spent waiting for the file system, so a few folders are listed at a time.
    /// </summary>
    private static (Root Root, string Folder, List<FoundExe> Programs)[] Walk(CancellationToken ct)
    {
        var folders = Roots().SelectMany(root => Folders(root).Select(folder => (Root: root, Folder: folder))).ToArray();
        var result = new (Root, string, List<FoundExe>)[folders.Length];
        Parallel.For(0, folders.Length, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct },
            i => result[i] = (folders[i].Root, folders[i].Folder, folders[i].Root.List(folders[i].Folder, ct)));
        return result;
    }

    private void ScanExtra(string extra, List<AppCandidate> found, CancellationToken ct)
    {
        if (!Directory.Exists(extra)) return;
        var files = FolderListing.Files(extra, recurse: false, ShortcutCandidates.LaunchableExtensions);
        // Libraries next to the programs mean this is the folder of one app, not a collection of portable ones.
        if (FolderListing.Files(extra, recurse: false, ".dll").Count > 0)
        {
            var programs = files.Where(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FoundExe(f.Path, f.Size, f.Written, [Path.GetFileName(extra.TrimEnd('\\'))]));
            if (ExeFolderScanner.PickBest(programs, ExeRules.ExtraFolderThreshold, needNameMatch: false) is { } main) found.Add(Candidate(main, extra));
            files.RemoveAll(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        }

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!file.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                if (ShortcutCandidates.Read(file, Kind) is { } shortcut) found.Add(shortcut);
            }
            // A portable program stands on its own, so its own name takes the place of the folder's.
            else if (ExeInspector.Inspect(file.Path) is { } facts && ExeRules.Score(facts, [Path.GetFileNameWithoutExtension(file.Path)]) >= ExeRules.ExtraFolderThreshold)
                found.Add(Candidate(facts, folder: null));
        }

        foreach (var folder in ExeFolderScanner.SubFolders(extra))
            if (ExeFolderScanner.PickBest(ExeFolderScanner.List(folder, ct), ExeRules.ExtraFolderThreshold, needNameMatch: false) is { } best)
                found.Add(Candidate(best, folder));
    }

    private AppCandidate Candidate(ExeFacts exe, string? folder) => FromExe(exe, Kind, exe.Path, ExeRules.DisplayName(exe, folder is null ? null : Path.GetFileName(folder.TrimEnd('\\')))) with
    {
        InstallLocation = folder,
        InstalledAt = CreatedAt(folder ?? exe.Path),
    };

    internal static AppCandidate FromExe(ExeFacts exe, AppSources source, string origin, string name)
    {
        var folder = Path.GetDirectoryName(exe.Path);
        var kind = EntryClassifier.Classify(new ClassifierInput(name, exe.Path));
        return new AppCandidate
        {
            Source = source,
            Name = name,
            Launch = new LaunchSpec(LaunchKind.ShellItem, exe.Path, null, folder),
            Kind = kind.Kind,
            KindReason = kind.Reason,
            OriginPath = origin,
            TargetPath = exe.Path,
            WorkingDirectory = folder,
            Publisher = exe.CompanyName,
            Version = exe.Version,
            Description = exe.FileDescription,
        };
    }

    private static DateTimeOffset? CreatedAt(string path)
    {
        var time = Directory.Exists(path) ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path);
        return time.Year > 1990 ? new DateTimeOffset(time, TimeSpan.Zero) : null;
    }

    private static IEnumerable<Root> Roots()
    {
        yield return new Root(KnownFolders.ProgramFiles, IsAppData: false);
        if (!string.Equals(KnownFolders.ProgramFiles, KnownFolders.ProgramFilesX86, StringComparison.OrdinalIgnoreCase))
            yield return new Root(KnownFolders.ProgramFilesX86, IsAppData: false);
        yield return new Root(KnownFolders.UserProgramFiles, IsAppData: false);
        yield return new Root(KnownFolders.LocalAppData, IsAppData: true);
        yield return new Root(KnownFolders.RoamingAppData, IsAppData: true);
    }

    private static IEnumerable<string> Folders(Root root)
    {
        if (root.Folder is null) yield break;
        foreach (var folder in ExeFolderScanner.SubFolders(root.Folder))
        {
            var name = Path.GetFileName(folder);
            // "arduino-ide-updater", "canva-updater": download folders of Electron apps.
            if (!root.Skipped.Contains(name) && !name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase)) yield return folder;
        }
    }
}
