using Nexus.Core.Model;

namespace Nexus.Core.Discovery;

public sealed record CatalogDifference(IReadOnlyList<AppEntry> Added, IReadOnlyList<AppEntry> Removed, IReadOnlyList<AppEntry> Updated);

public static class CatalogDiff
{
    public static CatalogDifference Compare(IReadOnlyList<AppEntry> before, IReadOnlyList<AppEntry> after)
    {
        var old = before.ToDictionary(e => e.Id, StringComparer.Ordinal);
        List<AppEntry> added = [], updated = [];
        foreach (var entry in after)
        {
            if (!old.Remove(entry.Id, out var known)) added.Add(entry);
            else if (!LooksSame(known, entry)) updated.Add(entry);
        }
        return new CatalogDifference(added, [.. before.Where(e => old.ContainsKey(e.Id))], updated);
    }

    /// <summary>
    /// Nothing the user sees and nothing about launching differs. Where the entry was found, its keys and dates are bookkeeping.
    /// The version counts: it is shown, and a new one means the icon may have changed.
    /// </summary>
    public static bool LooksSame(AppEntry a, AppEntry b) =>
        a.Name == b.Name && a.Launch == b.Launch && a.Kind == b.Kind && a.AutoCategory == b.AutoCategory
        && a.Publisher == b.Publisher && a.Version == b.Version && a.Description == b.Description
        && a.TargetPath == b.TargetPath && a.Arguments == b.Arguments && a.WorkingDirectory == b.WorkingDirectory
        && a.IconPath == b.IconPath && a.IconIndex == b.IconIndex && a.PackageFamilyName == b.PackageFamilyName;

    /// <summary>Equal in every stored field, so there is nothing to save.</summary>
    public static bool Identical(IReadOnlyList<AppEntry> a, IReadOnlyList<AppEntry> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var (x, y) = (a[i], b[i]);
            if (!x.Keys.SequenceEqual(y.Keys, StringComparer.Ordinal) || !x.OriginPaths.SequenceEqual(y.OriginPaths, StringComparer.Ordinal)) return false;
            // Records compare lists by reference; with those out of the way the generated equality covers the rest.
            if (x with { Keys = y.Keys, OriginPaths = y.OriginPaths } != y) return false;
        }
        return true;
    }
}
