<img src="docs/images/nara.gif" width="128" align="right" alt="Purple fire on black, the picture of NaRa">

# NaRa

One place for every app on your PC. NaRa finds what is installed, keeps the list up to date by itself, and opens
anything with a click or a few letters. It works offline and needs no account. On a new PC it can also download the apps you need.
In English and Arabic. *NaRa was called NEXUS up to version 1.1.0.*

This is the version in C#. There is also [one in Rust](https://github.com/NaMohaaa/NaRa-Rust). Both look and do nearly the same, can be on
the same PC, and each gets its own updates.

**[Download NaRa](https://github.com/NaMohaaa/NEXUS/releases/latest)** (free, Windows 10 and 11)

![NaRa showing the apps of a PC](docs/images/home.png)

- **Get apps and packs.** Set up a new PC in one go: choose Discord, Steam, Chrome and others from one page, or a whole pack, and share your own pack as a file.
- **PC diary.** Something stopped working since yesterday? See day by day what was added, updated or removed, and what now starts with Windows.
- **Burn it.** Uninstalls an app together with what it leaves behind, while its icon burns to ash. Or tick several and be rid of them in one go.
- **Living fire.** The flames on the home page are calm while your PC rests and wild while it works hard. One can burn on your desktop too.

![Packs of apps to install in one go](docs/images/packs.png)

## Install

1. Download `NaRa-Setup-….exe` from the [latest release](https://github.com/NaMohaaa/NEXUS/releases/latest) and run it.
2. Windows may say **"Windows protected your PC"**, because NaRa is not code-signed. Choose **More info**, then **Run anyway**.
3. Press **Alt+Space** and type the name of an app.

![Quick search](docs/images/search.png)

It needs 64-bit Windows 10 (version 2004 or newer) or Windows 11; PCs with an ARM processor need Windows 11. On Windows 10 the
window has a plain color, because the *Mica* material exists only on Windows 11. NaRa needs no administrator rights, installs only for you in
`%LOCALAPPDATA%\Programs\NaRa`, and brings everything it needs along.

**No "Run anyway"?** Some Windows 11 PCs have *Smart App Control* switched on, which blocks every app that is not signed and
allows no exceptions. NaRa cannot run there for now. Turning that protection off for one app is not worth it.

**Is it the real file?** Each release lists the SHA-256 of its installer. Compare it with
`Get-FileHash .\NaRa-Setup-1.3.1.exe` in PowerShell.

**Update:** NaRa tells you when a new version is ready. One click installs it, and your settings stay. That is also how NEXUS
becomes NaRa: choose *Update now* in NEXUS.
**Uninstall:** in Windows Settings, like any other app.

## Use

| To | Do this |
|---|---|
| Open an app from anywhere | **Alt+Space**, type, **Enter** (change the shortcut in Settings) |
| Set up a new PC | **Get apps** in the sidebar: tick what you want, **Install**. NaRa uses the *Windows Package Manager* from Microsoft, which gets each app from its maker. Windows asks for permission where an app needs it |
| Set up a PC in one go | **Packs** in the sidebar: install a ready-made set of apps, or make your own. With **Share as a file** a friend gets the same set. A pack holds names of apps only, and never installs anything by itself |
| Search in the window | Just start typing, or **Ctrl+F** |
| Search by what an app does | Type a word like *browser*, in English or Arabic (*متصفح*). Makers and categories work too |
| Run as administrator | **Ctrl+Enter**, or right-click |
| Favorites, collections, categories | Drag an app onto them in the sidebar, or right-click it |
| Your own order | Drag apps around in the grid |
| Add a portable program | **+** at the top right, or drop the file on the window |
| Rename, change icon or arguments | Right-click, **Edit details** (F2) |
| Color its name | Right-click, **Name color**. Sidebar and headings have their colors in Settings, under *Appearance* |
| See what changed on your PC | **PC diary** in the sidebar: apps added, updated and removed, and what now starts with Windows, day by day |
| Hide a category or page | Right-click it in the sidebar, **Hide from the sidebar**. **Choose what to show** lists everything, the parts of the home page too |
| Get rid of an app and what it leaves behind | Right-click, **Burn it (force uninstall)**. It runs the app's own uninstaller, then lists what is left and removes what you tick. Those files go to the Recycle Bin, registry entries are saved in `Documents\NaRa\Removed apps` first. Windows may ask for administrator rights. Store apps are removed by Windows itself, with their data and for good. Once the app is gone, its icon burns to ash and NaRa says how much space that made |
| Get rid of several apps at once | **Uninstall** in the sidebar: tick them, then **Uninstall** runs their uninstallers one after the other, and **Burn** also lists what all of them left behind |
| Hide an app | Right-click, **Hide**. It moves to *Hidden* in the sidebar and stays installed |
| Rescan now | **F5** |
| See how hard the PC works | Look at the fire: calm means idle, wild means busy. Settings, **Fire on the desktop** puts one behind your windows. Drag it where you like, click it to open NaRa, right-click it to hide it |
| Clear app shortcuts off the desktop | Settings, **Tidy desktop shortcuts**. They move to `Documents\NaRa`, and *Put back* returns them |

NaRa can also take the place of the desktop: Settings, **Use NaRa as**. **Show desktop icons** in the same place hides
the icons Windows shows, without deleting anything.

Closing the window keeps NaRa in the tray, so the shortcut keeps working. Quit from the tray menu or from Settings.

## If something is wrong

| Problem | What to do |
|---|---|
| Alt+Space opens something else | Another app uses it (PowerToys, Copilot and others). On its first start NaRa then picks a free one, usually Win+Alt+N, and names it on the welcome card. You can choose another one in Settings |
| An app is missing | **F5** scans again. Portable apps: add their folder in Settings, under *Finding apps* |
| Your PC is slow or odd since a few days | Open **PC diary** and choose since when. You see what was new, updated or removed since then |
| Anything else | [Open an issue](https://github.com/NaMohaaa/NEXUS/issues) and describe what you did. The log is in `%LOCALAPPDATA%\NaRa\logs`; read it before you attach it, because it can name your apps and folders |

The interface follows the language of Windows if that is Arabic, and is in English otherwise. You can choose it in Settings, under
*Appearance*. Search understands Arabic names and words for common apps in both.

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
push. If the tests and the clean machines are happy, GitHub publishes it ([publish.sh](tools/publish.sh)), and every NaRa offers it
within a day. To withdraw a version, delete its release but keep its tag, then raise the version for the next one. Do not rename
the repository or the account: installed copies ask at this address. That is why it is still called NEXUS.

See what discovery finds, without opening the app:

```powershell
dotnet run --project src\Nexus.Probe -- scan
dotnet run --project src\Nexus.Probe -- why discord
```

## Command line

`NaRa.exe` accepts `--search`, `--settings`, `--rescan`, `--minimized` and `--quit`. With a `.narapack` file it shows what is in it. If NaRa is already running, the
running copy does it.

## Your data

Everything is in `%LOCALAPPDATA%\NaRa`: favorites, collections, settings, icon cache and daily backups. Settings has
*Export* and *Import* for moving to another PC. The PC diary stays on this PC and goes back two years. Uninstalling asks whether to delete all of this. Only desktop shortcuts you tidied away and
saved registry entries are somewhere else, in `Documents\NaRa`, and they stay.
If you had NEXUS before, these folders and the one of the program keep the name `NEXUS`.

Once a day NaRa asks GitHub if there is a newer version. The request contains only the name NaRa and its version; GitHub sees
your IP address, as with any visit. You can switch this off in Settings, under *Updates*. When you choose *Update now*, the new
version is downloaded from GitHub too. The pages *Get apps* and *Packs* go online
only when you open them: the Windows Package Manager on your PC then reads Microsoft's public list of apps, and what you install is
downloaded from its maker. NaRa opens no other connection of its own. The licenses of the components from Microsoft
inside it let Microsoft collect data about their use, which you can limit in the diagnostics settings of Windows. Their licenses and those of all other parts are in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

The names and icons of the apps in *Get apps* and *Packs* belong to their makers. They are only there so that you recognize the apps; NaRa is not
connected with any of them.

The whole [privacy policy](docs/PRIVACY.md).

## License

NaRa is open source under the [MIT License](LICENSE). That covers the code and the pictures of NaRa itself. It does not cover the parts of others in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt), nor the names and icons of other apps.

## Code signing policy

NaRa is not signed yet. We plan to apply to the [SignPath Foundation](https://signpath.org), which signs open source programs for free, with the
Rust version first.
Who may change, review and sign what: [code signing policy](docs/CODE_SIGNING.md).

How it works inside, and why it is built with C# and WinUI 3: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
