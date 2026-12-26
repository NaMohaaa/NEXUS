using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>Installed games according to the manifests of Steam and the Epic Games Store.</summary>
public sealed class GameLibrarySource : IAppSource
{
    public AppSources Kind => AppSources.Games;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        var steam = SteamFolders();
        foreach (var library in SteamLibraries(steam)) digest.Add(library, FolderListing.Files(library, recurse: false, ".acf"));
        digest.Add(EpicManifests, FolderListing.Files(EpicManifests, recurse: false, ".item"));
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        ScanSteam(found, ct);
        ScanEpic(found, ct);
        return found;
    }

    // ---- Steam -----------------------------------------------------------------------------------

    private void ScanSteam(List<AppCandidate> found, CancellationToken ct)
    {
        var steam = SteamFolders();
        var seen = new HashSet<string>();
        foreach (var library in SteamLibraries(steam))
            foreach (var file in FolderListing.Files(library, recurse: false, ".acf"))
            {
                ct.ThrowIfCancellationRequested();
                if (!Path.GetFileName(file.Path).StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase)) continue;
                if (ReadText(file.Path) is not { } text || GameManifests.Steam(text) is not { } game) continue;
                var folder = Path.Combine(library, "common", game.InstallFolder);
                if (!Directory.Exists(folder) || !seen.Add(game.Id)) continue;
                var (icon, index) = SteamIcon(game.Id, steam);
                found.Add(new AppCandidate
                {
                    Source = Kind,
                    Name = game.Name,
                    Launch = new LaunchSpec(LaunchKind.Uri, game.LaunchUri),
                    Kind = game.Kind,
                    OriginPath = file.Path,
                    InstallLocation = folder,
                    IconPath = icon,
                    IconIndex = index,
                    InstalledAt = new DateTimeOffset(Directory.GetCreationTimeUtc(folder), TimeSpan.Zero),
                });
            }
    }

    /// <summary>Folders Steam may be installed in. Its registry value can name the folder above or below the real one.</summary>
    private static List<string> SteamFolders()
    {
        var folders = new List<string>();
        foreach (var (hive, key, value) in new[]
                 {
                     (RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                     (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                     (RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
                 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var steam = root.OpenSubKey(key);
            if (ShellLinkReader.AsPath(steam?.GetValue(value) as string) is not { } path) continue;
            path = path.TrimEnd('\\');
            Add(path);
            Add(Path.Combine(path, "Steam"));
            if (Path.GetDirectoryName(path) is { } parent) Add(parent);
        }
        return folders;

        void Add(string folder)
        {
            if (folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
            if (Directory.Exists(Path.Combine(folder, "steamapps")) || File.Exists(Path.Combine(folder, "config", "libraryfolders.vdf"))) folders.Add(folder);
        }
    }

    internal static List<string> SteamLibraryFolders() => SteamLibraries(SteamFolders());

    /// <summary>The "steamapps" folder of every library on every drive that is present.</summary>
    private static List<string> SteamLibraries(List<string> steamFolders)
    {
        var libraries = new List<string>();
        foreach (var steam in steamFolders)
            foreach (var list in new[] { Path.Combine(steam, "steamapps", "libraryfolders.vdf"), Path.Combine(steam, "config", "libraryfolders.vdf") })
                if (File.Exists(list) && ReadText(list) is { } text)
                    libraries.AddRange(GameManifests.SteamLibraries(text).Select(ShellLinkReader.AsPath).OfType<string>());

        // Steam's own list first: it has the paths in their proper spelling, the registry has them in lower case.
        libraries.AddRange(steamFolders);
        return [.. libraries.Select(l => Path.Combine(l.TrimEnd('\\'), "steamapps")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists)];
    }

    private static (string? Path, int Index) SteamIcon(string appId, List<string> steamFolders)
    {
        foreach (var (hive, path) in UninstallKeys.All)
        {
            using var key = UninstallKeys.Open(hive, $@"{path}\Steam App {appId}");
            var (icon, index) = RegistrySource.IconFile(key?.GetValue("DisplayIcon") as string);
            if (icon is not null && File.Exists(icon)) return (icon, index);
        }
        foreach (var steam in steamFolders)
        {
            var cache = Path.Combine(steam, "appcache", "librarycache");
            // Older clients: "381210_icon.jpg". Newer ones: "381210\<sha1>.jpg", the only file there named by hash.
            if (Path.Combine(cache, appId + "_icon.jpg") is var old && File.Exists(old)) return (old, 0);
            var newer = FolderListing.Files(Path.Combine(cache, appId), recurse: false, ".jpg")
                .Find(f => Path.GetFileNameWithoutExtension(f.Path) is { Length: 40 } name && name.All(char.IsAsciiHexDigit));
            if (newer.Path is not null) return (newer.Path, 0);
        }
        return (null, 0);
    }

    // ---- Epic ------------------------------------------------------------------------------------

    private static string? EpicManifests =>
        KnownFolders.ProgramData is { } data ? Path.Combine(data, "Epic", "EpicGamesLauncher", "Data", "Manifests") : null;

    private void ScanEpic(List<AppCandidate> found, CancellationToken ct)
    {
        foreach (var file in FolderListing.Files(EpicManifests, recurse: false, ".item"))
        {
            ct.ThrowIfCancellationRequested();
            if (ReadText(file.Path) is not { } text || GameManifests.Epic(text) is not { } game || !Directory.Exists(game.InstallFolder)) continue;
            var program = Path.Combine(game.InstallFolder, game.Executable!);
            found.Add(new AppCandidate
            {
                Source = Kind,
                Name = game.Name,
                Launch = new LaunchSpec(LaunchKind.Uri, game.LaunchUri),
                Kind = game.Kind,
                OriginPath = file.Path,
                TargetPath = File.Exists(program) ? program : null,
                InstallLocation = game.InstallFolder,
                IconPath = File.Exists(program) ? program : null,
                InstalledAt = new DateTimeOffset(Directory.GetCreationTimeUtc(game.InstallFolder), TimeSpan.Zero),
            });
        }
    }

    private static string? ReadText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Unreadable game manifest {path}", ex);
            return null;
        }
    }
}
