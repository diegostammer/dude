using System.Diagnostics.CodeAnalysis;
using Avalonia.Platform.Storage;

namespace Dude.App.Services;

/// <summary>The operating system's file and folder pickers (tests replace them with their own answers).</summary>
public interface IFileDialogs
{
    /// <summary>Lets the user choose files to open; empty when cancelled.</summary>
    Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool multiple);

    /// <summary>Lets the user choose a folder; null when cancelled.</summary>
    Task<string?> OpenFolderAsync(string title);

    /// <summary>Lets the user choose where to save a file; null when cancelled.</summary>
    Task<string?> SaveFileAsync(string title, string suggestedName);
}

/// <summary>The native pickers of a window's storage provider.</summary>
[ExcludeFromCodeCoverage(Justification = "Shows the operating system's native dialogs, which a headless test cannot answer.")]
public sealed class StorageFileDialogs(Func<IStorageProvider> provider) : IFileDialogs
{
    public async Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool multiple)
    {
        var files = await provider().OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = multiple }).ConfigureAwait(true);
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    public async Task<string?> OpenFolderAsync(string title)
    {
        var folders = await provider().OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title }).ConfigureAwait(true);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedName)
    {
        var file = await provider().SaveFilePickerAsync(new FilePickerSaveOptions { Title = title, SuggestedFileName = suggestedName }).ConfigureAwait(true);
        return file?.TryGetLocalPath();
    }
}
