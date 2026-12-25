using System.Collections.Concurrent;

namespace Nexus.Core.Discovery;

public enum PathState
{
    Exists,
    /// <summary>The drive is there, the file is not.</summary>
    Missing,
    /// <summary>On a drive that is not connected or on the network: no reason to forget the app.</summary>
    Away,
}

public interface IPathProbe
{
    PathState Check(string path);
}

/// <summary>Asks the disk, once per path and instance. Create one per scan.</summary>
public sealed class PathProbe : IPathProbe
{
    private readonly ConcurrentDictionary<string, PathState> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PathState> _drives = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _connected = new(StringComparer.OrdinalIgnoreCase);

    public PathState Check(string path) => _known.GetOrAdd(path, Query);

    /// <summary>
    /// Named by its server, in any spelling Windows accepts: "\\server\share", "//server/share", "\??\UNC\server\share".
    /// Even asking whether such a file exists signs in there, which gives whoever runs the server the user's name and a hash
    /// of the password. So a path that comes from a file somebody else may have made is not asked about.
    /// </summary>
    public static bool IsOnServer(string path) => path.Length > 1 && path[0] is '\\' or '/' && path[1] is '\\' or '/' or '?';

    /// <summary>On a server or a mapped network drive. Does not ask the server.</summary>
    public static bool IsRemote(string path) =>
        IsOnServer(path) || path.Length > 1 && char.IsAsciiLetter(path[0]) && path[1] == ':' && new DriveInfo(path[..2]).DriveType == DriveType.Network;

    /// <summary>
    /// Whether the drive or share of a path answers. Unlike <see cref="Check"/> this asks servers too, but one that is off
    /// takes 20 seconds and more to fail, so after a few seconds without an answer it counts as not connected.
    /// </summary>
    public bool IsConnected(string path) => _connected.GetOrAdd(Path.GetPathRoot(path) ?? "", static root =>
    {
        var answer = Task.Run(() => Directory.Exists(root));
        return answer.Wait(TimeSpan.FromSeconds(4)) && answer.Result;
    });

    private PathState Query(string path)
    {
        // Touching a dead server blocks for many seconds, so network files are always given the benefit of the doubt.
        if (IsOnServer(path)) return PathState.Away;
        if (path.Length < 3 || path[1] != ':') return PathState.Missing;
        var drive = _drives.GetOrAdd(path[..2] + "\\", static root =>
        {
            try
            {
                var info = new DriveInfo(root);
                if (info.DriveType == DriveType.Network) return PathState.Away;
                return info.IsReady ? PathState.Exists : PathState.Away;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return PathState.Away;
            }
        });
        if (drive != PathState.Exists) return drive;
        return File.Exists(path) || Directory.Exists(path) ? PathState.Exists : PathState.Missing;
    }
}
