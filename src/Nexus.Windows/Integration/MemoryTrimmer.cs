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

    /// <summary>A page of the window has gone: .NET holds next to nothing of it, but keeps Windows' much larger part alive.</summary>
    public static void Release()
    {
        for (var i = 0; i < 2; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>While the window is open: only what .NET holds without using it, and only if that is worth the short stop.</summary>
    public static void Settle()
    {
        if (GC.GetGCMemoryInfo().TotalCommittedBytes - GC.GetTotalMemory(false) < 8 << 20 && GC.CollectionCount(0) > 0) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EmptyWorkingSet(nint process);
}
