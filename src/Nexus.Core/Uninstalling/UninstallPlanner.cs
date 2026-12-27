using System.Text.RegularExpressions;
using Nexus.Core.Discovery;
using Nexus.Core.Library;
using Nexus.Core.Model;

namespace Nexus.Core.Uninstalling;

/// <summary>
/// Decides what belongs to an app and to nothing else. Pure: it is told what is on the PC and only answers.
/// Wherever evidence is missing or points two ways, the answer is to leave the thing alone.
/// </summary>
public sealed partial class UninstallPlanner(ProtectedPlaces places, RegistryPlaces registry, IPcView pc, string systemFolder)
{
    private static string NotForUs => L.T("It is a part of Windows or of another program, so NaRa can't uninstall it.");

    private static readonly HashSet<string> ScriptHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "pythonw", "py", "pyw", "java", "javaw", "node", "ruby", "perl", "electron", "wscript", "cscript", "powershell", "pwsh", "cmd", "conhost", "mshta", "rundll32", "autohotkey", "dosbox", "scummvm", "retroarch",
    };

    // Found in program folders of apps that keep the user's work next to the program.
    private static readonly HashSet<string> UserDataFolders = new(StringComparer.Ordinal)
    {
        "userdata", "users", "saves", "save", "savegames", "savedgames", "saved", "profiles", "profile", "projects", "memcards", "sstates", "documents", "mydocuments", "backups", "backup", "worlds",
        "roms", "screenshots", "recordings", "videos", "mods", "portableconfig",
        // Databases ("PostgreSQL\16\data"), portable editions, launchers that install games into their own folder, virtual machines.
        "data", "database", "databases", "games", "virtualmachines", "vms", "workspace", "workspaces", "myprojects", "myfiles", "captures", "capture", "output", "downloads", "library", "www", "htdocs",
    };

    /// <summary>Whether the menu should offer it at all. Quick, and without a promise that anything will be found.</summary>
    public static bool Offers(AppEntry entry)
    {
        if (LibraryQuery.IsNexus(entry) || entry.IsHelper || entry.Kind == EntryKind.SystemTool) return false;
        // Another copy of NaRa would take the data of this one along.
        if (entry.TargetPath is { } own && OwnName.IsOwnProgram(own)) return false;
        if (entry.PackageFamilyName is { } family) return !IsWindowsPackage(family);
        if (SteamId(entry) is not null) return true;
        return PathGuard.Canonical(entry.TargetPath) is { } program && !PathRules.IsWindowsPath(program) && !program.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Packages Windows needs or cannot get back by itself, such as the Store and Settings.</summary>
    public static bool IsWindowsPackage(string familyName) => WindowsPackage().IsMatch(familyName);

    // ---- Plan ------------------------------------------------------------------------------------

    public UninstallPlan Plan(AppEntry entry, string name, PcFacts facts)
    {
        var plan = new UninstallPlan { Name = name, Entry = entry };
        if (!Offers(entry)) return plan with { Refusal = NotForUs };
        if (entry.PackageFamilyName is { } family) return plan with { PackageFamily = family, Together = NamesOf(facts.Entries.Where(e => e.Id != entry.Id && family.Equals(e.PackageFamilyName, StringComparison.OrdinalIgnoreCase)), name) };

        var program = Plain(entry.TargetPath);
        if (program is not null && PathGuard.IsWindows(program, places)) return plan with { Refusal = NotForUs };
        if (program is null && SteamId(entry) is null) return plan with { Refusal = L.T("Its location is not clear, so NaRa can't uninstall it.") };

        var matches = Matching(entry, program, facts);
        if (matches.Exists(m => m.Record.NoRemove) || matches.Count > 0 && matches.TrueForAll(m => m.Record.IsHidden)) return plan with { Refusal = L.T("Its maker does not allow it to be uninstalled.") };
        var visible = matches.Where(m => m.IsIts && !m.Record.IsHidden).Select(m => m.Record).ToList();
        // Several records are fine only when they are the same uninstaller, registered again by an update.
        var records = visible.Count > 0 && visible.TrueForAll(r => SameCommand(r, visible[0])) ? visible : [];

        var hosted = IsGuest(entry, program, facts);
        var steam = SteamId(entry);
        var loose = !hosted && steam is null && matches.Count == 0 && (IsHandPlaced(entry) || !places.ProgramRoots.Concat(places.DataRoots).Any(r => PathRules.IsUnder(program!, r)));
        var command = records.Select(r => UninstallCommand.Parse(r.UninstallString, systemFolder, pc.Exists)).FirstOrDefault(c => c is not null);
        if (command is null && steam is not null) command = new UninstallCommand("steam://uninstall/" + steam, IsAddress: true);

        var publishers = records.Select(r => r.Publisher).Append(entry.Publisher).ToList();
        var ownNames = records.Select(r => r.Name).Append(entry.Name).ToList();
        var (folder, confirmed, note) = hosted || loose ? (null, false, null) : OwnFolder(entry, program, records, publishers, ownNames);

        var companions = facts.Entries.Where(e => !ReferenceEquals(e, entry) && e.Id != entry.Id && IsCompanion(e, entry, program, hosted, records, facts)).ToList();
        var product = folder ?? (program is null ? null : Product(program));
        return plan with
        {
            Program = program,
            Records = records,
            Command = command,
            Folder = folder,
            FolderConfirmed = confirmed,
            FolderNote = note,
            IsLoose = loose,
            IsHosted = hosted,
            IsWebApp = hosted && IdentityKeys.WebAppId(entry.Arguments) is not null,
            IsGame = steam is not null || entry.Kind == EntryKind.Game,
            Names = hosted ? [] : OwnNames.For([.. ownNames, .. FolderNames(product), program is null ? null : PathRules.FileStem(program)]),
            Vendors = hosted ? [] : OwnNames.VendorNames([.. publishers, loose ? null : VendorFolder(product)]),
            Others = Others(entry, companions, records, facts),
            Together = NamesOf(companions, name),
            Namesake = records.Count > 0 || steam is not null || hosted ? null : (visible.Find(r => IsNamesake(r, entry)) ?? visible.Find(r => r.Name?.Contains(entry.Name, StringComparison.OrdinalIgnoreCase) == true) ?? visible.FirstOrDefault() ?? facts.Records.FirstOrDefault(r => !r.IsHidden && IsNamesake(r, entry)))?.Name,
        };
    }

    /// <summary>
    /// The records that point at the program of this app or into its folder. A similar name proves nothing. Those that are not "its" are about an app
    /// that lies further down in the same folder; they still count when its maker forbids something.
    /// </summary>
    private List<(UninstallRecord Record, bool IsIts)> Matching(AppEntry entry, string? program, PcFacts facts)
    {
        var steam = SteamId(entry);
        if (steam is not null) return Its(r => r.KeyName.Equals("Steam App " + steam, StringComparison.OrdinalIgnoreCase));
        var webApp = IdentityKeys.WebAppId(entry.Arguments);
        if (webApp is not null || program is null || IsHosted(entry, program)) return webApp is null ? [] : Its(r => IdentityKeys.WebAppId(r.UninstallString) == webApp);
        // A launcher uninstalls its games itself: "RiotClientServices.exe --uninstall-product=valorant".
        if (IsGuest(entry, program, facts)) return Its(r => IsNamesake(r, entry) && Plain(UninstallCommand.ProgramOf(r.UninstallString)) is { } launcher && PathRules.SamePath(launcher, program));

        var product = Product(program);
        var shortcuts = entry.OriginPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var products = facts.Shortcuts.Where(s => s.ProductCode is not null && shortcuts.Contains(s.Path)).Select(s => s.ProductCode!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. facts.Records.Select(r => (Record: r, IsIts: IsAbout(r))).Where(m => m.IsIts is not null).Select(m => (m.Record, m.IsIts!.Value))];

        List<(UninstallRecord, bool)> Its(Func<UninstallRecord, bool> matches) => [.. facts.Records.Where(matches).Select(r => (r, true))];

        // Null: it has nothing to do with the app. False: it is about another one in its folder.
        bool? IsAbout(UninstallRecord r)
        {
            // Games and web apps are uninstalled through the program that hosts them, which is not what they are.
            if (IsSteamGame(r) || IdentityKeys.WebAppId(r.UninstallString) is not null) return null;
            if (products.Contains(r.KeyName) || UninstallCommand.ProductCode(r.UninstallString) is { } code && products.Contains(code)) return true;
            var location = Plain(r.InstallLocation);
            var holds = location is not null && PathRules.IsUnder(program, location);
            // An add-on for the program likes to show its picture too, but says that it is somewhere else.
            var elsewhere = location is not null && !holds && pc.Exists(location) && !(product is not null && PathRules.IsUnder(location, product));
            if (!elsewhere && Plain(r.Icon) is { } icon && PathRules.SamePath(icon, program)) return true;
            if (holds && entry.OriginPaths.Contains(r.Key, StringComparer.OrdinalIgnoreCase)) return true;
            if (product is null) return null;
            if (holds && (PathRules.SamePath(location!, product) || PathRules.IsUnder(location!, product) || IsNamedLike(location!, [entry.Name, r.Name]))) return true;
            // It says where the app is, and that is somewhere else.
            if (location is not null && pc.Exists(location) && !holds) return null;
            var pointers = new[] { Plain(r.Icon), Plain(UninstallCommand.ProgramOf(r.UninstallString)) }.OfType<string>().Where(p => PathRules.IsUnder(p, product)).ToList();
            return pointers.Count == 0 ? null : IsNamesake(r, entry) || !IsOfAnother(pointers, product, entry, facts);
        }
    }

    /// <summary>
    /// Whether one of the files is in the folder of another app, which lies in the folder of this one: "Suite\Other\uninstall.exe" removes Other,
    /// and not the program that lies in "Suite".
    /// </summary>
    private bool IsOfAnother(List<string> files, string product, AppEntry entry, PcFacts facts) =>
        facts.Entries.Any(other => other.Id != entry.Id && !other.IsHelper && Plain(other.TargetPath) is { } program && Product(program) is { } theirs
            && PathRules.IsUnder(theirs, product) && files.Exists(f => PathRules.IsUnder(f, theirs)));

    private static bool SameCommand(UninstallRecord a, UninstallRecord b) =>
        !string.IsNullOrWhiteSpace(a.UninstallString) && string.Equals(a.UninstallString.Trim(), b.UninstallString?.Trim(), StringComparison.OrdinalIgnoreCase)
        || ReferenceEquals(a, b);

    private (string? Folder, bool Confirmed, string? Note) OwnFolder(AppEntry entry, string? program, List<UninstallRecord> records, List<string?> publishers, List<string?> names)
    {
        if (SteamId(entry) is not null)
        {
            var game = Plain(entry.InstallLocation) ?? Plain(records.FirstOrDefault()?.InstallLocation);
            return game is not null && PathRules.Folder(game) is { } common && PathRules.Normalize(common).EndsWith(@"\steamapps\common", StringComparison.Ordinal) ? (game, records.Count > 0, null) : (null, false, null);
        }
        if (program is null) return default;

        var elsewhere = false;
        foreach (var record in records)
        {
            if (string.IsNullOrWhiteSpace(record.InstallLocation)) continue;
            // A record that names a folder like "C:\" or "%ProgramFiles%" is broken, and then nothing else in it is good enough to guess from.
            if (Plain(record.InstallLocation) is not { } location || PathGuard.RefuseGoneFolder(location, places, pc) is PathGuard.Unclear or PathGuard.Windows or PathGuard.SharedFolder or PathGuard.Yours) return (null, false, L.T("its installer gives {0} as its folder, which is not a folder of its own", record.InstallLocation));
            if (IsVendorFolder(location)) return (null, false, L.T("{0} is the folder of its maker, not its own", location));
            if (PathRules.IsUnder(program, location)) return IsItsOwn(location) ? (location, true, null) : (null, false, L.T("nothing proves that {0} is its own folder", location));
            elsewhere = true;
        }

        if (Product(program) is not { } product) return default;
        if (IsVendorFolder(product)) return (null, false, L.T("{0} is the folder of its maker, not its own", product));
        var confirmed = !elsewhere && records.Any(r => new[] { r.Icon, UninstallCommand.ProgramOf(r.UninstallString) }.Any(p => Plain(p) is { } file && PathRules.IsUnder(file, product)));
        // Without a record only the name says that the folder is the app's own and not that of a suite or a collection.
        if (!confirmed && !IsNamedLike(product, [.. names, PathRules.FileStem(program)]) || !IsItsOwn(product)) return (null, false, L.T("nothing proves that {0} is its own folder", product));
        return (product, confirmed, null);

        // An installer can be pointed at "D:\Stuff\Tools", where other programs lie loose that no list knows. Only below Program Files
        // does a folder with an unknown name belong to one program, unless the name is one like "Tools" or "Adobe".
        bool IsItsOwn(string folder)
        {
            // "Brave-Browser\Application", but not "Program Files\Apps".
            var parent = PathRules.Folder(folder)!;
            var named = PathRules.IsStructuralFolder(PathRules.FileName(folder)) && !IsRoot(parent) ? parent : folder;
            var name = AppNames.Fold(PathRules.FileName(named));
            var telling = OwnNames.IsTelling(name);
            // "tool.exe" says nothing about a folder called "Tools", so only telling names count here.
            if (OwnNames.For([.. names, PathRules.FileStem(program)]).Any(n => name.StartsWith(n, StringComparison.Ordinal) || telling && n.StartsWith(name, StringComparison.Ordinal))) return true;
            if (names.OfType<string>().Any(n => AppNames.Fold(n) == name || AppNames.Key(n).Base == name)) return true;
            return places.ProgramRoots.Any(r => PathRules.IsUnder(folder, r)) && (telling || !IsRoot(PathRules.Folder(named)!));
        }

        bool IsRoot(string folder) => places.ProgramRoots.Any(r => PathRules.SamePath(r, folder));

        bool IsVendorFolder(string folder)
        {
            var name = AppNames.Fold(PathRules.FileName(folder));
            return OwnNames.VendorNames(publishers).Contains(name) && !names.OfType<string>().Any(n => AppNames.Fold(n) == name || AppNames.Key(n).Base == name);
        }
    }

    private bool IsCompanion(AppEntry other, AppEntry entry, string? program, bool hosted, List<UninstallRecord> records, PcFacts facts)
    {
        if (hosted || other.IsPackaged || program is null || Plain(other.TargetPath) is not { } file || IsHosted(other, file)) return false;
        if (other.IsHelper) return records.Count > 0 && Product(program) is { } product && PathRules.IsUnder(file, product);
        if (records.Count > 0 && Matching(other, file, facts) is { Count: > 0 } theirs) return theirs.Exists(m => m.IsIts && records.Exists(o => o.Key == m.Record.Key));
        if (PathRules.SamePath(file, program)) return true;
        return PathRules.SamePath(PathRules.Folder(file)!, PathRules.Folder(program)!) && Publishers.Same(other.Publisher, entry.Publisher) && !IsHandPlaced(other);
    }

    private List<OtherApp> Others(AppEntry entry, List<AppEntry> companions, List<UninstallRecord> records, PcFacts facts)
    {
        var others = new List<OtherApp>();
        foreach (var e in facts.Entries)
        {
            if (e.Id == entry.Id || companions.Contains(e) || e.IsHelper) continue;
            var file = Plain(e.TargetPath);
            // InstallLocation of an entry can be a guess, so it only counts when it is not simply the folder above.
            others.Add(new OtherApp(e.Name, [.. new[] { file, Plain(e.InstallLocation) }.OfType<string>()],
                IsHosted(e, file) ? OwnNames.For(e.Name) : OwnNames.For(e.Name, file is null ? null : PathRules.FileStem(file), file is null ? null : PathRules.FileName(Product(file) ?? "")),
                OwnNames.VendorNames(e.Publisher, file is null ? null : VendorFolder(Product(file))), e.OriginPaths));
        }
        others.AddRange(OtherRecords(facts, records));
        return others;
    }

    private IEnumerable<OtherApp> OtherRecords(PcFacts facts, IReadOnlyList<UninstallRecord> own)
    {
        var products = own.Select(r => UninstallCommand.ProductCode(r.UninstallString)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var r in facts.Records)
        {
            // Some installers write a second, hidden record with the product code the visible one uninstalls.
            if (own.Any(o => o.Key.Equals(r.Key, StringComparison.OrdinalIgnoreCase)) || r.IsHidden && products.Contains(r.KeyName)) continue;
            string?[] paths = [Plain(r.InstallLocation), Plain(r.Icon), Plain(UninstallCommand.ProgramOf(r.UninstallString))];
            yield return new OtherApp(r.Name ?? r.KeyName, [.. paths.OfType<string>().Where(p => p.Length > 3)], OwnNames.For(r.Name), OwnNames.VendorNames(r.Publisher), []);
        }
    }

    // ---- Leftovers -------------------------------------------------------------------------------

    /// <summary>
    /// What the plan names and this PC still has, with every rule applied to the state of right now. Asked for the list the user
    /// sees, and asked again before anything is removed.
    /// </summary>
    public LeftoverList Leftovers(UninstallPlan plan, PcFacts now)
    {
        var items = new List<Leftover>();
        var notes = new List<string>();
        if (plan.Refusal is not null || plan.PackageFamily is not null) return new([], []);

        // Apps that went together with this one no longer stand in the way.
        var others = plan.Others.Concat(OtherRecords(now, plan.Records)).ToList();
        var taken = others.SelectMany(o => o.Paths).Where(pc.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var folder = plan.Folder;
        var folderGone = folder is not null && !pc.Exists(folder);
        if (plan.FolderNote is { } why) notes.Add(L.T("Its folder is left alone: {0}.", why));
        if (folder is not null)
        {
            var no = folderGone ? PathGuard.RefuseGoneFolder(folder, places, pc) : PathGuard.RefuseInstallFolder(folder, places, pc) ?? Tenant(folder);
            if (no is not null)
            {
                notes.Add(L.T("{0} is left alone: {1}.", folder, L.T(no)));
                folder = null;
            }
            else if (!folderGone)
            {
                var holdsData = plan.IsGame || MayHoldWork(folder);
                var usual = places.ProgramRoots.Any(r => PathRules.IsUnder(folder, r));
                items.Add(new Leftover(LeftoverKind.InstallFolder, folder, Ticked: plan.FolderConfirmed && usual && !holdsData, MayHoldUserData: holdsData || !usual));
            }
        }
        if (plan is { IsLoose: true, Program: { } file } && pc.Exists(file))
        {
            // A script or a document may be the user's own work.
            var isProgram = PathRules.Extension(file) == ".exe";
            if (PathGuard.RefuseProgramFile(file, places, pc) is { } no) notes.Add(L.T("{0} is left alone: {1}.", file, L.T(no)));
            else if (Tenant(file) is not null) notes.Add(L.T("{0} is left alone: other apps are started with it too.", file));
            // "C:\msys64\ucrt64\bin\gimp.exe" is a part of what is installed in "C:\msys64". A record that claims a whole drive says nothing.
            else if (taken.Exists(t => t.Length > 3 && !places.Has(t) && PathRules.IsUnder(file, t))) notes.Add(L.T("{0} is left alone: {1}.", file, L.T(PathGuard.SharedFolder)));
            else items.Add(new Leftover(LeftoverKind.ProgramFile, file, Ticked: isProgram && PathGuard.Refuse(file, places, pc) is null, MayHoldUserData: !isProgram));
        }

        // As long as the program stays, its shortcuts and entries are in use, and Windows needs the record to uninstall it another day.
        // A program on a drive that is not connected is not gone.
        var leaves = items.Exists(i => i.Ticked) || (plan.Program ?? plan.Folder) is { } place && !pc.Exists(place) && pc.IsOnFixedDrive(place);

        // A shortcut that other apps are known by is theirs, even if it starts the same program.
        var origins = plan.Others.SelectMany(o => o.Origins).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var shortcut in now.Shortcuts)
            if (!origins.Contains(shortcut.Path) && IsOwn(shortcut)) items.Add(new Leftover(LeftoverKind.Shortcut, shortcut.Path, Ticked: leaves));

        foreach (var record in plan.Records)
            if (now.Records.Any(r => r.Key.Equals(record.Key, StringComparison.OrdinalIgnoreCase) && SameCommand(r, record)))
                Add(new Leftover(LeftoverKind.UninstallRecord, record.Key, Ticked: leaves));
        foreach (var path in now.AppPaths)
            if (IsOwnFile(path.Program)) Add(new Leftover(LeftoverKind.AppPath, path.Key, Ticked: leaves));
        foreach (var run in now.RunEntries)
            if (IsOwnFile(run.Program)) Add(new Leftover(LeftoverKind.RunEntry, run.Key, run.ValueName, Ticked: leaves));

        // A name another app could go by as well says nothing about whose data it is.
        var home = plan.Folder ?? (plan.Program is null ? null : Product(plan.Program));
        var names = plan.Names.Where(n => !others.Exists(o => o.Names.Contains(n) || o.Vendors.Contains(n))).ToHashSet(StringComparer.Ordinal);
        if (names.Count > 0)
        {
            foreach (var root in places.DataRoots) AddData(Folders(root), Folders, f => PathGuard.RefuseDataFolder(f, names, [.. plan.Vendors], places, pc) is null && Tenant(f) is null, LeftoverKind.DataFolder);
            AddData(pc.SubKeys(registry.Software), pc.SubKeys, _ => true, LeftoverKind.SoftwareKey);
        }
        return new LeftoverList(items, notes);

        IReadOnlyList<string> Folders(string path) => pc.Folders(path) ?? [];

        string? Tenant(string candidate) => taken.Exists(t => PathRules.SamePath(t, candidate) || PathRules.IsUnder(t, candidate)) ? PathGuard.SharedFolder : null;

        bool IsOwnFile(string? path)
        {
            if (plan.IsHosted || Plain(path) is not { } own || taken.Exists(t => PathRules.SamePath(t, own))) return false;
            return plan.Program is { } p && PathRules.SamePath(own, p) || folder is not null && PathRules.IsUnder(own, folder);
        }

        bool IsOwn(ShortcutFact shortcut)
        {
            if (plan.Entry.OriginPaths.Contains(shortcut.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (shortcut.Target is null) return shortcut.ProductCode is not null && plan.Records.Any(r => r.KeyName.Equals(shortcut.ProductCode, StringComparison.OrdinalIgnoreCase));
                if (plan.IsHosted) return plan.Program is { } host && PathRules.SamePath(shortcut.Target, host) && SameArguments(shortcut.Arguments, plan.Entry.Arguments);
            }
            if (plan.IsHosted || shortcut.Target is null) return false;
            if (SteamId(plan.Entry) is { } steam && IdentityKeys.UriKey(shortcut.Target) == "steam:" + steam) return true;
            // A web app or a script started by this program is somebody's own thing.
            return IsOwnFile(shortcut.Target) && !IsHosted(new AppEntry { Id = "", Name = "", Launch = plan.Entry.Launch, TargetPath = shortcut.Target, Arguments = shortcut.Arguments }, Plain(shortcut.Target));
        }

        void Add(Leftover item)
        {
            if (RegistryGuard.Allows(item, registry) && !items.Exists(i => i.SameThing(item))) items.Add(item);
        }

        void AddData(IReadOnlyList<string> first, Func<string, IReadOnlyList<string>> inside, Func<string, bool> allowed, LeftoverKind kind)
        {
            foreach (var path in first)
            {
                var own = AppNames.Fold(PathRules.FileName(path));
                var found = names.Contains(own) ? [path] : plan.Vendors.Contains(own) ? inside(path).Where(p => names.Contains(AppNames.Fold(PathRules.FileName(p)))) : [];
                foreach (var data in found)
                {
                    // The program itself lives in there, which was decided above, or the other way round.
                    if (kind == LeftoverKind.DataFolder && home is { } f && (PathRules.SamePath(f, data) || PathRules.IsUnder(data, f) || PathRules.IsUnder(f, data) && pc.Exists(f))) continue;
                    var item = new Leftover(kind, data, MayHoldUserData: true);
                    if (!allowed(data)) continue;
                    if (kind == LeftoverKind.SoftwareKey) Add(item);
                    else items.Add(item);
                }
            }
        }
    }

    /// <summary>Whether a folder has a name in it, up to three levels down, under which programs keep the user's work. Too many folders to look through count as a yes, and so does one that cannot be listed.</summary>
    private bool MayHoldWork(string folder)
    {
        List<string> level = [folder];
        for (int depth = 0, seen = 0; depth < 3; depth++)
        {
            var next = new List<string>();
            foreach (var parent in level)
            {
                if (pc.Folders(parent) is not { } folders) return true;
                foreach (var inside in folders)
                {
                    if (UserDataFolders.Contains(AppNames.Fold(PathRules.FileName(inside))) || ++seen > 3000) return true;
                    next.Add(inside);
                }
            }
            level = next;
        }
        return false;
    }

    /// <summary>The last look at one item, immediately before it goes.</summary>
    public string? RefuseNow(Leftover item, UninstallPlan plan) => item.Kind switch
    {
        LeftoverKind.InstallFolder => PathGuard.RefuseInstallFolder(item.Path, places, pc),
        LeftoverKind.DataFolder => PathGuard.RefuseDataFolder(item.Path, plan.Names, plan.Vendors, places, pc),
        LeftoverKind.ProgramFile => PathGuard.RefuseProgramFile(item.Path, places, pc),
        LeftoverKind.Shortcut => null, // its folder and target were read a moment ago by whoever lists the shortcuts
        _ => RegistryGuard.Allows(item, registry) ? null : PathGuard.Unclear,
    };

    /// <summary>The uninstaller is not done, was cancelled or failed: both the record and the program are still there.</summary>
    public bool IsStillInstalled(UninstallPlan plan, IReadOnlyList<UninstallRecord> now)
    {
        var recorded = plan.Records.Any(o => now.Any(r => r.Key.Equals(o.Key, StringComparison.OrdinalIgnoreCase)));
        if (plan.Records.Count > 0 && !recorded) return false;
        // The browser stays when its web app goes, so only the record tells.
        var home = plan.IsHosted ? null : plan.Program ?? plan.Folder;
        return home is null ? recorded : pc.Exists(home);
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    /// <summary>The path in plain spelling, with 8.3 names written out.</summary>
    private string? Plain(string? path) =>
        PathGuard.Canonical(path?.Trim().Trim('"')) is { } plain ? plain.Contains('~') ? PathGuard.Canonical(pc.LongPath(plain)) : plain : null;

    /// <summary>The folder of the product a file belongs to, in the spelling of the file's path.</summary>
    private static string? Product(string program) =>
        PathRules.ProductFolder(program) is { } folder ? string.Join('\\', program.Split('\\').Take(folder.Split('\\').Length)) : null;

    private static IEnumerable<string?> FolderNames(string? folder)
    {
        if (folder is null) yield break;
        var name = PathRules.FileName(folder);
        yield return name;
        // "Brave-Browser\Application"
        if (PathRules.IsStructuralFolder(name) && PathRules.Folder(folder) is { Length: > 3 } parent) yield return PathRules.FileName(parent);
    }

    /// <summary>"BraveSoftware" for a program in "Program Files\BraveSoftware\Brave-Browser".</summary>
    private string? VendorFolder(string? product)
    {
        if (product is null) return null;
        foreach (var root in places.ProgramRoots.Concat(places.DataRoots))
            if (PathRules.IsUnder(product, root))
            {
                var parts = product[(root.Length + 1)..].Split('\\');
                return parts.Length > 1 ? parts[0] : null;
            }
        return null;
    }

    private static bool IsNamedLike(string folder, IEnumerable<string?> names)
    {
        var name = AppNames.Fold(PathRules.FileName(folder));
        // "Foo x64" is Foo's, but "Blackmagic RAW" is not "Blackmagic RAW Player"'s alone.
        return names.OfType<string>().SelectMany(n => new[] { AppNames.Fold(n), AppNames.Key(n).Base }).Any(n => n.Length >= 3 && name.StartsWith(n, StringComparison.Ordinal));
    }

    /// <summary>Someone added it or put it on the desktop; no installer is known to have been here.</summary>
    private static bool IsHandPlaced(AppEntry entry) => (entry.Sources & ~(AppSources.Manual | AppSources.Desktop)) == 0 && !entry.OriginPaths.Any(o => o.StartsWith("HKEY_", StringComparison.Ordinal));

    private static bool IsHosted(AppEntry entry, string? program)
    {
        if (IdentityKeys.IsHostedApp(new AppCandidate { Source = AppSources.StartMenu, Name = entry.Name, TargetPath = entry.TargetPath, Arguments = entry.Arguments })) return true;
        if (program is null || string.IsNullOrWhiteSpace(entry.Arguments) || !ScriptHosts.Contains(PathRules.FileStem(program))) return false;
        // Python's own IDLE is started like that too, with a script from Python's folder.
        return AbsolutePath().Matches(entry.Arguments).Any(m => !PathRules.IsUnder(m.Value, Product(program) ?? PathRules.Folder(program)!));
    }

    /// <summary>
    /// Something that another program starts and that goes by a name of its own: a web app, a script, or a game behind
    /// "RiotClientServices.exe --launch-product=valorant". The other program must stay when it goes.
    /// </summary>
    private bool IsGuest(AppEntry entry, string? program, PcFacts facts)
    {
        if (IsHosted(entry, program)) return true;
        if (program is null || SteamId(entry) is not null || IdentityKeys.MeaningfulArguments(entry.Arguments, PathRules.FileName(program)).Length == 0) return false;
        var own = AppNames.Fold(entry.Name);
        if (FolderNames(Product(program)).Append(PathRules.FileStem(program)).OfType<string>().Select(AppNames.Fold).Any(n => n == own || OwnNames.IsTelling(n) && own.Contains(n, StringComparison.Ordinal) || OwnNames.IsTelling(own) && n.Contains(own, StringComparison.Ordinal))) return false;
        return !facts.Records.Any(r => IsNamesake(r, entry) && Plain(r.InstallLocation) is { } location && PathRules.IsUnder(program, location));
    }

    private static bool IsNamesake(UninstallRecord record, AppEntry entry) => record.Name is not null && AppNames.Key(record.Name).Base == AppNames.Key(entry.Name).Base;

    private static string[] NamesOf(IEnumerable<AppEntry> entries, string except) =>
        [.. entries.Where(e => !e.IsHelper).Select(e => e.Name).Where(n => n != except).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];

    private static bool SameArguments(string? a, string? b) => IdentityKeys.MeaningfulArguments(a) == IdentityKeys.MeaningfulArguments(b);

    private static bool IsSteamGame(UninstallRecord record) => record.KeyName.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase);

    private static string? SteamId(AppEntry entry) =>
        entry.Keys.FirstOrDefault(k => k.StartsWith("steam:", StringComparison.Ordinal)) is { } key && key.Length > 6 && key.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0 ? key[6..] : null;

    [GeneratedRegex(@"[a-z]:[\\/][^""*?<>|]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"^(?:windows\.|MicrosoftWindows\.|Microsoft\.Windows\.(?!Photos_|DevHome_)|Microsoft\.(?:WindowsStore|StorePurchaseApp|DesktopAppInstaller|SecHealthUI|UI\.|VCLibs|NET\.|WindowsAppRuntime|WinAppRuntime|LanguageExperiencePack|AAD\.|AccountsControl|LockApp|CredDialogHost|Win32WebViewHost|ECApp|AsyncTextService|BioEnrollment|WebpImageExtension|HEIFImageExtension|HEVCVideoExtension|VP9VideoExtensions|WebMediaExtensions|RawImageExtension|XboxIdentityProvider|GamingServices)|NcsiUwpApp|E2A4F912)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsPackage();
}
