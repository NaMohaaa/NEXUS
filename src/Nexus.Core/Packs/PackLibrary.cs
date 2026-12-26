using Nexus.Core.Library;
using Nexus.Core.Storage;

namespace Nexus.Core.Packs;

/// <summary>The user's own packs, in packs.json. The file is read when somebody asks for them, not when NaRa starts.</summary>
public sealed class PackLibrary : IDisposable
{
    private const int MostPacks = 200;

    private readonly DocumentStore<PackData> _store;
    private readonly Lock _gate = new();
    private IReadOnlyList<Pack>? _packs;

    public PackLibrary(NexusPaths paths) => _store = new(paths.Packs, NexusJson.Default.PackData, new PackData(), PackData.CurrentSchema);

    /// <summary>Raised on the thread that changed something.</summary>
    public event Action? Changed;

    public IReadOnlyList<Pack> Packs { get { lock (_gate) return _packs ??= Sanitize(_store.Load()?.Packs); } }

    /// <summary>Adds it, or replaces the one with the same id. Returns it the way it is kept.</summary>
    public Pack Save(Pack pack)
    {
        var kept = PackRules.Sanitize(pack.Id.Length > 0 ? pack : pack with { Id = "pack_" + Guid.NewGuid().ToString("N") });
        Change(packs => packs.Any(p => p.Id == kept.Id) ? [.. packs.Select(p => p.Id == kept.Id ? kept : p)] : [.. packs, kept]);
        return kept;
    }

    public void Delete(string id) => Change(packs => [.. packs.Where(p => p.Id != id)]);

    /// <summary>With those of a backup.</summary>
    public void Replace(IReadOnlyList<Pack> packs) => Change(_ => Sanitize(packs));

    public void Flush() => _store.Flush();
    public void Dispose() => _store.Dispose();

    private void Change(Func<IReadOnlyList<Pack>, IReadOnlyList<Pack>> change)
    {
        lock (_gate) _store.Save(new PackData { Packs = _packs = change(Packs) });
        Changed?.Invoke();
    }

    private static IReadOnlyList<Pack> Sanitize(IReadOnlyList<Pack>? packs) =>
        [.. (packs ?? []).Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Id)).DistinctBy(p => p.Id).Take(MostPacks).Select(PackRules.Sanitize)];
}
