using System.Text.Json;
using Nexus.Core.Storage;

namespace Nexus.Core.Packs;

/// <summary>What is in a .narapack file.</summary>
public sealed record PackDocument
{
    public const string FormatName = "nara-pack";
    public const int CurrentVersion = 1;
    public string Format { get; init; } = FormatName;
    public int Version { get; init; } = CurrentVersion;
    public string? Name { get; init; }
    public string? Description { get; init; }
    public string? Glyph { get; init; }
    public string? Color { get; init; }
    public IReadOnlyList<PackApp?>? Apps { get; init; }
}

/// <summary>A pack to pass on. Whoever made the file may mean harm, so all of it is checked and nothing in it is ever started.</summary>
public static class PackFile
{
    public const string Extension = ".narapack";
    private const int MostBytes = 256 * 1024;

    private static string NotAPack => L.T("This file is not a NaRa pack.");
    private static string TooBig => L.T("This pack is too big. NaRa takes up to {0} apps.", PackRules.MostApps);

    public static bool IsPack(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    public static void Write(string path, Pack pack) => JsonFile.Export(path, new PackDocument
    {
        Name = pack.Name, Description = pack.Description, Glyph = pack.Glyph, Color = pack.Color, Apps = pack.Apps,
    }, NexusJson.Default.PackDocument);

    /// <summary>Throws InvalidDataException with a text for the user if it cannot be used. The pack has no id yet.</summary>
    public static Pack Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Not the length of the file, which may still grow.
        var bytes = new byte[MostBytes + 1];
        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return length > MostBytes ? throw new InvalidDataException(TooBig) : Parse(bytes.AsMemory(0, length));
    }

    internal static Pack Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Span is [0xEF, 0xBB, 0xBF, ..]) json = json[3..];
        PackDocument? file;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || !format.ValueEquals(PackDocument.FormatName)
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number < 1)
                throw new InvalidDataException(NotAPack);
            // Before the rest is read, which may look different by then.
            if (number > PackDocument.CurrentVersion) throw new InvalidDataException(L.T("This pack was made by a newer version of NaRa. Update NaRa and try again."));
            file = root.Deserialize(NexusJson.Default.PackDocument);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException(NotAPack, ex);
        }
        if (file!.Apps is { Count: > PackRules.MostApps }) throw new InvalidDataException(TooBig);
        var pack = PackRules.Sanitize(new Pack("", file.Name!, file.Description!, file.Glyph!, file.Color!, [.. (file.Apps ?? []).OfType<PackApp>()]));
        return pack.Apps.Count > 0 ? pack : throw new InvalidDataException(L.T("There is no app in this pack that NaRa can install."));
    }
}
