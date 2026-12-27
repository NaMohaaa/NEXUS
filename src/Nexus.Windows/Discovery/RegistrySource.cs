using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>
/// The "installed programs" list. Its publisher, version and install date enrich what other sources find; on its own it
/// creates an entry only when it leads to an existing program that is clearly the app.
/// </summary>
public sealed partial class RegistrySource : IAppSource
{
    public AppSources Kind => AppSources.Registry;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        foreach (var (root, path) in UninstallKeys.All)
        {
            using var key = UninstallKeys.Open(root, path);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                ct.ThrowIfCancellationRequested();
                using var entry = UninstallKeys.Entry(key, name);
                if (entry is null) continue;
                digest.Add(name).Add(RegistryStamp.LastWrite(entry));
                // The registry says nothing when the program itself appears later or is deleted by hand.
                if (IconFile(entry.GetValue("DisplayIcon") as string).Path is { } icon) digest.Add(File.Exists(icon) ? 1 : 0);
            }
        }
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        foreach (var (root, path) in UninstallKeys.All)
        {
            using var key = UninstallKeys.Open(root, path);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                ct.ThrowIfCancellationRequested();
                using var entry = UninstallKeys.Entry(key, name);
                if (entry is not null && Read(entry, name) is { } record) found.Add(ToCandidate(record, ct));
            }
        }
        return found;
    }

    internal sealed record Record
    {
        public required string KeyPath { get; init; }
        public required string Name { get; init; }
        public string? Publisher { get; init; }
        public string? Version { get; init; }
        public string? InstallLocation { get; init; }
        public string? IconPath { get; init; }
        public int IconIndex { get; init; }
        public string? UninstallCommand { get; init; }
        public DateTimeOffset? InstalledAt { get; init; }
        public bool IsHidden { get; init; }
    }

    private static Record? Read(RegistryKey key, string keyName)
    {
        // Library games come from Steam's own manifests, which also know about unfinished downloads.
        if (keyName.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase)) return null;
        if (Text(key, "DisplayName") is not { } name) return null;
        if (Text(key, "ParentKeyName") is not null || Text(key, "ReleaseType") is not null) return null; // an update of something else

        var (icon, index) = IconFile(Text(key, "DisplayIcon"));
        var hidden = key.GetValue("SystemComponent") is int component && component != 0;
        var location = Folder(Text(key, "InstallLocation"));
        if (hidden && location is null && icon is null) return null;
        return new Record
        {
            KeyPath = key.Name,
            Name = name,
            Publisher = Publishers.Clean(Text(key, "Publisher")),
            Version = Text(key, "DisplayVersion"),
            InstallLocation = location,
            IconPath = icon,
            IconIndex = index,
            UninstallCommand = Text(key, "UninstallString"),
            InstalledAt = Date(Text(key, "InstallDate")),
            IsHidden = hidden,
        };
    }

    internal AppCandidate ToCandidate(Record record, CancellationToken ct)
    {
        var iconIsProgram = record.IconPath is { } icon && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        var folder = record.InstallLocation ?? FolderOfUninstaller(record);
        var main = record.IsHidden || Plumbing().IsMatch(record.Name) ? null : FindProgram(record, iconIsProgram, folder, ct);

        var candidate = new AppCandidate
        {
            Source = Kind,
            Name = record.Name,
            OriginPath = record.KeyPath,
            // Even without an entry of its own this links the record to the shortcut that starts the same file.
            TargetPath = main?.Path ?? (iconIsProgram ? record.IconPath : null),
            Arguments = IdentityKeys.WebAppId(record.UninstallCommand) is { } webApp ? "--app-id=" + webApp : null,
            Publisher = record.Publisher,
            Version = record.Version,
            InstallLocation = folder,
            IconPath = record.IconPath,
            IconIndex = record.IconIndex,
            InstalledAt = record.InstalledAt,
            UninstallKey = UninstallKey(record.UninstallCommand),
            EnrichOnly = main is null,
        };
        if (main is null) return candidate;
        var working = Path.GetDirectoryName(main.Path);
        return candidate with
        {
            Launch = new LaunchSpec(LaunchKind.ShellItem, main.Path, null, working),
            WorkingDirectory = working,
            Publisher = record.Publisher ?? main.CompanyName,
            Description = main.FileDescription,
        };
    }

    /// <summary>The app's program, if the record leaves no doubt which one that is.</summary>
    private static ExeFacts? FindProgram(Record record, bool iconIsProgram, string? folder, CancellationToken ct)
    {
        if (IdentityKeys.WebAppId(record.UninstallCommand) is not null) return null;
        var ownName = folder is null ? new[] { record.Name } : [Path.GetFileName(folder.TrimEnd('\\')), record.Name];
        if (iconIsProgram && !IsUninstaller(record.IconPath!) && !PathRules.IsWindowsPath(record.IconPath!) && !SharedInstallerFolder().IsMatch(record.IconPath!)
            && ExeInspector.Inspect(record.IconPath!) is { } facts && ExeRules.Score(facts, ownName) is not null) return facts;

        if (folder is null || PathRules.InstallRootOfFolder(folder) is null || PathRules.IsWindowsPath(folder + "\\") || !Directory.Exists(folder)) return null;
        var programs = ExeFolderScanner.List(folder, ct)
            .Where(p => !ExeRules.IsNeverAnApp(Path.GetFileName(p.Path)) && !IsUninstaller(p.Path))
            .Select(p => (Exe: ExeInspector.Inspect(p.Path), p.Folders))
            .Where(p => p.Exe is not null && ExeRules.Score(p.Exe, [.. p.Folders, record.Name]) >= ExeRules.ProgramFilesThreshold)
            .Take(2).ToList();
        return programs.Count == 1 ? programs[0].Exe : null;

        // "Desinstalar.exe" is easy, "fmclean.exe" is not, but a program that Windows starts by itself to remove the app is no app.
        // With arguments it can well be: "Foo.exe /uninstall".
        bool IsUninstaller(string path) =>
            UninstallKey(record.UninstallCommand) == IdentityKeys.ExeKeys(path, null).First()
            && AppNames.Fold(PathRules.FileStem(path)) != AppNames.Key(record.Name).Base;
    }

    internal static string? UninstallKey(string? command)
    {
        if (ProgramOf(command) is not { } program || PathRules.IsWindowsPath(program)) return null;
        // Qt's tool also adds and updates components, and developers look for it.
        if (PathRules.FileName(program).Equals("maintenancetool.exe", StringComparison.OrdinalIgnoreCase)) return null;
        var text = command!.Trim();
        var end = text[0] == '"' ? text.IndexOf('"', 1) + 1 : text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + 4;
        return IdentityKeys.ExeKeys(program, text[end..]).First();
    }

    /// <summary>Many installers leave InstallLocation empty but put their uninstaller next to the program.</summary>
    private static string? FolderOfUninstaller(Record record)
    {
        foreach (var text in new[] { record.IconPath, ProgramOf(record.UninstallCommand) })
        {
            if (text is null || Path.GetDirectoryName(text) is not { } folder) continue;
            if (PathRules.IsWindowsPath(text) || PathRules.InstallRoot(text) is null || SharedInstallerFolder().IsMatch(text)) continue;
            return folder;
        }
        return null;
    }

    internal static string? ProgramOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var text = command.Trim();
        if (text[0] == '"') return text.IndexOf('"', 1) is > 1 and var quote ? ShellLinkReader.AsPath(text[1..quote]) : null;
        var end = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return end > 0 ? ShellLinkReader.AsPath(text[..(end + 4)]) : null;
    }

    /// <summary>Splits "C:\App\app.exe,0"; also copes with quotes, forward slashes and negative resource ids.</summary>
    internal static (string? Path, int Index) IconFile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (null, 0);
        var text = value.Trim();
        var index = 0;
        var comma = text.LastIndexOf(',');
        if (comma > 2 && int.TryParse(text.AsSpan(comma + 1), NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var number))
            (text, index) = (text[..comma], number);
        return ShellLinkReader.AsPath(text) is { } path ? (path, index) : (null, 0);
    }

    internal static DateTimeOffset? Date(string? text) =>
        DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date) && date.Year > 1995 ? new DateTimeOffset(date) : null;

    private static string? Folder(string? text) => ShellLinkReader.AsPath(text)?.TrimEnd('\\') is { Length: > 3 } folder ? folder : null;

    private static string? Text(RegistryKey key, string value) => key.GetValue(value) is string { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    [GeneratedRegex(@"\b(?:redistributables?|runtime|sdk|drivers?|hotfix|update for|service pack|language pack|targeting pack|host fx|\.net host|webview2?|click-to-run|extensibility|prerequisites|common components|components?|maintenance service|auto updater|physx|vulkan|openal|anti-?cheat|vanguard|chipset|health check|bootstrapper|telemetry|shared framework)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Plumbing();

    [GeneratedRegex(@"\\(?:package cache|installshield installation information|common files|installer2?|clicktorun|nvidia corporation\\installer2)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SharedInstallerFolder();
}

/// <summary>The registry keys behind "Installed apps". Also used by the change watcher.</summary>
internal static class UninstallKeys
{
    private const string Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Path32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static readonly (RegistryHive Hive, string Path)[] All = [(RegistryHive.LocalMachine, Path), (RegistryHive.LocalMachine, Path32), (RegistryHive.CurrentUser, Path)];

    public static RegistryKey? Open(RegistryHive hive, string path)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return root.OpenSubKey(path);
    }

    /// <summary>Null for an entry that this user may not read or that is just being deleted. The others still count.</summary>
    public static RegistryKey? Entry(RegistryKey key, string name)
    {
        try
        {
            return key.OpenSubKey(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn($"Could not read {key.Name}\\{name}", ex);
            return null;
        }
    }
}
