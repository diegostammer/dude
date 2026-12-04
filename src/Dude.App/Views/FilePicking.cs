using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The platform's file chooser for a request, filtered by the suggested file's extension.</summary>
internal static class FilePicking
{
    [ExcludeFromCodeCoverage(Justification = "Native file dialogs cannot open in the headless test window; tests answer through PickFile.")]
    public static async Task<string?> PickAsync(Control owner, FileRequest request)
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { } storage)
        {
            return null;
        }

        var extension = Path.GetExtension(request.SuggestedName ?? string.Empty);
        var type = new FilePickerFileType(extension.TrimStart('.').ToUpperInvariant()) { Patterns = [extension.Length == 0 ? "*" : "*" + extension] };
        if (request.Save)
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = request.Title, SuggestedFileName = request.SuggestedName, FileTypeChoices = [type] }).ConfigureAwait(true);
            return file?.TryGetLocalPath();
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = request.Title, FileTypeFilter = [type] }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
