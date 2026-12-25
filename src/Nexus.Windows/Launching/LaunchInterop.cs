using System.Runtime.InteropServices;
using System.Text;

namespace Nexus.Windows.Launching;

/// <summary>Shell and process P/Invoke used by the launching code (and by the parts of Icons and Integration that need shell items).</summary>
internal static partial class LaunchInterop
{
    internal const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
    internal const uint SEE_MASK_NOASYNC = 0x00000100;
    internal const uint SEE_MASK_FLAG_NO_UI = 0x00000400;
    internal const uint SEE_MASK_UNICODE = 0x00004000;
    internal const uint SEE_MASK_FLAG_LOG_USAGE = 0x04000000;
    internal const uint SEE_MASK_FLAG_HINST_IS_SITE = 0x08000000;

    internal const int SW_SHOWNORMAL = 1;
    internal const int ASFW_ANY = -1;

    internal const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    internal const uint JOB_OBJECT_LIMIT_BREAKAWAY_OK = 0x00000800;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIconOrMonitor;
        public nint hProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO info);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint attributesIn, nint attributesOut);

    [LibraryImport("shell32.dll")]
    internal static partial int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);

    [LibraryImport("shell32.dll")]
    internal static partial int SHGetNameFromIDList(nint pidl, uint form, out nint name);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial void SHChangeNotify(int eventId, uint flags, string? item1, string? item2);

    [DllImport("shell32.dll")]
    internal static extern int SHCreateItemFromIDList(nint pidl, in Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object? item);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("user32.dll")]
    internal static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    internal static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("kernel32.dll")]
    internal static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsProcessInJob(nint process, nint job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool QueryInformationJobObject(nint job, int infoClass, out JOBOBJECT_BASIC_LIMIT_INFORMATION info, int length, nint returned);

    /// <param name="inherit">Whether to add the variables of this process, which is what the caller wants to get away from.</param>
    [LibraryImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool CreateEnvironmentBlock(out char* block, nint token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [LibraryImport("userenv.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static unsafe partial bool DestroyEnvironmentBlock(char* block);

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int AssocQueryStringW(uint flags, uint what, string association, string? extra, [Out] char[]? result, ref uint length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static unsafe partial int GetPackagesByPackageFamily(string familyName, ref uint count, char** fullNames, ref uint bufferLength, char* buffer);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static unsafe partial int GetPackagePathByFullName(string fullName, ref uint length, char* path);

    /// <summary>Runs an action with the ID list of a parsing name; false when the shell does not know the name.</summary>
    internal static bool TryParse(string parsingName, out nint pidl) =>
        SHParseDisplayName(parsingName, 0, out pidl, 0, 0) >= 0 && pidl != 0;
}

[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
internal class ApplicationActivationManager;

[ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IApplicationActivationManager
{
    [PreserveSig]
    int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
}

[ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IServiceProvider
{
    [PreserveSig]
    int QueryService(in Guid service, in Guid interfaceId, out nint result);
}

/// <summary>Lets the caller of ShellExecuteEx adjust the CreateProcess call the shell is about to make.</summary>
[ComImport, Guid("c2b937a9-3110-4398-8a56-f34c6342d244"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICreatingProcess
{
    [PreserveSig]
    int OnCreating(ICreateProcessInputs inputs);
}

[ComImport, Guid("f6ef6140-e26f-4d82-bac4-e9ba5fd239a8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICreateProcessInputs
{
    [PreserveSig] int GetCreateFlags(out uint flags);
    [PreserveSig] int SetCreateFlags(uint flags);
    [PreserveSig] int AddCreateFlags(uint flags);
    [PreserveSig] int SetHotKey(ushort hotKey);
    [PreserveSig] int AddStartupFlags(uint flags);
    [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
    [PreserveSig] int SetEnvironmentVariable([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? value);
}

[ComImport, Guid("00021401-0000-0000-C000-000000000046")]
internal class ShellLinkObject;

[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int length, nint findData, uint flags);
    [PreserveSig] int GetIDList(out nint pidl);
    void SetIDList(nint pidl);
    [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int length);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int length);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
    [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
    [PreserveSig] int GetHotkey(out ushort hotkey);
    void SetHotkey(ushort hotkey);
    [PreserveSig] int GetShowCmd(out int command);
    void SetShowCmd(int command);
    [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, out int index);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
    [PreserveSig] int Resolve(nint window, uint flags);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
}

[ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFile
{
    [PreserveSig] int GetClassID(out Guid classId);
    [PreserveSig] int IsDirty();
    [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
    [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string? file, [MarshalAs(UnmanagedType.Bool)] bool remember);
    [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
    [PreserveSig] int GetCurFile(out nint file);
}

[ComImport, Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkDataList
{
    [PreserveSig] int AddDataBlock(nint block);
    [PreserveSig] int CopyDataBlock(uint signature, out nint block);
    [PreserveSig] int RemoveDataBlock(uint signature);
    [PreserveSig] int GetFlags(out uint flags);
    [PreserveSig] int SetFlags(uint flags);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid Set;
    public uint Id;
}

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem2
{
    [PreserveSig] int BindToHandler(nint bindContext, in Guid handler, in Guid interfaceId, out nint result);
    [PreserveSig] int GetParent(out nint parent);
    [PreserveSig] int GetDisplayName(uint form, out nint name);
    [PreserveSig] int GetAttributes(uint mask, out uint attributes);
    [PreserveSig] int Compare(nint item, uint hint, out int order);
    [PreserveSig] int GetPropertyStore(int flags, in Guid interfaceId, out nint store);
    [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, nint creator, in Guid interfaceId, out nint store);
    [PreserveSig] int GetPropertyStoreForKeys(nint keys, uint count, int flags, in Guid interfaceId, out nint store);
    [PreserveSig] int GetPropertyDescriptionList(in PropertyKey key, in Guid interfaceId, out nint list);
    [PreserveSig] int Update(nint bindContext);
    [PreserveSig] int GetProperty(in PropertyKey key, nint value);
    [PreserveSig] int GetCLSID(in PropertyKey key, out Guid value);
    [PreserveSig] int GetFileTime(in PropertyKey key, out long value);
    [PreserveSig] int GetInt32(in PropertyKey key, out int value);
    [PreserveSig] int GetString(in PropertyKey key, out nint value);
}
