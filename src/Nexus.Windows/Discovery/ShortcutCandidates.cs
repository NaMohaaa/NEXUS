using Nexus.Core.Discovery;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>Turns one launchable file (.lnk, .url, .exe, .bat …) into a candidate. Shared by all sources that find files.</summary>
internal static class ShortcutCandidates
{
    public static readonly string[] ShortcutExtensions = [".lnk", ".url", ".appref-ms"];
    public static readonly string[] LaunchableExtensions = [".lnk", ".url", ".appref-ms", ".exe", ".bat", ".cmd"];

    /// <summary>Null when the file is damaged or leads nowhere.</summary>
    public static AppCandidate? Read(ListedFile file, AppSources source, string? displayName = null)
    {
        var name = displayName ?? Path.GetFileNameWithoutExtension(file.Path);
        var basis = new AppCandidate
        {
            Source = source,
            Name = name,
            Launch = new LaunchSpec(LaunchKind.ShellItem, file.Path),
            OriginPath = file.Path,
            InstalledAt = new DateTimeOffset(file.Created),
        };
        var extension = Path.GetExtension(file.Path).ToLowerInvariant();
        if (extension is ".lnk" or ".url" && IsUnavailable(file.Path))
        {
            var kind = EntryClassifier.Classify(new ClassifierInput(name));
            return basis with { Kind = kind.Kind, KindReason = kind.Reason, IsUnread = true };
        }
        return extension switch
        {
            ".lnk" => FromLink(basis),
            ".url" => FromUrl(basis),
            ".appref-ms" => basis,
            _ => FromProgram(basis),
        };
    }

    /// <summary>In use by another program, or only in the cloud, where opening it would download it.</summary>
    private static bool IsUnavailable(string path)
    {
        try
        {
            if (ExeInspector.IsCloudOnly(File.GetAttributes(path))) return true;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static AppCandidate? FromLink(AppCandidate basis)
    {
        if (ShellLinkReader.Read(basis.OriginPath!) is not { } link) return null;
        var target = link.Target is null ? null : CorrectProgramFiles(link.Target);
        if (target is null && link.Uri is null && link.ShellTarget is null && link.Aumid is null) return null;

        var isFolder = target is not null && IsFolder(target);
        var kind = EntryClassifier.Classify(new ClassifierInput(basis.Name, target ?? link.Uri ?? link.ShellTarget, link.Arguments, link.Aumid, isFolder));
        return WithFileFacts(basis with
        {
            Kind = kind.Kind,
            KindReason = kind.Reason,
            TargetPath = target ?? link.Uri,
            Arguments = link.Arguments,
            WorkingDirectory = link.WorkingDirectory,
            Aumid = link.Aumid,
            Description = link.Description,
            IconPath = link.IconPath,
            IconIndex = link.IconIndex,
        });
    }

    private static AppCandidate? FromUrl(AppCandidate basis)
    {
        if (UrlFile.Read(basis.OriginPath!) is not { } url) return null;
        var kind = EntryClassifier.Classify(new ClassifierInput(basis.Name, url.Url));
        return basis with { Kind = kind.Kind, KindReason = kind.Reason, TargetPath = url.Url, IconPath = url.IconPath, IconIndex = url.IconIndex };
    }

    private static AppCandidate FromProgram(AppCandidate basis)
    {
        var path = basis.OriginPath!;
        var kind = EntryClassifier.Classify(new ClassifierInput(basis.Name, path));
        // Here the file name is all the user sees, so it decides alone.
        if (kind.Kind == EntryKind.App && ExeRules.IsInstaller(Path.GetFileName(path))) kind = new Classification(EntryKind.Helper, "Installer");
        return WithFileFacts(basis with { Kind = kind.Kind, KindReason = kind.Reason, TargetPath = path, WorkingDirectory = Path.GetDirectoryName(path) });
    }

    /// <summary>A server that is off takes 20 seconds and more to say so, so what is on the network is judged by its name.</summary>
    public static bool IsFolder(string target) => Path.GetExtension(target).Length == 0 && (PathProbe.IsRemote(target) || Directory.Exists(target));

    /// <summary>Adds publisher, version and description from the program file, unless the program only hosts something else.</summary>
    public static AppCandidate WithFileFacts(AppCandidate candidate)
    {
        if (IdentityKeys.FilePath(candidate) is not { } path || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return candidate;
        if (IdentityKeys.IsHostedApp(candidate) || PathProbe.IsRemote(path)) return candidate;
        if (PathRules.IsWindowsPath(path) && candidate.Kind != EntryKind.SystemTool && !string.IsNullOrEmpty(candidate.Arguments)) return candidate;
        if (ExeInspector.Inspect(path) is not { } facts) return candidate;
        return candidate with
        {
            Publisher = candidate.Publisher ?? facts.CompanyName,
            Version = candidate.Version ?? facts.Version,
            Description = candidate.Description ?? facts.FileDescription,
        };
    }

    /// <summary>
    /// Shortcuts written by 32-bit installers can name "Program Files (x86)" although the program is in "Program Files";
    /// Explorer silently corrects that when it opens them.
    /// </summary>
    private static string CorrectProgramFiles(string target)
    {
        const string x86 = @"\Program Files (x86)\", x64 = @"\Program Files\";
        var at = target.IndexOf(x86, StringComparison.OrdinalIgnoreCase);
        if (at != 2 || File.Exists(target)) return target;
        var other = target[..at] + x64 + target[(at + x86.Length)..];
        return File.Exists(other) ? other : target;
    }
}
