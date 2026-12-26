# How NEXUS is built

## Why C# and WinUI 3

| | Tauri | C# + WinUI 3 | Electron |
|---|---|---|---|
| Memory while idle | Low, plus a WebView2 process tree | Low, one process | Highest: a whole browser |
| Windows look and feel | Imitated in CSS | The real Fluent controls, Mica, Acrylic | Imitated in CSS |
| Start Menu, registry, Store apps, icons, tray, hotkeys | Written in Rust against Win32 | Direct Win32, COM and WinRT access | Native add-ons or helper programs |
| Smooth lists with hundreds of icons | Good | Good, virtualized natively | Good |
| Tools needed to build | Rust, C++ build tools, Node | The .NET SDK | Node, plus C++ tools for add-ons |

Nearly everything NEXUS does is Windows integration, and it lives in the tray all day. That makes native API access
and low idle cost matter most, so it uses **C# on .NET 10 with WinUI 3** (Windows App SDK). It is published
self-contained: nothing has to be installed first, and nothing is downloaded at run time except an update the user asked for.

The trade-off is size on disk, because the .NET and Windows App SDK runtimes ship with the app.

## Projects

```
src/Nexus.Core      No Windows UI. Models, storage, merging, search, categories, user data.
src/Nexus.Windows   Talks to Windows: discovery sources, launching, icons, tray, hotkeys, start-up.
src/Nexus.App       The WinUI 3 interface. AppHost.cs wires everything together.
src/Nexus.Probe     Command line tool that runs discovery on this PC and prints what it finds.
tests/Nexus.Tests   Unit and integration tests (xUnit).
```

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

Everything is in `%LOCALAPPDATA%\NEXUS`, as JSON you can open.

| File | Contents | If deleted |
|---|---|---|
| `library.json` | Favorites, collections, edits, hidden apps, launch counts | Your choices are lost (a daily copy is in `backups`) |
| `settings.json` | Settings | Back to defaults |
| `catalog.json`, `scan-cache.json` | What was found | Rebuilt by the next scan |
| `icons` | Icon cache | Rebuilt as needed |
| `updates` | What the last update check found, and a downloaded setup until it was used | Fetched again |

Files are written to a temporary file and then swapped in, with the previous version kept as `.bak`. A crash or power cut
cannot leave half a file.

Your choices never live in the catalog. If a program moves or updates and gets a new ID, `LibraryService.Reconcile`
finds it again by its identity keys, so it stays a favorite.

`NEXUS_DATA` points everything at another folder. The tests use it, and it is handy for trying things out.

## Force uninstall

`Nexus.Core/Uninstalling` decides, `Nexus.Windows/Uninstalling` acts, `Views/ForceUninstallDialog.cs` asks.

1. `UninstallPlanner.Plan` notes what belongs to the app before its uninstaller destroys the evidence. Uninstall records are
   matched by path or product code, never by name alone.
2. `UninstallPlanner.Leftovers` lists what of that is still there and allowed. `PathGuard` and `RegistryGuard` hold the limits:
   nothing of Windows, nothing shared, no personal folder, no link, no drive that isn't built in. A folder in which another known
   app lives is never offered. When in doubt a thing is left out, and data that may be the user's is never ticked.
   Outside Program Files the name of the folder must fit the app too, and folders in which people keep work (`data`, `saves`,
   `projects`, `games` …) keep the whole program folder unticked. A game or script that another program starts never takes
   that program along.
3. Before removing, the list is made again. Every item is checked once more when Windows is about to move it.

All places are injected (`UninstallPlaces`), so tests never see real ones. `nexus-probe uninstall-plan --all` prints what would be
offered for every app on a PC and changes nothing. Run it after any change to the rules.

## Updates

Once a day `UpdateMonitor` asks GitHub for the latest release of this repository. The request carries the name NEXUS and its
version, nothing else. A release counts only if its version is higher, it is not a draft or preview, and it has a file
`NEXUS-Setup-<version>.exe` with a SHA-256 from GitHub at the expected address; `ReleaseFeed` holds these rules.

A click on "Update now" downloads that file, following redirects only within GitHub, and compares size and SHA-256. The file
is checked again right before it is started and stays locked against changes from then on. An update that an earlier session found
is confirmed by GitHub first, because other programs can write to the data folder.

The setup runs with `/UPDATE=1`, asks NEXUS to quit, replaces it and starts `NEXUS.exe --updated`. It keeps the old version in
`nexus-previous` until the new one is complete, and puts it back if that fails. After a power cut, the next setup does that first.
A copy without `unins000.exe` next to it was not
installed by the setup; there the button opens the download page instead.

The SHA-256 comes from the same place as the file. It protects against damaged and swapped downloads, not against someone who
can publish releases in this repository.

The window shows the text of the release without the parts below the headings `Install`, `Is it the real file?` and `SHA-256`.

## What NEXUS never does

- It never downloads or installs an update without a click on "Update now".
- It never uninstalls, updates or changes another program by itself. *Hide* and *Remove* only affect NEXUS. The one exception is
  *Force uninstall*, and only for the app the user chose: it starts that app's own uninstaller, then removes the leftovers the
  user ticked. Files go to the Recycle Bin, past it only if Windows asks first because something is too big for it. Registry
  entries are saved in `Documents\NEXUS\Removed apps` first. (Windows itself removes Store apps, for good.)
- It opens no connection of its own apart from the update check, which can be switched off. All networking code is in
  `Core/Updates/UpdateService.cs`. A path that a shortcut names on a server (`\\server\...`) is not followed to draw a tile
  either, because that alone would sign in to the server. Pictures and programs the user picked are.
- It never deletes shortcuts, except those of an app being force uninstalled, which go to the Recycle Bin too. "Tidy desktop"
  asks first, moves them to `Documents\NEXUS\Desktop shortcuts`, and can put them back.
- Its installer only removes its own files. `build.ps1` lists them in `nexus-files.txt`; an upgrade deletes the files the
  previous version listed there and leaves everything else in the folder alone.

## Adding to it

- **Another place to look for apps:** implement `IAppSource` and add it to `WindowsDiscovery.CreateSources()`.
- **Smarter categories:** implement `ICategorizer` (the current one is a rule table in `CategoryRules.cs`).
- **Other words for an app in search** (what it does, Arabic spellings): the table in `SearchAliases.cs`.
- **Another theme:** colors are in `Theming/Tokens.xaml`; everything else refers to those names.
- **Another setting:** add a property to `NexusSettings`, then a row in `SettingsView.xaml`. Old files keep working.
