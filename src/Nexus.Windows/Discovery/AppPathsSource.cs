using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>
/// "App Paths" makes programs startable by file name. Most entries are plumbing, so only convincing apps are taken, and
/// the merger drops those whose folder is already known.
/// </summary>
public sealed partial class AppPathsSource : IAppSource
{
    private const string Path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string Path32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths";
    private static readonly (RegistryHive Hive, string Path)[] Roots = [(RegistryHive.LocalMachine, Path), (RegistryHive.LocalMachine, Path32), (RegistryHive.CurrentUser, Path)];

    public AppSources Kind => AppSources.AppPaths;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        foreach (var (keyPath, program) in Entries()) digest.Add(keyPath).Add(program).Add(File.Exists(program) ? 1 : 0);
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        var found = new List<AppCandidate>();
        foreach (var (keyPath, program) in Entries().DistinctBy(e => PathRules.Normalize(e.Program)))
        {
            ct.ThrowIfCancellationRequested();
            var file = System.IO.Path.GetFileName(program);
            if (!keyPath.EndsWith("\\" + file, StringComparison.OrdinalIgnoreCase)) continue; // an alias such as mplayer2.exe
            if (PathRules.IsWindowsPath(program) || PathRules.InstallRoot(program) is not { } root || Shared().IsMatch(program) || Plumbing().IsMatch(file)) continue;
            if (ExeInspector.Inspect(program) is not { } facts) continue;
            var folder = PathRules.FileName(root);
            if (ExeRules.Score(facts, [folder, System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(program)!)]) is not { } score || score < ExeRules.ProgramFilesThreshold) continue;
            found.Add(ProgramFoldersSource.FromExe(facts, Kind, keyPath, ExeRules.DisplayName(facts, folder)));
        }
        // Programs of one suite share a product name; then only the description tells them apart.
        foreach (var suite in found.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToList())
            if (suite.Description is not null) found[found.IndexOf(suite)] = suite with { Name = AppNames.Clean(suite.Description, allVersions: true) };
        return found;
    }

    private static IEnumerable<(string KeyPath, string Program)> Entries()
    {
        foreach (var (hive, path) in Roots)
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(path);
            if (key is null) continue;
            foreach (var name in key.GetSubKeyNames())
            {
                using var entry = UninstallKeys.Entry(key, name);
                if (ShellLinkReader.AsPath(entry?.GetValue(null) as string) is { } program) yield return ($"{key.Name}\\{name}", program.Trim());
            }
        }
    }

    // Aliases of Store apps, which the AppsFolder source lists properly, and folders that belong to Windows.
    [GeneratedRegex(@"\\(?:windowsapps|common files|internet explorer|windows (?:mail|media player|photo viewer|nt|defender))\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Shared();

    [GeneratedRegex(@"^(?:mso\w*|sdxhelper|skypeserver|table30|tabtip|ie\w*|wab\w*|cmmgr32|fsquirt|setup|install)\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Plumbing();
}
