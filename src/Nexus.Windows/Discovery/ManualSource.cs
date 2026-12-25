using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Windows.Discovery;

/// <summary>What the user added by hand. Always wanted, so nothing here is ever classified as a helper.</summary>
public sealed class ManualSource : IAppSource
{
    public AppSources Kind => AppSources.Manual;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        foreach (var app in options.ManualApps)
        {
            digest.Add(app.Id).Add(app.Name).Add(app.Target).Add(app.Arguments).Add(app.WorkingDirectory);
            if (IsLocalFile(app.Target)) digest.Add(File.GetLastWriteTimeUtc(app.Target)); // a shortcut may be re-pointed
        }
        return digest.Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct) => [.. options.ManualApps.Select(Read)];

    private AppCandidate Read(ManualApp app)
    {
        var target = app.Target.Trim().Trim('"');
        var isUri = ResolvedApp.LooksLikeUri(target);
        var candidate = new AppCandidate
        {
            Source = Kind,
            Name = app.Name,
            Launch = new LaunchSpec(isUri ? LaunchKind.Uri : LaunchKind.ShellItem, target, Blank(app.Arguments), Blank(app.WorkingDirectory)),
            OriginPath = "manual:" + app.Id,
            TargetPath = target,
            Arguments = Blank(app.Arguments),
            WorkingDirectory = Blank(app.WorkingDirectory),
            InstalledAt = app.AddedAt == default ? null : app.AddedAt,
        };

        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && IsLocalFile(target) && ShellLinkReader.Read(target) is { } link)
            candidate = candidate with
            {
                TargetPath = link.Target ?? link.Uri ?? target,
                Arguments = candidate.Arguments ?? link.Arguments,
                WorkingDirectory = candidate.WorkingDirectory ?? link.WorkingDirectory,
                Aumid = link.Aumid,
                Description = link.Description,
                IconPath = link.IconPath,
                IconIndex = link.IconIndex,
            };
        else if (target.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && IsLocalFile(target) && UrlFile.Read(target) is { } url)
            candidate = candidate with { TargetPath = url.Url, IconPath = url.IconPath, IconIndex = url.IconIndex };

        var kind = EntryClassifier.Classify(new ClassifierInput(app.Name, candidate.TargetPath, candidate.Arguments, candidate.Aumid)).Kind;
        return ShortcutCandidates.WithFileFacts(candidate with { Kind = kind == EntryKind.Game ? kind : EntryKind.App });
    }

    private static bool IsLocalFile(string target) => target.Length > 3 && target[1] == ':' && !PathProbe.IsRemote(target) && File.Exists(target);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
