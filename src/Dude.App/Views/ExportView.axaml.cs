using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The export dialog: format, file and options, progress and cancel.</summary>
public sealed partial class ExportView : UserControl
{
    public ExportView() => AvaloniaXamlLoader.Load(this);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is ExportViewModel export)
        {
            export.PickFile ??= choice => FilePicker.PickAsync(this, choice);
        }
    }
}

/// <summary>The platform's file chooser for the export and import tabs.</summary>
internal static class FilePicker
{
    [ExcludeFromCodeCoverage(Justification = "Native file dialogs cannot open in the headless test window; tests answer through PickFile.")]
    public static async Task<string?> PickAsync(Control owner, FileChoice choice)
    {
        if (TopLevel.GetTopLevel(owner)?.StorageProvider is not { } storage)
        {
            return null;
        }

        var types = new FilePickerFileType(string.Join(", ", choice.Patterns)) { Patterns = choice.Patterns };
        if (choice.Save)
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = choice.Title, SuggestedFileName = choice.SuggestedName, FileTypeChoices = [types] }).ConfigureAwait(true);
            return file?.TryGetLocalPath();
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = choice.Title, FileTypeFilter = [types] }).ConfigureAwait(true);
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
