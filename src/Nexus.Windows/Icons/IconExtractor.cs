using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Windows.Discovery;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Icons;

/// <summary>Finds the best picture for a request. Runs on the STA icon workers.</summary>
internal static class IconExtractor
{
    private const int ShellSize = 256;

    /// <summary>Artwork this large needs no better source: the stored icon is not much bigger.</summary>
    private const int GoodSide = 96;

    /// <summary>The finished square icon, or null when the app only has the generic program or document icon.</summary>
    /// <param name="complete">False when a source failed for a reason that may pass, so "no icon" must not be remembered.</param>
    public static PixelImage? Extract(IconRequest request, int canvas, out bool complete)
    {
        complete = true;
        (PixelImage Image, int Side)? best = null;
        foreach (var source in request.Sources)
        {
            if (!request.IsCustom && source.Kind != IconSourceKind.AppItem && IsCloudOnly(source.Location))
            {
                complete = false;
                continue;
            }
            PixelImage? image;
            try { image = Load(source); }
            catch (Exception ex)
            {
                // Anything can come out of third-party shell extensions and damaged files; the next source may still work.
                Log.Warn($"No icon from {source.Kind} {source.Location},{source.Index}", ex);
                complete = false;
                continue;
            }
            if (image is null || StockIcons.IsGeneric(image)) continue;

            var side = image.Bounds(4).Side;
            if (best is null) best = (image, side);
            // A later source replaces an earlier one only if it is the same picture, sharper: the program behind a
            // shortcut may well have a different icon than the shortcut.
            else if (side > best.Value.Side * 5 / 4 && IconComparison.LooksTheSame(image, best.Value.Image)) best = (image, side);
            if (best.Value.Side >= GoodSide) break;
        }
        return best is { } found ? IconComposer.Compose(found.Image, canvas) : null;
    }

    /// <summary>Reading the file would make OneDrive download it.</summary>
    private static bool IsCloudOnly(string path) =>
        !PathProbe.IsOnServer(path) && new FileInfo(path) is { Exists: true } file && ExeInspector.IsCloudOnly(file.Attributes);

    private static PixelImage? Load(IconSource source) => source.Kind switch
    {
        IconSourceKind.AppItem => FromShell(AppLauncher.AppsFolder + source.Location),
        IconSourceKind.Shortcut => FromShortcut(source.Location),
        IconSourceKind.Artwork => FromArtwork(source.Location, source.Index),
        _ => File.Exists(source.Location) ? FromShell(source.Location) : null,
    };

    private static PixelImage? FromShortcut(string path)
    {
        if (!File.Exists(path) || NamesServer(path)) return null;
        if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
        {
            var (icon, index) = UrlFile.ReadIcon(path);
            if (icon is not null && TryArtwork(icon, index) is { } fromUrl) return fromUrl;
        }
        else if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ShellLinkFile.TryRead(path) is { } link)
        {
            if (link.IconPath is not null && TryArtwork(link.IconPath, link.IconIndex) is { } own) return own;
            if (link.IconPath is null && link.Path is not null && link.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && TryArtwork(link.Path, 0) is { } program) return program;
        }
        return FromShell(path);
    }

    /// <summary>
    /// Whether finding the icon of a shortcut would mean signing in to a server that the author of the shortcut chose. The shell
    /// must not be asked either: it follows the same paths.
    /// </summary>
    internal static bool NamesServer(string shortcut)
    {
        if (shortcut.EndsWith(".url", StringComparison.OrdinalIgnoreCase))
            return Discovery.UrlFile.Read(shortcut) is { } url
                   && (url.IconPath is not null && PathProbe.IsOnServer(url.IconPath) || Uri.TryCreate(url.Url, UriKind.Absolute, out var address) && address.IsUnc);
        return shortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && ShellLinkFile.TryRead(shortcut) is { } link
               && new[] { link.IconPath, link.Path, link.TargetName }.Any(p => p is not null && PathProbe.IsOnServer(AppLauncher.CleanPath(p)));
    }

    private static PixelImage? TryArtwork(string path, int index)
    {
        try { return !PathProbe.IsOnServer(path) && File.Exists(path) && !IsCloudOnly(path) ? FromArtwork(path, index) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or COMException)
        {
            Log.Warn($"Could not read the icon in {path}", ex);
            return null;
        }
    }

    private static PixelImage? FromArtwork(string path, int index)
    {
        if (!File.Exists(path)) return null;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".ico" or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp":
                const int tooLarge = 64 * 1024 * 1024;
                if (new FileInfo(path).Length > tooLarge) return null;
                var data = File.ReadAllBytes(path);
                // Plenty of ".ico" files are renamed PNGs.
                return IconFrames.FromIco(data) ?? (IconFrames.IsIco(data) ? null : ImageDecoder.Decode(data));
            default:
                return IconFrames.FromModule(path, index);
        }
    }

    private static PixelImage? FromShell(string parsingName)
    {
        if (!LaunchInterop.TryParse(parsingName, out var pidl)) return null;
        nint item = 0, bitmap = 0;
        object? factory = null;
        try
        {
            if (IconInterop.SHCreateItemFromIDList(pidl, typeof(IShellItemImageFactory).GUID, out item) < 0) return null;
            factory = Marshal.GetObjectForIUnknown(item);
            const uint iconOnly = 0x4;
            var hr = ((IShellItemImageFactory)factory).GetImage(new IconInterop.SIZE { Width = ShellSize, Height = ShellSize }, iconOnly, out bitmap);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            return GdiPixels.FromShellBitmap(bitmap) is { } image ? ShellFrame.Remove(image) : null;
        }
        finally
        {
            if (bitmap != 0) IconInterop.DeleteObject(bitmap);
            ShellLinkFile.Release(factory);
            if (item != 0) Marshal.Release(item);
            Marshal.FreeCoTaskMem(pidl);
        }
    }
}

/// <summary>
/// Icons without large artwork come back from the shell at their true size in the middle of the canvas, with a faint
/// frame around the edge, as in the "extra large icons" view of Explorer.
/// </summary>
internal static class ShellFrame
{
    private const int Width = 6;
    private const byte Faint = 128;

    /// <summary>Erases the frame in place, so that only the icon itself is left to be measured and enlarged.</summary>
    public static PixelImage Remove(PixelImage image)
    {
        int side = image.Width, far = side - 1, middle = side / 2;
        if (side != image.Height || side < 128) return image;
        // The frame is closed: visible in the middle of all four edges, and never strong.
        if (image.AlphaAt(0, middle) == 0 || image.AlphaAt(far, middle) == 0 || image.AlphaAt(middle, 0) == 0 || image.AlphaAt(middle, far) == 0) return image;
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                var edge = Math.Min(Math.Min(x, y), Math.Min(far - x, far - y));
                if (edge < Width ? image.AlphaAt(x, y) >= Faint : edge < Width * 2 && image.AlphaAt(x, y) != 0) return image;
            }
        }
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
                if (Math.Min(Math.Min(x, y), Math.Min(far - x, far - y)) < Width) image.Pixels.AsSpan((y * side + x) * 4, 4).Clear();
        return image;
    }
}

/// <summary>Perceptual comparison on a small common size.</summary>
internal static class IconComparison
{
    private const int Side = 24;

    public static bool LooksTheSame(PixelImage a, PixelImage b) => Difference(Signature(a), Signature(b)) < 14;

    /// <summary>Colours over transparency at 24x24, premultiplied so that invisible pixels do not count.</summary>
    public static byte[]? Signature(PixelImage image)
    {
        var box = image.Bounds(4);
        if (box.IsEmpty) return null;
        int Fit(int size) => Math.Max(1, (int)Math.Round((double)size / box.Side * Side));
        var (width, height) = (Fit(box.Width), Fit(box.Height));
        var small = Resampler.Draw(image, box, Side, new PixelBox((Side - width) / 2, (Side - height) / 2, width, height)).Pixels;
        for (var i = 0; i < small.Length; i += 4)
            for (var c = i; c < i + 3; c++) small[c] = (byte)(small[c] * small[i + 3] / 255);
        return small;
    }

    /// <summary>Mean difference per channel, 0-255.</summary>
    public static double Difference(byte[]? a, byte[]? b)
    {
        if (a is null || b is null) return 255;
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }
}

/// <summary>The icons Windows shows for "some program" and "some document". An app that has only these has no icon.</summary>
internal static class StockIcons
{
    private static readonly Lazy<byte[][]> Signatures = new(Load);

    public static bool IsGeneric(PixelImage image)
    {
        var signature = IconComparison.Signature(image);
        return Signatures.Value.Any(s => IconComparison.Difference(signature, s) < 4);
    }

    private static unsafe byte[][] Load()
    {
        const int document = 0, documentWithApp = 1, application = 2;
        var result = new List<byte[]>();
        foreach (var id in (ReadOnlySpan<int>)[document, documentWithApp, application])
        {
            try
            {
                var info = new IconInterop.SHSTOCKICONINFO { Size = sizeof(IconInterop.SHSTOCKICONINFO) };
                if (IconInterop.SHGetStockIconInfo(id, 0, ref info) < 0) continue;
                var icon = IconFrames.FromModule(new string(info.Path), info.IconIndex);
                if (icon is not null && IconComparison.Signature(icon) is { } signature) result.Add(signature);
            }
            catch (Exception ex) { Log.Warn($"Could not load stock icon {id}", ex); }
        }
        return [.. result];
    }
}

/// <summary>The icon of an internet shortcut, which is an INI file in ANSI or UTF-16.</summary>
internal static class UrlFile
{
    public static (string? Path, int Index) ReadIcon(string file)
    {
        string? icon = null;
        var index = 0;
        foreach (var line in Discovery.UrlFile.Lines(file))
        {
            if (Value(line, "IconFile") is { Length: > 0 } path) icon = path;
            else if (Value(line, "IconIndex") is { } number && int.TryParse(number, System.Globalization.CultureInfo.InvariantCulture, out var i)) index = i;
        }
        // Browsers also store web addresses here; those are not files.
        return icon is not null && Path.IsPathFullyQualified(icon = AppLauncher.CleanPath(icon)) ? (icon, index) : (null, 0);
    }

    private static string? Value(string line, string key) =>
        line.Length > key.Length && line[key.Length] == '=' && line.StartsWith(key, StringComparison.OrdinalIgnoreCase) ? line[(key.Length + 1)..].Trim() : null;
}
