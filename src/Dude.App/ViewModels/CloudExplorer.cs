using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;

namespace Dude.App.ViewModels;

/// <summary>A database found in a cloud account; ticked ones become data sources.</summary>
public sealed partial class CloudInstanceItem(DiscoveredDatabase database) : ObservableObject
{
    public DiscoveredDatabase Database => database;

    public string Name => database.Name;

    public string Detail => $"{database.Host}:{database.Port}" + (database.User is { } user ? " · " + user : string.Empty)
        + " · " + Loc.Instance[database.CloudSignIn ? "Cloud.SignsInWithCloud" : "Cloud.SignsInWithPassword"];

    [ObservableProperty] public partial bool IsChecked { get; set; }
}

/// <summary>The databases of one region and service of an account.</summary>
public sealed record CloudGroupItem(string Title, IReadOnlyList<CloudInstanceItem> Instances);

/// <summary>A cloud account in the cloud explorer: how to sign in, where to look, and what was found.</summary>
public sealed partial class CloudAccountItem : ObservableObject
{
    public CloudAccountItem(CloudAccount account, string? awsSecret)
    {
        Account = account;
        Name = account.Name;
        Regions = account.Regions;
        Projects = account.Projects;
        AwsCredentials = AwsCredentialSources.First(a => a.Value == account.SignIn.AwsCredentials);
        AwsProfile = account.SignIn.AwsProfile;
        AwsAccessKeyId = account.SignIn.AwsAccessKeyId;
        AwsSecretAccessKey = awsSecret;
        AwsRoleArn = account.SignIn.AwsRoleArn;
        AzureTenantId = account.SignIn.AzureTenantId;
        AzureBrowser = account.SignIn.AzureBrowser;
        GoogleCredentialsFile = account.SignIn.GoogleCredentialsFile;
    }

    public CloudAccount Account { get; private set; }

    public string ProviderLabel => Loc.Instance["Cloud.Provider." + Account.Provider];

    public bool IsAws => Account.Provider == CloudProvider.Aws;

    public bool IsGoogle => Account.Provider == CloudProvider.Google;

    public bool IsAzure => Account.Provider == CloudProvider.Azure;

    public IReadOnlyList<Option<AwsCredentialSource>> AwsCredentialSources { get; } =
        [.. Enum.GetValues<AwsCredentialSource>().Select(a => new Option<AwsCredentialSource>(a, Loc.Instance["Aws.Credentials." + a]))];

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Regions { get; set; }
    [ObservableProperty] public partial string Projects { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesAwsProfile), nameof(UsesAwsKeys))]
    public partial Option<AwsCredentialSource> AwsCredentials { get; set; }

    public bool UsesAwsProfile => AwsCredentials.Value == AwsCredentialSource.Profile;

    public bool UsesAwsKeys => AwsCredentials.Value == AwsCredentialSource.Keys;

    [ObservableProperty] public partial string? AwsProfile { get; set; }
    [ObservableProperty] public partial string? AwsAccessKeyId { get; set; }
    [ObservableProperty] public partial string? AwsSecretAccessKey { get; set; }
    [ObservableProperty] public partial string? AwsRoleArn { get; set; }
    [ObservableProperty] public partial string? AzureTenantId { get; set; }
    [ObservableProperty] public partial bool AzureBrowser { get; set; }
    [ObservableProperty] public partial string? GoogleCredentialsFile { get; set; }

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial bool StatusIsError { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    /// <summary>What was found, by region and service.</summary>
    public ObservableCollection<CloudGroupItem> Groups { get; } = [];

    /// <summary>The account as the form describes it (and keeps it).</summary>
    public CloudAccount Build() => Account = Account with
    {
        Name = Name.Trim().Length == 0 ? ProviderLabel : Name.Trim(),
        Regions = Regions.Trim(),
        Projects = Projects.Trim(),
        SignIn = new CloudSignIn
        {
            AwsCredentials = AwsCredentials.Value,
            AwsProfile = NetworkSettingsEditor.Blank(AwsProfile),
            AwsAccessKeyId = NetworkSettingsEditor.Blank(AwsAccessKeyId),
            AwsRoleArn = NetworkSettingsEditor.Blank(AwsRoleArn),
            AzureTenantId = NetworkSettingsEditor.Blank(AzureTenantId),
            AzureBrowser = AzureBrowser,
            GoogleCredentialsFile = NetworkSettingsEditor.Blank(GoogleCredentialsFile),
        },
    };
}

/// <summary>
/// The cloud explorer: cloud accounts (AWS, Google Cloud, Azure), the PostgreSQL databases each one has by region and
/// service, and adding the ticked ones as data sources (signing in with the account's identity where the server takes it).
/// </summary>
public sealed partial class CloudExplorerViewModel : DudeDocument
{
    public const string KindName = "cloud-explorer";

    private readonly AppServices _services;

    public CloudExplorerViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Cloud.Title"], "Cloud.Title")
    {
        _services = services;
        foreach (var account in services.Settings.Current.Connectivity.CloudAccounts)
        {
            Accounts.Add(new CloudAccountItem(account, services.Secrets.Get(account.SecretKey)));
        }
    }

    public override string? TabIcon => "Network";

    public ObservableCollection<CloudAccountItem> Accounts { get; } = [];

    public bool NoAccounts => Accounts.Count == 0;

    /// <summary>Asks for a one-time code (an MFA code for a role); null cancels.</summary>
    public Func<string, CancellationToken, Task<string?>> AskCode { get; set; } = (_, _) => Task.FromResult<string?>(null);

    [ObservableProperty] public partial string? Status { get; set; }

    [RelayCommand]
    public void AddAwsAccount() => Add(CloudProvider.Aws);

    [RelayCommand]
    public void AddGoogleAccount() => Add(CloudProvider.Google);

    [RelayCommand]
    public void AddAzureAccount() => Add(CloudProvider.Azure);

    private void Add(CloudProvider provider)
    {
        Accounts.Add(new CloudAccountItem(new CloudAccount { Provider = provider, Name = Loc.Instance["Cloud.Provider." + provider] }, null));
        OnPropertyChanged(nameof(NoAccounts));
    }

    /// <summary>Keeps an account in the settings (its AWS secret key in the secret store).</summary>
    [RelayCommand]
    public void SaveAccount(CloudAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var account = item.Build();
        var accounts = _services.Settings.Current.Connectivity.CloudAccounts;
        accounts.RemoveAll(a => a.Id == account.Id);
        accounts.Add(account);
        _services.Settings.Save();
        NetworkSettingsEditor.Store(_services.Secrets, account.SecretKey, item.UsesAwsKeys ? item.AwsSecretAccessKey : null);
        item.Status = Loc.Instance["Cloud.Saved"];
        item.StatusIsError = false;
    }

    [RelayCommand]
    public void RemoveAccount(CloudAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        _services.Settings.Current.Connectivity.CloudAccounts.RemoveAll(a => a.Id == item.Account.Id);
        _services.Settings.Save();
        _services.Secrets.Delete(item.Account.SecretKey);
        Accounts.Remove(item);
        OnPropertyChanged(nameof(NoAccounts));
    }

    /// <summary>Lists the account's databases (saving the account first).</summary>
    [RelayCommand]
    public async Task Discover(CloudAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        SaveAccount(item);
        item.IsBusy = true;
        item.Status = Loc.Instance["Cloud.Discovering"];
        item.Groups.Clear();
        try
        {
            var found = await new CloudDiscovery(_services.Cloud).DiscoverAsync(item.Account, _services.Secrets.Get, AskCode).ConfigureAwait(true);
            foreach (var group in found.GroupBy(d => $"{d.Region} · {d.Service}").OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                item.Groups.Add(new CloudGroupItem(group.Key, [.. group.OrderBy(d => d.Name, StringComparer.Ordinal).Select(d => new CloudInstanceItem(d))]));
            }

            item.Status = Loc.Instance.Format("Cloud.Found", found.Count);
            item.StatusIsError = false;
        }
        catch (ConnectionException e)
        {
            item.Status = e.Message;
            item.StatusIsError = true;
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    /// <summary>Adds every ticked database as a data source (in the folder Cloud/&lt;account&gt;).</summary>
    [RelayCommand]
    public void AddSelected()
    {
        var chosen = Accounts.SelectMany(a => a.Groups).SelectMany(g => g.Instances).Where(i => i.IsChecked).ToList();
        foreach (var item in chosen)
        {
            _services.DataSources.Save(item.Database.ToDataSource(_services.DataSources.UniqueName(item.Database.Name)));
            item.IsChecked = false;
        }

        Status = Loc.Instance.Format("Cloud.Added", chosen.Count);
    }
}
