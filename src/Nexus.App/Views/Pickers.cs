using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;

namespace Nexus.App.Views;

/// <summary>File and folder dialogs, owned by the window the element lives in.</summary>
public static class Pickers
{
    public static async Task<string?> OpenFileAsync(XamlRoot root, params string[] extensions)
    {
        var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
        foreach (var e in extensions) picker.FileTypeFilter.Add(e);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> SaveFileAsync(XamlRoot root, string suggestedName, string typeName, string extension)
    {
        var picker = new FileSavePicker(root.ContentIslandEnvironment.AppWindowId) { SuggestedFileName = suggestedName, DefaultFileExtension = extension };
        picker.FileTypeChoices.Add(typeName, [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }

    public static async Task<string?> FolderAsync(XamlRoot root) =>
        (await new FolderPicker(root.ContentIslandEnvironment.AppWindowId).PickSingleFolderAsync())?.Path;
}
