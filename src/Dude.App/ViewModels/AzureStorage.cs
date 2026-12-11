using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;

namespace Dude.App.ViewModels;

/// <summary>
/// "Connect to Azure Storage": a storage account (or an S3-compatible store) browsed on its own, with files uploaded
/// to a container, blobs downloaded and deleted. The same browser as the backup, restore and BACPAC dialogs.
/// </summary>
public sealed partial class AzureStorageViewModel : DudeDocument
{
    public const string KindName = "azure-storage";

    public AzureStorageViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Storage.Title"], "Storage.Title")
    {
        Storage = new StorageBrowserViewModel(services);
        Storage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(StorageBrowserViewModel.HasContainer) or nameof(StorageBrowserViewModel.SelectedItem))
            {
                OnPropertyChanged(nameof(HasItem));
            }
        };
    }

    public override string? TabIcon => "Cloud";

    public StorageBrowserViewModel Storage { get; }

    public IFileDialogs? Dialogs { get; set; }

    /// <summary>Asks before deleting (title, message); null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    public bool HasItem => Storage.SelectedItem is not null;

    /// <summary>Uploads files the user picks to the chosen container.</summary>
    [RelayCommand]
    public async Task Upload()
    {
        if (Storage.Container is not { Length: > 0 } container || Dialogs is null)
        {
            return;
        }

        var files = await Dialogs.OpenFilesAsync(Loc.Instance["Storage.Upload"], true).ConfigureAwait(true);
        if (files.Count == 0)
        {
            return;
        }

        if (await Storage.Work(async () =>
        {
            foreach (var file in files)
            {
                await using var stream = File.OpenRead(file);
                await Storage.Client().UploadAsync(container, Path.GetFileName(file), stream).ConfigureAwait(true);
            }
        }).ConfigureAwait(true))
        {
            await Storage.RefreshItems().ConfigureAwait(true);
        }
    }

    /// <summary>Saves the selected blob to a file the user picks.</summary>
    [RelayCommand]
    public async Task Download()
    {
        if (Storage.SelectedItem is not { } item || Dialogs is null || await Dialogs.SaveFileAsync(Loc.Instance["Storage.Download"], Path.GetFileName(item.Name)).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        await Storage.Work(async () =>
        {
            await using (var stream = File.Create(path))
            {
                await Storage.Client().DownloadAsync(Storage.Container!, item.Name, stream).ConfigureAwait(true);
            }

            Storage.Report(Loc.Instance.Format("Storage.Downloaded", item.Name, path));
        }).ConfigureAwait(true);
    }

    /// <summary>Deletes the selected blob after asking.</summary>
    [RelayCommand]
    public async Task Delete()
    {
        if (Storage.SelectedItem is not { } item
            || (Confirm is { } confirm && !await confirm(Loc.Instance["Storage.Delete"], Loc.Instance.Format("Storage.DeleteConfirm", item.Name)).ConfigureAwait(true)))
        {
            return;
        }

        if (await Storage.Work(() => Storage.Client().DeleteAsync(Storage.Container!, item.Name)).ConfigureAwait(true))
        {
            await Storage.RefreshItems().ConfigureAwait(true);
        }
    }
}
