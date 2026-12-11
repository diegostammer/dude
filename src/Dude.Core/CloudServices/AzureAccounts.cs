using Dude.Core.Secrets;

namespace Dude.Core.CloudServices;

/// <summary>
/// The accounts linked in DUDE (several Microsoft accounts of any cloud, several GitHub accounts) and what they give:
/// tokens for connections, and clients of Azure Resource Manager, Fabric and Power BI for the tenant chosen. The
/// accounts are kept in the settings; their tokens only in the secret store.
/// </summary>
public sealed class AzureAccounts(Func<AccountSettings> settings, Action save, Func<ISecretStore> secrets, IEntraSignIn entra, GitHubSignIn github, HttpMessageHandler handler)
{
    /// <summary>Waits between polls of long-running operations (tests wait no time).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public AccountSettings Settings => settings();

    public IReadOnlyList<LinkedAccount> All => Settings.Accounts;

    /// <summary>The built-in and registered clouds.</summary>
    public IReadOnlyList<AzureCloud> Clouds => AzureCloud.All(Settings.Clouds);

    /// <summary>The cloud of a Microsoft account (with DUDE's client id where the cloud names none).</summary>
    public AzureCloud CloudOf(LinkedAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return CloudNamed(account.Cloud);
    }

    public AzureCloud CloudNamed(string? name) => AzureCloud.Find(Settings.Clouds, name, Settings.EntraClientId);

    public LinkedAccount? Find(Guid id) => All.FirstOrDefault(a => a.Id == id);

    /// <summary>Signs a Microsoft account of <paramref name="cloud"/> in, lists its directories and links it.</summary>
    public async Task<LinkedAccount> AddMicrosoftAsync(string cloud, SignInMethod method, Func<string, CancellationToken, Task> showCode, CancellationToken cancellationToken = default)
    {
        var target = CloudNamed(cloud);
        var token = await entra.SignInAsync(target, method, target.ManagementScope, showCode, cancellationToken).ConfigureAwait(false);
        var account = Settings.Accounts.FirstOrDefault(a => a.Kind == AccountKind.Microsoft && a.Cloud == target.Name && a.HomeAccountId == token.HomeAccountId)
            ?? new LinkedAccount { Kind = AccountKind.Microsoft, Cloud = target.Name };
        account = account with
        {
            UserName = token.UserName,
            HomeAccountId = token.HomeAccountId,
            HomeTenantId = token.TenantId,
            RefreshedAt = DateTimeOffset.UtcNow,
        };
        var tenants = await new ArmClient(Rest(target.ResourceManager, "Azure Resource Manager", _ => Task.FromResult(token.AccessToken))).TenantsAsync(cancellationToken).ConfigureAwait(false);
        return Keep(account with { Tenants = [.. tenants] }, AccountKind.Microsoft);
    }

    /// <summary>Signs a GitHub account in with the device flow and links it.</summary>
    public async Task<LinkedAccount> AddGitHubAsync(string host, Func<string, CancellationToken, Task> showCode, CancellationToken cancellationToken = default)
    {
        var where = string.IsNullOrWhiteSpace(host) ? GitHubSignIn.PublicHost : host.Trim();
        var (token, login) = await github.SignInAsync(where, Settings.GitHubClientId, showCode, cancellationToken).ConfigureAwait(false);
        var account = (Settings.Accounts.FirstOrDefault(a => a.Kind == AccountKind.GitHub && a.GitHubHost == where && a.UserName == login)
            ?? new LinkedAccount { Kind = AccountKind.GitHub, GitHubHost = where, UserName = login }) with
        { RefreshedAt = DateTimeOffset.UtcNow };
        secrets().Set(account.SecretKey, token);
        return Keep(account, AccountKind.GitHub);
    }

    /// <summary>Checks an account still signs in (a fresh token) and, for Microsoft accounts, lists its directories again.</summary>
    public async Task<LinkedAccount> RefreshAsync(LinkedAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Kind == AccountKind.GitHub)
        {
            var token = secrets().Get(account.SecretKey) ?? throw new CloudServiceException($"{account.UserName}: no GitHub token is saved; sign in again.");
            var login = await github.LoginAsync(account.GitHubHost, token, cancellationToken).ConfigureAwait(false);
            return Keep(account with { UserName = login, RefreshedAt = DateTimeOffset.UtcNow }, null);
        }

        var tenants = await Arm(account, account.HomeTenantId).TenantsAsync(cancellationToken).ConfigureAwait(false);
        return Keep(account with { Tenants = [.. tenants], RefreshedAt = DateTimeOffset.UtcNow }, null);
    }

    /// <summary>Unlinks an account and forgets its tokens.</summary>
    public async Task RemoveAsync(LinkedAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Kind == AccountKind.Microsoft)
        {
            await entra.SignOutAsync(CloudOf(account), account.HomeAccountId, cancellationToken).ConfigureAwait(false);
        }

        secrets().Delete(account.SecretKey);
        Settings.Accounts.RemoveAll(a => a.Id == account.Id);
        save();
    }

    /// <summary>Makes the account the one Azure dialogs (or GitHub features) start with.</summary>
    public void SetActive(LinkedAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Kind == AccountKind.Microsoft)
        {
            Settings.ActiveMicrosoftAccount = account.Id;
        }
        else
        {
            Settings.ActiveGitHubAccount = account.Id;
        }

        save();
    }

    /// <summary>Changes the directory an account uses by default.</summary>
    public LinkedAccount SetDefaultTenant(LinkedAccount account, string? tenant)
    {
        ArgumentNullException.ThrowIfNull(account);
        return Keep(account with { DefaultTenantId = tenant }, null);
    }

    /// <summary>A token of a Microsoft account for <paramref name="scope"/> in <paramref name="tenant"/> (its default one when null).</summary>
    public async Task<string> TokenAsync(LinkedAccount account, string? tenant, string scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Kind != AccountKind.Microsoft)
        {
            throw new CloudServiceException($"{account.UserName} is a GitHub account: it cannot sign in to Azure.");
        }

        return (await entra.TokenAsync(CloudOf(account), account.HomeAccountId, account.TenantOr(tenant), scope, cancellationToken).ConfigureAwait(false)).AccessToken;
    }

    /// <summary>
    /// A token for a database connection: the linked account <paramref name="accountId"/> signs in to the server of
    /// <paramref name="driverId"/> (Azure SQL's scope for SQL Server, the open-source databases' scope otherwise).
    /// </summary>
    public Task<string> DatabaseTokenAsync(Guid accountId, string? tenant, string driverId, CancellationToken cancellationToken = default)
    {
        var account = Find(accountId) ?? throw new CloudServiceException("The Microsoft account of this data source is not linked any more: choose another (Accounts).");
        var cloud = CloudOf(account);
        return TokenAsync(account, tenant, driverId == "sqlserver" ? cloud.SqlScope : cloud.OssrdbmsScope, cancellationToken);
    }

    /// <summary>The GitHub token of a GitHub account (null when none is saved).</summary>
    public string? GitHubToken(LinkedAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return secrets().Get(account.SecretKey);
    }

    /// <summary>Azure Resource Manager as <paramref name="account"/> in <paramref name="tenant"/>.</summary>
    public ArmClient Arm(LinkedAccount account, string? tenant)
    {
        var cloud = CloudOf(account);
        return new ArmClient(Rest(cloud.ResourceManager, "Azure Resource Manager", ct => TokenAsync(account, tenant, cloud.ManagementScope, ct)));
    }

    /// <summary>The Fabric REST API as <paramref name="account"/> (null where the cloud has no Fabric).</summary>
    public FabricClient? Fabric(LinkedAccount account, string? tenant)
    {
        var cloud = CloudOf(account);
        return cloud.Fabric.Length == 0 ? null : new FabricClient(Rest(cloud.Fabric, "Microsoft Fabric", ct => TokenAsync(account, tenant, cloud.FabricScope, ct)));
    }

    /// <summary>The Power BI REST API as <paramref name="account"/> (null where the cloud has no Power BI).</summary>
    public PowerBiClient? PowerBi(LinkedAccount account, string? tenant)
    {
        var cloud = CloudOf(account);
        return cloud.PowerBi.Length == 0 ? null : new PowerBiClient(Rest(cloud.PowerBi, "Power BI", ct => TokenAsync(account, tenant, cloud.PowerBiScope, ct)));
    }

    /// <summary>Registers (or replaces) a user's cloud; problems are field names, empty when it was saved.</summary>
    public IReadOnlyList<string> SaveCloud(AzureCloud cloud)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        var problems = cloud.Problems();
        if (AzureCloud.BuiltIns.Any(b => b.Name == cloud.Name.Trim()))
        {
            problems = [.. problems, nameof(AzureCloud.Name)];
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        Settings.Clouds.RemoveAll(c => c.Name == cloud.Name.Trim());
        Settings.Clouds.Add(cloud with { Name = cloud.Name.Trim(), SqlSuffix = cloud.SqlSuffix.Trim(), OpenSourceSuffix = cloud.OpenSourceSuffix.Trim(), BuiltIn = false });
        save();
        return [];
    }

    /// <summary>Removes a user's cloud (its accounts stay linked and fall back to the public cloud's endpoints).</summary>
    public void RemoveCloud(string name)
    {
        Settings.Clouds.RemoveAll(c => c.Name == name);
        save();
    }

    private CloudRest Rest(string url, string service, Func<CancellationToken, Task<string>> token) => new(handler, url, service, token) { Delay = Delay };

    private LinkedAccount Keep(LinkedAccount account, AccountKind? activateFirst)
    {
        var index = Settings.Accounts.FindIndex(a => a.Id == account.Id);
        if (index >= 0)
        {
            Settings.Accounts[index] = account;
        }
        else
        {
            Settings.Accounts.Add(account);
        }

        if (activateFirst is { } kind && Settings.Active(kind)!.Id == account.Id)
        {
            SetActive(account);
        }

        save();
        return account;
    }
}
