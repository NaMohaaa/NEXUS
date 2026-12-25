using System.Runtime.InteropServices.ComTypes;
using Nexus.Core;
using Nexus.Core.Discovery;
using Nexus.Core.Model;
using Nexus.Windows.Discovery;

namespace Nexus.Tests.Discovery;

/// <summary>A temporary folder with an Arabic name, because the real desktop has one, that removes itself.</summary>
internal sealed class TestFolder : IDisposable
{
    public TestFolder() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nexus-tests", Guid.NewGuid().ToString("N")[..8] + " اختبار");

    public string this[string name] => System.IO.Path.Combine(Path, name);

    public string Folder(string name)
    {
        Directory.CreateDirectory(this[name]);
        return this[name];
    }

    /// <summary>Not a real program: enough for everything that only checks whether the file is there.</summary>
    public string File(string name, string content = "x")
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(this[name])!);
        System.IO.File.WriteAllText(this[name], content);
        return this[name];
    }

    public string Link(string name, string target, Action<ShellInterop.IShellLinkW>? configure = null)
    {
        var file = this[name + ".lnk"];
        Sta.Run(() =>
        {
            var link = new ShellInterop.ShellLinkObject();
            try
            {
                var shell = (ShellInterop.IShellLinkW)link;
                Assert.Equal(0, shell.SetPath(target));
                configure?.Invoke(shell);
                ((IPersistFile)link).Save(file, true);
            }
            finally { ShellInterop.Release(link); }
        });
        return file;
    }

    /// <summary>
    /// The shell asks the server while it writes a link, which takes most of a minute when there is none, so this one is
    /// put together by hand: header, then the target in an environment block.
    /// </summary>
    public string LinkToServer(string name, string target)
    {
        var data = new byte[76 + 0x314 + 4];
        BitConverter.TryWriteBytes(data, 76);
        new Guid("00021401-0000-0000-C000-000000000046").TryWriteBytes(data.AsSpan(4));
        BitConverter.TryWriteBytes(data.AsSpan(20), 0x280); // Unicode, has environment block
        BitConverter.TryWriteBytes(data.AsSpan(60), 1);     // normal window
        BitConverter.TryWriteBytes(data.AsSpan(76), 0x314);
        BitConverter.TryWriteBytes(data.AsSpan(80), 0xA0000001);
        System.Text.Encoding.ASCII.GetBytes(target, data.AsSpan(84));
        System.Text.Encoding.Unicode.GetBytes(target, data.AsSpan(84 + 260));
        var file = this[name + ".lnk"];
        System.IO.File.WriteAllBytes(file, data);
        return file;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { } // a watcher may still hold the folder for a moment; it is in the temp folder anyway
        catch (UnauthorizedAccessException) { }
    }
}

internal static class Sta
{
    /// <summary>Runs on a thread like the ones sources get.</summary>
    public static void Run(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
    }

    public static T Get<T>(Func<T> read)
    {
        T result = default!;
        Run(() => result = read());
        return result;
    }
}

/// <summary>The Start Menu source pointed at one folder.</summary>
internal sealed class ShortcutFolderSource(string folder, AppSources kind = AppSources.StartMenu) : IAppSource
{
    public int Scans;
    public AppSources Kind => kind;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct)
    {
        using var digest = new Digest();
        return digest.Add(folder, FolderListing.Files(folder, recurse: true, ShortcutCandidates.LaunchableExtensions)).Finish();
    }

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        Interlocked.Increment(ref Scans);
        return [.. FolderListing.Files(folder, recurse: true, ShortcutCandidates.LaunchableExtensions).Select(f => ShortcutCandidates.Read(f, kind)).OfType<AppCandidate>()];
    }
}

/// <summary>A source that does as it is told.</summary>
internal sealed class FakeSource(AppSources kind) : IAppSource
{
    public int Scans;
    public string? Fingerprint { get; set; } = "same";
    public Func<ScanOptions, CancellationToken, IReadOnlyList<AppCandidate>> OnScan { get; set; } = (_, _) => [];
    public AppSources Kind => kind;

    public string? GetFingerprint(ScanOptions options, CancellationToken ct) => Fingerprint;

    public IReadOnlyList<AppCandidate> Scan(ScanOptions options, CancellationToken ct)
    {
        Interlocked.Increment(ref Scans);
        return OnScan(options, ct);
    }
}
