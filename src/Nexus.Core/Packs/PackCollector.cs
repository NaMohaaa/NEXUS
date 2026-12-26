namespace Nexus.Core.Packs;

/// <summary>
/// Puts the apps of a pack into a collection with its name. The library finds a new app only some seconds after it was installed,
/// so this is asked again until all are there.
/// </summary>
/// <param name="idOf">The id of an app in the library, or null as long as it is not known there.</param>
public sealed class PackCollector(ILibraryService library, Pack pack, IEnumerable<PackApp> apps, Func<PackApp, string?> idOf)
{
    private readonly List<PackApp> _left = [.. apps];

    /// <summary>The collection, once there is something to put into it.</summary>
    public string? CollectionId { get; private set; }

    /// <summary>True when nothing is left to wait for.</summary>
    public bool Collect()
    {
        var found = new List<string>();
        _left.RemoveAll(app =>
        {
            if (idOf(app) is not { } id) return false;
            found.Add(id);
            return true;
        });
        if (found.Count > 0)
        {
            CollectionId ??= (library.Data.Collections.FirstOrDefault(c => c.Name.Equals(pack.Name, StringComparison.CurrentCultureIgnoreCase)) ?? library.CreateCollection(pack.Name, pack.Glyph, pack.Color)).Id;
            library.AddToCollection(CollectionId, found);
        }
        return _left.Count == 0;
    }
}
