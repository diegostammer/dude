using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Dude.Core.CloudServices;

namespace Dude.App.ViewModels;

/// <summary>
/// The Microsoft account and directory (tenant) an Azure dialog works in: every dialog that touches Azure resources
/// shows the same two pickers, starting with the active account and its default directory.
/// </summary>
public sealed partial class AzureScopeViewModel : ObservableObject
{
    private readonly AzureAccounts _azure;

    public AzureScopeViewModel(AzureAccounts azure)
    {
        _azure = azure;
        Reload();
    }

    public ObservableCollection<LinkedAccount> Accounts { get; } = [];

    public ObservableCollection<AzureTenant> Tenants { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccount))]
    public partial LinkedAccount? Account { get; set; }

    [ObservableProperty]
    public partial AzureTenant? Tenant { get; set; }

    public bool HasAccount => Account is not null;

    public bool NoAccounts => Accounts.Count == 0;

    /// <summary>The directory chosen (null: the account's default).</summary>
    public string? TenantId => Tenant?.Id;

    /// <summary>The cloud of the account chosen.</summary>
    public AzureCloud Cloud => _azure.CloudOf(Account!);

    /// <summary>Raised when the account or the directory changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Lists the Microsoft accounts again, keeping the one chosen when it is still linked.</summary>
    public void Reload()
    {
        var keep = Account?.Id;
        Accounts.Clear();
        foreach (var account in _azure.All.Where(a => a.Kind == AccountKind.Microsoft))
        {
            Accounts.Add(account);
        }

        Account = Accounts.FirstOrDefault(a => a.Id == keep) ?? Accounts.FirstOrDefault(a => a.Id == _azure.Settings.Active(AccountKind.Microsoft)?.Id);
        OnPropertyChanged(nameof(NoAccounts));
    }

    partial void OnAccountChanged(LinkedAccount? value)
    {
        Tenants.Clear();
        foreach (var tenant in value?.Tenants ?? [])
        {
            Tenants.Add(tenant);
        }

        var preferred = value?.TenantOr(null);
        Tenant = Tenants.FirstOrDefault(t => t.Id == preferred) ?? Tenants.FirstOrDefault();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnTenantChanged(AzureTenant? value) => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Azure Resource Manager as the account chosen, in the directory chosen.</summary>
    public ArmClient Arm() => _azure.Arm(Account ?? throw new CloudServiceException(Localization.Loc.Instance["Azure.NoAccount"]), TenantId);

    public FabricClient? Fabric() => _azure.Fabric(Account!, TenantId);

    public PowerBiClient? PowerBi() => _azure.PowerBi(Account!, TenantId);
}
