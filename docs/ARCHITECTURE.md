# How NaRa is built

## Why C# and WinUI 3

| | Tauri | C# + WinUI 3 | Electron |
|---|---|---|---|
| Memory while idle | Low, plus a WebView2 process tree | Low, one process | Highest: a whole browser |
| Windows look and feel | Imitated in CSS | The real Fluent controls, Mica, Acrylic | Imitated in CSS |
| Start Menu, registry, Store apps, icons, tray, hotkeys | Written in Rust against Win32 | Direct Win32, COM and WinRT access | Native add-ons or helper programs |
| Smooth lists with hundreds of icons | Good | Good, virtualized natively | Good |
| Tools needed to build | Rust, C++ build tools, Node | The .NET SDK | Node, plus C++ tools for add-ons |

Nearly everything NaRa does is Windows integration, and it lives in the tray all day. That makes native API access
and low idle cost matter most, so it uses **C# on .NET 10 with WinUI 3** (Windows App SDK). It is published
self-contained: nothing has to be installed first, and nothing is downloaded at run time except what the user asked for: an
update, or an app from the page "Get apps".

The trade-off is size on disk, because the .NET and Windows App SDK runtimes ship with the app.

**And memory?** Most of it is the interface of Windows, whatever language asks for it. Measured in December 2026 on Windows 11, as memory
that belongs to the process alone: an empty WinUI window 25 MB, NaRa with its home page and 200 apps 62 MB, NaRa closed to the
tray 3 MB. The data of NaRa itself is about 5 MB of that. So what counts is how many controls exist: tiles hold back only half a page
in reserve, parts that few tiles show are created where they are shown (`x:Load`), and pages exist once somebody opens them. What .NET keeps
for later is given back a few seconds after a page was opened (`AppHost.SettleSoon`).

Use is another matter: changing pages frees thousands of small pieces, and the old heap of Windows keeps the gaps. After opening every page
and going back and forth for half a minute, 63 of 204 MB were gaps. With the segment heap (`heapType` in `app.manifest`) it was 22 of 162.
*Settings* and *Get apps* take 19 and 17 MB, so MainWindow drops them a minute after they were left. Whatever a page listens to
must be let go in its `Release`, or it stays in memory all the same.

## Projects

```
src/Nexus.Core      No Windows UI. Models, storage, merging, search, categories, user data.
src/Nexus.Windows   Talks to Windows: discovery sources, launching, icons, tray, hotkeys, start-up.
src/Nexus.App       The WinUI 3 interface. AppHost.cs wires everything together.
src/Nexus.Probe     Command line tool that runs discovery on this PC and prints what it finds.
tests/Nexus.Tests   Unit and integration tests (xUnit).
```

NaRa was called NEXUS up to version 1.1.0. The code still is, and so are things that old copies look for: the repository, the
id of the setup, `nexus-files.txt`, the variables that start with `NEXUS_`, the name of the single instance and the word
`nexus-export` in exports. `OwnName.cs` knows both names. Whoever comes from NEXUS keeps the folders with that name
(`NexusPaths.OwnFolder`), and the setup turns its shortcuts and startup entry into ones of NaRa (`CarryOver` in `nara.iss`).

`Nexus.Core/Abstractions.cs` holds the interface of every module. The app only uses those, so a module can be replaced
without touching the others.

## From Windows to the screen

```
 Start Menu ─┐
 Desktop ────┤
 Store apps ─┤                  one thread per source,
 Registry ───┼─► IAppSource ──► skipped when its fingerprint ──► CatalogMerger ──► Catalog ──► catalog.json
 App Paths ──┤                  has not changed                  (duplicates)        │
 Folders ────┤                                                                       │  + library.json (your choices)
 Steam etc. ─┘                                                                       ▼
                                                             LibraryQuery ──► search index ──► interface
```

1. **Fingerprint.** Each source can cheaply describe its current state (names, sizes, dates). If that matches the last
   scan, its cached results are reused, so most background scans read almost nothing.
2. **Scan.** Sources return *candidates*: a name, a way to launch, a path, a publisher.
3. **Merge.** Candidates that are the same program become one entry. Identity comes from the program's path, its
   Store ID or its game ID, never from the name alone. The best name and launch command win.
4. **Classify.** Uninstallers, help files, updaters and Windows' own tools are marked as such and kept out of the way.
5. **Compare.** The new catalog is compared with the old one, which is how "newly added" and "removed" are known.

Program folders are only searched a few levels deep and only for programs that nothing else pointed to. The drive as a
whole is never scanned.

Files that exist only in the cloud (OneDrive) are never opened, because that would download them, and nothing waits for a
server that does not answer. What was found there earlier stays in the list until it can be checked again.

**Noticing installs.** `ChangeWatcher` asks Windows to report changes to the Start Menu, desktop, registry keys and
Store packages. While nothing changes it uses no CPU. A slow periodic rescan is only a safety net.

## What is stored, and where

Everything is in `%LOCALAPPDATA%\NaRa`, as JSON you can open.

| File | Contents | If deleted |
|---|---|---|
| `library.json` | Favorites, collections, edits, hidden apps, launch counts | Your choices are lost (a daily copy is in `backups`) |
| `settings.json` | Settings | Back to defaults |
| `packs.json` | Your packs | They are gone (the version before is in `packs.json.bak`) |
| `catalog.json`, `scan-cache.json` | What was found | Rebuilt by the next scan |
| `icons` | Icon cache | Rebuilt as needed |
| `diary.json` | What changed on this PC in the last two years, and the apps the next scan is compared with | The diary starts again |
| `updates` | What the last update check found, and a downloaded setup until it was used | Fetched again |

Files are written to a temporary file and then swapped in, with the previous version kept as `.bak`. A crash or power cut
cannot leave half a file.

Your choices never live in the catalog. If a program moves or updates and gets a new ID, `LibraryService.Reconcile`
finds it again by its identity keys, so it stays a favorite.

`NEXUS_DATA` points everything at another folder. The tests use it, and it is handy for trying things out.

## Force uninstall

In the menu it is called "Burn it (force uninstall)". `Nexus.Core/Uninstalling` decides, `Nexus.Windows/Uninstalling` acts, `Views/ForceUninstallDialog.cs` asks.

1. `UninstallPlanner.Plan` notes what belongs to the app before its uninstaller destroys the evidence. Uninstall records are
   matched by path or product code, never by name alone.
2. `UninstallPlanner.Leftovers` lists what of that is still there and allowed. `PathGuard` and `RegistryGuard` hold the limits:
   nothing of Windows, nothing shared, no personal folder, no link, no drive that isn't built in. A folder in which another known
   app lives is never offered. When in doubt a thing is left out, and data that may be the user's is never ticked.
   Outside Program Files the name of the folder must fit the app too, and folders in which people keep work (`data`, `saves`,
   `projects`, `games` …) keep the whole program folder unticked. A game or script that another program starts never takes
   that program along.
3. Before removing, the list is made again. Every item is checked once more when Windows is about to move it.

The icon burns only if the app itself goes (`BurnRules`): on the spot while things are removed, down to ash in the report.
`Nexus.Windows/Icons/IconFire` draws the frames, `Controls/BurningIcon` shows them. What the app took up is measured in the background while
the first question is open, and again at the end (`SpaceMeter`). `Reclaimed` turns that into a sentence, or into none if a part could
not be measured, and never calls space free that is still in the Recycle Bin.

All places are injected (`UninstallPlaces`), so tests never see real ones. `nexus-probe uninstall-plan --all` prints what would be
offered for every app on a PC and changes nothing. Run it after any change to the rules.

## Get apps

`Nexus.Core/Store` holds the list of recommended apps (`StoreShelf`), its search words (`StoreSearch`) and the queue;
`Nexus.Windows/Store/WingetStore` talks to the Windows Package Manager through its COM interface, which runs in a process of its own.
NaRa hosts no files and knows no download addresses: they come from Microsoft's public list, the file from the maker, and WinGet
refuses a file whose SHA-256 is not the one in the list.

- Nothing connects before the page is opened.
- Nothing is installed without `StoreInstallDialog`, which shows maker, version and license first. Agreements of an app are only
  accepted if their text was in that dialog. An app that is not on the shelf gets a warning, because names can be imitated.
- One at a time, silent, never with administrator rights of NaRa's own. If a setup needs them, Windows asks.
- Without WinGet (some first days of a new PC, Windows Server) the page says what is missing and offers to register it.
- `nexus-probe store <text>` prints what the page would find.

Before an app goes on the shelf: its setup in WinGet must run without questions, and it must not carry agreements. Look at
`winget show <id>`. What exists only in the Microsoft Store gets a `StorePage` and is opened there.

## Packs

A pack is a named list of WinGet ids (`Nexus.Core/Packs`). The ready-made ones (`PackTemplates`) take their apps from `StoreShelf`; the user's own
are in `packs.json` and part of an export. Packs install through the same dialog and queue as "Get apps".

- A `.narapack` file comes from somebody else. `PackFile` takes over names and ids only, never a path or a command, and `PackRules` limits
  what they may look like. An app of the shelf is shown with the name from there, and `PackOpenDialog` warns about all others.
- What is installed is known from WinGet and from the library, because WinGet does not recognize everything. It is asked when the page is opened.
- `PackCollector` turns an installed pack into a collection. It waits up to five minutes for the library to find the new apps.

## PC diary

`Nexus.Core/Diary/DiaryRules` compares every scan with the apps that `diary.json` knows and decides what is written down;
`Services/DiaryKeeper` hands it the scan. It does not use the differences the catalog reports: those say what NaRa sees, and
the diary has to say what happened.

- An app is **new** when a second scan, about a minute later, still finds it, and nothing says it was there before: a source or folder
  that is searched for the first time, a new version of NaRa, or files that are older than the last scan.
- It is **removed** when its program or its game manifest is gone from a drive that is there. A Store app has no such file; for it the
  app list of Windows has to answer twice. If it is back within an hour, it was updated.
- It is **updated** when the number from the same place (Windows' list, or the program) has changed. "2.1" and "2.1.0.0" are the same.
- What is **older than NaRa** comes from the dates in Windows, on the first scan. Many setups move that date with every update, so
  the page says "Installed or updated".
- `StartupPrograms` reads the Run keys and the Startup folders, and what Task Manager has switched off. Store apps that start with
  Windows keep that elsewhere and are not covered.

## Updates

Once a day `UpdateMonitor` asks GitHub for the latest release of this repository. The request carries the name NaRa and its
version, nothing else. A release counts only if its version is higher, it is not a draft or preview, and it has a file
`NaRa-Setup-<version>.exe` with a SHA-256 from GitHub at the expected address; `ReleaseFeed` holds these rules. The same file is
published as `NEXUS-Setup-<version>.exe` too, because NEXUS 1.1.0 takes no other name.

A click on "Update now" downloads that file, following redirects only within GitHub, and compares size and SHA-256. The file
is checked again right before it is started and stays locked against changes from then on. An update that an earlier session found
is confirmed by GitHub first, because other programs can write to the data folder.

The setup runs with `/UPDATE=1`, asks NaRa to quit, replaces it and starts `NaRa.exe --updated`. It keeps the old version in
`nexus-previous` until the new one is complete, and puts it back if that fails. After a power cut, the next setup does that first.
A copy without `unins000.exe` next to it was not
installed by the setup; there the button opens the download page instead.

The SHA-256 comes from the same place as the file. It protects against damaged and swapped downloads, not against someone who
can publish releases in this repository.

The window shows the text of the release without the parts below the headings `Install`, `Is it the real file?` and `SHA-256`.

## Languages

The English text in the code is the key: `L.T("Settings")`, or `{controls:T Text='Settings'}` in XAML. `L.N(count, "{0} app", "{0} apps")`
is for numbers of things, because Arabic has five forms where English has two. The translations are in
`Nexus.Core/Localization/Arabic.json`; `TranslationTests` reads the sources and names every text that is missing there or no longer used.

The language is set once at the start, so a change restarts NaRa. In Arabic every window runs from right to left (`Theming/Direction.cs`),
and names and paths inside a sentence are isolated so that they keep their own direction. Logs stay English.

## Pages and what is shown

A page that fills the window instead of the library implements `IPage` and is created by `MainWindow.NewPage` when it is first opened.
What the user has hidden is a list of codes in `NexusSettings.HiddenParts` (`ShownParts` writes them). It lists what is hidden, not what is
shown, so whatever a new version adds is visible.

## The picture

`tools/make-fire.cs` draws the fire and writes the icon, the GIF for GitHub and `nara.fire`, the film the app plays: `dotnet run tools/make-fire.cs`.
The film holds heat instead of colors, 48 frames of a normal and of a wild fire. `Core/Fire/FirePainter` mixes the two, or squeezes the normal
one into a calm one, and only then gives it colors, so it is sharp in every size and changes its strength smoothly.

- **In the window** `Controls/Flame.cs` paints it 20 times a second, in exactly the pixels it has on the screen. All flames share one clock.
  Nothing runs, and the film is let go, while the window is hidden or animations are off.
- **On the desktop** `Windows/Integration/DesktopFlame` is a transparent window without WinUI on its own thread, kept behind everything by
  `BottomMostWindow`. It rests while another window hides it, the PC is locked or the display is off.
- **How hard the PC works** comes from `PcLoad`: processor and graphics ("3D" in Task Manager), every two seconds, and only while a flame wants
  to know. `FlameMood` turns that into a strength that rises within 2 seconds and calms down within 8.

Windows itself has no moving icons, so on the taskbar the fire stands still.

## What NaRa never does

- It never downloads or installs an update without a click on "Update now".
- It never uninstalls, updates or changes another program by itself. *Hide* and *Remove* only affect NaRa. The one exception is
  *Burn it (force uninstall)*, and only for the app the user chose: it starts that app's own uninstaller, then removes the leftovers the
  user ticked. Files go to the Recycle Bin, past it only if Windows asks first because something is too big for it. Registry
  entries are saved in `Documents\NaRa\Removed apps` first. (Windows itself removes Store apps, for good.)
- It opens no connection of its own apart from the update check, which can be switched off. All networking code is in
  `Core/Updates/UpdateService.cs`. A path that a shortcut names on a server (`\\server\...`) is not followed to draw a tile
  either, because that alone would sign in to the server. Pictures and programs the user picked are.
- It never deletes shortcuts, except those of an app being force uninstalled, which go to the Recycle Bin too. "Tidy desktop"
  asks first, moves them to `Documents\NaRa\Desktop shortcuts`, and can put them back.
- Its installer only removes its own files. `build.ps1` lists them in `nexus-files.txt`; an upgrade deletes the files the
  previous version listed there and leaves everything else in the folder alone.

## Adding to it

- **Another place to look for apps:** implement `IAppSource` and add it to `WindowsDiscovery.CreateSources()`.
- **Smarter categories:** implement `ICategorizer` (the current one is a rule table in `CategoryRules.cs`).
- **Other words for an app in search** (what it does, Arabic spellings): the table in `SearchAliases.cs`.
- **Another theme:** colors are in `Theming/Tokens.xaml`; everything else refers to those names.
- **Another language:** a table like `Arabic.json` and a value in `UiLanguage`; `L.cs` chooses between them.
- **Another setting:** add a property to `NexusSettings`, then a row in `SettingsView.xaml`. Old files keep working.
