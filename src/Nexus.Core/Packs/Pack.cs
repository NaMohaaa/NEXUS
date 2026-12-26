using System.Text.Json.Serialization;

namespace Nexus.Core.Packs;

/// <summary>An app of a pack. StoreId is its id in WinGet, or that of an app on the shelf which only the Microsoft Store has.</summary>
public sealed record PackApp([property: JsonPropertyName("id")] string StoreId, string Name);

/// <summary>A named set of apps that sets up a PC in one go. Nothing but names and ids: no paths, no addresses, no commands.</summary>
public sealed record Pack(string Id, string Name, string Description, string Glyph, string Color, IReadOnlyList<PackApp> Apps);

/// <summary>packs.json: the packs of the user.</summary>
public sealed record PackData
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    public IReadOnlyList<Pack> Packs { get; init; } = [];
}
