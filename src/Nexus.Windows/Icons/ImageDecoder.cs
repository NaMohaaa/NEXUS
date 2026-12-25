using System.Runtime.InteropServices.WindowsRuntime;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage.Streams;

namespace Nexus.Windows.Icons;

/// <summary>PNG, JPEG, BMP, GIF, WebP and whatever other codecs Windows has, through WIC.</summary>
internal static class ImageDecoder
{
    private const uint LargestSide = 512;

    /// <summary>Throws when the data is no picture. Large photos are scaled down while decoding.</summary>
    public static PixelImage Decode(byte[] data)
    {
        // Blocking is fine: this runs on an icon worker, and the continuations run on the thread pool.
        return DecodeAsync(data).GetAwaiter().GetResult();
    }

    private static async Task<PixelImage> DecodeAsync(byte[] data)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.AsBuffer()).AsTask().ConfigureAwait(false);
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
        uint width = decoder.PixelWidth, height = decoder.PixelHeight;
        var scale = Math.Min(1.0, LargestSide / (double)Math.Max(width, height));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(width * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(height * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb).AsTask().ConfigureAwait(false);
        // A photo turned by its EXIF tag comes out with the sides swapped.
        var turned = decoder.OrientedPixelWidth != decoder.PixelWidth;
        return new PixelImage((int)(turned ? transform.ScaledHeight : transform.ScaledWidth), (int)(turned ? transform.ScaledWidth : transform.ScaledHeight), pixels.DetachPixelData());
    }
}
