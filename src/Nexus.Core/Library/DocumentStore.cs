using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Nexus.Core.Storage;

namespace Nexus.Core.Library;

/// <summary>
/// One JSON document that lives in memory and is written shortly after it changes. Loading is as forgiving as possible,
/// because the alternative to a half-readable file is losing the user's choices.
/// </summary>
internal sealed class DocumentStore<T> : IDisposable where T : class
{
    private const int QuietMs = 400;
    // A drag or a slider changes the value continuously; without a ceiling the save would be pushed back forever.
    private const int LongestWaitMs = 2000;
    private const int MaxRepairs = 500;

    private readonly string _path;
    private readonly JsonTypeInfo<T> _type;
    private readonly T _defaults;
    private readonly int _schema;
    private readonly Lock _gate = new();     // guards the fields below, never held during disk access
    private readonly Lock _writing = new();  // one writer at a time, in the order the values were taken
    private readonly Timer _timer;
    private T? _pending;
    private long _pendingSince;
    private bool _mainWasUnreadable;
    private bool _backupWasUnreadable;
    private bool _disposed;

    public DocumentStore(string path, JsonTypeInfo<T> type, T defaults, int schema)
    {
        _path = path;
        _type = type;
        _defaults = defaults;
        _schema = schema;
        _timer = new Timer(static s => ((DocumentStore<T>)s!).Write(), this, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The file, else the version before it, else null.</summary>
    public T? Load()
    {
        // Not JsonFile.Load: that gives up on the whole file for one bad value, and leaves properties the file does not have
        // yet at false, 0 or null instead of their default (see JsonDefaults).
        if (ReadBytes(_path, out _mainWasUnreadable) is { } bytes)
        {
            if (Read(bytes, _path) is { } value) return value;
            SetAside();
        }
        if (ReadBytes(_path + ".bak", out _backupWasUnreadable) is not { } older || Read(older, _path + ".bak") is not { } restored) return null;
        Log.Warn($"{Path.GetFileName(_path)} was missing or unusable; restored from .bak");
        return restored;
    }

    public void Save(T value)
    {
        bool now;
        lock (_gate)
        {
            if (_pending is null) _pendingSince = Environment.TickCount64;
            _pending = value;
            now = _disposed;
            if (!now)
            {
                var left = LongestWaitMs - (Environment.TickCount64 - _pendingSince);
                _timer.Change(Math.Clamp(left, 0, QuietMs), Timeout.Infinite);
            }
        }
        // Something still changed data during shutdown: there will be no timer to save it later.
        if (now) Write();
    }

    /// <summary>Returns once everything saved so far is on disk, or has failed and been logged.</summary>
    public void Flush() => Write();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
        }
        Write();
    }

    private void Write()
    {
        lock (_writing)
        {
            T? value;
            lock (_gate)
            {
                value = _pending;
                _pending = null;
                if (!_disposed) _timer.Change(Timeout.Infinite, Timeout.Infinite);
            }
            if (value is null) return;
            try
            {
                if (_mainWasUnreadable)
                {
                    KeepCopy(_path, ".unread");
                    _mainWasUnreadable = false;
                }
                // It was needed, and the second save from now on would replace it.
                if (_backupWasUnreadable) _backupWasUnreadable = !KeepCopy(_path + ".bak", ".bak.unread");
                SaveThroughShortLocks(value);
            }
            catch (Exception ex) // also runs on a timer thread, where an escaping exception would end the process
            {
                Log.Warn($"Could not save {_path}; trying again with the next change", ex);
                lock (_gate) _pending ??= value;
            }
        }
    }

    /// <summary>Virus scanners and sync clients open fresh files for a moment, which makes the swap fail.</summary>
    private void SaveThroughShortLocks(T value)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                JsonFile.Save(_path, value, _type);
                return;
            }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(25 * attempt);
            }
        }
    }

    /// <summary>Null when there is no such file, or when something keeps it locked.</summary>
    private static byte[]? ReadBytes(string path, out bool locked)
    {
        locked = false;
        for (var attempt = 1; File.Exists(path); attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < 5)
                {
                    Thread.Sleep(40);
                    continue;
                }
                // Good data may be behind that lock: Write sets the file aside before replacing it.
                Log.Warn($"Could not read {path}", ex);
                locked = true;
                return null;
            }
        }
        return null;
    }

    private T? Read(byte[] bytes, string path)
    {
        var json = bytes.AsMemory(PreambleLength(bytes));
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return null; } // cut off or overwritten; Load logs it

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            KeepOtherVersion(root, path);
            try
            {
                if (JsonDefaults.HasAll(root, _defaults, _type)) return root.Deserialize(_type);
            }
            catch (JsonException)
            {
                // A value that does not fit; Repair drops just that value and logs it.
            }
        }
        return Repair(json.Span, path);
    }

    /// <summary>Whatever this version does not understand would be gone after the next save.</summary>
    private void KeepOtherVersion(JsonElement root, string path)
    {
        var found = root.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Number && schema.TryGetInt64(out var number)
            ? number.ToString(CultureInfo.InvariantCulture)
            : "unknown";
        if (found == _schema.ToString(CultureInfo.InvariantCulture)) return;
        KeepCopy(path, $".v{found}");
        Log.Warn($"{Path.GetFileName(path)} has schema {found}, expected {_schema}; kept a copy and reading what is understood");
    }

    private T? Repair(ReadOnlySpan<byte> json, string path)
    {
        var dropped = new List<string>();
        try
        {
            var root = JsonNode.Parse(json)!.AsObject();
            while (dropped.Count < MaxRepairs)
            {
                try
                {
                    JsonDefaults.Fill(root, _defaults, _type);
                    var value = root.Deserialize(_type);
                    if (dropped.Count > 0)
                    {
                        KeepCopy(path, ".damaged");
                        Log.Warn($"{Path.GetFileName(path)}: ignored unusable values at {string.Join(", ", dropped)}");
                    }
                    return value;
                }
                catch (JsonException ex) when (ex.Path is { } place && JsonPath.Remove(root, place))
                {
                    dropped.Add(place);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Warn($"{Path.GetFileName(path)} could not be repaired", ex);
        }
        return null;
    }

    /// <summary>Moved rather than copied: the next save would otherwise turn the damaged file into the .bak and lose the good one.</summary>
    private void SetAside()
    {
        try
        {
            File.Move(_path, _path + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not set the damaged {_path} aside", ex);
        }
    }

    private bool KeepCopy(string source, string suffix)
    {
        try
        {
            File.Copy(source, _path + suffix, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not keep a copy of {source}", ex);
            return false;
        }
    }

    // Editors such as Notepad may add a byte order mark, which the UTF-8 reader rejects.
    private static int PreambleLength(byte[] bytes) => bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
}

/// <summary>
/// The generated serializer assigns every init-only property, so one that is missing in the file ends up as false, 0 or null
/// and not as the default written in the record. Files from before a property existed therefore need it filled in.
/// </summary>
internal static class JsonDefaults
{
    public static bool HasAll<T>(JsonElement target, T defaults, JsonTypeInfo<T> type) where T : class
    {
        foreach (var property in type.Properties)
            if (!target.TryGetProperty(property.Name, out _) && property.Get?.Invoke(defaults) is not null) return false;
        return true;
    }

    public static void Fill<T>(JsonObject target, T defaults, JsonTypeInfo<T> type) where T : class
    {
        foreach (var (name, value) in JsonSerializer.SerializeToNode(defaults, type)!.AsObject())
            if (!target.ContainsKey(name)) target[name] = value?.DeepClone();
    }
}

/// <summary>Just enough of the path syntax in JsonException.Path ("$.apps['a.b'].keys[2]") to find a node again.</summary>
internal static class JsonPath
{
    /// <summary>False when the path is the root or cannot be found, meaning nothing smaller can be dropped.</summary>
    public static bool Remove(JsonNode? root, string path)
    {
        if (!TrySplit(path, out var steps)) return false;
        JsonNode? parent = null, node = root;
        var last = "";
        foreach (var step in steps)
        {
            // When the exact place no longer exists, the closest one that does is to blame.
            if (node is null || !TryGetChild(node, step, out var child)) break;
            (parent, last, node) = (node, step, child);
        }
        switch (parent)
        {
            case JsonObject o:
                return o.Remove(last);
            case JsonArray a:
                a.RemoveAt(int.Parse(last, CultureInfo.InvariantCulture));
                return true;
            default:
                return false;
        }
    }

    private static bool TryGetChild(JsonNode node, string step, out JsonNode? child)
    {
        child = null;
        if (node is JsonObject o) return o.TryGetPropertyValue(step, out child);
        if (node is not JsonArray a || !int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out var i) || i >= a.Count) return false;
        child = a[i];
        return true;
    }

    private static bool TrySplit(string path, out List<string> steps)
    {
        steps = [];
        if (!path.StartsWith('$')) return false;
        var i = 1;
        while (i < path.Length)
        {
            if (path[i] == '.')
            {
                var end = path.AsSpan(i + 1).IndexOfAny('.', '[');
                end = end < 0 ? path.Length : i + 1 + end;
                steps.Add(path[(i + 1)..end]);
                i = end;
            }
            else if (path[i] == '[' && i + 1 < path.Length && path[i + 1] == '\'')
            {
                // Quotes inside the name are not escaped, so the name ends at the first "']" that something valid follows.
                var end = i + 2;
                while (true)
                {
                    end = path.IndexOf("']", end, StringComparison.Ordinal);
                    if (end < 0) return false;
                    if (end + 2 == path.Length || path[end + 2] is '.' or '[') break;
                    end++;
                }
                steps.Add(path[(i + 2)..end]);
                i = end + 2;
            }
            else if (path[i] == '[')
            {
                var end = path.IndexOf(']', i);
                if (end < 0) return false;
                steps.Add(path[(i + 1)..end]);
                i = end + 1;
            }
            else return false;
        }
        return steps.Count > 0;
    }
}
