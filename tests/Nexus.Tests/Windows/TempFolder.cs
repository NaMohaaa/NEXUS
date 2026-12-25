namespace Nexus.Tests.WindowsModule;

/// <summary>A folder of its own per test, removed afterwards. Holds spaces and Arabic on purpose: real paths on this PC do.</summary>
public sealed class TempFolder : IDisposable
{
    public TempFolder() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NEXUS tests", $"مجلد {Guid.NewGuid():N}");

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public string Folder(string name) => Directory.CreateDirectory(File(name)).FullName;

    public string Write(string name, string content = "x")
    {
        System.IO.File.WriteAllText(File(name), content);
        return File(name);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { /* a child process may still be closing its output; the temp folder is cleaned by Windows */ }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class Wait
{
    /// <summary>Polls until the condition holds; false after the timeout.</summary>
    public static async Task<bool> For(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }
}
