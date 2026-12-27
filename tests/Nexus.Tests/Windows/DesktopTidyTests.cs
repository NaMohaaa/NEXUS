using Nexus.Core.Model;
using Nexus.Windows.Integration;
using Nexus.Windows.Launching;

namespace Nexus.Tests.WindowsModule;

/// <summary>Works on two temporary folders that play the user's and the public desktop. The real desktop is never touched.</summary>
public sealed class DesktopTidyTests : IDisposable
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private readonly TempFolder _temp = new();
    private readonly string _user, _public, _archive;
    private readonly DesktopTidy _tidy;

    public DesktopTidyTests()
    {
        (_user, _public, _archive) = (_temp.Folder("سطح المكتب"), _temp.Folder("Public Desktop"), _temp.File(@"Documents\NaRa\Desktop shortcuts"));
        _tidy = new DesktopTidy(_user, _public);
    }

    public void Dispose() => _temp.Dispose();

    private static string Link(string folder, string name, string target, string? arguments = null)
    {
        var path = Path.Combine(folder, name);
        StaThread.Run("test", () => { ShellLinkFile.WriteToPath(path, target, arguments, null, null, 0, null); return 0; }).GetAwaiter().GetResult();
        return path;
    }

    private static string LinkToItem(string folder, string name, string parsingName)
    {
        var path = Path.Combine(folder, name);
        StaThread.Run("test", () =>
        {
            Assert.True(LaunchInterop.TryParse(parsingName, out var pidl));
            ShellLinkFile.WriteToItem(path, pidl, null, null);
            System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pidl);
            return 0;
        }).GetAwaiter().GetResult();
        return path;
    }

    private static string File_(string folder, string name, string content)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Lists_app_shortcuts_and_nothing_else()
    {
        Link(_user, "Tool.lnk", Cmd);
        Link(_public, "Shared.lnk", Cmd);
        Link(_user, "Gone.lnk", Path.Combine(_temp.Path, "removed", "app.exe"));
        File_(_user, "Game.url", "[InternetShortcut]\r\nURL=steam://rungameid/1\r\n");
        File_(_user, "ClickOnce.appref-ms", "x");
        Link(_user, "Store.lnk", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), @"shell:AppsFolder\X!App");

        File_(_user, "Report.docx", "x");
        File_(_user, "setup.exe", "x");
        File_(_user, "Site.url", "[InternetShortcut]\r\nURL=https://example.com/\r\n");
        Directory.CreateDirectory(Path.Combine(_user, "Folder.lnk.d"));
        Link(_user, "To folder.lnk", _temp.Folder("Photos"));
        Link(_user, "To document.lnk", File_(_temp.Path, "notes.txt", "x"));
        Link(_user, "Folder in disguise.lnk", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), _temp.Path);
        Link(_user, "NaRa.lnk", @"C:\Program Files\NaRa\NaRa.exe");
        Link(_user, "Unknown.lnk", Cmd);

        var found = _tidy.Find(path => Path.GetFileName(path) != "Unknown.lnk");
        Assert.Equal(["ClickOnce", "Game", "Gone", "Shared", "Store", "Tool"], found.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Shared", Assert.Single(found, f => f.IsPublic).Name);
    }

    [Fact]
    public void An_internet_shortcut_is_read_by_section()
    {
        Assert.True(DesktopTidy.IsAppShortcut(File_(_user, "A.url", "[Other]\r\nURL=https://example.com/\r\n[InternetShortcut]\r\nURL=steam://rungameid/1\r\n")));
        Assert.False(DesktopTidy.IsAppShortcut(File_(_user, "B.url", "[Other]\r\nURL=steam://rungameid/1\r\n[InternetShortcut]\r\nURL=https://example.com/\r\n")));
    }

    [Fact]
    public void A_shortcut_to_the_address_of_a_launcher_is_one_to_an_app()
    {
        Assert.True(DesktopTidy.IsAppShortcut(LinkToItem(_user, "Game.lnk", "steam://rungameid/1")));
        Assert.False(DesktopTidy.IsAppShortcut(LinkToItem(_user, "Site.lnk", "https://example.com/")));
    }

    [Fact, Trait("Category", "Machine")]
    public async Task A_shortcut_to_a_Store_app_names_its_id()
    {
        const string id = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
        var file = LinkToItem(_user, "Settings app.lnk", @"shell:AppsFolder\" + id);
        var link = await StaThread.Run("test", () => Nexus.Windows.Discovery.ShellLinkReader.Read(file));
        Assert.Equal(id, link?.Aumid);
        Assert.Null(link?.ShellTarget);
    }

    [Fact, Trait("Category", "Machine")]
    public void Tells_Store_apps_from_places()
    {
        Assert.True(DesktopTidy.IsAppShortcut(LinkToItem(_user, "Settings.lnk", @"shell:AppsFolder\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel")));
        Assert.False(DesktopTidy.IsAppShortcut(LinkToItem(_user, "Bin.lnk", "shell:RecycleBinFolder")));
        Assert.False(DesktopTidy.IsAppShortcut(LinkToItem(_user, "PC.lnk", "shell:MyComputerFolder")));
    }

    [Fact]
    public async Task Moves_shortcuts_away_and_back()
    {
        Link(_user, "Tool.lnk", Cmd);
        Link(_public, "Tool.lnk", Cmd, "/public");
        Link(_user, "لعبة.lnk", Cmd);
        File_(_user, "Report.docx", "keep me");
        Directory.CreateDirectory(_archive);
        File_(_archive, "Tool.lnk", "from an earlier run");

        var archived = await _tidy.ArchiveAsync(_tidy.Find(_ => true), _archive, 0);
        Assert.False(archived.Cancelled);
        Assert.Empty(archived.Failed);
        Assert.Equal(3, archived.Moved.Count);
        Assert.Equal([Path.Combine(_user, "Report.docx")], Directory.GetFiles(_user));
        Assert.Empty(Directory.GetFiles(_public));
        Assert.All(archived.Moved, m => Assert.True(File.Exists(m.ArchivedPath) && m.ArchivedPath.StartsWith(_archive, StringComparison.Ordinal)));
        Assert.Equal("from an earlier run", File.ReadAllText(Path.Combine(_archive, "Tool.lnk")));
        Assert.Equal(["Tool (2).lnk", "Tool (3).lnk", "Tool.lnk", "لعبة.lnk"], Directory.GetFiles(_archive).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // A new shortcut took the old name in the meantime.
        File_(_user, "Tool.lnk", "newer");
        var restored = await _tidy.RestoreAsync(archived.Moved, _archive, 0);
        Assert.Empty(restored.Failed);
        Assert.Equal(archived.Moved.OrderBy(m => m.ArchivedPath), restored.Moved.OrderBy(m => m.ArchivedPath));
        Assert.Equal("newer", File.ReadAllText(Path.Combine(_user, "Tool.lnk")));
        Assert.True(File.Exists(Path.Combine(_user, "Tool (2).lnk")) && File.Exists(Path.Combine(_user, "لعبة.lnk")));
        var shared = await StaThread.Run("test", () => ShellLinkFile.TryRead(Path.Combine(_public, "Tool.lnk")));
        Assert.Equal("/public", shared!.Arguments);
        Assert.Single(Directory.GetFiles(_archive));
    }

    [Fact]
    public async Task What_cannot_be_moved_is_reported_and_the_rest_still_moves()
    {
        var locked = Link(_user, "Locked.lnk", Cmd);
        var free = Link(_user, "Free.lnk", Cmd);
        var missing = Path.Combine(_user, "Missing.lnk");
        TidyResult result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            result = await _tidy.ArchiveAsync([new(locked, "Locked", false), new(free, "Free", false), new(missing, "Missing", false)], _archive, 0);
        Assert.Equal([free], result.Moved.Select(m => m.OriginalPath));
        Assert.Equal([locked, missing], result.Failed);
        Assert.False(result.Cancelled);
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public async Task Restoring_copes_with_changes_in_between()
    {
        var gone = new ArchivedShortcut(Path.Combine(_user, "A.lnk"), Path.Combine(_archive, "A.lnk"), DateTimeOffset.Now);
        var undone = new ArchivedShortcut(Link(_user, "B.lnk", Cmd), Path.Combine(_archive, "B.lnk"), DateTimeOffset.Now);
        Directory.CreateDirectory(_archive);
        var oldDesktop = new ArchivedShortcut(Path.Combine(_temp.Path, "old desktop", "C.lnk"), Link(_archive, "C.lnk", Cmd), DateTimeOffset.Now);

        var result = await _tidy.RestoreAsync([gone, undone, oldDesktop], _archive, 0);
        Assert.Equal([undone, oldDesktop], result.Moved);
        Assert.Equal([gone.ArchivedPath], result.Failed);
        Assert.True(File.Exists(Path.Combine(_user, "C.lnk")));
    }

    [Fact]
    public async Task Restoring_works_after_OneDrive_moved_the_desktop_and_Documents()
    {
        Link(_user, "Tool.lnk", Cmd);
        Link(_public, "Shared.lnk", Cmd);
        var moved = (await _tidy.ArchiveAsync(_tidy.Find(_ => true), _archive, 0)).Moved;
        Assert.Equal(2, moved.Count);

        // OneDrive takes Documents along, while the old desktop folder stays behind.
        var newArchive = Path.Combine(_temp.Folder("OneDrive"), @"Documents\NaRa\Desktop shortcuts");
        Directory.Move(_temp.File("Documents"), _temp.File(@"OneDrive\Documents"));
        var newDesktop = _temp.Folder(@"OneDrive\Desktop");
        Assert.All(moved, m => Assert.NotNull(DesktopTidy.FindArchived(m, newArchive)));

        var result = await new DesktopTidy(newDesktop, _public).RestoreAsync(moved, newArchive, 0);
        Assert.Empty(result.Failed);
        Assert.Equal(moved, result.Moved);
        Assert.True(File.Exists(Path.Combine(newDesktop, "Tool.lnk")) && File.Exists(Path.Combine(_public, "Shared.lnk")));
        Assert.Empty(Directory.GetFiles(_user));
        Assert.All(moved, m => Assert.Null(DesktopTidy.FindArchived(m, newArchive)));
    }
}
