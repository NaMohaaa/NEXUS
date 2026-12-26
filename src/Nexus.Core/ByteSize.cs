namespace Nexus.Core;

/// <summary>Sizes the way people read them: "1.2 GB", "340 MB".</summary>
public static class ByteSize
{
    public static string Text(long bytes) => bytes switch
    {
        >= 1L << 30 => L.T("{0} GB", $"{bytes / (double)(1L << 30):0.0}"),
        >= 1L << 20 => L.T("{0} MB", $"{bytes / (double)(1L << 20):0}"),
        _ => L.T("{0} KB", Math.Max(1, bytes >> 10)),
    };
}
