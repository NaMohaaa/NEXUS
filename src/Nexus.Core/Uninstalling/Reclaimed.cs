using Nexus.Core.Discovery;

namespace Nexus.Core.Uninstalling;

/// <param name="Before">Bytes in it before the uninstaller ran.</param>
/// <param name="After">Bytes that are still there. Null, like everywhere here, when that could not be measured.</param>
public sealed record MeasuredPlace(string Path, long? Before, long? After);

/// <summary>Something NaRa removed itself, and how much of it lies in the Recycle Bin.</summary>
public sealed record BinnedItem(string Path, long? Bytes);

/// <summary>How much room an app gave back, from what was measured and nothing else.</summary>
/// <param name="InBin">The part that is only free once the Recycle Bin is emptied. Null when Windows did not say where things went.</param>
public sealed record Reclaimed(long Total, long? InBin)
{
    /// <returns>Null when a part is missing: the rest would look like the whole.</returns>
    public static Reclaimed? From(IReadOnlyList<MeasuredPlace> places, IReadOnlyList<BinnedItem> binned)
    {
        long total = 0, inBin = 0;
        var known = true;
        foreach (var place in places)
        {
            if (place is not { Before: { } before, After: { } after }) return null;
            total += Math.Max(0, before - after);
        }
        foreach (var item in binned)
        {
            // Not there yet in the beginning: the uninstaller made it, or it lay somewhere else.
            var isNew = !places.Any(p => PathRules.SamePath(p.Path, item.Path) || PathRules.IsUnder(item.Path, p.Path));
            if (item.Bytes is { } bytes) { inBin += bytes; if (isNew) total += bytes; }
            else if (isNew) return null;
            else known = false;
        }
        return new Reclaimed(total, known ? Math.Min(inBin, total) : null);
    }

    /// <summary>Of several apps. Null when one of them is not known, for the same reason.</summary>
    public static Reclaimed? Sum(IReadOnlyList<Reclaimed?> all) =>
        all.Count == 0 || all.Contains(null) ? null : new(all.Sum(r => r!.Total), all.Any(r => r!.InBin is null) ? null : all.Sum(r => r!.InBin));

    /// <summary>What to tell the user; null when it was nothing. Parts too small to change the number are not worth a word.</summary>
    public string? Sentence
    {
        get
        {
            if (Total <= 0) return null;
            var all = ByteSize.Text(Total);
            if (InBin is not { } bin) return L.T("{0} burned. What went to the Recycle Bin is free once you empty it.", all);
            if (bin == 0 || ByteSize.Text(Total - bin) == all) return L.T("{0} burned, and that space is free again.", all);
            var part = ByteSize.Text(bin);
            return part == all
                ? L.T("{0} burned. That space is free once you empty the Recycle Bin.", all)
                : L.T("{0} burned. {1} of it is in the Recycle Bin, and free once you empty it.", all, part);
        }
    }
}
