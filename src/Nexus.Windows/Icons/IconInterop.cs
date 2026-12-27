using System.Runtime.InteropServices;

namespace Nexus.Windows.Icons;

internal static unsafe partial class IconInterop
{
    internal const uint LOAD_LIBRARY_AS_DATAFILE = 0x02;
    internal const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;
    internal const int RT_ICON = 3;
    internal const int RT_GROUP_ICON = 14;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SIZE { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAP
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ICONINFO
    {
        public int IsIcon;
        public uint HotspotX, HotspotY;
        public nint Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SHSTOCKICONINFO
    {
        public int Size;
        public nint Icon;
        public int SysIconIndex, IconIndex;
        public fixed char Path[260];
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReadProcessMemory(nint process, void* from, void* to, nint size, out nint read);

    [LibraryImport("shell32.dll")]
    internal static partial int SHCreateItemFromIDList(nint pidl, in Guid interfaceId, out nint item);

    [LibraryImport("shell32.dll")]
    internal static partial int SHGetStockIconInfo(int id, uint flags, ref SHSTOCKICONINFO info);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(nint handle);

    [LibraryImport("gdi32.dll")]
    internal static partial int GetObjectW(nint handle, int size, out BITMAP bitmap);

    [LibraryImport("gdi32.dll")]
    internal static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte* bits, ref BITMAPINFOHEADER info, uint usage);

    [LibraryImport("user32.dll")]
    internal static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    internal static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetIconInfo(nint icon, out ICONINFO info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyIcon(nint icon);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint PrivateExtractIconsW(string file, int index, int width, int height, out nint icon, out uint id, uint count, uint flags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    internal static partial nint LoadLibraryExW(string file, nint reserved, uint flags);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool FreeLibrary(nint module);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EnumResourceNamesW(nint module, nint type, delegate* unmanaged<nint, nint, nint, nint, int> callback, nint state);

    [LibraryImport("kernel32.dll")]
    internal static partial nint FindResourceW(nint module, nint name, nint type);

    [LibraryImport("kernel32.dll")]
    internal static partial nint LoadResource(nint module, nint resource);

    [LibraryImport("kernel32.dll")]
    internal static partial byte* LockResource(nint data);

    [LibraryImport("kernel32.dll")]
    internal static partial uint SizeofResource(nint module, nint resource);
}

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig]
    int GetImage(IconInterop.SIZE size, uint flags, out nint bitmap);
}
