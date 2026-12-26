using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Core.Uninstalling;
using Nexus.Windows.Discovery;

namespace Nexus.Windows.Uninstalling;

/// <summary>Reads what the rules need to know. Changes nothing. Call it on an STA thread, because shortcuts are read through the shell.</summary>
internal sealed class PcReader(UninstallPlaces places)
{
    public PcFacts Read(IReadOnlyList<AppEntry> entries) => new()
    {
        Entries = entries,
        Records = Records(),
        AppPaths = AppPaths(),
        RunEntries = RunEntries(),
        Shortcuts = Shortcuts(),
    };

    public List<UninstallRecord> Records()
    {
        var found = new List<UninstallRecord>();
        foreach (var root in places.Registry.Uninstall)
            Each(root, (path, key) =>
            {
                var record = new UninstallRecord
                {
                    Key = path,
                    Name = Text(key, "DisplayName"),
                    Publisher = Text(key, "Publisher"),
                    InstallLocation = Text(key, "InstallLocation") is { } location ? ShellLinkReader.AsPath(location) ?? location : null,
                    Icon = RegistrySource.IconFile(Text(key, "DisplayIcon")).Path,
                    UninstallString = Text(key, "UninstallString") is { } command ? Environment.ExpandEnvironmentVariables(command) : null,
                    QuietUninstallString = Text(key, "QuietUninstallString") is { } quiet ? Environment.ExpandEnvironmentVariables(quiet) : null,
                    IsHidden = Number(key, "SystemComponent") != 0,
                    NoRemove = Number(key, "NoRemove") != 0,
                };
                if (record is not { Name: null, InstallLocation: null, UninstallString: null }) found.Add(record);
            });
        return found;
    }

    private List<RegisteredProgram> AppPaths()
    {
        var found = new List<RegisteredProgram>();
        foreach (var root in places.Registry.AppPaths)
            Each(root, (path, key) =>
            {
                if (ShellLinkReader.AsPath(Text(key, "")) is { } program) found.Add(new RegisteredProgram(path, null, program));
            });
        return found;
    }

    private List<RegisteredProgram> RunEntries()
    {
        var found = new List<RegisteredProgram>();
        foreach (var path in places.Registry.Run)
            Guarded(path, () =>
            {
                using var key = RegistryPath.Open(path);
                foreach (var name in key?.GetValueNames() ?? [])
                    if (key!.GetValue(name) is string command && UninstallCommand.ProgramOf(Environment.ExpandEnvironmentVariables(command)) is { } program) found.Add(new RegisteredProgram(path, name, program));
            });
        return found;
    }

    public List<ShortcutFact> Shortcuts()
    {
        var files = places.ShortcutFolders.SelectMany(f => FolderListing.Files(f, recurse: true, ".lnk", ".url"))
            .Concat(places.FlatShortcutFolders.SelectMany(f => FolderListing.Files(f, recurse: false, ".lnk", ".url")));
        return [.. files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(f => Shortcut(f.Path)).OfType<ShortcutFact>()];
    }

    /// <summary>Null for a file that is not a readable shortcut, is a link itself, or is only in the cloud.</summary>
    public static ShortcutFact? Shortcut(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || ExeInspector.IsCloudOnly(file.Attributes) || file.LinkTarget is not null) return null;
            if (file.Extension.Equals(".url", StringComparison.OrdinalIgnoreCase)) return UrlFile.Read(path)?.Url is { } address ? new ShortcutFact(path, address) : null;
            if (!file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ShellLinkReader.Read(path) is not { } link) return null;
            var product = new char[39];
            var code = ShellInterop.MsiGetShortcutTargetW(path, product, null, new char[39]) == 0 ? ShellInterop.FromBuffer(product) : null;
            return new ShortcutFact(path, link.Target ?? link.Uri, link.Arguments, code);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read {path}", ex);
            return null;
        }
    }

    private static void Each(string root, Action<string, RegistryKey> read) => Guarded(root, () =>
    {
        using var key = RegistryPath.Open(root);
        foreach (var name in key?.GetSubKeyNames() ?? [])
            Guarded(root, () =>
            {
                using var child = key!.OpenSubKey(name);
                if (child is not null) read($"{root}\\{name}", child);
            });
    });

    private static void Guarded(string what, Action read)
    {
        try { read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Warn($"Could not read {what}", ex); }
    }

    private static string? Text(RegistryKey key, string value) => key.GetValue(value) is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static int Number(RegistryKey key, string value) => key.GetValue(value) is int number ? number : 0;
}
