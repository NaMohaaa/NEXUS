using System.Runtime.InteropServices.WindowsRuntime;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage.Streams;
using Nexus.Core;
using Nexus.Core.Model;
using Nexus.Windows.Icons;

namespace Nexus.Tests.WindowsModule;

public sealed class IconServiceTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly NexusPaths _paths;
    private readonly IconService _icons;

    public IconServiceTests()
    {
        _paths = new NexusPaths(_temp.Folder("data"));
        _icons = new IconService(_paths) { PruneGrace = TimeSpan.Zero };
    }

    public void Dispose() => _temp.Dispose();

    private string IcoFile(string name, byte red = 200)
    {
        var path = _temp.File(name);
        File.WriteAllBytes(path, Paint.Ico(32, true, Paint.Circle(64, 30, red, 60, 20)));
        return path;
    }

    private static AppEntry Entry(string? icon, string id = "app", string target = @"C:\No such folder\app.exe") =>
        new() { Id = id, Name = id, Launch = new(LaunchKind.ShellItem, target), IconPath = icon };

    private string[] Files(string pattern) => Directory.Exists(_paths.Icons) ? Directory.GetFiles(_paths.Icons, pattern) : [];

    [Fact]
    public async Task Creates_a_png_once_and_finds_it_again()
    {
        var entry = Entry(IcoFile("a.ico"));
        Assert.Null(_icons.TryGetCached(entry));
        var path = await _icons.GetOrCreateAsync(entry);
        Assert.NotNull(path);
        Assert.Equal(path, _icons.TryGetCached(entry));
        var image = ImageDecoder.Decode(await File.ReadAllBytesAsync(path));
        Assert.Equal((IconService.Size, IconService.Size), (image.Width, image.Height));

        var written = File.GetLastWriteTimeUtc(path);
        Assert.Equal(path, await _icons.GetOrCreateAsync(entry));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        // A new start of NEXUS needs no index to find it.
        Assert.Equal(path, new IconService(_paths).TryGetCached(entry));
        Assert.Empty(Files("*.tmp"));
    }

    [Fact]
    public async Task A_file_that_is_only_in_the_cloud_is_not_downloaded_for_its_icon()
    {
        var icon = IcoFile("cloud.ico");
        File.SetAttributes(icon, FileAttributes.Offline);
        Assert.Null(await _icons.GetOrCreateAsync(Entry(icon)));
        Assert.Empty(Files("*")); // "no icon" is not remembered either
        Assert.NotNull(await _icons.GetOrCreateAsync(Entry(null, "picked"), icon)); // the user chose this picture

        File.SetAttributes(icon, FileAttributes.Normal);
        Assert.NotNull(await new IconService(_paths).GetOrCreateAsync(Entry(icon)));
    }

    [Fact]
    public async Task An_updated_app_gets_a_new_file()
    {
        var icon = IcoFile("a.ico");
        var first = await _icons.GetOrCreateAsync(Entry(icon));
        IcoFile("a.ico", red: 90);
        File.SetLastWriteTimeUtc(icon, DateTime.UtcNow.AddMinutes(5));
        var second = await _icons.GetOrCreateAsync(Entry(icon));
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Package_updates_are_seen_through_the_version()
    {
        AppEntry App(string version) => new()
        {
            Id = "p", Name = "p", Launch = new(LaunchKind.AppsFolder, "Nexus.NoSuchApp_8wekyb3d8bbwe!App"), PackageFamilyName = "Nexus.NoSuchApp_8wekyb3d8bbwe", Version = version,
        };
        Assert.NotEqual(IconRequest.ForEntry(App("1.0")).Key, IconRequest.ForEntry(App("1.1")).Key);
        Assert.Equal(IconRequest.ForEntry(App("1.0")).Key, IconRequest.ForEntry(App("1.0")).Key);
        Assert.Null(await _icons.GetOrCreateAsync(App("1.0")));
    }

    [Fact]
    public async Task An_app_without_an_icon_is_looked_at_once()
    {
        var program = _temp.Write("plain.exe", "no icon in here");
        var entry = Entry(null, target: program);
        Assert.Null(await _icons.GetOrCreateAsync(entry));
        var note = Assert.Single(Files("*.none"));
        var written = File.GetLastWriteTimeUtc(note);
        Assert.Null(_icons.TryGetCached(entry));
        Assert.Null(await new IconService(_paths).GetOrCreateAsync(entry));
        Assert.Equal(written, File.GetLastWriteTimeUtc(note));
    }

    [Fact]
    public async Task A_custom_picture_wins_and_a_broken_one_falls_back()
    {
        var entry = Entry(IcoFile("own.ico"));
        var own = await _icons.GetOrCreateAsync(entry);
        var photo = _temp.File("photo.jpg");
        await WriteJpeg(photo, 1200, 600);

        var custom = await _icons.GetOrCreateAsync(entry, photo);
        Assert.NotNull(custom);
        Assert.NotEqual(own, custom);
        Assert.Equal(custom, _icons.TryGetCached(entry, photo));
        var box = ImageDecoder.Decode(await File.ReadAllBytesAsync(custom)).Bounds(8);
        Assert.InRange((double)box.Width / box.Height, 1.9, 2.1);

        Assert.Equal(own, await _icons.GetOrCreateAsync(entry, _temp.File("missing.png")));
        Assert.Equal(own, await _icons.GetOrCreateAsync(entry, _temp.Write("broken.png", "not a picture")));
        Assert.Equal(own, _icons.TryGetCached(entry, _temp.File("missing.png")));
    }

    [Fact]
    public async Task Simultaneous_requests_share_the_work_and_cancelled_ones_step_out()
    {
        var entries = Enumerable.Range(0, 40).Select(i => Entry(IcoFile($"{i % 8}.ico", (byte)(i % 8 * 20)), $"app{i}")).ToList();
        using var cancelled = new CancellationTokenSource();
        var abandoned = entries.Select(e => _icons.GetOrCreateAsync(e, null, cancelled.Token)).ToList();
        var wanted = entries.Select(e => _icons.GetOrCreateAsync(e)).ToList();
        cancelled.Cancel();
        var paths = await Task.WhenAll(wanted);
        Assert.All(paths, Assert.NotNull);
        Assert.Equal(8, paths.Distinct().Count());
        Assert.Equal(8, Files("*.png").Length);
        foreach (var task in abandoned)
            try { Assert.NotNull(await task); } catch (OperationCanceledException) { }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _icons.GetOrCreateAsync(entries[0], null, cancelled.Token));
    }

    [Fact]
    public async Task Invalidate_makes_a_new_file_with_a_new_name()
    {
        var entry = Entry(IcoFile("a.ico"));
        var first = await _icons.GetOrCreateAsync(entry);
        _icons.Invalidate(entry);
        Assert.False(File.Exists(first));
        Assert.Null(_icons.TryGetCached(entry));
        var second = await _icons.GetOrCreateAsync(entry);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Prune_keeps_only_what_is_in_use()
    {
        var kept = Entry(IcoFile("kept.ico"), "kept");
        var gone = Entry(IcoFile("gone.ico", 10), "gone");
        var custom = IcoFile("custom.ico", 120);
        var unused = IcoFile("unused.ico", 160);
        var keptPath = await _icons.GetOrCreateAsync(kept);
        var gonePath = await _icons.GetOrCreateAsync(gone);
        var customPath = await _icons.GetOrCreateAsync(kept, custom);
        var unusedPath = await _icons.GetOrCreateAsync(kept, unused);
        var foreign = Path.Combine(_paths.Icons, "readme.txt");
        File.WriteAllText(foreign, "not ours");

        new IconService(_paths).Prune([kept], [custom]);
        Assert.True(File.Exists(gonePath), "Files made a moment ago are left alone");

        _icons.Prune([kept], [custom]);
        Assert.True(File.Exists(keptPath) && File.Exists(customPath) && File.Exists(foreign));
        Assert.False(File.Exists(gonePath) || File.Exists(unusedPath));
        Assert.Null(_icons.TryGetCached(gone));
    }

    [Fact]
    public async Task Internet_shortcuts_use_their_icon_file()
    {
        var icon = IcoFile("game.ico");
        var url = _temp.Write("Game.url", $"[InternetShortcut]\r\nURL=steam://rungameid/1\r\nIconIndex=0\r\nIconFile={icon}\r\n");
        var web = _temp.Write("Web.url", "[InternetShortcut]\r\nURL=https://example.com\r\nIconFile=https://example.com/favicon.ico\r\n");
        Assert.Equal((icon, 0), UrlFile.ReadIcon(url));
        Assert.Equal((null, 0), UrlFile.ReadIcon(web));
        Assert.NotNull(await _icons.GetOrCreateAsync(Entry(null, target: url)));
    }

    [Theory]
    [InlineData(@"C:\a\b.dll,-12", @"C:\a\b.dll", -12)]
    [InlineData(@"""C:\a b\c.exe"",3", @"C:\a b\c.exe", 3)]
    [InlineData(@"C:\a, b\c.ico", @"C:\a, b\c.ico", 0)]
    public void Splits_icon_locations(string text, string path, int index) => Assert.Equal((path, index), IconRequest.SplitLocation(text));

    [Theory]
    [InlineData("ar-SA")] // the minus sign of these regions is not "-" alone
    [InlineData("fa-IR")]
    [InlineData("he-IL")]
    public void Icon_numbers_do_not_depend_on_the_region(string region)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(region);
        try { Assert.Equal((@"C:\a\b.dll", -12), IconRequest.SplitLocation(@"C:\a\b.dll,-12")); }
        finally { System.Globalization.CultureInfo.CurrentCulture = before; }
    }

    [Fact, Trait("Category", "Machine")]
    public void Reads_icons_of_Windows_programs()
    {
        // Their artwork lives in separate .mun files, which only the resource loader knows about.
        var notepadLike = IconFrames.FromModule(Path.Combine(Environment.SystemDirectory, "cmd.exe"), 0);
        Assert.True(notepadLike is { Width: >= 48 });
        var byId = IconFrames.FromModule(Path.Combine(Environment.SystemDirectory, "imageres.dll"), -15);
        Assert.NotNull(byId);
        Assert.True(StockIcons.IsGeneric(byId));
        Assert.False(StockIcons.IsGeneric(notepadLike));
        Assert.Null(IconFrames.FromModule(Path.Combine(Environment.SystemDirectory, "cmd.exe"), 5000));
    }

    [Fact, Trait("Category", "Machine")]
    public async Task Extracts_the_icon_of_a_packaged_app()
    {
        var settings = new AppEntry { Id = "s", Name = "Settings", Launch = new(LaunchKind.AppsFolder, "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel") };
        var path = await _icons.GetOrCreateAsync(settings);
        Assert.NotNull(path);
        Assert.InRange(ImageDecoder.Decode(await File.ReadAllBytesAsync(path)).Bounds(8).Side, 110, 128);
    }

    private static async Task WriteJpeg(string path, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        var pixels = Paint.Image(width, height, (x, y) => ((byte)(x / 8), (byte)(y / 4), 120, 255)).Pixels;
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        await File.WriteAllBytesAsync(path, bytes);
    }
}
