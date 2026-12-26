namespace Nexus.Windows.Uninstalling;

/// <summary>Windows Installer does one thing at a time and turns the next one away, without a word when that one runs by itself.</summary>
internal static class WindowsInstaller
{
    public static bool IsBusy()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", out var held)) return false;
            using (held)
            {
                if (!held.WaitOne(0)) return true;
                held.ReleaseMutex();
                return false;
            }
        }
        catch (AbandonedMutexException) { return false; }
        // Not ours to open: then somebody else has it.
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception) { return false; }
    }

    /// <summary>Waits until it is free. Gives up after a while: then the installer says so itself.</summary>
    public static async Task WaitAsync(TimeSpan patience, CancellationToken ct)
    {
        for (var until = Environment.TickCount64 + (long)patience.TotalMilliseconds; IsBusy() && Environment.TickCount64 < until;) await Task.Delay(500, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
}
