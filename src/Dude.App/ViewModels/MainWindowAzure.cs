using Avalonia.Threading;
using Dude.App.Localization;
using Dude.Core.CloudServices;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>The main window's side of Azure, Fabric and the deployment wizards: their tabs, and the firewall question.</summary>
public sealed partial class MainWindowViewModel
{
    private void WireAzure()
    {
        Creators[AccountsViewModel.KindName] = _ => Accounts();
        Creators[AzureExplorerViewModel.KindName] = _ => AzureExplorer();
        Creators[DeploymentViewModel.KindName] = _ => Deployment();
        Creators[DeployToAzureViewModel.KindName] = _ => new DeployToAzureViewModel(_services);
        Creators[AzureStorageViewModel.KindName] = _ => AzureStorage();
        Creators[ManagedInstanceLinkViewModel.KindName] = _ => new ManagedInstanceLinkViewModel(_services);
        Creators[FirewallRuleViewModel.KindName] = _ => null; // a question about one connection, nothing to reopen
        _services.FirewallPrompt ??= AskFirewallAsync;
        Factory.DocumentClosed += (_, document) => (document as FirewallRuleViewModel)?.Abandon();
    }

    private AccountsViewModel Accounts() => new(_services) { Confirm = Confirm.AskAsync };

    private AzureExplorerViewModel AzureExplorer() => new(_services)
    {
        OpenSource = source => OpenConsole(source),
        OpenFirewall = (server, account, tenant) => OpenFirewallRule(server, account, tenant),
        OpenLink = (instance, account, tenant) => OpenManagedInstanceLink().Choose(instance, account, tenant),
        OpenDeploy = () => OpenDeployment(),
        OpenAccounts = () => OpenAccounts(),
        Confirm = Confirm.AskAsync,
        AskText = (title, text) => Prompt.AskAsync(title, text),
    };

    private DeploymentViewModel Deployment() => new(_services) { OpenSource = source => OpenConsole(source), Confirm = Confirm.AskAsync };

    /// <summary>Opens (or brings forward) Accounts.</summary>
    public AccountsViewModel OpenAccounts() => (AccountsViewModel)Factory.OpenDocument(Accounts());

    /// <summary>Opens (or brings forward) the Azure explorer.</summary>
    public AzureExplorerViewModel OpenAzureExplorer() => (AzureExplorerViewModel)Factory.OpenDocument(AzureExplorer());

    /// <summary>Opens (or brings forward) the deployment wizard.</summary>
    public DeploymentViewModel OpenDeployment() => (DeploymentViewModel)Factory.OpenDocument(Deployment());

    /// <summary>Opens (or brings forward) "Deploy a database to Azure SQL".</summary>
    public DeployToAzureViewModel OpenDeployToAzure() => (DeployToAzureViewModel)Factory.OpenDocument(new DeployToAzureViewModel(_services));

    private AzureStorageViewModel AzureStorage()
    {
        var document = new AzureStorageViewModel(_services) { Dialogs = FileDialogs, Confirm = Confirm.AskAsync };
        document.Storage.AskText = (title, text) => Prompt.AskAsync(title, text);
        return document;
    }

    /// <summary>Opens (or brings forward) "Connect to Azure Storage".</summary>
    public AzureStorageViewModel OpenAzureStorage() => (AzureStorageViewModel)Factory.OpenDocument(AzureStorage());

    /// <summary>Opens (or brings forward) the Managed Instance link wizard.</summary>
    public ManagedInstanceLinkViewModel OpenManagedInstanceLink() => (ManagedInstanceLinkViewModel)Factory.OpenDocument(new ManagedInstanceLinkViewModel(_services));

    /// <summary>Opens the firewall rule dialog for a server of the Azure explorer.</summary>
    public FirewallRuleViewModel OpenFirewallRule(AzureResource server, LinkedAccount account, string? tenant) =>
        (FirewallRuleViewModel)Factory.OpenDocument(new FirewallRuleViewModel(_services, server, account, tenant) { Close = d => Factory.CloseDockable(d) });

    /// <summary>
    /// A cloud server turned a connection away: asks for a firewall rule in a tab of its own (the data source's linked
    /// account preselected) and tells the connection whether to try again.
    /// </summary>
    private async Task<bool> AskFirewallAsync(DataSource source, FirewallBlock block, CancellationToken cancellationToken)
    {
        var rule = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var document = new FirewallRuleViewModel(_services, block.Host, block.ClientIp, retries: true) { Close = d => Factory.CloseDockable(d) };
            if (document.Scope.Accounts.FirstOrDefault(a => a.Id == source.Cloud.AzureAccountId) is { } account)
            {
                document.Scope.Choose(account, source.Cloud.AzureTenantId);
            }

            _services.Notifications.Post(Loc.Instance["Firewall.Notice"], Loc.Instance.Format("Firewall.Blocked", source.Name, block.ClientIp ?? "?"),
                Core.Notifications.NotificationSeverity.Warning, "azure");
            return (FirewallRuleViewModel)Factory.OpenDocument(document);
        });
        await using var registration = cancellationToken.Register(rule.Abandon).ConfigureAwait(false);
        return await rule.Result.ConfigureAwait(false);
    }
}
