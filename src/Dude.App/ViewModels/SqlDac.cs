using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// Data-tier tasks on a database of a SQL Server data source: extract a .dacpac (schema, or schema and data), deploy
/// one (with a preview of the script and its data-loss warnings), register the database as a data-tier application or
/// remove the registration, export a .bacpac or import one into a new database, copy the database to another server
/// (with the logins its users map to), and assess moving it to a newer SQL Server or to Azure SQL.
/// </summary>
public sealed partial class SqlDacViewModel : DudeDocument
{
    public const string KindName = "sql-dac";

    private readonly AppServices _services;

    public SqlDacViewModel(AppServices services)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance["Dac.Title"], "Dac.Title")
    {
        _services = services;
        Sources = SqlServerTools.Sources(services);
        Source = Sources.FirstOrDefault();
        TargetSource = Source;
        Target = SqlPlatform.All[4];
        Storage = new StorageBrowserViewModel(services);
        Storage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StorageBrowserViewModel.SelectedItem) && Storage.SelectedItem is { } item)
            {
                BacpacBlob = item.Name;
            }
        };
    }

    /// <summary>The storage account (or S3 store) BACPAC files are exported to and imported from.</summary>
    public StorageBrowserViewModel Storage { get; }

    /// <summary>The blob a BACPAC is exported to or imported from (empty: the database's name).</summary>
    [ObservableProperty]
    public partial string BacpacBlob { get; set; } = string.Empty;

    private string Blob => BacpacBlob.Trim() is { Length: > 0 } blob ? blob : Db + ".bacpac";

    /// <summary>Exports a BACPAC to DUDE's cache, then uploads it to the chosen container.</summary>
    [RelayCommand]
    public Task ExportToStorageAsync() => RunAsync(async connection =>
    {
        var file = CacheFile();
        try
        {
            await DacTasks.ExportBacpacAsync(connection, Db, file).ConfigureAwait(true);
            await using var stream = System.IO.File.OpenRead(file);
            await Storage.Client().UploadAsync(Storage.Container!, Blob, stream).ConfigureAwait(true);
        }
        finally
        {
            System.IO.File.Delete(file);
        }

        await Storage.RefreshItems().ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Exported", Storage.Store.ObjectUrl(Storage.Container!, Blob));
    });

    /// <summary>Downloads the BACPAC blob to DUDE's cache, then imports it as the database.</summary>
    [RelayCommand]
    public Task ImportFromStorageAsync() => RunAsync(async connection =>
    {
        var file = CacheFile();
        try
        {
            await using (var stream = System.IO.File.Create(file))
            {
                await Storage.Client().DownloadAsync(Storage.Container!, Blob, stream).ConfigureAwait(true);
            }

            await DacTasks.ImportBacpacAsync(file, connection, Db).ConfigureAwait(true);
        }
        finally
        {
            System.IO.File.Delete(file);
        }

        return Loc.Instance.Format("Dac.Imported", Db);
    });

    private string CacheFile()
    {
        var folder = Path.Combine(_services.Paths.Cache, "bacpac-storage");
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, Guid.NewGuid().ToString("N") + ".bacpac");
    }

    /// <summary>Every task is a tab of its own.</summary>
    public override string ObjectKey => Id;

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty]
    public partial DataSource? Source { get; set; }

    /// <summary>The database the tasks work on (for an import, the new database).</summary>
    [ObservableProperty]
    public partial string Database { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DacpacFile { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Version { get; set; } = "1.0.0";

    [ObservableProperty]
    public partial bool WithData { get; set; }

    [ObservableProperty]
    public partial string ApplicationName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    public ObservableCollection<RegisteredDac> Registered { get; } = [];

    [ObservableProperty]
    public partial RegisteredDac? SelectedRegistered { get; set; }

    [ObservableProperty]
    public partial string BacpacFile { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DataSource? TargetSource { get; set; }

    [ObservableProperty]
    public partial string TargetDatabase { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CopyLogins { get; set; } = true;

    public IReadOnlyList<SqlPlatform> Platforms => SqlPlatform.All;

    [ObservableProperty]
    public partial SqlPlatform Target { get; set; }

    public ObservableCollection<AssessmentIssue> Issues { get; } = [];

    public SqlDeployOptions Options { get; } = new();

    [ObservableProperty]
    public partial string Output { get; private set; } = string.Empty;

    public ObservableCollection<DeployAlert> Alerts { get; } = [];

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public IFileDialogs? Dialogs { get; set; }

    [RelayCommand]
    public async Task BrowseDacpacAsync() => DacpacFile = await PickAsync(".dacpac").ConfigureAwait(true) ?? DacpacFile;

    [RelayCommand]
    public async Task BrowseBacpacAsync() => BacpacFile = await PickAsync(".bacpac").ConfigureAwait(true) ?? BacpacFile;

    private async Task<string?> PickAsync(string extension) =>
        Dialogs is null ? null : await Dialogs.SaveFileAsync(Loc.Instance["Dac.ChooseFile"], (Db.Length > 0 ? Db : "database") + extension).ConfigureAwait(true);

    [RelayCommand]
    public async Task OpenDacpacAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["Dac.ChooseFile"], false).ConfigureAwait(true) is [var file, ..])
        {
            DacpacFile = file;
        }
    }

    [RelayCommand]
    public async Task OpenBacpacAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["Dac.ChooseFile"], false).ConfigureAwait(true) is [var file, ..])
        {
            BacpacFile = file;
        }
    }

    [RelayCommand]
    public Task ExtractAsync() => RunAsync(async connection =>
    {
        await DacTasks.ExtractAsync(connection, Db, File(DacpacFile), Db, ParseVersion(), WithData).ConfigureAwait(true);
        var info = DacTasks.Inspect(DacpacFile.Trim());
        return Loc.Instance.Format("Dac.Extracted", DacpacFile.Trim(), info.Version);
    });

    [RelayCommand]
    public Task PreviewAsync() => RunAsync(async connection =>
    {
        var preview = await DacTasks.PreviewAsync(File(DacpacFile), connection, Db, Options).ConfigureAwait(true);
        Show(preview.Script, preview.Alerts);
        return Loc.Instance.Format("SqlPub.Scripted", preview.Operations.Count);
    });

    [RelayCommand]
    public Task DeployAsync() => RunAsync(async connection =>
    {
        await DacTasks.DeployAsync(File(DacpacFile), connection, Db, Options).ConfigureAwait(true);
        return Loc.Instance.Format("SqlPub.Published", Db);
    });

    [RelayCommand]
    public Task RegisterAsync() => RunAsync(async connection =>
    {
        var name = ApplicationName.Trim() is { Length: > 0 } given ? given : Db;
        await DacTasks.RegisterAsync(connection, Db, name, ParseVersion(), Description.Trim() is { Length: > 0 } d ? d : null).ConfigureAwait(true);
        await ListAsync(connection).ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Registered", name);
    });

    [RelayCommand]
    public Task UnregisterAsync() => RunAsync(async connection =>
    {
        var database = SelectedRegistered?.Database ?? Db;
        await DacTasks.UnregisterAsync(connection, database).ConfigureAwait(true);
        await ListAsync(connection).ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Unregistered", database);
    }, needsDatabase: SelectedRegistered is null);

    [RelayCommand]
    public Task RefreshRegisteredAsync() => RunAsync(async connection =>
    {
        await ListAsync(connection).ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Listed", Registered.Count);
    }, needsDatabase: false);

    private async Task ListAsync(string connection)
    {
        Registered.Clear();
        foreach (var dac in await DacTasks.RegisteredAsync(connection).ConfigureAwait(true))
        {
            Registered.Add(dac);
        }
    }

    [RelayCommand]
    public Task ExportBacpacAsync() => RunAsync(async connection =>
    {
        await DacTasks.ExportBacpacAsync(connection, Db, File(BacpacFile)).ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Exported", BacpacFile.Trim());
    });

    [RelayCommand]
    public Task ImportBacpacAsync() => RunAsync(async connection =>
    {
        await DacTasks.ImportBacpacAsync(File(BacpacFile), connection, Db).ConfigureAwait(true);
        return Loc.Instance.Format("Dac.Imported", Db);
    });

    /// <summary>Copies the database through a BACPAC in DUDE's cache, then the logins its users map to.</summary>
    [RelayCommand]
    public Task CopyAsync() => RunAsync(async connection =>
    {
        if (TargetSource is not { } target || TargetDatabase.Trim().Length == 0)
        {
            throw new InvalidOperationException(Loc.Instance["SqlTools.NoTarget"]);
        }

        var work = Path.Combine(_services.Paths.Cache, "dac-copy", Guid.NewGuid().ToString("N"));
        var created = await SqlServerTools.WithConnectionAsync(_services, target, null,
            to => DacTasks.CopyDatabaseAsync(connection, Db, to, TargetDatabase.Trim(), work, CopyLogins)).ConfigureAwait(true);
        Output = string.Join(Environment.NewLine, created);
        return Loc.Instance.Format("Dac.Copied", TargetDatabase.Trim(), created.Count);
    });

    /// <summary>Lists what stands in the way of moving the database to the target platform.</summary>
    [RelayCommand]
    public Task AssessAsync() => RunAsync(async connection =>
    {
        Issues.Clear();
        foreach (var issue in await UpgradeAssessment.AssessAsync(connection, Db, Target).ConfigureAwait(true))
        {
            Issues.Add(issue);
        }

        return Loc.Instance.Format("Dac.Assessed", Issues.Count, Target.Name);
    });

    private string Db => Database.Trim();

    private static string File(string path) => path.Trim() is { Length: > 0 } file ? file : throw new InvalidOperationException(Loc.Instance["Dac.NoFile"]);

    private Version ParseVersion() => System.Version.TryParse(Version.Trim(), out var version) ? version : throw new InvalidOperationException(Loc.Instance.Format("Dac.BadVersion", Version));

    private void Show(string script, IReadOnlyList<DeployAlert> alerts)
    {
        Output = script;
        Alerts.Clear();
        foreach (var alert in alerts)
        {
            Alerts.Add(alert);
        }
    }

    private async Task RunAsync(Func<string, Task<string>> work, bool needsDatabase = true)
    {
        if (Source is not { } source || (needsDatabase && Db.Length == 0))
        {
            Say(Loc.Instance["SqlTools.NoTarget"], true);
            return;
        }

        IsBusy = true;
        Say(Loc.Instance["SqlTools.Working"]);
        try
        {
            if (!await SqlServerTools.ReadyAsync(_services).ConfigureAwait(true))
            {
                Say(Loc.Instance["SqlTools.Declined"], true);
                return;
            }

            Say(await SqlServerTools.WithConnectionAsync(_services, source, null, work).ConfigureAwait(true));
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }
}
