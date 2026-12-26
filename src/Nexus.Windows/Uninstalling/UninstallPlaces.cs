using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Discovery;

namespace Nexus.Windows.Uninstalling;

/// <summary>Every place the uninstaller looks at or keeps its hands off. Tests build their own; only <see cref="OfThisPc"/> names real ones.</summary>
public sealed record UninstallPlaces
{
    public required ProtectedPlaces Folders { get; init; }
    public required RegistryPlaces Registry { get; init; }
    /// <summary>Folders whose shortcuts are looked at, with everything below them.</summary>
    public IReadOnlyList<string> ShortcutFolders { get; init; } = [];
    /// <summary>Folders whose own shortcuts are looked at, but not those in folders inside: the desktop also holds the user's folders.</summary>
    public IReadOnlyList<string> FlatShortcutFolders { get; init; } = [];
    /// <summary>Where the registry backups go.</summary>
    public required string BackupFolder { get; init; }

    private const string Version = @"\Microsoft\Windows\CurrentVersion\";
    private static readonly string[] Roots = [@"HKEY_LOCAL_MACHINE\SOFTWARE", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node", @"HKEY_CURRENT_USER\Software"];

    public static UninstallPlaces OfThisPc(NexusPaths paths)
    {
        string local = KnownFolders.LocalAppData, roaming = KnownFolders.RoamingAppData;
        var profile = Known("5E6C858F-0E22-4760-9AFE-EA3317B67173") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Path.GetDirectoryName(local)!;
        var low = Known("A520A1A4-1780-4FF6-BD18-167343C5AF16") ?? Path.Combine(appData, "LocalLow");
        var programs = Present(KnownFolders.ProgramFiles, KnownFolders.ProgramFilesX86, KnownFolders.UserProgramFiles, Known("6D809377-6AF0-444B-8957-A3773F02200E"), Environment.GetEnvironmentVariable("ProgramW6432"));
        var data = Present(roaming, local, low, KnownFolders.ProgramData);
        var startMenus = KnownFolders.StartMenus.ToList();
        var documents = Path.GetDirectoryName(paths.ShortcutArchive)!;

        var folders = new ProtectedPlaces
        {
            ProgramRoots = programs,
            DataRoots = data,
            Shared = [.. Present(Known("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB"), Known("BCBD3057-CA5C-4622-B42D-BC56DB0AE516")), .. GameLibraries()],
            Sealed =
            [
                .. Present(KnownFolders.Windows, Known("F7F1ED05-9F6D-47A2-AAAE-29D317C6F066"), Known("DE974D24-D9C6-4D3E-BF91-F4455120B917"), Known("FD228CB7-AE11-4AE3-864C-16F3910AB8FE"),
                    paths.Root, documents, AppContext.BaseDirectory.TrimEnd('\\'), Path.Combine(local, OwnName.Now), Path.Combine(local, OwnName.Before), Path.Combine(local, "Programs", OwnName.Now), Path.Combine(local, "Programs", OwnName.Before), Path.GetTempPath().TrimEnd('\\')),
                .. data.Select(d => Path.Combine(d, "Microsoft")), Path.Combine(local, "Packages"), Path.Combine(local, "Temp"), Path.Combine(low, "Temp"),
                .. startMenus,
            ],
            Personal = [.. PersonalFolders(profile)],
            Users = Known("0762D272-C50A-4BB0-A382-697DCD729B80") ?? Path.GetDirectoryName(profile),
            Profile = profile,
            AppData = appData,
        };
        return new UninstallPlaces
        {
            Folders = folders,
            Registry = new RegistryPlaces
            {
                Uninstall = [.. Roots.Select(r => r + Version + "Uninstall")],
                AppPaths = [.. Roots.Select(r => r + Version + "App Paths")],
                Run = [.. Roots.SelectMany(r => new[] { r + Version + "Run", r + Version + "RunOnce" })],
            },
            ShortcutFolders = [.. startMenus, .. Present(Path.Combine(roaming, @"Microsoft\Internet Explorer\Quick Launch"))],
            FlatShortcutFolders = Present(KnownFolders.Desktop, KnownFolders.PublicDesktop, paths.ShortcutArchive),
            BackupFolder = Path.Combine(documents, "Removed apps"),
        };
    }

    private static IEnumerable<string> PersonalFolders(string profile)
    {
        // Desktop, Documents, Downloads, Pictures, Music, Videos, Saved Games, Favorites, Contacts, Links, Searches, 3D Objects, Public, OneDrive.
        foreach (var id in new[]
                 {
                     "B4BFCC3A-DB2C-424C-B029-7FE99A87C641", "FDD39AD0-238F-46AF-ADB4-6C85480369C7", "374DE290-123F-4565-9164-39C4925E467B", "33E28130-4E1E-4676-835A-98395C3BC3BB",
                     "4BD8D571-6D19-48D3-BE97-422220080E43", "18989B1D-99B5-455B-841C-AB7C74E4DDFC", "4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4", "1777F761-68AD-4D8A-87BD-30B759FA33DD",
                     "56784854-C6CB-462B-8169-88E350ACB882", "BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968", "7D1D3A04-DEBB-4115-95CF-2F29DA2920DA", "31C0DD25-9439-4F12-BF41-7FF4EDA38722",
                     "DFDF76A2-C82A-4D63-906A-5644AC457385", "A52BBA46-E9E1-435F-B3D9-28DAA648C0F6",
                 })
            if (Known(id) is { } folder) yield return folder;
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (PathGuard.Canonical(Environment.GetEnvironmentVariable(name)) is { } drive) yield return drive;
        using var accounts = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
        foreach (var name in accounts?.GetSubKeyNames() ?? [])
        {
            using var account = accounts!.OpenSubKey(name);
            if (PathGuard.Canonical(account?.GetValue("UserFolder") as string) is { } drive) yield return drive;
        }
        yield return Path.Combine(profile, "OneDrive");
    }

    /// <summary>Folders that hold one folder per game.</summary>
    private static IEnumerable<string> GameLibraries()
    {
        foreach (var steam in GameLibrarySource.SteamLibraryFolders()) { yield return steam; yield return Path.Combine(steam, "common"); }
        foreach (var candidate in new GameLibrarySource().Scan(new ScanOptions(), default))
            if (candidate.InstallLocation is { } game && PathGuard.Canonical(game) is { Length: > 3 } plain && Path.GetDirectoryName(plain) is { Length: > 3 } library) yield return library;
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var gog = machine.OpenSubKey(@"SOFTWARE\GOG.com\Games");
        foreach (var name in gog?.GetSubKeyNames() ?? [])
        {
            using var game = gog!.OpenSubKey(name);
            if (PathGuard.Canonical(game?.GetValue("path") as string) is { Length: > 3 } path && Path.GetDirectoryName(path) is { Length: > 3 } library) yield return library;
        }
    }

    private static string? Known(string id) => KnownFolders.Path(new Guid(id));

    private static string[] Present(params IEnumerable<string?> paths) =>
        [.. paths.Select(PathGuard.Canonical).OfType<string>().Where(p => p.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase)];
}
