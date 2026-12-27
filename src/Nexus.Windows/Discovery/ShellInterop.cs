using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Nexus.Core.Discovery;

namespace Nexus.Windows.Discovery;

/// <summary>The few shell COM interfaces discovery needs. Only the methods used are typed; the others keep their vtable slot.</summary>
internal static class ShellInterop
{
    public const int SOk = 0;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public readonly struct PropertyKey(Guid format, uint id)
    {
        public readonly Guid Format = format;
        public readonly uint Id = id;
    }

    public static class Keys
    {
        private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
        public static readonly PropertyKey AppUserModelId = new(AppUserModel, 5);
        public static readonly PropertyKey PackageInstallPath = new(AppUserModel, 15);
        public static readonly PropertyKey PackageFamilyName = new(AppUserModel, 17);
        public static readonly PropertyKey LinkTargetParsingPath = new(new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), 2);
        public static readonly PropertyKey LinkArguments = new(new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), 100);
    }

    public enum Sigdn : uint
    {
        NormalDisplay = 0x00000000,
        ParentRelativeParsing = 0x80018001,
        DesktopAbsoluteParsing = 0x80028000,
        FileSysPath = 0x80058000,
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        [PreserveSig] int BindToHandler(IBindCtx? bindContext, in Guid handler, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
        [PreserveSig] int GetParent(out IShellItem? parent);
        [PreserveSig] int GetDisplayName(Sigdn form, out nint name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem2 : IShellItem
    {
        // COM interop needs the base interface's slots repeated.
        [PreserveSig] new int BindToHandler(IBindCtx? bindContext, in Guid handler, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? result);
        [PreserveSig] new int GetParent(out IShellItem? parent);
        [PreserveSig] new int GetDisplayName(Sigdn form, out nint name);
        [PreserveSig] new int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] new int Compare(IShellItem other, uint hint, out int order);
        [PreserveSig] int GetPropertyStore(uint flags, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnumShellItems
    {
        [PreserveSig] int Next(uint count, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item, out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IEnumShellItems? copy);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(in PropertyKey key, in PropVariant value);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant
    {
        public ushort Type;
        public ushort Reserved1, Reserved2, Reserved3;
        public nint Value;
        public nint Value2;
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public unsafe interface IShellLinkW
    {
        [PreserveSig] int GetPath(char* file, int size, nint findData, uint flags);
        [PreserveSig] int GetIDList(out nint pidl);
        [PreserveSig] int SetIDList(nint pidl);
        [PreserveSig] int GetDescription(char* name, int size);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetWorkingDirectory(char* folder, int size);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        [PreserveSig] int GetArguments(char* arguments, int size);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        [PreserveSig] int GetHotkey(out ushort hotkey);
        [PreserveSig] int SetHotkey(ushort hotkey);
        [PreserveSig] int GetShowCmd(out int command);
        [PreserveSig] int SetShowCmd(int command);
        [PreserveSig] int GetIconLocation(char* path, int size, out int index);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        [PreserveSig] int Resolve(nint window, uint flags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [ComImport, Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellLinkDataList
    {
        [PreserveSig] int AddDataBlock(nint block);
        [PreserveSig] int CopyDataBlock(uint signature, out nint block);
        [PreserveSig] int RemoveDataBlock(uint signature);
        [PreserveSig] int GetFlags(out uint flags);
        [PreserveSig] int SetFlags(uint flags);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    public class ShellLinkObject;

    [DllImport("shell32.dll", ExactSpelling = true)]
    public static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    [DllImport("shell32.dll", ExactSpelling = true)]
    public static extern int SHGetKnownFolderItem(in Guid id, uint flags, nint token, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    public static extern int SHGetNameFromIDList(nint pidl, Sigdn form, out nint name);

    [DllImport("shlwapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int SHLoadIndirectString(string source, [Out] char[] buffer, int size, nint reserved);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int PropVariantClear(ref PropVariant value);

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern uint MsiGetShortcutTargetW(string shortcut, [Out] char[] product, [Out] char[]? feature, [Out] char[] component);

    [DllImport("msi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int MsiGetComponentPathW(string product, string component, [Out] char[] path, ref int size);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int GetPrivateProfileSectionW(string section, [Out] char[] buffer, int size, string file);

    /// <summary>Takes ownership of a CoTaskMem string.</summary>
    public static string? TakeString(nint text)
    {
        if (text == 0) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    public static string? DisplayName(IShellItem item, Sigdn form) =>
        item.GetDisplayName(form, out var name) == SOk ? TakeString(name) : null;

    /// <summary>Reads a string property; null when absent or of another type.</summary>
    public static string? GetString(IPropertyStore store, in PropertyKey key)
    {
        // Windows has more than one way to say yes: the long arguments of a web app come with INPLACE_S_TRUNCATED.
        if (store.GetValue(key, out var value) < 0) return null;
        try
        {
            const ushort vtBstr = 8, vtLpwstr = 31;
            var text = value.Type switch
            {
                vtLpwstr => Marshal.PtrToStringUni(value.Value),
                vtBstr => Marshal.PtrToStringBSTR(value.Value),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally { PropVariantClear(ref value); }
    }

    public static string? FromBuffer(ReadOnlySpan<char> buffer)
    {
        var end = buffer.IndexOf('\0');
        var text = (end < 0 ? buffer : buffer[..end]).Trim();
        return text.IsEmpty ? null : text.ToString();
    }

    public static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }

    /// <summary>Resolves "@file,-123" and "ms-resource:" style strings. Null when the resource is gone or on a server, see <see cref="PathProbe.IsOnServer"/>.</summary>
    public static string? LoadIndirect(string source)
    {
        if (PathProbe.IsOnServer(Environment.ExpandEnvironmentVariables(source.TrimStart('@', ' ', '"')))) return null;
        var buffer = new char[512];
        return SHLoadIndirectString(source, buffer, buffer.Length, 0) == SOk ? FromBuffer(buffer) : null;
    }
}
