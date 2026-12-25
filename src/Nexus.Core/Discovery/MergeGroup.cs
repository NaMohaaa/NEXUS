using Nexus.Core.Model;

namespace Nexus.Core.Discovery;

/// <summary>One candidate with everything the merger compares worked out once.</summary>
internal sealed class MergeItem
{
    public MergeItem(AppCandidate candidate, IReadOnlyList<string> extraFolders)
    {
        Candidate = candidate;
        Keys = IdentityKeys.For(candidate);
        Name = AppNames.Key(candidate.Name);
        Arguments = IdentityKeys.MeaningfulArguments(candidate.Arguments, candidate.TargetPath is { } t ? PathRules.FileName(t) : null);
        IsHosted = IdentityKeys.IsHostedApp(candidate);

        if (IdentityKeys.FilePath(candidate) is { } path)
        {
            File = PathRules.Normalize(path);
            // Everything in the Windows folder shares one "install folder", which says nothing about being the same product.
            if (!PathRules.IsWindowsPath(File))
            {
                Root = PathRules.InstallRoot(File);
                Product = PathRules.ProductFolder(File);
            }
        }
        if (candidate.InstallLocation is { } location && candidate.Source is AppSources.Games or AppSources.ProgramFolders)
            Location = PathRules.Normalize(location);

        FromExtraFolder = candidate.Source == AppSources.ProgramFolders && File is not null && extraFolders.Any(f => PathRules.IsUnder(File, f));
        IsWeak = candidate.Source is AppSources.Registry or AppSources.AppPaths or AppSources.ProgramFolders && !FromExtraFolder;
        IsVendorListed = candidate.Source is AppSources.StartMenu or AppSources.AppsFolder;
        IsLooseDesktopProgram = candidate.Source == AppSources.Desktop && candidate.OriginPath is { } origin && File is not null
                                && File.EndsWith(".exe", StringComparison.Ordinal) && PathRules.Normalize(origin) == File;
        LaunchRank = RankLaunch(candidate);
        NameRank = RankName(candidate, FromExtraFolder);
    }

    public AppCandidate Candidate { get; }
    public IReadOnlyList<string> Keys { get; }
    public NameKey Name { get; }
    /// <summary>Normalised target file, when there is one.</summary>
    public string? File { get; }
    public string Arguments { get; }
    public string? Root { get; }
    public string? Product { get; }
    public string? Location { get; }
    public bool IsHosted { get; }
    /// <summary>Guessed from files or the registry rather than offered by a shortcut.</summary>
    public bool IsWeak { get; }
    public bool FromExtraFolder { get; }
    public bool IsVendorListed { get; }
    public bool IsLooseDesktopProgram { get; }
    public int LaunchRank { get; }
    public int NameRank { get; }
    public bool IsHelper => Candidate.Kind >= EntryKind.WebLink;

    private static int RankLaunch(AppCandidate c) => c.Source switch
    {
        AppSources.Manual => 0,
        AppSources.AppsFolder when c.PackageFamilyName is not null => 1,
        AppSources.Games => 2,
        AppSources.StartMenu => 3,
        AppSources.Desktop => 4,
        AppSources.AppsFolder => 5,
        AppSources.Registry => 6,
        AppSources.AppPaths => 7,
        _ => 8,
    };

    private static int RankName(AppCandidate c, bool extra) => c.Source switch
    {
        // The plain file name was suggested by NEXUS, not chosen by the user: "7zFM" must not replace "7-Zip File Manager".
        AppSources.Manual when string.Equals(c.Name.Trim(), Path.GetFileNameWithoutExtension(c.Launch?.Target), StringComparison.OrdinalIgnoreCase) => 8,
        AppSources.Manual => 0,
        AppSources.Games => 1,
        AppSources.StartMenu => 2,
        AppSources.AppsFolder => 3,
        AppSources.Desktop => 4,
        AppSources.Registry => 5,
        _ => extra ? 6 : 7,
    };

    /// <summary>A total order that does not depend on how sources delivered their findings.</summary>
    public static int Compare(MergeItem a, MergeItem b)
    {
        var order = a.LaunchRank.CompareTo(b.LaunchRank);
        if (order == 0) order = (a.Candidate.OriginPath?.Length ?? 0).CompareTo(b.Candidate.OriginPath?.Length ?? 0);
        if (order == 0) order = string.CompareOrdinal(a.Candidate.OriginPath, b.Candidate.OriginPath);
        if (order == 0) order = string.CompareOrdinal(a.Candidate.Launch?.Target, b.Candidate.Launch?.Target);
        if (order == 0) order = string.CompareOrdinal(a.File, b.File);
        if (order == 0) order = string.CompareOrdinal(a.Candidate.Arguments, b.Candidate.Arguments);
        return order != 0 ? order : string.CompareOrdinal(a.Candidate.Name, b.Candidate.Name);
    }
}

/// <summary>Candidates that were found to describe one application.</summary>
internal sealed class MergeGroup
{
    public MergeGroup(IEnumerable<MergeItem> items)
    {
        Items = [.. items];
        Items.Sort(MergeItem.Compare);
        NameItem = Items.MinBy(i => i.NameRank)!; // MinBy keeps the first of equals, and Items is sorted
    }

    public List<MergeItem> Items { get; }
    /// <summary>The item whose name describes the group best.</summary>
    public MergeItem NameItem { get; private set; }
    /// <summary>The uninstall entry that belongs to this group.</summary>
    public MergeItem? Registry { get; set; }
    /// <summary>Registry names of the group's own program file; they link "LGHUB" to "Logitech G HUB".</summary>
    public HashSet<string> Aliases { get; } = new(StringComparer.Ordinal);

    public MergeItem Launch => Items[0];
    public bool IsWeak => Items.TrueForAll(i => i.IsWeak);
    public bool IsVendorListed => Items.Exists(i => i.IsVendorListed);
    public bool IsHelper => Kind >= EntryKind.WebLink;
    public bool IsPackaged => Items.Exists(i => i.Candidate.PackageFamilyName is not null);

    public EntryKind Kind => (Items.Find(i => i.Candidate.Source == AppSources.Games) ?? NameItem).Candidate.Kind;

    /// <summary>
    /// Names that may link this group to others. A guess's name comes from version info, where Word and Excel both call
    /// themselves "Microsoft Office", so it only counts when there is nothing better.
    /// </summary>
    public IEnumerable<string> NameBases => Items.Where(i => !i.IsWeak || IsWeak).Select(i => i.Name.Base).Concat(Aliases).Where(b => b.Length > 0).Distinct();

    public void Absorb(MergeGroup other)
    {
        Items.AddRange(other.Items);
        Items.Sort(MergeItem.Compare);
        NameItem = Items.MinBy(i => i.NameRank)!;
        Aliases.UnionWith(other.Aliases);
    }

    /// <summary>Uses the registry to settle which of several Start Menu names is the product's own.</summary>
    public void SettleName()
    {
        if (Registry is not { } registry) return;
        var rank = NameItem.NameRank;
        NameItem = Items.Find(i => i.NameRank == rank && i.Name.Base == registry.Name.Base) ?? NameItem;
        // The same shortcut should then also be the one that is launched, if it is as good as the others.
        var launch = Items.FindIndex(i => i.LaunchRank == Launch.LaunchRank && ReferenceEquals(i, NameItem));
        if (launch <= 0) return;
        Items.RemoveAt(launch);
        Items.Insert(0, NameItem);
    }
}
