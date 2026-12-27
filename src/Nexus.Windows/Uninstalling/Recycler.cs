using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Windows.Integration;
using Nexus.Windows.Launching;

namespace Nexus.Windows.Uninstalling;

/// <param name="Removed">Path to where it is in the Recycle Bin now; null when Windows did not say.</param>
/// <param name="Failed">Path to the reason, as the end of a sentence.</param>
internal sealed record RecycleResult(Dictionary<string, string?> Removed, Dictionary<string, string> Failed);

/// <summary>Puts files and folders into the Recycle Bin through Explorer's own engine. It never deletes anything for good.</summary>
internal static class Recycler
{
    [Flags]
    private enum Flags : uint
    {
        Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorUi = 0x400,
        /// <summary>Has Windows ask before it deletes what is too big for the Recycle Bin, although other questions are off.</summary>
        WarnBeforeDestroying = 0x4000,
        ShowElevationPrompt = 0x0004_0000,
        RecycleOnDelete = 0x0008_0000,
        ExpectElevation = 0x1000_0000,
        AddUndoRecord = 0x2000_0000,
    }

    private const string NoBin = "this drive has no Recycle Bin, or it is switched off";

    /// <summary>
    /// First what the user may delete alone, then the rest with one question for administrator rights. Call on an STA thread.
    /// </summary>
    /// <param name="check">Asked for each path immediately before it is handed to Windows; answers why not, or null.</param>
    /// <param name="attended">Whether someone is there to answer questions.</param>
    public static RecycleResult Recycle(IReadOnlyList<string> paths, Func<string, string?> check, nint owner, bool attended)
    {
        var result = new RecycleResult(new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase));
        foreach (var group in paths.Where(Path.Exists).GroupBy(p => !FileMover.CanMoveAway(p)).OrderBy(g => g.Key))
        {
            var left = group.ToList();
            // An item without a Recycle Bin ends the whole operation, so the others are started again without it.
            while (left.Count > 0)
            {
                Run(left, check, group.Key, owner, attended, result);
                var next = left.Where(p => !result.Removed.ContainsKey(p) && !result.Failed.ContainsKey(p)).ToList();
                if (next.Count == left.Count) { foreach (var path in next) result.Failed[path] = Reason(path); break; }
                left = next;
            }
        }
        return result;
    }

    private static void Run(List<string> paths, Func<string, string?> check, bool elevate, nint owner, bool attended, RecycleResult result)
    {
        var instance = new FileOperation();
        var operation = (IFileOperation)instance;
        var sink = new Sink(check);
        try
        {
            var flags = Flags.NoConfirmation | Flags.AllowUndo | Flags.NoErrorUi | Flags.WarnBeforeDestroying | Flags.RecycleOnDelete | Flags.AddUndoRecord;
            if (elevate) flags |= Flags.ShowElevationPrompt | Flags.ExpectElevation;
            if (!attended) flags |= Flags.Silent;
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags((uint)flags));
            if (owner != 0) operation.SetOwnerWindow(owner);
            Marshal.ThrowExceptionForHR(operation.Advise(sink, out var cookie));

            var queued = new List<string>();
            foreach (var path in paths)
            {
                if (check(path) is { } no) { result.Failed[path] = no; continue; }
                var hr = SHCreateItemFromParsingName(path, 0, typeof(IShellItem).GUID, out var item);
                if (hr >= 0 && item is not null)
                {
                    try { hr = operation.DeleteItem(item, null); }
                    finally { ShellLinkFile.Release(item); }
                }
                if (hr >= 0) queued.Add(path);
                else { Log.Warn($"Could not prepare removing {path} (0x{hr:X8})"); result.Failed[path] = "Windows could not open it"; }
            }
            if (queued.Count == 0) return;

            var outcome = operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var aborted);
            operation.Unadvise(cookie);
            const int cancelled = unchecked((int)0x800704C7), copyEngineCancelled = unchecked((int)0x80270000), abort = unchecked((int)0x80004004);
            var stopped = sink.WithoutBin ?? sink.Refused?.Path;
            var declined = stopped is null && (outcome is cancelled or copyEngineCancelled or abort || aborted && elevate);

            // The disk has the last word.
            foreach (var path in queued)
            {
                if (Disk.IsGoneForGood(path)) result.Removed[path] = sink.InBin.GetValueOrDefault(path);
                else if (string.Equals(path, sink.WithoutBin, StringComparison.OrdinalIgnoreCase)) result.Failed[path] = NoBin;
                else if (sink.Refused is { } refused && string.Equals(path, refused.Path, StringComparison.OrdinalIgnoreCase)) result.Failed[path] = refused.Why;
                else if (declined) result.Failed[path] = elevate ? "administrator rights were not given" : "it was cancelled";
                else if (stopped is null) result.Failed[path] = Reason(path);
            }
            if (outcome < 0) Log.Warn($"Moving to the Recycle Bin ended with 0x{outcome:X8}");
        }
        finally { ShellLinkFile.Release(instance); }
    }

    private static string Reason(string path) => FileMover.CanMoveAway(path) ? "something in it is in use. Restart Windows and try again" : "Windows did not allow it";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Sink(Func<string, string?> check) : IFileOperationProgressSink
    {
        public readonly Dictionary<string, string?> InBin = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The item Windows was about to delete for good.</summary>
        public string? WithoutBin { get; private set; }
        /// <summary>The item that is no longer what was agreed to, for example because a link took its place while Windows asked for administrator rights.</summary>
        public (string Path, string Why)? Refused { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            const uint recycleIfPossible = 0x80;
            const int abort = unchecked((int)0x80004004);
            var path = PathOf(item);
            if (path is null) return abort;
            if (check(path) is { } no) { Refused = (path, no); return abort; }
            if ((flags & recycleIfPossible) != 0) return 0;
            WithoutBin = path;
            Log.Warn($"Not removed, because there is no Recycle Bin for it: {WithoutBin}");
            return abort;
        }

        public int PostDeleteItem(uint flags, nint item, int result, nint created)
        {
            if (PathOf(item) is not { } path) return 0;
            if (result >= 0) InBin[path] = PathOf(created);
            else Log.Warn($"Windows did not remove {path} (0x{result:X8})");
            return 0;
        }

        private static string? PathOf(nint pointer)
        {
            const uint fileSystemPath = 0x80058000;
            if (pointer == 0 || Marshal.GetObjectForIUnknown(pointer) is not IShellItem item || item.GetDisplayName(fileSystemPath, out var name) < 0) return null;
            try { return Marshal.PtrToStringUni(name); }
            finally { Marshal.FreeCoTaskMem(name); }
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint newName) => 0;
        public int PostRenameItem(uint flags, nint item, nint newName, int result, nint created) => 0;
        public int PreMoveItem(uint flags, nint item, nint folder, nint newName) => 0;
        public int PostMoveItem(uint flags, IShellItem? item, IShellItem? folder, string? newName, int result, IShellItem? created) => 0;
        public int PreCopyItem(uint flags, nint item, nint folder, nint newName) => 0;
        public int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => 0;
        public int PreNewItem(uint flags, nint folder, nint newName) => 0;
        public int PostNewItem(uint flags, nint folder, nint newName, nint template, uint attributes, int result, nint created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
