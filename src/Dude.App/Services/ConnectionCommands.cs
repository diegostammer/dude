using Avalonia.Threading;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Notifications;

namespace Dude.App.Services;

/// <summary>
/// Commands about saved passwords and shared connection profiles, and the master-password questions of the vault
/// (at start-up, and when a password is first saved under a master password).
/// </summary>
public static class ConnectionCommands
{
    public const string UnlockVault = "connections.unlockVault";
    public const string LockVault = "connections.lockVault";
    public const string ResetVault = "connections.resetVault";
    public const string ForgetSessionPasswords = "connections.forgetSessionPasswords";
    public const string Profiles = "connections.profiles";
    public const string Catalog = "connections.catalog";
    public const string FindInWorkspace = "connections.findInWorkspace";
    public const string ImportFromTool = "connections.importFromTool";
    public const string FindServersId = "connections.findServers";

    public const string CentralServersId = "connections.centralServers";
    public const string TunnelsId = "connections.tunnels";
    public const string Manager = "connections.manager";
    public const string CloudExplorerId = "connections.cloudExplorer";
    public const string AccountsId = "connections.accounts";
    public const string AzureExplorerId = "connections.azureExplorer";
    public const string DeployId = "connections.deploy";
    public const string DeployToAzureId = "connections.deployToAzure";
    public const string ManagedInstanceLinkId = "connections.managedInstanceLink";
    public const string AzureStorageId = "connections.azureStorage";

    /// <summary>Notification group of the password vault.</summary>
    public const string Group = "vault";

    public static void Register(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(active);
        var loc = Loc.Instance;
        void Add(string id, string titleKey, Action<MainWindowViewModel> run, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc["Cat.Connections"], () => run(active())) { Keywords = keywords });

        Add(UnlockVault, "Cmd.UnlockVault", m => _ = UnlockAsync(m), "master password", "secrets", "keychain");
        Add(LockVault, "Cmd.LockVault", m => Lock(m), "master password", "secrets");
        Add(ResetVault, "Cmd.ResetVault", m => _ = ResetAsync(m), "master password", "forgot", "secrets", "delete passwords");
        Add(ForgetSessionPasswords, "Cmd.ForgetSessionPasswords", m => Forget(m), "clear passwords", "until restart");
        Add(Catalog, "Cmd.ConnectionCatalog", m => m.OpenCatalog(), "new connection", "driver", "product", "cloud", "wizard");
        Add(FindInWorkspace, "Cmd.FindDatabases", m => _ = FindInFolderAsync(m), "scan", "docker compose", ".env", "appsettings", "project");
        Add(ImportFromTool, "Cmd.ImportConnections", m => _ = ImportFromToolAsync(m), "pgadmin", "dbeaver", "servers.json", "migrate");
        Add(FindServersId, "Cmd.FindServers", m => _ = FindServersAsync(m), "browse", "network", "sql server browser", "instances", "discover");
        Add(CentralServersId, "Cmd.CentralServers", m => _ = CentralServersAsync(m), "browse", "registered servers", "central management server", "cms", "groups");
        Add(Profiles, "Cmd.ConnectionProfiles", m => m.OpenConnectionProfiles(), "network profile", "credential profile", "ssh", "proxy", "shared");
        Add(TunnelsId, "Cmd.Tunnels", m => m.OpenTunnels(), "ssh", "port forwarding", "tunnel explorer");
        Add(Manager, "Cmd.DataSourcesManager", m => m.OpenDataSourcesManager(), "drivers", "templates", "data sources", "usages");
        Add(CloudExplorerId, "Cmd.CloudExplorer", m => m.OpenCloudExplorer(), "aws", "rds", "aurora", "google cloud sql", "alloydb", "azure", "import", "discover");
        Add(AccountsId, "Cmd.Accounts", m => m.OpenAccounts(), "azure", "microsoft", "entra", "github", "sign in", "tenant", "cloud", "sovereign");
        Add(AzureExplorerId, "Cmd.AzureExplorer", m => m.OpenAzureExplorer(), "azure", "subscription", "fabric", "power bi", "datamart", "synapse", "managed instance", "arc");
        Add(DeployId, "Cmd.Deploy", m => m.OpenDeployment(), "container", "docker", "sql server", "azure sql", "emulator", "virtual machine", "sql edge", "arc");
        Add(DeployToAzureId, "Cmd.DeployToAzure", m => m.OpenDeployToAzure(), "bacpac", "migrate", "azure sql", "export", "import");
        Add(AzureStorageId, "Cmd.AzureStorage", m => m.OpenAzureStorage(), "blob", "storage account", "container", "s3", "minio", "upload", "download", "sas");
        Add(ManagedInstanceLinkId, "Cmd.ManagedInstanceLink", m => m.OpenManagedInstanceLink(), "azure", "managed instance", "availability group", "replicate", "failover");
        services.Vault.MasterPasswordNeeded += (_, _) => Dispatcher.UIThread.Post(() => _ = UnlockAsync(active()));
    }

    /// <summary>Opens the vault at start-up: silently with the OS keychain, else asking for the master password when there are saved passwords.</summary>
    public static async Task StartAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var vault = window.Services.Vault;
        if (vault.TryOpen())
        {
            return;
        }

        if (vault.Problem is { } problem)
        {
            Post(window, problem + " " + Loc.Instance["Vault.ResetHint"], NotificationSeverity.Error);
        }
        else if (vault.Exists)
        {
            await UnlockAsync(window).ConfigureAwait(true);
        }
    }

    /// <summary>Opens the vault, asking for the master password (or a new one, when there is no vault yet) until it is right or the user cancels.</summary>
    public static async Task<bool> UnlockAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var vault = window.Services.Vault;
        if (vault.State == VaultState.Open || vault.TryOpen())
        {
            Post(window, Loc.Instance["Vault.Unlocked"], NotificationSeverity.Success);
            return true;
        }

        if (vault.Asking || !vault.NeedsMasterPassword)
        {
            return false;
        }

        vault.Asking = true;
        try
        {
            var creating = !vault.Exists;
            var title = Loc.Instance[creating ? "Vault.Choose" : "Vault.Enter"];
            while (true)
            {
                var answer = await window.Prompt.AskSecretAsync(title, canSave: false).ConfigureAwait(true);
                if (answer is not { Text.Length: > 0 } given)
                {
                    Post(window, Loc.Instance["Vault.StillLocked"], NotificationSeverity.Warning);
                    return false;
                }

                if (creating)
                {
                    var repeated = await window.Prompt.AskSecretAsync(Loc.Instance["Vault.Repeat"], canSave: false).ConfigureAwait(true);
                    if (repeated is null)
                    {
                        Post(window, Loc.Instance["Vault.StillLocked"], NotificationSeverity.Warning);
                        return false;
                    }

                    if (repeated.Value.Text != given.Text)
                    {
                        title = Loc.Instance["Vault.Mismatch"];
                        continue;
                    }
                }

                if (vault.Unlock(given.Text))
                {
                    Post(window, Loc.Instance["Vault.Unlocked"], NotificationSeverity.Success);
                    return true;
                }

                if (vault.Problem is { } problem)
                {
                    Post(window, problem + " " + Loc.Instance["Vault.ResetHint"], NotificationSeverity.Error);
                    return false;
                }

                title = Loc.Instance["Vault.Wrong"];
            }
        }
        finally
        {
            vault.Asking = false;
        }
    }

    /// <summary>Scans the workspace folder (or a folder the user names) for databases and lists them.</summary>
    public static async Task FindInFolderAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var folder = window.Services.Workspaces.Current?.Directory
            ?? await window.AskPathAsync(Loc.Instance["Cmd.FindDatabases"], null).ConfigureAwait(true);
        if (folder is null)
        {
            return;
        }

        folder = Core.Platform.PathInput.Expand(folder, window.Services.Platform);
        if (!Directory.Exists(folder))
        {
            window.Services.Notifications.Post(Loc.Instance["Cmd.FindDatabases"], Loc.Instance.Format("File.NotFound", folder), NotificationSeverity.Warning, "connections");
            return;
        }

        window.ShowFound(folder, Core.Connections.DatabaseFinder.Scan(folder, window.Services.Drivers));
    }

    /// <summary>How long the drivers listen for servers' answers.</summary>
    internal static TimeSpan DiscoveryWait { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Asks every driver for the servers of its engine on the network (SQL Server's browser service) and lists them, to add as data sources.</summary>
    public static async Task FindServersAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var found = new List<Core.Connections.FoundDatabase>();
        foreach (var driver in window.Services.Drivers.All)
        {
            foreach (var server in await driver.DiscoverAsync(DiscoveryWait).ConfigureAwait(true))
            {
                var source = new Core.Connections.DataSource
                {
                    Name = server.Name,
                    DriverId = driver.Info.Id,
                    Host = server.Host,
                    Port = server.Port,
                    Properties = new(server.Properties, StringComparer.OrdinalIgnoreCase),
                };
                found.Add(new Core.Connections.FoundDatabase(source, $"{driver.Info.Name} · {server.Detail}"));
            }
        }

        window.ShowFound(Loc.Instance["Found.Network"], found); // restored with the session, it is no file: the list comes back empty
    }

    /// <summary>Lists the servers registered in a Central Management Server (a SQL Server data source the user picks), to add as data sources.</summary>
    public static async Task CentralServersAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var centrals = window.Services.DataSources.All.Where(s => s.DriverId == ViewModels.SqlServerTools.DriverId).ToList();
        var pick = await window.Choice.AskAsync(Loc.Instance["Cmd.CentralServers"], Loc.Instance["Cms.PickServer"], [.. centrals.Select(c => c.Name), Loc.Instance["Common.Cancel"]]).ConfigureAwait(true);
        if (pick >= centrals.Count)
        {
            return;
        }

        try
        {
            var (_, servers) = await CentralServers.ReadAsync(window.Services, centrals[pick]).ConfigureAwait(true);
            window.ShowFound(Loc.Instance.Format("Cms.Where", centrals[pick].Name), servers);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            window.Services.Notifications.Post(Loc.Instance["Cmd.CentralServers"], e.Message, NotificationSeverity.Error, Group);
        }
    }

    /// <summary>Reads another tool's connection list (pgAdmin servers.json, DBeaver data-sources.json) and lists its databases.</summary>
    public static async Task ImportFromToolAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (await window.AskPathAsync(Loc.Instance["Cmd.ImportConnections"], null).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        var file = Core.Platform.PathInput.Expand(path, window.Services.Platform);
        window.ShowFound(file, Core.Connections.DatabaseFinder.Read(file, window.Services.Drivers));
    }

    private static void Lock(MainWindowViewModel window)
    {
        window.Services.Vault.Lock();
        Post(window, Loc.Instance["Vault.LockedNow"], NotificationSeverity.Info);
    }

    /// <summary>Deletes every saved password and the vault's key, after asking.</summary>
    public static async Task ResetAsync(MainWindowViewModel window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (await window.Confirm.AskAsync(Loc.Instance["Cmd.ResetVault"], Loc.Instance["Vault.ResetConfirm"]).ConfigureAwait(true))
        {
            window.Services.Vault.Reset();
            Post(window, Loc.Instance["Vault.ResetDone"], NotificationSeverity.Info);
        }
    }

    /// <summary>Forgets the passwords kept until DUDE exits.</summary>
    private static void Forget(MainWindowViewModel window)
    {
        var session = window.Services.SessionSecrets;
        foreach (var key in session.Keys.ToList())
        {
            session.Delete(key);
        }

        Post(window, Loc.Instance["Vault.SessionForgotten"], NotificationSeverity.Info);
    }

    private static void Post(MainWindowViewModel window, string message, NotificationSeverity severity) =>
        window.Services.Notifications.Post(Loc.Instance["Vault.Title"], message, severity, Group);
}
