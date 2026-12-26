using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Nexus.Core.Storage;

/// <summary>
/// Crash-safe JSON files. Save writes a temp file, flushes it to disk, then swaps it in and keeps the previous
/// version as ".bak"; Load falls back to that when the main file is missing or damaged.
/// </summary>
public static class JsonFile
{
    public static T? Load<T>(string path, JsonTypeInfo<T> type) where T : class
    {
        var main = TryRead(path, type, out var mainDamaged);
        if (main is not null) return main;
        var backup = TryRead(path + ".bak", type, out _);
        if (mainDamaged)
        {
            Log.Warn($"{Path.GetFileName(path)} was unreadable; {(backup is null ? "starting fresh" : "restored from .bak")}");
            // Keep the damaged file for inspection instead of overwriting the only evidence.
            try { File.Copy(path, path + ".damaged", overwrite: true); } catch { }
        }
        return backup;
    }

    public static void Save<T>(string path, T value, JsonTypeInfo<T> type) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, type);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(temp, path);
    }

    /// <summary>For a folder the user picked, where a ".bak" has no place.</summary>
    public static void Export<T>(string path, T value, JsonTypeInfo<T> type) where T : class
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder) Directory.CreateDirectory(folder);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, type);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); } catch (Exception ex) { Log.Warn($"Could not delete {temp}", ex); }
            throw;
        }
    }

    private static T? TryRead<T>(string path, JsonTypeInfo<T> type, out bool damaged) where T : class
    {
        damaged = false;
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var value = JsonSerializer.Deserialize(stream, type);
            damaged = value is null;
            return value;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            damaged = true;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read {path}", ex);
            return null;
        }
    }
}
