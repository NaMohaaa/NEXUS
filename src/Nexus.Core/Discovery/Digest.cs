using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Nexus.Core.Discovery;

/// <summary>Builds short, stable fingerprints out of names, sizes and times.</summary>
public sealed class Digest : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public Digest Add(string? text)
    {
        // The length keeps ("ab","c") and ("a","bc") apart.
        Add(text?.Length ?? -1);
        if (text is not null) _hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
        return this;
    }

    public Digest Add(long number)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, number);
        _hash.AppendData(bytes);
        return this;
    }

    public Digest Add(DateTime time) => Add(time.Ticks);

    public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset().AsSpan(0, 12));

    /// <summary>12 characters that identify a text; used for app ids.</summary>
    public static string ShortId(string text) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)).AsSpan(0, 6));

    public void Dispose() => _hash.Dispose();
}
