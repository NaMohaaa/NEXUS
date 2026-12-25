using System.Globalization;
using System.Text;

namespace Nexus.Core;

/// <summary>Small append-only log file, 512 KB with one predecessor. Logging never throws.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();
    private static string? _file;

    public static void Init(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            _file = Path.Combine(folder, "nexus.log");
        }
        catch { _file = null; }
    }

    public static void Info(string message) => Write("INF", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WRN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        // Not in the calendar of the user's region: 2026 is 1448 in Saudi Arabia and 2569 in Thailand.
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var line = $"{now} {level} [{Environment.CurrentManagedThreadId}] {message}{(ex is null ? "" : " | " + ex)}";
        System.Diagnostics.Debug.WriteLine(line);
        if (_file is null) return;
        try
        {
            lock (Gate) Append(_file, line);
        }
        catch { /* disk full or file locked: dropping a log line is fine */ }
    }

    /// <summary>Checked for every line: NEXUS runs for weeks, and an error that repeats must not fill the disk meanwhile.</summary>
    internal static void Append(string file, string line)
    {
        if (new FileInfo(file) is { Exists: true, Length: > MaxBytes })
        {
            try { File.Move(file, Path.ChangeExtension(file, ".old.log"), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // someone has it open: better no line than no limit
        }
        File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
    }
}
