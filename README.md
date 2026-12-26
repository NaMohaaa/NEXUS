# NEXUS

One place for every app on your PC. NEXUS finds what is installed, keeps the list up to date by itself, and opens
anything with a click or a few letters. It works offline and needs no account.

**[Download NEXUS](https://github.com/NaMohaaa/NEXUS/releases/latest)** (free, Windows 10 and 11)

![NEXUS showing the apps of a PC](docs/images/home.png)

## Install

1. Download `NEXUS-Setup-….exe` from the [latest release](https://github.com/NaMohaaa/NEXUS/releases/latest) and run it.
2. Windows may say **"Windows protected your PC"**, because NEXUS is not code-signed. Choose **More info**, then **Run anyway**.
3. Press **Alt+Space** and type the name of an app.

![Quick search](docs/images/search.png)

It needs 64-bit Windows 10 (version 2004 or newer) or Windows 11; PCs with an ARM processor need Windows 11. On Windows 10 the
window has a plain color, because the *Mica* material exists only on Windows 11. NEXUS needs no administrator rights, installs only for you in
`%LOCALAPPDATA%\Programs\NEXUS`, and brings everything it needs along.

**No "Run anyway"?** Some Windows 11 PCs have *Smart App Control* switched on, which blocks every app that is not signed and
allows no exceptions. NEXUS cannot run there for now. Turning that protection off for one app is not worth it.

**Is it the real file?** Each release lists the SHA-256 of its installer. Compare it with
`Get-FileHash .\NEXUS-Setup-1.1.0.exe` in PowerShell.

**Update:** NEXUS tells you when a new version is ready. One click installs it, and your settings stay.
**Uninstall:** in Windows Settings, like any other app.

## Use

| To | Do this |
|---|---|
| Open an app from anywhere | **Alt+Space**, type, **Enter** (change the shortcut in Settings) |
| Search in the window | Just start typing, or **Ctrl+F** |
| Search by what an app does | Type a word like *browser*, in English or Arabic (*متصفح*). Makers and categories work too |
| Run as administrator | **Ctrl+Enter**, or right-click |
| Favorites, collections, categories | Drag an app onto them in the sidebar, or right-click it |
| Your own order | Drag apps around in the grid |
| Add a portable program | **+** at the top right, or drop the file on the window |
| Rename, change icon or arguments | Right-click, **Edit details** (F2) |
| Color its name | Right-click, **Name color**. Sidebar and headings have their colors in Settings, under *Appearance* |
| Get rid of an app and what it leaves behind | Right-click, **Force uninstall**. It runs the app's own uninstaller, then lists what is left and removes what you tick. Those files go to the Recycle Bin, registry entries are saved in `Documents\NEXUS\Removed apps` first. Windows may ask for administrator rights. Store apps are removed by Windows itself, with their data and for good |
| Hide an app | Right-click, **Hide**. It moves to *Hidden* in the sidebar and stays installed |
| Rescan now | **F5** |
| Clear app shortcuts off the desktop | Settings, **Tidy desktop shortcuts**. They move to `Documents\NEXUS`, and *Put back* returns them |

NEXUS can also take the place of the desktop: Settings, **Use NEXUS as**. **Show desktop icons** in the same place hides
the icons Windows shows, without deleting anything.

Closing the window keeps NEXUS in the tray, so the shortcut keeps working. Quit from the tray menu or from Settings.

## If something is wrong

| Problem | What to do |
|---|---|
| Alt+Space opens something else | Another app uses it (PowerToys, Copilot and others). On its first start NEXUS then picks a free one, usually Win+Alt+N, and names it on the welcome card. You can choose another one in Settings |
| An app is missing | **F5** scans again. Portable apps: add their folder in Settings, under *Finding apps* |
| Anything else | [Open an issue](https://github.com/NaMohaaa/NEXUS/issues) and describe what you did. The log is in `%LOCALAPPDATA%\NEXUS\logs`; read it before you attach it, because it can name your apps and folders |

The interface is in English. Search also understands Arabic names and words for common apps.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and, for the installer,
[Inno Setup 6](https://jrsoftware.org/isdl.php). Visual Studio is not needed.

```powershell
.\build.ps1 -Run          # debug build, and start it
.\build.ps1               # run the tests, then publish to %USERPROFILE%\.nexus-build\dist\app
.\build.ps1 -Installer    # the same, plus the installer in %USERPROFILE%\.nexus-build\dist
```

If PowerShell refuses to run scripts, use `powershell -ExecutionPolicy Bypass -File build.ps1 -Installer`.

The first build downloads its packages from nuget.org. Output goes outside this folder on purpose: OneDrive locks files
while it syncs them. Set `NEXUS_ARTIFACTS` and `NEXUS_DIST` to use other places.

Every push is also built on GitHub, and the installer is tried on clean Windows machines
([build.yml](.github/workflows/build.yml)).

To release a new version, raise `<Version>` in `Directory.Build.props`, write in [CHANGELOG.md](CHANGELOG.md) what is new, and
push. If the tests and the clean machines are happy, GitHub publishes it ([publish.sh](tools/publish.sh)), and every NEXUS offers it
within a day. To withdraw a version, delete its release but keep its tag, then raise the version for the next one. Do not rename
the repository or the account: installed copies ask at this address.

See what discovery finds, without opening the app:

```powershell
dotnet run --project src\Nexus.Probe -- scan
dotnet run --project src\Nexus.Probe -- why discord
```

## Command line

`NEXUS.exe` accepts `--search`, `--settings`, `--rescan`, `--minimized` and `--quit`. If NEXUS is already running, the
running copy does it.

## Your data

Everything is in `%LOCALAPPDATA%\NEXUS`: favorites, collections, settings, icon cache and daily backups. Settings has
*Export* and *Import* for moving to another PC. Uninstalling asks whether to delete it. Only desktop shortcuts you tidied away and
saved registry entries are somewhere else, in `Documents\NEXUS`, and they stay.

Once a day NEXUS asks GitHub if there is a newer version. The request contains only the name NEXUS and its version; GitHub sees
your IP address, as with any visit. You can switch this off in Settings, under *Updates*. When you choose *Update now*, the new
version is downloaded from GitHub too. NEXUS opens no other connection of its own. The Windows components from Microsoft inside it
follow the diagnostics setting of your Windows. Their licenses and those of all other parts are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

How it works inside, and why it is built with C# and WinUI 3: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
