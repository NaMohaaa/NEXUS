using System.Collections.Concurrent;
using Nexus.Core.Library;
using Nexus.Core.Model;
using Nexus.Core.Storage;

namespace Nexus.Tests.CoreServices;

public sealed class LibraryServiceTests : IDisposable
{
    private readonly TestData _data = new();
    private readonly LibraryService _library;
    private int _changes;

    public LibraryServiceTests()
    {
        _library = new LibraryService(_data.Paths);
        _library.Changed += (_, _) => _changes++;
    }

    public void Dispose()
    {
        _library.Dispose();
        _data.Dispose();
    }

    private LibraryService Reopen()
    {
        _library.Flush();
        return new LibraryService(_data.Paths);
    }

    private static readonly AppEdits NoEdits = new(null, null, null, null, null, null, false);

    // ---- Favourites, hiding, removing ----

    [Fact]
    public void Favorites_are_appended_and_survive_a_restart()
    {
        foreach (var id in new[] { "b", "a", "c" }) _library.SetFavorite(id, true);
        _library.SetFavorite("a", true);
        Assert.Equal(["b", "a", "c"], _library.Data.FavoriteOrder);
        Assert.Equal(3, _changes);
        using var again = Reopen();
        Assert.Equal(["b", "a", "c"], again.Data.FavoriteOrder);
        Assert.True(again.Get("a").Favorite);
    }

    [Fact]
    public void A_name_color_survives_a_restart_and_editing_the_details_until_it_is_taken_back()
    {
        _library.SetNameColor(["a", "b"], "#e86aa6");
        _library.SetEdits("a", NoEdits);
        using (var again = Reopen()) Assert.Equal("#E86AA6", again.Get("a").NameColor);
        _library.SetNameColor(["a"], null);
        _library.SetNameColor(["b"], "pink");
        Assert.Empty(_library.Data.Apps);
    }

    [Fact]
    public void Removing_a_favorite_and_adding_it_again_puts_it_last()
    {
        foreach (var id in new[] { "a", "b" }) _library.SetFavorite(id, true);
        _library.SetFavorite("a", false);
        Assert.False(_library.Data.Apps.ContainsKey("a"));
        _library.SetFavorite("a", true);
        Assert.Equal(["b", "a"], _library.Data.FavoriteOrder);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hiding_or_removing_takes_a_favorite_out_of_the_order_and_undo_puts_it_back_in_place(bool remove)
    {
        foreach (var id in new[] { "a", "b", "c", "d" }) _library.SetFavorite(id, true);
        void Set(string id, bool value) { if (remove) _library.SetRemoved(id, value); else _library.SetHidden(id, value); }

        Set("b", true);
        Set("c", true);
        Assert.Equal(["a", "d"], _library.Data.FavoriteOrder);
        Assert.True(_library.Get("b").Favorite);

        Set("b", false);
        Set("c", false);
        Assert.Equal(["a", "b", "c", "d"], _library.Data.FavoriteOrder);
    }

    [Fact]
    public void A_hidden_favorite_returns_after_a_restart()
    {
        _library.SetFavorite("a", true);
        _library.SetFavorite("b", true);
        _library.SetHidden("a", true);
        using var again = Reopen();
        Assert.Equal(["b"], again.Data.FavoriteOrder);
        again.SetHidden("a", false);
        Assert.Equal(["b", "a"], again.Data.FavoriteOrder);
    }

    [Fact]
    public void An_app_that_is_both_hidden_and_removed_returns_only_when_it_is_neither()
    {
        _library.SetFavorite("a", true);
        _library.SetHidden("a", true);
        _library.SetRemoved("a", true);
        _library.SetHidden("a", false);
        Assert.Empty(_library.Data.FavoriteOrder);
        _library.SetRemoved("a", false);
        Assert.Equal(["a"], _library.Data.FavoriteOrder);
    }

    [Fact]
    public void Reordering_favorites_keeps_the_ones_the_view_did_not_mention()
    {
        foreach (var id in new[] { "a", "gone", "b", "c" }) _library.SetFavorite(id, true);
        _library.SetFavoriteOrder(["c", "a", "a", "stranger", "b"]);
        Assert.Equal(["c", "gone", "a", "b"], _library.Data.FavoriteOrder);
        Assert.False(_library.Get("stranger").Favorite);
    }

    // ---- Data rules ----

    [Fact]
    public void Untouched_apps_have_the_shared_default()
    {
        Assert.Same(AppUserData.Default, _library.Get("nobody"));
        _library.SetHidden("a", true);
        _library.SetHidden("a", false);
        Assert.Empty(_library.Data.Apps);
        Assert.Same(AppUserData.Default, _library.Get("a"));
    }

    [Fact]
    public void Get_does_not_allocate()
    {
        for (var i = 0; i < 100; i++) _library.SetFavorite($"app{i}", true);
        _library.Get("app1");
        _library.Get("nobody");
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            _library.Get("app50");
            _library.Get("nobody");
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Doing_nothing_raises_nothing()
    {
        _library.SetFavorite("a", false);
        _library.SetHidden("a", false);
        _library.SetEdits("a", NoEdits);
        _library.SetCategory(["a"], null);
        _library.SetCustomOrder([]);
        _library.ClearHistory();
        _library.DeleteCollection("col_x");
        _library.DeleteCategory("cat_x");
        _library.RemoveManual("man_x");
        _library.AddToCollection("col_x", ["a"]);
        _library.SetArchivedShortcuts([]);
        _library.Reconcile([TestData.Entry("a", "A", "exe:a")]);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public void Edits_are_trimmed_and_blanks_mean_the_discovered_value()
    {
        _library.SetEdits("a", new AppEdits("  My App ", "games", " ", "", null, @" C:\x ", true));
        var user = _library.Get("a");
        Assert.Equal(("My App", "games", null, null, null, @"C:\x", true), (user.Name, user.CategoryId, user.IconPath, user.Target, user.Arguments, user.WorkingDirectory, user.AlwaysAdmin));
        _library.SetEdits("a", new AppEdits(" \u200B ", "", "", "", "", "", false));
        Assert.Empty(_library.Data.Apps);
    }

    [Fact]
    public void Saving_the_discovered_name_does_not_freeze_it()
    {
        _library.SetFavorite("a", true);
        _library.Reconcile([TestData.Entry("a", "Blender 5.0", "exe:a")]);
        _library.SetEdits("a", NoEdits with { Name = "Blender 5.0 " });
        Assert.Null(_library.Get("a").Name);
    }

    [Fact]
    public void Launches_are_counted_newest_first_and_capped()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 70; i++) _library.RecordLaunch("a", start.AddHours(i));
        _library.RecordLaunch("a", start.AddHours(-5)); // a clock that was set back
        var user = _library.Get("a");
        Assert.Equal(71, user.LaunchCount);
        Assert.Equal(start.AddHours(69), user.LastLaunched);
        Assert.Equal(60, user.RecentLaunches.Count);
        Assert.Equal(start.AddHours(69), user.RecentLaunches[0]);
        Assert.Equal(start.AddHours(10), user.RecentLaunches[^1]);
    }

    [Fact]
    public void Clearing_the_history_keeps_decisions_and_drops_the_rest()
    {
        _library.RecordLaunch("a", DateTimeOffset.Now);
        _library.SetFavorite("b", true);
        _library.RecordLaunch("b", DateTimeOffset.Now);
        _library.ClearHistory();
        Assert.Equal(["b"], _library.Data.Apps.Keys);
        Assert.Equal((0, null, true), (_library.Get("b").LaunchCount, _library.Get("b").LastLaunched, _library.Get("b").Favorite));
    }

    [Fact]
    public void Custom_order_of_a_filtered_view_leaves_the_others_in_place()
    {
        _library.SetCustomOrder(["a", "b", "b", "c", "d", "e"]);
        Assert.Equal(["a", "b", "c", "d", "e"], _library.Data.CustomOrder);
        _library.SetCustomOrder(["d", "b"]);
        Assert.Equal(["a", "d", "c", "b", "e"], _library.Data.CustomOrder);
        _library.SetCustomOrder(["new", "a", "d", "c", "b", "e"]);
        Assert.Equal(["new", "a", "d", "c", "b", "e"], _library.Data.CustomOrder);
        _library.SetCustomOrder([]);
        Assert.Empty(_library.Data.CustomOrder);
    }

    // ---- Collections ----

    [Fact]
    public void Collections_can_be_created_changed_moved_and_deleted()
    {
        var a = _library.CreateCollection("  Work ", "\uE001", "#ff0000");
        var b = _library.CreateCollection("Work");
        var c = _library.CreateCollection("   ");
        Assert.StartsWith("col_", a.Id);
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(("Work", "\uE001", "#FF0000"), (a.Name, a.Glyph, a.Color));
        Assert.Equal(("Work", "\uE8B7", "#7C8CFF"), (b.Name, b.Glyph, b.Color));
        Assert.False(string.IsNullOrWhiteSpace(c.Name));

        _library.UpdateCollection(a.Id, " ", "\uE002", "nonsense");
        Assert.Equal(("Work", "\uE002", "#FF0000"), (_library.Data.Collections[0].Name, _library.Data.Collections[0].Glyph, _library.Data.Collections[0].Color));

        _library.MoveCollection(a.Id, 99);
        Assert.Equal([b.Id, c.Id, a.Id], _library.Data.Collections.Select(x => x.Id));
        _library.MoveCollection(a.Id, -1);
        Assert.Equal([a.Id, b.Id, c.Id], _library.Data.Collections.Select(x => x.Id));

        _library.DeleteCollection(b.Id);
        using var again = Reopen();
        Assert.Equal([a.Id, c.Id], again.Data.Collections.Select(x => x.Id));
    }

    [Fact]
    public void Collection_members_are_unique_and_can_be_reordered_partially()
    {
        var id = _library.CreateCollection("Tools").Id;
        IReadOnlyList<string> Members() => _library.Data.Collections[0].AppIds;
        _library.AddToCollection(id, ["a", "b", "a"]);
        _library.AddToCollection(id, ["b", "c", " "]);
        Assert.Equal(["a", "b", "c"], Members());
        _library.SetCollectionOrder(id, ["c", "stranger", "a"]);
        Assert.Equal(["c", "b", "a"], Members());
        _library.RemoveFromCollection(id, ["b", "nobody"]);
        Assert.Equal(["c", "a"], Members());
    }

    // ---- Categories ----

    [Fact]
    public void Category_names_are_unique_ignoring_case()
    {
        var mine = _library.CreateCategory(" 3D Printing ");
        Assert.StartsWith("cat_", mine.Id);
        Assert.False(mine.BuiltIn);
        Assert.Equal(mine, _library.CreateCategory("3d PRINTING"));
        Assert.Equal(BuiltInCategories.Games, _library.CreateCategory("games").Id);
        Assert.Equal(1, _changes);
        Assert.Equal(BuiltInCategories.All.Count + 1, _library.Categories.Count);
        Assert.Equal(mine, _library.Categories[^1]);
        using var again = Reopen();
        Assert.Equal(mine, again.Categories[^1]);
    }

    [Fact]
    public void Renaming_a_category_cannot_create_a_duplicate_or_touch_a_built_in_one()
    {
        var a = _library.CreateCategory("A");
        var b = _library.CreateCategory("B");
        _library.RenameCategory(b.Id, "a", "\uE001");
        Assert.Equal(("B", "\uE001"), (_library.Categories[^1].Name, _library.Categories[^1].Glyph));
        _library.RenameCategory(a.Id, "a", a.Glyph);
        Assert.Equal("a", _library.Categories[^2].Name);
        _library.RenameCategory(BuiltInCategories.Games, "Spiele", "x");
        Assert.Equal("Games", _library.Categories[0].Name);
    }

    [Fact]
    public void Deleting_a_category_sends_its_apps_back_to_automatic()
    {
        var mine = _library.CreateCategory("Mine");
        _library.SetCategory(["a", "b", "c"], mine.Id);
        _library.SetFavorite("b", true);
        _library.SetCategory(["c"], BuiltInCategories.Media);
        _changes = 0;
        _library.DeleteCategory(mine.Id);
        Assert.Equal(1, _changes);
        Assert.Equal(["b", "c"], _library.Data.Apps.Keys.Order());
        Assert.Null(_library.Get("b").CategoryId);
        Assert.Equal(BuiltInCategories.Media, _library.Get("c").CategoryId);
        _library.DeleteCategory(BuiltInCategories.Games);
        Assert.Equal(BuiltInCategories.All, _library.Categories);
        _library.SetCategory(["a"], mine.Id); // no longer exists
        Assert.Null(_library.Get("a").CategoryId);
    }

    // ---- Manual apps and shortcuts ----

    [Fact]
    public void Manual_apps_get_a_usable_name_and_leave_nothing_behind()
    {
        var a = _library.AddManual("  ", @" C:\Tools\My Tool.exe ", " ", null);
        Assert.StartsWith("man_", a.Id);
        Assert.Equal(("My Tool", @"C:\Tools\My Tool.exe", null), (a.Name, a.Target, a.Arguments));
        Assert.Equal("steam://rungameid/10", _library.AddManual("", "steam://rungameid/10").Name);
        Assert.Throws<ArgumentException>(() => _library.AddManual("x", " "));

        _library.UpdateManual(a with { Name = " ", Arguments = "-fast" });
        Assert.Equal(("My Tool", "-fast"), (_library.Data.ManualApps[0].Name, _library.Data.ManualApps[0].Arguments));

        _library.SetFavorite(a.Id, true);
        _library.SetCustomOrder([a.Id, "b"]);
        var collection = _library.CreateCollection("C");
        _library.AddToCollection(collection.Id, [a.Id, "b"]);
        _library.RemoveManual(a.Id);
        Assert.Single(_library.Data.ManualApps);
        Assert.Empty(_library.Data.Apps);
        Assert.Empty(_library.Data.FavoriteOrder);
        Assert.Equal(["b"], _library.Data.CustomOrder);
        Assert.Equal(["b"], _library.Data.Collections[0].AppIds);
    }

    [Fact]
    public void A_removed_manual_app_can_be_added_back_as_it_was()
    {
        var a = _library.AddManual("Tool", @"C:\Tools\tool.exe", "-x");
        _library.RemoveManual(a.Id);
        Assert.Empty(_library.Data.ManualApps);
        _library.UpdateManual(a);
        Assert.Equal(a, Assert.Single(_library.Data.ManualApps));
    }

    [Fact]
    public void Archived_shortcuts_are_stored()
    {
        var shortcut = new ArchivedShortcut(@"C:\D\a.lnk", @"C:\X\a.lnk", DateTimeOffset.UnixEpoch);
        _library.SetArchivedShortcuts([shortcut]);
        using var again = Reopen();
        Assert.Equal(shortcut, Assert.Single(again.Data.ArchivedShortcuts));
    }

    // ---- Reconcile ----

    [Fact]
    public void Reconcile_moves_everything_to_the_new_id_of_the_same_app()
    {
        var c = _library.CreateCollection("C");
        foreach (var id in new[] { "x", "old", "y" }) _library.SetFavorite(id, true);
        _library.SetEdits("old", NoEdits with { Name = "Renamed" });
        _library.SetCustomOrder(["x", "old", "y"]);
        _library.AddToCollection(c.Id, ["old", "x"]);
        _library.Reconcile([TestData.Entry("x", "X", "exe:x"), TestData.Entry("old", "App", "exe:app", "lnk:app"), TestData.Entry("y", "Y", "exe:y")]);
        _changes = 0;

        _library.Reconcile([TestData.Entry("x", "X", "exe:x"), TestData.Entry("new", "App 2", "aumid:app", "EXE:APP"), TestData.Entry("y", "Y", "exe:y")]);

        Assert.Equal(1, _changes);
        Assert.Equal(("Renamed", "App 2"), (_library.Get("new").Name, _library.Get("new").LastKnownName));
        Assert.Equal(["aumid:app", "EXE:APP"], _library.Get("new").Keys);
        Assert.Same(AppUserData.Default, _library.Get("old"));
        Assert.Equal(["x", "new", "y"], _library.Data.FavoriteOrder);
        Assert.Equal(["x", "new", "y"], _library.Data.CustomOrder);
        Assert.Equal(["new", "x"], _library.Data.Collections[0].AppIds);
    }

    [Fact]
    public void Reconcile_is_quiet_when_nothing_changed()
    {
        _library.SetFavorite("a", true);
        AppEntry[] entries = [TestData.Entry("a", "A", "exe:a"), TestData.Entry("b", "B", "exe:b")];
        _library.Reconcile(entries);
        _changes = 0;
        _library.Reconcile(entries);
        Assert.Equal(0, _changes);
        Assert.Equal(["a"], _library.Data.Apps.Keys);
    }

    [Fact]
    public void Uninstalled_apps_keep_their_data_until_they_return()
    {
        _library.SetFavorite("a", true);
        _library.Reconcile([TestData.Entry("a", "App A", "exe:a")]);
        _library.Reconcile([]);
        _library.Reconcile([TestData.Entry("b", "B", "exe:b")]);
        Assert.Equal(["a"], _library.Data.FavoriteOrder);
        Assert.Equal("App A", _library.Get("a").LastKnownName);
        using var again = Reopen();
        again.Reconcile([TestData.Entry("a", "App A", "exe:a")]);
        Assert.True(again.Get("a").Favorite);
    }

    [Fact]
    public void Reconcile_does_not_overwrite_an_app_that_has_its_own_data()
    {
        _library.SetFavorite("old", true);
        _library.Reconcile([TestData.Entry("old", "Old", "exe:a")]);
        _library.SetHidden("new", true);
        _library.Reconcile([TestData.Entry("new", "New", "exe:a")]);
        Assert.True(_library.Get("old").Favorite);
        Assert.False(_library.Get("new").Favorite);
        Assert.True(_library.Get("new").Hidden);
    }

    [Fact]
    public void Two_leftovers_with_the_same_key_are_handed_out_once_each()
    {
        _library.SetFavorite("old1", true);
        _library.RecordLaunch("old2", DateTimeOffset.Now);
        _library.Reconcile([TestData.Entry("old1", "A", "exe:a"), TestData.Entry("old2", "A", "exe:a", "lnk:a")]);
        _library.Reconcile([TestData.Entry("n1", "A", "exe:a"), TestData.Entry("n2", "A", "exe:a")]);
        Assert.Equal(1, _library.Get("n1").LaunchCount); // the one used last goes first
        Assert.Equal(2, _library.Data.Apps.Count);
        Assert.True(_library.Get("old1").Favorite); // still there
    }

    [Fact]
    public void Membership_follows_an_app_that_is_only_in_a_collection()
    {
        var c = _library.CreateCollection("C");
        _library.AddToCollection(c.Id, ["old"]);
        _library.Reconcile([TestData.Entry("old", "App", "exe:a")]);
        _library.Reconcile([TestData.Entry("new", "App", "exe:a")]);
        Assert.Equal(["new"], _library.Data.Collections[0].AppIds);
        _library.RemoveFromCollection(c.Id, ["new"]);
        _library.Reconcile([TestData.Entry("new", "App", "exe:a")]);
        Assert.Empty(_library.Data.Apps);
    }

    // ---- Loading and replacing ----

    [Fact]
    public void Odd_files_are_tolerated()
    {
        File.WriteAllText(_data.Paths.Library, """
            {
              "schema": 1,
              "apps": {
                "a": { "favorite": true, "launchCount": -3, "name": "  ", "categoryId": "cat_gone", "recentLaunches": null, "keys": ["k", "k", null] },
                "b": { "favorite": true, "hidden": true },
                "c": null, "": { "hidden": true }, "d": {}, "e": { "favorite": true }
              },
              "favoriteOrder": ["zombie", "a", "a", "b", null],
              "customOrder": null,
              "collections": [ { "id": "col_1", "name": "", "color": "blue", "appIds": ["a", "a", "not-installed"] }, { "id": "col_1", "name": "Twin" }, null ],
              "customCategories": [ { "id": "cat_1", "name": "Mine", "glyph": null, "builtIn": true }, { "id": "games", "name": "Fake", "glyph": "x", "builtIn": true } ],
              "manualApps": [ { "id": "man_1", "name": null, "target": "C:\\T\\Tool.exe" }, { "id": "man_2", "name": "No target", "target": "" } ],
              "archivedShortcuts": null
            }
            """);
        using var library = new LibraryService(_data.Paths);
        var d = library.Data;
        Assert.Equal(["a", "b", "e"], d.Apps.Keys.Order());
        var a = d.Apps["a"];
        Assert.Equal((0, null, null, 0), (a.LaunchCount, a.Name, a.CategoryId, a.RecentLaunches.Count));
        Assert.Equal(["k"], a.Keys);
        Assert.Equal(["a", "e"], d.FavoriteOrder);
        Assert.Empty(d.CustomOrder);
        var collection = Assert.Single(d.Collections);
        Assert.Equal(["a", "not-installed"], collection.AppIds);
        Assert.Equal(("Collection", "#7C8CFF"), (collection.Name, collection.Color));
        Assert.Equal(("cat_1", false), (Assert.Single(d.CustomCategories).Id, d.CustomCategories[0].BuiltIn));
        Assert.Equal("Tool", Assert.Single(d.ManualApps).Name);
        Assert.Empty(d.ArchivedShortcuts);
    }

    [Fact]
    public void One_unreadable_value_does_not_cost_the_library()
    {
        File.WriteAllText(_data.Paths.Library, """
            {
              "schema": 1,
              "apps": { "C:\\my app's.exe": { "favorite": true, "launchCount": "many" }, "b.c": { "hidden": "maybe", "alwaysAdmin": true }, "ok": { "favorite": true, "launchCount": 4 } },
              "collections": [ { "name": "No id" }, { "id": "col_2", "name": "Fine", "appIds": ["ok", 5] } ]
            }
            """);
        using var library = new LibraryService(_data.Paths);
        Assert.True(library.Get(@"C:\my app's.exe").Favorite);
        Assert.Equal((false, true), (library.Get("b.c").Hidden, library.Get("b.c").AlwaysAdmin));
        Assert.Equal(4, library.Get("ok").LaunchCount);
        var collection = Assert.Single(library.Data.Collections);
        Assert.Equal("col_2", collection.Id);
        Assert.Equal(["ok"], collection.AppIds);
    }

    [Fact]
    public void A_truncated_library_comes_back_from_the_backup()
    {
        _library.SetFavorite("a", true);
        _library.Flush();
        _library.SetFavorite("b", true);
        _library.Flush();
        var text = File.ReadAllText(_data.Paths.Library);
        File.WriteAllText(_data.Paths.Library, text[..(text.Length / 2)]);
        using (var again = new LibraryService(_data.Paths))
        {
            Assert.Equal(["a"], again.Data.FavoriteOrder); // one save older, but not empty
            again.SetFavorite("c", true);
        }
        // The good backup must not have been replaced by the broken file.
        Assert.Equal(["a"], JsonFile.Load(_data.Paths.Library + ".bak", NexusJson.Default.LibraryData)!.FavoriteOrder);
        Assert.Equal(["a", "c"], JsonFile.Load(_data.Paths.Library, NexusJson.Default.LibraryData)!.FavoriteOrder);
    }

    [Fact]
    public void Two_damaged_files_mean_an_empty_library_and_the_evidence_is_kept()
    {
        File.WriteAllText(_data.Paths.Library, "{ \"apps\": {");
        File.WriteAllText(_data.Paths.Library + ".bak", "nonsense");
        using var library = new LibraryService(_data.Paths);
        Assert.Empty(library.Data.Apps);
        Assert.True(File.Exists(_data.Paths.Library + ".damaged"));
    }

    [Fact]
    public void A_newer_library_is_kept_aside()
    {
        File.WriteAllText(_data.Paths.Library, """{ "schema": 3, "apps": { "a": { "favorite": true, "mood": "happy" } }, "galaxies": [] }""");
        var newer = File.ReadAllText(_data.Paths.Library);
        using (var library = new LibraryService(_data.Paths))
        {
            Assert.True(library.Get("a").Favorite);
            library.SetFavorite("b", true);
        }
        Assert.Equal(newer, File.ReadAllText(_data.Paths.Library + ".v3"));
        Assert.Equal(1, JsonFile.Load(_data.Paths.Library, NexusJson.Default.LibraryData)!.Schema);
    }

    [Fact]
    public void Replace_swaps_everything_and_cleans_it()
    {
        _library.SetFavorite("mine", true);
        _changes = 0;
        _library.Replace(new LibraryData
        {
            Apps = new Dictionary<string, AppUserData> { ["x"] = new() { Favorite = true } },
            FavoriteOrder = ["x", "x", "y"],
            CustomCategories = [new CategoryInfo("cat_9", "Nine", "g", false)],
        });
        Assert.Equal(1, _changes);
        Assert.Equal(["x"], _library.Data.FavoriteOrder);
        Assert.False(_library.Get("mine").Favorite);
        Assert.Equal("cat_9", _library.Categories[^1].Id);
    }

    // ---- Threads ----

    [Fact]
    public async Task Parallel_mutations_lose_nothing_and_are_announced_in_order()
    {
        const int threads = 8, each = 150;
        using var library = new LibraryService(_data.Paths);
        var announced = new ConcurrentQueue<LibraryData>();
        var inside = 0;
        var overlapped = false;
        library.Changed += (_, d) =>
        {
            if (Interlocked.Increment(ref inside) != 1) overlapped = true;
            announced.Enqueue(d);
            Interlocked.Decrement(ref inside);
        };

        var collection = library.CreateCollection("All");
        await Task.WhenAll(Enumerable.Range(0, threads).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < each; i++)
            {
                library.SetFavorite($"t{t}-{i}", true);
                library.RecordLaunch("shared", DateTimeOffset.UnixEpoch.AddMinutes(t * each + i));
                library.AddToCollection(collection.Id, [$"t{t}-{i}"]);
            }
        })));

        Assert.Equal(threads * each, library.Data.FavoriteOrder.Count);
        Assert.Equal(threads * each, library.Data.Collections[0].AppIds.Count);
        Assert.Equal(threads * each, library.Get("shared").LaunchCount);
        Assert.True(TestData.Eventually(() => announced.Count == threads * each * 3 + 1));
        Assert.False(overlapped);
        Assert.Same(library.Data, announced.Last());
        var counts = announced.Select(d => d.FavoriteOrder.Count + d.Collections[0].AppIds.Count + (d.Apps.TryGetValue("shared", out var s) ? s.LaunchCount : 0)).ToArray();
        Assert.Equal(Enumerable.Range(0, counts.Length), counts);

        library.Flush();
        using var again = new LibraryService(_data.Paths);
        Assert.Equal(threads * each, again.Data.FavoriteOrder.Count);
    }

    [Fact]
    public void A_listener_may_change_the_library_again()
    {
        var seen = new List<int>();
        _library.Changed += (_, d) => { if (d.Apps.Count < 4) _library.SetFavorite($"n{d.Apps.Count}", true); };
        _library.Changed += (_, d) => seen.Add(d.Apps.Count);
        _library.Changed += (_, _) => throw new InvalidOperationException("a broken listener");
        _library.SetFavorite("first", true);
        Assert.Equal([1, 2, 3, 4], seen);
    }

    [Fact]
    public async Task Saving_while_changing_never_leaves_a_broken_file()
    {
        using var library = new LibraryService(_data.Paths);
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested) library.Flush();
        });
        for (var i = 0; i < 300; i++) library.SetFavorite($"a{i}", true);
        stop.Cancel();
        await writer;
        library.Flush();
        using var again = new LibraryService(_data.Paths);
        Assert.Equal(300, again.Data.FavoriteOrder.Count);
    }
}
