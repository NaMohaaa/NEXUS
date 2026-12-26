using System.Text.Json;
using System.Text.Json.Serialization;
using Nexus.Core.Diary;
using Nexus.Core.Model;
using Nexus.Core.Packs;

namespace Nexus.Core.Storage;

/// <summary>Cached result of one source from an earlier scan; reused while its fingerprint is unchanged or when a rescan of it fails.</summary>
public sealed record SourceSnapshot(AppSources Source, string? Fingerprint, IReadOnlyList<AppCandidate> Candidates);

public sealed record ScanCache
{
    public const int CurrentSchema = 1;
    public int Schema { get; init; } = CurrentSchema;
    public IReadOnlyList<SourceSnapshot> Snapshots { get; init; } = [];
}

public sealed record ExportFile
{
    public const string FormatName = "nexus-export";
    public string Format { get; init; } = FormatName;
    public int Schema { get; init; } = 1;
    public DateTimeOffset ExportedAt { get; init; }
    public required NexusSettings Settings { get; init; }
    public required LibraryData Library { get; init; }
    /// <summary>Null in files from before there were packs.</summary>
    public IReadOnlyList<Pack>? Packs { get; init; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(NexusSettings))]
[JsonSerializable(typeof(LibraryData))]
[JsonSerializable(typeof(Catalog))]
[JsonSerializable(typeof(ScanCache))]
[JsonSerializable(typeof(ExportFile))]
[JsonSerializable(typeof(PackData))]
[JsonSerializable(typeof(PackDocument))]
[JsonSerializable(typeof(DiaryData))]
public sealed partial class NexusJson : JsonSerializerContext;
