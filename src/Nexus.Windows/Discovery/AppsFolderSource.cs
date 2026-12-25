using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace Nexus.Windows.Discovery;

/// <summary>
/// shell:AppsFolder, the list behind Windows' own "All apps": every Store app plus every registered Start entry.
/// </summary>
public sealed class AppsFolderSource : IAppSource
{
    private const string PackageRepository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private static readonly Guid EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");
    private static readonly TimeSpan ShellDelay = TimeSpan.FromSeconds(60);

    public AppSources Kind => AppSources.AppsFolder;

    /// <summary>
    /// Listing the folder takes the shell a third of a second however little is read, so the fingerprint looks at what
    /// the list is made from instead: the registered packages and the Start Menu shortcuts.
    /// </summary>
    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        digest.Add(CultureInfo.CurrentUICulture.Name);
        var now = DateTime.UtcNow;
        var settled = true;

        using (var packages = Registry.CurrentUser.OpenSubKey(PackageRepository))
        {
            if (packages is null) return null;
            foreach (var name in packages.GetSubKeyNames()) digest.Add(name);
            Look(RegistryStamp.LastWrite(packages));
        }

        foreach (var folder in KnownFolders.StartMenus)
        {
            var files = FolderListing.Files(folder, recurse: true, ShortcutCandidates.ShortcutExtensions);
            digest.Add(folder, files);
            foreach (var file in files)
            {
                Look(file.Written);
                Look(file.Created);
            }
            Look(Directory.GetLastWriteTimeUtc(folder)); // tells of deleted shortcuts
            Look(Directory.GetLastWriteTimeUtc(Path.Combine(folder, "Programs")));
        }

        // The shell updates its list a little after the files change. A result read in that window could be stale,
        // so it must not be remembered as the answer to this state.
        return settled ? digest.Finish() : null;

        void Look(DateTime changed) => settled &= (now - changed).Duration() > ShellDelay; // Duration: a file dated 2030 is not news
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        Marshal.ThrowExceptionForHR(ShellInterop.SHGetKnownFolderItem(KnownFolders.AppsFolderId, 0, 0, typeof(ShellInterop.IShellItem).GUID, out var folder));
        object? handler = null;
        try
        {
            Marshal.ThrowExceptionForHR(folder!.BindToHandler(null, EnumItems, typeof(ShellInterop.IEnumShellItems).GUID, out handler));
            var items = (ShellInterop.IEnumShellItems)handler!;
            var packages = new PackageDirectory();
            var found = new List<AppCandidate>(256);
            while (items.Next(1, out var item, out var fetched) == ShellInterop.SOk && fetched == 1 && item is not null)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (Read(item, packages) is { } candidate) found.Add(candidate);
                }
                finally { ShellInterop.Release(item); }
            }
            // Every Windows installation has entries here. None means the shell was not ready, and that must not look like "all gone".
            return found.Count > 0 ? found : throw new InvalidOperationException("The shell returned an empty application list");
        }
        finally
        {
            ShellInterop.Release(handler);
            ShellInterop.Release(folder);
        }
    }

    private AppCandidate? Read(ShellInterop.IShellItem item, PackageDirectory packages)
    {
        var name = ShellInterop.DisplayName(item, ShellInterop.Sigdn.NormalDisplay);
        var id = ShellInterop.DisplayName(item, ShellInterop.Sigdn.ParentRelativeParsing);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) return null;

        string? family = null, target = null, arguments = null, installPath = null;
        if (((ShellInterop.IShellItem2)item).GetPropertyStore(0, typeof(ShellInterop.IPropertyStore).GUID, out var store) == ShellInterop.SOk && store is not null)
        {
            try
            {
                family = ShellInterop.GetString(store, ShellInterop.Keys.PackageFamilyName);
                installPath = ShellInterop.GetString(store, ShellInterop.Keys.PackageInstallPath);
                target = ShellInterop.GetString(store, ShellInterop.Keys.LinkTargetParsingPath);
                arguments = ShellInterop.GetString(store, ShellInterop.Keys.LinkArguments);
            }
            finally { ShellInterop.Release(store); }
        }
        return family is not null ? FromPackage(name, id, family, installPath, packages.Find(family)) : FromShortcut(name, id, target, arguments);
    }

    private AppCandidate FromPackage(string name, string aumid, string family, string? installPath, PackageDetails? package)
    {
        var kind = EntryClassifier.Classify(new ClassifierInput(name, Aumid: aumid));
        // Every game made for the Xbox app and Game Pass carries this file.
        if (kind.Kind == EntryKind.App && installPath is not null && File.Exists(Path.Combine(installPath, "MicrosoftGame.config"))) kind = new Classification(EntryKind.Game, null);
        return new AppCandidate
        {
            Source = Kind,
            Name = name,
            Launch = new LaunchSpec(LaunchKind.AppsFolder, aumid),
            Kind = kind.Kind,
            KindReason = kind.Reason,
            Aumid = aumid,
            PackageFamilyName = family,
            Publisher = package?.Publisher,
            Version = package?.Version,
            InstallLocation = package?.InstallFolder ?? installPath,
            InstalledAt = package?.InstalledAt,
        };
    }

    private AppCandidate FromShortcut(string name, string id, string? target, string? arguments)
    {
        // The id is a real AppUserModelID, a path with a known-folder prefix, a URL, or generated from the shortcut.
        var path = ShellLinkReader.AsPath(target) ?? ShellLinkReader.AsPath(id);
        var uri = path is null ? new[] { target, id }.FirstOrDefault(t => t is not null && ResolvedApp.LooksLikeUri(t)) : null;
        var isRealId = uri is null && ShellLinkReader.AsPath(id) is null && !id.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase);

        var isFolder = path is not null && ShortcutCandidates.IsFolder(path);
        var kind = EntryClassifier.Classify(new ClassifierInput(name, path ?? uri, arguments, isRealId ? id : null, isFolder));
        return ShortcutCandidates.WithFileFacts(new AppCandidate
        {
            Source = Kind,
            Name = name,
            Launch = new LaunchSpec(LaunchKind.AppsFolder, id),
            Kind = kind.Kind,
            KindReason = kind.Reason,
            Aumid = isRealId ? id : null,
            TargetPath = path ?? uri,
            Arguments = arguments,
        });
    }

    private sealed record PackageDetails(string? Publisher, string Version, string? InstallFolder, DateTimeOffset? InstalledAt);

    /// <summary>Details of installed packages, read on demand: asking for display strings loads resources and is slow.</summary>
    private sealed class PackageDirectory
    {
        private readonly Dictionary<string, Package> _byFamily = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PackageDetails?> _details = new(StringComparer.OrdinalIgnoreCase);

        public PackageDirectory()
        {
            try
            {
                foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
                    _byFamily[package.Id.FamilyName] = package;
            }
            catch (Exception ex) { Log.Warn("Could not list packages; Store apps will lack publisher and version", ex); }
        }

        public PackageDetails? Find(string family)
        {
            if (_details.TryGetValue(family, out var known)) return known;
            return _details[family] = _byFamily.TryGetValue(family, out var package) ? Read(package) : null;
        }

        private static PackageDetails Read(Package package)
        {
            var v = package.Id.Version;
            return new PackageDetails(
                Resolve(package, Try(() => package.PublisherDisplayName)),
                $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                Try(() => package.InstalledPath),
                Try(() => (DateTimeOffset?)package.InstalledDate) is { Year: > 2000 } date ? date : null);
        }

        private static string? Resolve(Package package, string? text)
        {
            if (text is not null && text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
            {
                var resource = text["ms-resource:".Length..].TrimStart('/');
                var path = resource.Contains('/') ? resource : "Resources/" + resource;
                text = ShellInterop.LoadIndirect($"@{{{package.Id.FullName}?ms-resource://{package.Id.Name}/{path}}}");
            }
            return Publishers.Clean(text);
        }

        // Single properties fail for packages that are being updated or whose files are damaged.
        private static T? Try<T>(Func<T?> read)
        {
            try { return read(); }
            catch (Exception) { return default; }
        }
    }
}
