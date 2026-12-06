using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.CloudServices;

namespace Dude.App.ViewModels;

/// <summary>A linked account in the Accounts panel: who it is, where, and the directory it uses by default.</summary>
public sealed partial class LinkedAccountItem : ObservableObject
{
    private readonly Action<LinkedAccountItem, AzureTenant?> _tenantChosen;
    private bool _loading;

    public LinkedAccountItem(LinkedAccount account, bool active, Action<LinkedAccountItem, AzureTenant?> tenantChosen)
    {
        _tenantChosen = tenantChosen;
        Account = account;
        IsActive = active;
        _loading = true;
        DefaultTenant = account.Tenants.FirstOrDefault(t => t.Id == account.TenantOr(null));
        _loading = false;
    }

    public LinkedAccount Account { get; set; }

    public string Title => Account.UserName;

    /// <summary>The cloud (or GitHub host), the directories, and when the account last signed in.</summary>
    public string Detail => Account.Kind == AccountKind.GitHub
        ? Account.GitHubHost
        : Loc.Instance.Format("Accounts.Detail", Account.Cloud, Account.Tenants.Count);

    public IReadOnlyList<AzureTenant> Tenants => Account.Tenants;

    public bool IsMicrosoft => Account.Kind == AccountKind.Microsoft;

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial AzureTenant? DefaultTenant { get; set; }

    partial void OnDefaultTenantChanged(AzureTenant? value)
    {
        if (!_loading)
        {
            _tenantChosen(this, value);
        }
    }
}

/// <summary>A cloud in the Accounts panel's list (the built-in ones cannot be changed).</summary>
public sealed record CloudItem(AzureCloud Cloud)
{
    public string Title => Cloud.BuiltIn ? Cloud.Name : $"{Cloud.Name} ({Loc.Instance["Accounts.Custom"]})";

    public override string ToString() => Title;
}

/// <summary>
/// Accounts: the Microsoft accounts (any registered cloud) and GitHub accounts linked in DUDE, which one of each is in
/// use, signing in (browser or device code), refreshing and removing them; the registered clouds and their endpoints;
/// and the Entra ID and GitHub applications DUDE signs in as.
/// </summary>
public sealed partial class AccountsViewModel : DudeDocument
{
    public const string KindName = "accounts";

    private readonly AppServices _services;

    public AccountsViewModel(AppServices services)
        : base(KindName, KindName, Loc.Instance["Accounts.Title"], "Accounts.Title")
    {
        _services = services;
        Methods = [.. Enum.GetValues<SignInMethod>().Select(m => new Option<SignInMethod>(m, Loc.Instance["Accounts.Method." + m]))];
        Method = Methods[0];
        EntraClientId = Azure.Settings.EntraClientId;
        GitHubClientId = Azure.Settings.GitHubClientId;
        Reload();
        NewCloud();
    }

    public override string? TabIcon => "Cloud";

    private AzureAccounts Azure => _services.Azure;

    public ObservableCollection<LinkedAccountItem> MicrosoftAccounts { get; } = [];

    public ObservableCollection<LinkedAccountItem> GitHubAccounts { get; } = [];

    public bool NoMicrosoftAccounts => MicrosoftAccounts.Count == 0;

    public bool NoGitHubAccounts => GitHubAccounts.Count == 0;

    /// <summary>Asks a yes/no question (title, message); set by the main window.</summary>
    public Func<string, string, Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    // ---- Signing in -------------------------------------------------------------------------------

    public ObservableCollection<CloudItem> Clouds { get; } = [];

    [ObservableProperty]
    public partial CloudItem? SignInCloud { get; set; }

    public IReadOnlyList<Option<SignInMethod>> Methods { get; }

    [ObservableProperty]
    public partial Option<SignInMethod> Method { get; set; }

    [ObservableProperty]
    public partial string GitHubHost { get; set; } = Core.CloudServices.GitHubSignIn.PublicHost;

    /// <summary>The code (and page) to enter it on, while a device-code sign-in waits.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCode))]
    public partial string? Code { get; set; }

    public bool HasCode => Code is { Length: > 0 };

    /// <summary>A sign-in waits for the browser or the code.</summary>
    [ObservableProperty]
    public partial bool IsSigningIn { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    private CancellationTokenSource? _signIn;

    [RelayCommand]
    public Task SignInMicrosoft() => SignInAsync(token => Azure.AddMicrosoftAsync(SignInCloud!.Cloud.Name, Method.Value, ShowCodeAsync, token));

    [RelayCommand]
    public Task SignInGitHub() => SignInAsync(token => Azure.AddGitHubAsync(GitHubHost, ShowCodeAsync, token));

    /// <summary>Stops a sign-in that waits for the browser or the code.</summary>
    [RelayCommand]
    public void CancelSignIn() => _signIn?.Cancel();

    private Task ShowCodeAsync(string text, CancellationToken cancellationToken)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() => Code = text);
        return Task.CompletedTask;
    }

    private async Task SignInAsync(Func<CancellationToken, Task<LinkedAccount>> signIn)
    {
        using var cancel = _signIn = new CancellationTokenSource();
        IsBusy = IsSigningIn = true;
        Say(Loc.Instance["Accounts.SigningIn"]);
        try
        {
            var account = await signIn(cancel.Token).ConfigureAwait(true);
            Reload();
            Say(Loc.Instance.Format("Accounts.SignedIn", account));
        }
        catch (OperationCanceledException)
        {
            Say(Loc.Instance["Accounts.SignInCancelled"], true);
        }
        catch (CloudServiceException e)
        {
            Say(e.Message, true);
        }
        finally
        {
            _signIn = null;
            Code = null;
            IsBusy = IsSigningIn = false;
        }
    }

    // ---- Managing accounts --------------------------------------------------------------------------

    /// <summary>Makes the account the one Azure dialogs (or GitHub features) start with.</summary>
    [RelayCommand]
    public void UseAccount(LinkedAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Azure.SetActive(item.Account);
        Reload();
    }

    /// <summary>Signs the account in again quietly (and lists its directories again).</summary>
    [RelayCommand]
    public async Task RefreshAccount(LinkedAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        IsBusy = true;
        try
        {
            var account = await Azure.RefreshAsync(item.Account).ConfigureAwait(true);
            Reload();
            Say(Loc.Instance.Format("Accounts.Refreshed", account));
        }
        catch (CloudServiceException e)
        {
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task RemoveAccount(LinkedAccountItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!await Confirm(Loc.Instance["Accounts.Remove"], Loc.Instance.Format("Accounts.RemoveConfirm", item.Account)).ConfigureAwait(true))
        {
            return;
        }

        await Azure.RemoveAsync(item.Account).ConfigureAwait(true);
        Reload();
        Say(Loc.Instance.Format("Accounts.Removed", item.Account));
    }

    private void TenantChosen(LinkedAccountItem item, AzureTenant? tenant) => item.Account = Azure.SetDefaultTenant(item.Account, tenant?.Id);

    private void Reload()
    {
        MicrosoftAccounts.Clear();
        GitHubAccounts.Clear();
        var activeMicrosoft = Azure.Settings.Active(AccountKind.Microsoft)?.Id;
        var activeGitHub = Azure.Settings.Active(AccountKind.GitHub)?.Id;
        foreach (var account in Azure.All)
        {
            var microsoft = account.Kind == AccountKind.Microsoft;
            (microsoft ? MicrosoftAccounts : GitHubAccounts).Add(new LinkedAccountItem(account, account.Id == (microsoft ? activeMicrosoft : activeGitHub), TenantChosen));
        }

        OnPropertyChanged(nameof(NoMicrosoftAccounts));
        OnPropertyChanged(nameof(NoGitHubAccounts));
        var keep = SignInCloud?.Cloud.Name;
        Clouds.Clear();
        foreach (var cloud in Azure.Clouds)
        {
            Clouds.Add(new CloudItem(cloud));
        }

        SignInCloud = Clouds.FirstOrDefault(c => c.Cloud.Name == keep) ?? Clouds[0];
        EditedCloud = Clouds.FirstOrDefault(c => c.Cloud.Name == EditedCloud?.Cloud.Name);
    }

    // ---- Clouds and applications ------------------------------------------------------------------

    /// <summary>The cloud shown in the form (null: a new one).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditCloud), nameof(CanRemoveCloud))]
    public partial CloudItem? EditedCloud { get; set; }

    public bool CanEditCloud => EditedCloud is not { Cloud.BuiltIn: true };

    public bool CanRemoveCloud => EditedCloud is { Cloud.BuiltIn: false };

    [ObservableProperty] public partial string CloudName { get; set; } = string.Empty;
    [ObservableProperty] public partial string Authority { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResourceManager { get; set; } = string.Empty;
    [ObservableProperty] public partial string GraphUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string FabricUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string PowerBiUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string PortalUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string FabricPortalUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string SqlSuffix { get; set; } = string.Empty;
    [ObservableProperty] public partial string OpenSourceSuffix { get; set; } = string.Empty;
    [ObservableProperty] public partial string CloudClientId { get; set; } = string.Empty;
    [ObservableProperty] public partial string EntraClientId { get; set; }
    [ObservableProperty] public partial string GitHubClientId { get; set; }

    partial void OnEditedCloudChanged(CloudItem? value)
    {
        if (value is null)
        {
            return;
        }

        var cloud = value.Cloud;
        CloudName = cloud.Name;
        Authority = cloud.Authority;
        ResourceManager = cloud.ResourceManager;
        GraphUrl = cloud.Graph;
        FabricUrl = cloud.Fabric;
        PowerBiUrl = cloud.PowerBi;
        PortalUrl = cloud.Portal;
        FabricPortalUrl = cloud.FabricPortal;
        SqlSuffix = cloud.SqlSuffix;
        OpenSourceSuffix = cloud.OpenSourceSuffix;
        CloudClientId = cloud.ClientId;
    }

    /// <summary>Clears the form for a new cloud.</summary>
    [RelayCommand]
    public void NewCloud()
    {
        EditedCloud = null;
        CloudName = Authority = ResourceManager = GraphUrl = FabricUrl = PowerBiUrl = PortalUrl = FabricPortalUrl = CloudClientId = string.Empty;
        SqlSuffix = "database.windows.net";
        OpenSourceSuffix = "database.azure.com";
    }

    [RelayCommand]
    public void SaveCloud()
    {
        var cloud = new AzureCloud
        {
            Name = CloudName,
            Authority = Authority.Trim(),
            ResourceManager = ResourceManager.Trim(),
            Graph = GraphUrl.Trim(),
            Fabric = FabricUrl.Trim(),
            PowerBi = PowerBiUrl.Trim(),
            Portal = PortalUrl.Trim(),
            FabricPortal = FabricPortalUrl.Trim(),
            SqlSuffix = SqlSuffix,
            OpenSourceSuffix = OpenSourceSuffix,
            ClientId = CloudClientId.Trim(),
        };
        var problems = Azure.SaveCloud(cloud);
        if (problems.Count > 0)
        {
            Say(Loc.Instance.Format("Accounts.CloudProblems", string.Join(", ", problems.Select(p => Loc.Instance["Accounts.Field." + p]))), true);
            return;
        }

        EditedCloud = new CloudItem(cloud with { Name = cloud.Name.Trim() });
        Reload();
        Say(Loc.Instance.Format("Accounts.CloudSaved", cloud.Name.Trim()));
    }

    [RelayCommand]
    public void RemoveCloud()
    {
        var name = EditedCloud!.Cloud.Name;
        Azure.RemoveCloud(name);
        NewCloud();
        Reload();
        Say(Loc.Instance.Format("Accounts.CloudRemoved", name));
    }

    /// <summary>Keeps the client ids of the Entra ID and GitHub applications DUDE signs in as.</summary>
    [RelayCommand]
    public void SaveApplications()
    {
        Azure.Settings.EntraClientId = EntraClientId.Trim();
        Azure.Settings.GitHubClientId = GitHubClientId.Trim();
        _services.Settings.Save();
        Say(Loc.Instance["Accounts.ApplicationsSaved"]);
    }

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }
}
