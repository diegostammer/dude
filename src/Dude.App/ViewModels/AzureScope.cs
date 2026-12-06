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
        foreach (var account in azure.All.Where(a => a.Kind == AccountKind.Microsoft))
        {
            Accounts.Add(account);
        }

        var active = azure.Settings.Active(AccountKind.Microsoft)?.Id;
        Account = Accounts.FirstOrDefault(a => a.Id == active);
    }

    /// <summary>The linked Microsoft accounts.</summary>
    public ObservableCollection<LinkedAccount> Accounts { get; } = [];

    /// <summary>The directories of the account chosen (its home directory when it lists none).</summary>
    public ObservableCollection<AzureTenant> Tenants { get; } = [];

    [ObservableProperty]
    public partial LinkedAccount? Account { get; set; }

    [ObservableProperty]
    public partial AzureTenant? Tenant { get; set; }

    /// <summary>No Microsoft account is linked: the dialogs say where to link one.</summary>
    public bool NoAccounts => Accounts.Count == 0;

    /// <summary>The directory chosen (set whenever an account is).</summary>
    public string TenantId => Tenant!.Id;

    /// <summary>The cloud of the account chosen.</summary>
    public AzureCloud Cloud => _azure.CloudOf(Account!);

    partial void OnAccountChanged(LinkedAccount? value)
    {
        Tenants.Clear();
        foreach (var tenant in value!.Tenants.DefaultIfEmpty(new AzureTenant(value.HomeTenantId, value.HomeTenantId)))
        {
            Tenants.Add(tenant);
        }

        var preferred = value.TenantOr(null);
        Tenant = Tenants.OrderByDescending(t => t.Id == preferred).First();
    }

    /// <summary>Chooses an account and, when it has it, a directory.</summary>
    public void Choose(LinkedAccount account, string? tenant)
    {
        Account = Accounts.First(a => a.Id == account.Id);
        Tenant = Tenants.OrderByDescending(t => t.Id == tenant).First();
    }

    /// <summary>Resource Manager as the account in the directory chosen.</summary>
    public ArmClient Arm() => _azure.Arm(Account ?? throw new CloudServiceException(Localization.Loc.Instance["Azure.NoAccount"]), TenantId);

    /// <summary>Fabric as the account (null where the cloud has no Fabric).</summary>
    public FabricClient? Fabric() => _azure.Fabric(Account!, TenantId);

    /// <summary>Power BI as the account (null where the cloud has no Power BI).</summary>
    public PowerBiClient? PowerBi() => _azure.PowerBi(Account!, TenantId);
}
