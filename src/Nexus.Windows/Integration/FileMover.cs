using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Integration;

/// <summary>One file to move. NewName includes the extension and is free in the target folder.</summary>
internal sealed record FileMove(string Source, string TargetFolder, string NewName);

/// <summary>Moves files the way Explorer does: undoable with Ctrl+Z, and with a UAC prompt where one is needed.</summary>
internal static partial class FileMover
{
    [Flags]
    private enum Flags : uint
    {
        Silent = 0x4, RenameOnCollision = 0x8, NoConfirmation = 0x10, AllowUndo = 0x40, NoConfirmMakeFolder = 0x200, NoErrorUi = 0x400,
        /// <summary>NoErrorUi would otherwise suppress the UAC prompt too.</summary>
        ShowElevationPrompt = 0x0004_0000,
        /// <summary>Skips the "you need administrator permission" question that normally comes before the UAC prompt.</summary>
        ExpectElevation = 0x1000_0000,
        AddUndoRecord = 0x2000_0000,
    }

    /// <summary>Performs all moves as one operation, hence with at most one UAC prompt. Call on an STA thread.</summary>
    /// <returns>Source path to new path for what was moved, and whether the user cancelled.</returns>
    public static (Dictionary<string, string> Moved, bool Cancelled) Move(IReadOnlyList<FileMove> moves, bool elevate, nint owner)
    {
        var done = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (moves.Count == 0) return (done, false);

        var instance = new FileOperation();
        var operation = (IFileOperation)instance;
        var sink = new Sink();
        try
        {
            var flags = Flags.Silent | Flags.RenameOnCollision | Flags.NoConfirmation | Flags.AllowUndo | Flags.NoConfirmMakeFolder | Flags.NoErrorUi | Flags.AddUndoRecord;
            if (elevate) flags |= Flags.ShowElevationPrompt | Flags.ExpectElevation;
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags((uint)flags));
            if (owner != 0) operation.SetOwnerWindow(owner);
            Marshal.ThrowExceptionForHR(operation.Advise(sink, out var cookie));

            var queued = 0;
            foreach (var move in moves)
            {
                var hr = WithItem(move.Source, file => WithItem(move.TargetFolder, folder => operation.MoveItem(file, folder, move.NewName, null)));
                if (hr >= 0) queued++;
                else Log.Warn($"Could not prepare moving {move.Source} (0x{hr:X8})");
            }
            if (queued == 0) return (done, false);

            var result = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var aborted);
            operation.Unadvise(cookie);

            // The disk has the last word; the sink only knows the name in case it differs from the planned one.
            foreach (var move in moves)
            {
                var target = sink.NewPaths.GetValueOrDefault(move.Source) ?? Path.Combine(move.TargetFolder, move.NewName);
                if (!File.Exists(move.Source) && File.Exists(target)) done[move.Source] = target;
            }
            const int cancelled = unchecked((int)0x800704C7), copyEngineCancelled = unchecked((int)0x80270000), abort = unchecked((int)0x80004004);
            var userCancelled = done.Count < moves.Count && (result is cancelled or copyEngineCancelled or abort || (aborted && elevate));
            if (result < 0 && !userCancelled) Log.Warn($"Moving files ended with 0x{result:X8}");
            return (done, userCancelled);
        }
        finally { ShellLinkFile.Release(instance); }
    }

    /// <summary>Whether this process may move the file away, judged by asking for exactly that right.</summary>
    public static bool CanMoveAway(string file) => CanOpen(file, DeleteAccess);

    /// <summary>Whether this process may create files in the folder.</summary>
    public static bool CanAddTo(string folder) => CanOpen(folder, AddFileAccess);

    private const uint DeleteAccess = 0x0001_0000, AddFileAccess = 0x0002;

    private static bool CanOpen(string path, uint access)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x0200_0000, openReparsePoint = 0x0020_0000;
        var handle = CreateFileW(path, access, shareAll, 0, openExisting, backupSemantics | openReparsePoint, 0);
        if (handle == -1)
        {
            // Only a refusal calls for administrator rights; they do not help against a missing or locked file.
            const int accessDenied = 5;
            return Marshal.GetLastPInvokeError() != accessDenied;
        }
        CloseHandle(handle);
        return true;
    }

    private static int WithItem(string path, Func<IShellItem, int> use)
    {
        var hr = SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item);
        if (hr < 0 || item is null) return hr < 0 ? hr : unchecked((int)0x80004005);
        try { return use(item); }
        finally { ShellLinkFile.Release(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateFileW(string file, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>Learns the final path of every moved file.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Sink : IFileOperationProgressSink
    {
        public readonly Dictionary<string, string> NewPaths = new(StringComparer.OrdinalIgnoreCase);

        public int PostMoveItem(uint flags, IShellItem? item, IShellItem? folder, string? newName, int result, IShellItem? created)
        {
            if (result >= 0 && PathOf(item) is { } source && PathOf(created) is { } target) NewPaths[source] = target;
            else if (result < 0) Log.Warn($"Windows did not move {PathOf(item)} (0x{result:X8})");
            return 0;
        }

        private static string? PathOf(IShellItem? item)
        {
            const uint fileSystemPath = 0x80058000;
            if (item is null || item.GetDisplayName(fileSystemPath, out var name) < 0) return null;
            try { return Marshal.PtrToStringUni(name); }
            finally { Marshal.FreeCoTaskMem(name); }
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint newName) => 0;
        public int PostRenameItem(uint flags, nint item, nint newName, int result, nint created) => 0;
        public int PreMoveItem(uint flags, nint item, nint folder, nint newName) => 0;
        public int PreCopyItem(uint flags, nint item, nint folder, nint newName) => 0;
        public int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => 0;
        public int PreDeleteItem(uint flags, nint item) => 0;
        public int PostDeleteItem(uint flags, nint item, int result, nint created) => 0;
        public int PreNewItem(uint flags, nint folder, nint newName) => 0;
        public int PostNewItem(uint flags, nint folder, nint newName, nint template, uint attributes, int result, nint created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
internal class FileOperation;

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    [PreserveSig] int BindToHandler(nint bindContext, in Guid handler, in Guid interfaceId, out nint result);
    [PreserveSig] int GetParent(out nint parent);
    [PreserveSig] int GetDisplayName(uint form, out nint name);
    [PreserveSig] int GetAttributes(uint mask, out uint attributes);
    [PreserveSig] int Compare(nint item, uint hint, out int order);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
    [PreserveSig] int Unadvise(uint cookie);
    [PreserveSig] int SetOperationFlags(uint flags);
    [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    [PreserveSig] int SetProgressDialog(nint dialog);
    [PreserveSig] int SetProperties(nint properties);
    [PreserveSig] int SetOwnerWindow(nint owner);
    [PreserveSig] int ApplyPropertiesToItem(nint item);
    [PreserveSig] int ApplyPropertiesToItems(nint items);
    [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, IFileOperationProgressSink? sink);
    [PreserveSig] int RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
    [PreserveSig] int MoveItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
    [PreserveSig] int MoveItems(nint items, IShellItem folder);
    [PreserveSig] int CopyItem(IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, IFileOperationProgressSink? sink);
    [PreserveSig] int CopyItems(nint items, IShellItem folder);
    [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink? sink);
    [PreserveSig] int DeleteItems(nint items);
    [PreserveSig] int NewItem(IShellItem folder, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink? sink);
    [PreserveSig] int PerformOperations();
    [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint newName);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint newName, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint newName);
    [PreserveSig] int PostMoveItem(uint flags, IShellItem? item, IShellItem? folder, [MarshalAs(UnmanagedType.LPWStr)] string? newName, int result, IShellItem? created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint newName);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint folder, nint newName);
    [PreserveSig] int PostNewItem(uint flags, nint folder, nint newName, nint template, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}
