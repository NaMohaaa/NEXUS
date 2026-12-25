using System.Runtime;
using System.Runtime.InteropServices;

namespace Nexus.Windows.Integration;

/// <summary>Gives memory back to Windows when the UI goes to the tray.</summary>
public static partial class MemoryTrimmer
{
    /// <summary>Takes some tens of milliseconds; may be called from any thread.</summary>
    public static void Trim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Finalizers release the pictures and COM objects of the closed window; the second pass collects what they held.
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Pages that are really in use come back on first touch.
        K32EmptyWorkingSet(GetCurrentProcess());
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EmptyWorkingSet(nint process);
}
