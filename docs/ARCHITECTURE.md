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
self-contained: nothing has to be installed first, and nothing is downloaded at run time.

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

Files are written to a temporary file and then swapped in, with the previous version kept as `.bak`. A crash or power cut
cannot leave half a file.

Your choices never live in the catalog. If a program moves or updates and gets a new ID, `LibraryService.Reconcile`
finds it again by its identity keys, so it stays a favorite.

`NEXUS_DATA` points everything at another folder. The tests use it, and it is handy for trying things out.

## What NEXUS never does

- It never uninstalls, updates or changes another program. *Hide* and *Remove* only affect NEXUS.
- It never goes online. There is no networking code in it. A path that a shortcut names on a server (`\\server\...`) is not
  followed to draw a tile either, because that alone would sign in to the server. Pictures and programs the user picked are.
- It never deletes shortcuts. "Tidy desktop" asks first, moves them to `Documents\NEXUS\Desktop shortcuts`,
  and can put them back.
- Its installer only removes its own files. `build.ps1` lists them in `nexus-files.txt`; an upgrade deletes the files the
  previous version listed there and leaves everything else in the folder alone.

## Adding to it

- **Another place to look for apps:** implement `IAppSource` and add it to `WindowsDiscovery.CreateSources()`.
- **Smarter categories:** implement `ICategorizer` (the current one is a rule table in `CategoryRules.cs`).
- **Other words for an app in search** (what it does, Arabic spellings): the table in `SearchAliases.cs`.
- **Another theme:** colors are in `Theming/Tokens.xaml`; everything else refers to those names.
- **Another setting:** add a property to `NexusSettings`, then a row in `SettingsView.xaml`. Old files keep working.
