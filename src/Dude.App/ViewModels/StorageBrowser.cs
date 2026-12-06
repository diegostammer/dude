using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A blob (object) of the container shown, ticked when the user picks it.</summary>
public sealed partial class StorageItemRow(StorageItem item) : ObservableObject
{
    public StorageItem Item => item;

    public string Name => item.Name;

    public string Size => item.Size.ToString("N0", CultureInfo.CurrentCulture);

    public string Modified => item.Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public override string ToString() => Name;
}

/// <summary>
/// Connects to an Azure storage account (account key, shared access signature, or a linked Microsoft account through
/// Azure Resource Manager) or an S3-compatible store, and browses its containers and blobs. Every dialog that reads or
/// writes cloud storage (backup and restore to URL, BACPAC files, the storage tab) shows this same browser.
/// </summary>
public sealed partial class StorageBrowserViewModel : ObservableObject
{
    private readonly AppServices _services;

    public StorageBrowserViewModel(AppServices services, bool allowS3 = true)
    {
        _services = services;
        Kinds = allowS3
            ? [new(StorageKind.AzureBlob, Loc.Instance["Storage.Kind.AzureBlob"]), new(StorageKind.S3, Loc.Instance["Storage.Kind.S3"])]
            : [new(StorageKind.AzureBlob, Loc.Instance["Storage.Kind.AzureBlob"])];
    }

    public IReadOnlyList<Choice<StorageKind>> Kinds { get; private set; }

    /// <summary>Offers S3 or not (SQL Server backs up to S3 from 2022 on).</summary>
    public void AllowS3(bool allowed)
    {
        Kinds = allowed
            ? [new(StorageKind.AzureBlob, Loc.Instance["Storage.Kind.AzureBlob"]), new(StorageKind.S3, Loc.Instance["Storage.Kind.S3"])]
            : [new(StorageKind.AzureBlob, Loc.Instance["Storage.Kind.AzureBlob"])];
        OnPropertyChanged(nameof(Kinds));
        if (!allowed)
        {
            Kind = StorageKind.AzureBlob;
        }
    }

    public static IReadOnlyList<Choice<StorageAuth>> Auths { get; } =
        [.. Enum.GetValues<StorageAuth>().Select(a => new Choice<StorageAuth>(a, Loc.Instance["Storage.Auth." + a]))];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAzure), nameof(IsS3), nameof(UsesKey), nameof(UsesSas), nameof(UsesAccount), nameof(CredentialKinds), nameof(NeedsSasDays))]
    public partial StorageKind Kind { get; set; }

    partial void OnKindChanged(StorageKind value) => CredentialKind = CredentialKinds[0].Value;

    // ---- SQL Server's credential for the container ------------------------------------------------------------------

    /// <summary>The dialog runs SQL Server statements (a backup or restore tab shows the credential part).</summary>
    public Func<IReadOnlyList<string>, Task>? RunStatements { get; set; }

    public bool ShowCredential => RunStatements is not null;

    /// <summary>How SQL Server signs in to the container: a SAS or its managed identity on Azure, an access key on S3.</summary>
    public IReadOnlyList<Choice<UrlCredentialKind>> CredentialKinds => IsS3
        ? [new(UrlCredentialKind.S3AccessKey, Loc.Instance["Storage.Cred.S3AccessKey"])]
        : [new(UrlCredentialKind.SharedAccessSignature, Loc.Instance["Storage.Auth.SharedAccessSignature"]), new(UrlCredentialKind.ManagedIdentity, Loc.Instance["Storage.Cred.ManagedIdentity"])];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSasDays))]
    public partial UrlCredentialKind CredentialKind { get; set; }

    /// <summary>A SAS signed with the account key is made for SQL Server.</summary>
    public bool NeedsSasDays => CredentialKind == UrlCredentialKind.SharedAccessSignature && IsAzure && Auth != StorageAuth.SharedAccessSignature;

    [ObservableProperty]
    public partial string SasDays { get; set; } = "365";

    /// <summary>The statements that (re)make SQL Server's credential for the chosen container; empty while something is missing.</summary>
    public IReadOnlyList<string> CredentialStatements()
    {
        if (ContainerUrl.Length == 0)
        {
            return [];
        }

        var secret = CredentialKind switch
        {
            UrlCredentialKind.SharedAccessSignature => ServerSas(MsSql.Number(SasDays, 365)),
            UrlCredentialKind.S3AccessKey => AccessKey.Trim().Length == 0 ? string.Empty : $"{AccessKey.Trim()}:{SecretKey}",
            _ => "-",
        };
        return secret.Length == 0 ? [] : BackupUrls.Credential(CredentialKind, ContainerUrl, secret);
    }

    /// <summary>Makes SQL Server's credential for the chosen container (the dialog shows the statements and asks first).</summary>
    [RelayCommand]
    public async Task CreateCredential()
    {
        var statements = CredentialStatements();
        if (statements.Count == 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return;
        }

        await RunStatements!(statements).ConfigureAwait(true);
    }

    public bool IsAzure => Kind == StorageKind.AzureBlob;

    public bool IsS3 => Kind == StorageKind.S3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesKey), nameof(UsesSas), nameof(UsesAccount), nameof(NeedsSasDays))]
    public partial StorageAuth Auth { get; set; }

    public bool UsesKey => IsAzure && Auth == StorageAuth.AccountKey;

    public bool UsesSas => IsAzure && Auth == StorageAuth.SharedAccessSignature;

    public bool UsesAccount => IsAzure && Auth == StorageAuth.MicrosoftAccount;

    [ObservableProperty]
    public partial string Account { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Suffix { get; set; } = "core.windows.net";

    [ObservableProperty]
    public partial string AccountKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Sas { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Endpoint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Region { get; set; } = "us-east-1";

    [ObservableProperty]
    public partial string AccessKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SecretKey { get; set; } = string.Empty;

    /// <summary>The Microsoft account and directory, for storage accounts found through Azure Resource Manager.</summary>
    public AzureScopeViewModel Scope => _scope ??= new AzureScopeViewModel(_services.Azure);

    private AzureScopeViewModel? _scope;

    private bool _connecting;

    public ObservableCollection<AzureSubscription> Subscriptions { get; } = [];

    [ObservableProperty]
    public partial AzureSubscription? Subscription { get; set; }

    public ObservableCollection<AzureStorageAccount> StorageAccounts { get; } = [];

    [ObservableProperty]
    public partial AzureStorageAccount? StorageAccount { get; set; }

    public ObservableCollection<string> Containers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasContainer))]
    public partial string? Container { get; set; }

    public bool HasContainer => !string.IsNullOrEmpty(Container);

    public ObservableCollection<StorageItemRow> Items { get; } = [];

    [ObservableProperty]
    public partial StorageItemRow? SelectedItem { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>The store answered: its containers are listed.</summary>
    [ObservableProperty]
    public partial bool IsConnected { get; private set; }

    /// <summary>Asks for a text (title, suggested text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Raised when the blobs ticked change (dialogs fill their file lists from them).</summary>
    public event EventHandler? CheckedChanged;

    /// <summary>Raised when another container is chosen.</summary>
    public event EventHandler? ContainerChanged;

    /// <summary>Where the store is and how DUDE signs in to it, as typed (or found through the Microsoft account).</summary>
    public StorageEndpoint Store => new()
    {
        Kind = Kind,
        Account = Account.Trim(),
        Suffix = Suffix.Trim(),
        AccountKey = Auth == StorageAuth.SharedAccessSignature ? string.Empty : AccountKey.Trim(),
        Sas = Auth == StorageAuth.SharedAccessSignature ? Sas.Trim() : string.Empty,
        Endpoint = Endpoint.Trim(),
        Region = Region.Trim(),
        AccessKey = AccessKey.Trim(),
        SecretKey = SecretKey,
    };

    public ObjectStorage Client() => new(_services.CloudHandler, Store);

    /// <summary>The ticked blobs as SQL Server names them (https://… or s3://…).</summary>
    public IReadOnlyList<string> CheckedUrls => Container is { } container ? [.. Items.Where(i => i.IsChecked).Select(i => Store.ObjectUrl(container, i.Name))] : [];

    /// <summary>The chosen container as SQL Server names it (empty when none is chosen).</summary>
    public string ContainerUrl => Container is { Length: > 0 } container ? Store.ContainerUrl(container) : string.Empty;

    /// <summary>
    /// A shared access signature of the chosen container for SQL Server's credential: the one typed, or one signed with
    /// the account key, valid for <paramref name="days"/> days.
    /// </summary>
    public string ServerSas(int days)
    {
        if (Auth == StorageAuth.SharedAccessSignature)
        {
            return Store.SasQuery;
        }

        var now = DateTimeOffset.UtcNow;
        return AccountKey.Trim().Length == 0 || Container is not { Length: > 0 } container ? string.Empty
            : ObjectStorage.ContainerSas(Account.Trim(), AccountKey.Trim(), container, now.AddMinutes(-15), now.AddDays(days));
    }

    partial void OnSubscriptionChanged(AzureSubscription? value)
    {
        if (value is not null)
        {
            _ = Work(async () =>
            {
                StorageAccounts.Clear();
                foreach (var account in await Scope.Arm().StorageAccountsAsync(value.Id).ConfigureAwait(true))
                {
                    StorageAccounts.Add(account);
                }

                StorageAccount = StorageAccounts.FirstOrDefault();
            });
        }
    }

    partial void OnStorageAccountChanged(AzureStorageAccount? value)
    {
        if (value is not null)
        {
            Account = value.Name;
            Suffix = value.Suffix;
            AccountKey = string.Empty; // read with the account's rights on Connect
        }
    }

    partial void OnContainerChanged(string? value)
    {
        Items.Clear();
        ContainerChanged?.Invoke(this, EventArgs.Empty);
        if (IsConnected && !_connecting && value is { Length: > 0 })
        {
            _ = Work(LoadItemsAsync);
        }
    }

    /// <summary>Lists the subscriptions the Microsoft account sees.</summary>
    [RelayCommand]
    public Task LoadSubscriptions() => Work(async () =>
    {
        Subscriptions.Clear();
        foreach (var subscription in await Scope.Arm().SubscriptionsAsync().ConfigureAwait(true))
        {
            Subscriptions.Add(subscription);
        }

        Subscription = Subscriptions.FirstOrDefault();
    });

    /// <summary>Connects and lists the containers (a container SAS cannot list them: the container is then typed).</summary>
    [RelayCommand]
    public Task Connect() => Work(async () =>
    {
        IsConnected = false;
        if (UsesAccount && StorageAccount is { } account && AccountKey.Length == 0)
        {
            AccountKey = await Scope.Arm().StorageKeyAsync(account).ConfigureAwait(true);
        }

        var wanted = Container;
        Containers.Clear();
        try
        {
            foreach (var name in await Client().ContainersAsync().ConfigureAwait(true))
            {
                Containers.Add(name);
            }
        }
        catch (CloudServiceException) when (UsesSas && wanted is { Length: > 0 })
        {
            Containers.Add(wanted); // a container SAS: its own container only
        }

        IsConnected = true;
        await ChooseAsync(wanted is not null && Containers.Contains(wanted) ? wanted : Containers.FirstOrDefault()).ConfigureAwait(true);

        Done(Loc.Instance.Format("Storage.Connected", Containers.Count));
    });

    /// <summary>Makes a container and chooses it.</summary>
    [RelayCommand]
    public async Task NewContainer()
    {
        if (AskText is null || await AskText(Loc.Instance["Storage.NewContainer"], "backups").ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        await Work(async () =>
        {
            await Client().CreateContainerAsync(name.Trim()).ConfigureAwait(true);
            Containers.Add(name.Trim());
            await ChooseAsync(name.Trim()).ConfigureAwait(true);
            Done(Loc.Instance.Format("Storage.Created", name.Trim()));
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    public Task RefreshItems() => Work(LoadItemsAsync);

    /// <summary>Chooses a container and lists its blobs within the work under way.</summary>
    private async Task ChooseAsync(string? container)
    {
        _connecting = true;
        try
        {
            Container = container;
        }
        finally
        {
            _connecting = false;
        }

        if (container is not null)
        {
            await LoadItemsAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadItemsAsync()
    {
        Items.Clear();
        foreach (var item in await Client().ItemsAsync(Container!).ConfigureAwait(true))
        {
            var row = new StorageItemRow(item);
            row.PropertyChanged += (_, _) => CheckedChanged?.Invoke(this, EventArgs.Empty);
            Items.Add(row);
        }

        Done(Loc.Instance.Format("Storage.Items", Items.Count, Container!));
    }

    /// <summary>Shows what a dialog did with the store in the browser's status line.</summary>
    public void Report(string status) => Done(status);

    private void Done(string status)
    {
        Status = status;
        StatusIsError = false;
    }

    /// <summary>Runs work against the store, reporting a refusal in the status line; true when it worked.</summary>
    internal async Task<bool> Work(Func<Task> work)
    {
        IsBusy = true;
        try
        {
            await work().ConfigureAwait(true);
            return true;
        }
        catch (Exception e) when (e is CloudServiceException or HttpRequestException or FormatException or UriFormatException or System.Xml.XmlException)
        {
            Status = e.Message;
            StatusIsError = true;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
