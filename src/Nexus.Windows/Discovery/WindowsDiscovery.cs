using Nexus.Core;

namespace Nexus.Windows.Discovery;

public static class WindowsDiscovery
{
    /// <summary>Every place Windows applications can be registered, one source each.</summary>
    public static IReadOnlyList<IAppSource> CreateSources() =>
    [
        new AppsFolderSource(),
        new StartMenuSource(),
        new DesktopSource(),
        new RegistrySource(),
        new AppPathsSource(),
        new ProgramFoldersSource(),
        new GameLibrarySource(),
        new ManualSource(),
    ];
}
