using Dude.Core.Commands;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Core.Logging;
using Dude.Core.Notifications;
using Dude.Core.Platform;
using Dude.Core.Search;
using Dude.Core.Secrets;
using Dude.Core.Settings;
using Dude.Core.Tasks;
using Dude.Core.Workspaces;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Drivers.SqlServer;
using Microsoft.Extensions.Logging;

namespace Dude.App.Services;

/// <summary>An SSH host key the user trusted on first use, now saved for <paramref name="DataSourceId"/>'s hop.</summary>
public sealed record HostKeyRemembered(Guid DataSourceId, int Hop, string Fingerprint);

/// <summary>Everything the user interface needs, created once at start-up (tests create their own).</summary>
public sealed class AppServices : IDisposable
{
    public AppServices(AppPaths paths, IPlatform platform, string version)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Paths = paths;
        Platform = platform;
        Version = version;
        paths.EnsureCreated();
        Settings = new SettingsStore(paths.SettingsFile, paths.AdminDefaultsFile, paths.AdminPolicyFile);
        Session = new SessionStore(paths.SessionFile);
        StartupMessage = Settings.Load();
        Logs = new DudeLoggerProvider(paths.Logs, Settings.Current.LogLevel);
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        ClientEvents = new ClientEventChannel(LoggerFactory.CreateLogger(ClientEventChannel.Category));
        Notifications = new NotificationCenter(() => Settings.Current.Notifications);
        Workspaces = new WorkspaceManager(Settings);
        Search = new SearchEverywhere([]);
        Search.Add(new CommandSearchProvider(Commands, () => Keymap, () => Settings.Current.PreviewFeatures));
        DataSources = new DataSourceStore(Path.Combine(paths.Config, "data-sources.json"))
        {
            EditingAllowed = () => Settings.Policy.Allows(Restriction.DataSourceEditing),
        };
        DataSources.Link(Settings.Current.Connectivity.SharedFolders);
        ProvisioningProblems = DataSources.LoadProvisioned(paths.ProvisionedDataSources);
        DataSources.Refused += (_, source) => Notifications.Post(
            Localization.Loc.Instance["Policy.Title"],
            source is null ? Localization.Loc.Instance["Policy.DataSourceEditing"] : Localization.Loc.Instance.Format("Policy.Managed", source.Name),
            Core.Notifications.NotificationSeverity.Warning,
            "policy");
        Cloud = new Core.Connections.Cloud.CloudTokens(platform, new ShellCommandRunner(platform))
        {
            AccountToken = (account, tenant, driver, cancellationToken) => Azure.DatabaseTokenAsync(account, tenant, driver, cancellationToken),
        };
        History = new QueryHistory(Path.Combine(paths.Data, "history.db")) { MaxStatementLength = () => Settings.Current.Execution.MaxHistoryLength, MaxEntries = () => Settings.Current.Execution.MaxHistoryEntries };
        SavedTasks = new SavedTaskStore(Path.Combine(paths.Config, "tasks.json"));
        Tiles = new TileCache(new SocketsHttpHandler(), key => Secrets.Get(key));
        Commands_ = new ShellCommandRunner(platform);
        TrustedCommands = new TrustedCommands(Path.Combine(paths.Config, "trusted-commands.txt"));
        CommandRunner = new TrustingCommandRunner(Commands_, TrustedCommands, null, () => Settings.Current.Security.ConfirmShellCommands);
        Vault = new PasswordVault(paths, platform, () => Settings.Current.Security.PasswordStorage);
        _secrets = Restricted(Vault);
        Docker = () => Core.Containers.DockerEngine.FromEnvironment(platform);
        Connections = CreateConnections();
        Monitor = new ConnectionMonitor(this);
        PowerShell = new PowerShellLanguage(this);
        _storage = Settings.Current.Security.PasswordStorage;
        Settings.Changed += (_, s) =>
        {
            Logs.MinimumLevel = s.LogLevel;
            if (!s.Connectivity.SharedFolders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(Path.GetFullPath).Select(Path.TrimEndingDirectorySeparator).SequenceEqual(DataSources.LinkedFolders))
            {
                DataSources.Link(s.Connectivity.SharedFolders);
            }

            if (_templates is not null && _templates.Folder != TemplatesFolder)
            {
                _templates = null;
            }
            if (s.Security.PasswordStorage != _storage)
            {
                _storage = s.Security.PasswordStorage;
                Vault.StorageChanged();
            }
        };
    }

    private Core.Settings.PasswordStorage _storage;

    /// <summary>Saved passwords: the encrypted vault, opened at start-up (see <see cref="PasswordVault"/>).</summary>
    public PasswordVault Vault { get; }

    /// <summary>Runs the connection housekeeping on a timer and reports what it did.</summary>
    public ConnectionMonitor Monitor { get; }

    /// <summary>Raised (on any thread) when an SSH host key was trusted on first use and saved on its data source or network profile.</summary>
    public event EventHandler<HostKeyRemembered>? HostKeyRemembered;

    public AppPaths Paths { get; }

    public IPlatform Platform { get; }

    public string Version { get; }

    /// <summary>Message about a settings file that had to be reset, shown once after start-up.</summary>
    public string? StartupMessage { get; }

    public SettingsStore Settings { get; }

    /// <summary>Windows and tabs of the last session.</summary>
    public SessionStore Session { get; }

    public DudeLoggerProvider Logs { get; }

    public ILoggerFactory LoggerFactory { get; }

    /// <summary>The database client libraries' events, recorded in the log while switched on.</summary>
    public ClientEventChannel ClientEvents { get; }

    public CommandRegistry Commands { get; } = new();

    /// <summary>The active preset plus the user's shortcuts, including those of quick lists.</summary>
    public Keymap Keymap
    {
        get
        {
            var overrides = new Dictionary<string, List<string>>(Settings.Current.Shortcuts, StringComparer.Ordinal);
            foreach (var list in Settings.Current.QuickLists.Where(q => q.Shortcut is not null))
            {
                overrides.TryAdd(CommandIds.QuickListNamed(list.Name), [list.Shortcut!]);
            }

            return new Keymap(KeymapPresets.ByName(Settings.Current.Keymap), overrides);
        }
    }

    public SearchEverywhere Search { get; }

    public NotificationCenter Notifications { get; }

    public BackgroundTaskManager Tasks { get; } = new();

    /// <summary>DUDE's own performance: startup time, freezes, memory and CPU.</summary>
    public PerformanceMonitor Performance { get; } = new();

    /// <summary>Set once the data sources an earlier command line left behind were removed (the first window does it).</summary>
    public bool CommandLineSourcesForgotten { get; set; }

    /// <summary>Saved backup and restore tasks, and the options each tool used last.</summary>
    public SavedTaskStore SavedTasks { get; }

    /// <summary>Map tiles from the user's tile layers (nothing is fetched while there are none).</summary>
    public TileCache Tiles { get; }

    public WorkspaceManager Workspaces { get; }

    /// <summary>Saved secrets: <see cref="Vault"/> (tests may put another store here).</summary>
    public ISecretStore Secrets
    {
        get => _secrets;
        set
        {
            _secrets = Restricted(value);
            Connections = CreateConnections();
        }
    }

    private ISecretStore _secrets;

    /// <summary>Saving passwords stops while the administrator's policy forbids it.</summary>
    private ISecretStore Restricted(ISecretStore store) =>
        new RestrictedSecretStore(store is RestrictedSecretStore restricted ? restricted.Inner : store, () => Settings.Policy.Allows(Restriction.SavePasswords));

    /// <summary>Data sources supplied by the administrator that could not be read (file: problem).</summary>
    public IReadOnlyList<string> ProvisioningProblems { get; }

    /// <summary>Shell commands the user trusted (Settings → Passwords and security; ADMN-0018).</summary>
    public TrustedCommands TrustedCommands { get; }

    /// <summary>Runs shell commands, asking before one that is not trusted yet.</summary>
    public TrustingCommandRunner CommandRunner { get; }

    /// <summary>Asks a yes/no question (title, message); set by the main window.</summary>
    public Func<string, string, Task<bool>>? ConfirmAction { get; set; }

    /// <summary>Asks whether to run (and trust) a shell command; null refuses every untrusted command (set by the main window).</summary>
    public Func<string, CancellationToken, Task<bool>>? ConfirmCommand
    {
        get => CommandRunner.Confirm;
        set => CommandRunner.Confirm = value;
    }

    /// <summary>Passwords kept only until DUDE exits.</summary>
    public ISecretStore SessionSecrets { get; } = new SessionSecretStore();

    /// <summary>Database drivers; PostgreSQL is built in.</summary>
    public DriverRegistry Drivers { get; } = new DriverRegistry().Register(PostgresDriver.Instance).Register(MySqlDriver.Instance).Register(SqlServerDriver.Instance);

    /// <summary>The user's saved data sources.</summary>
    public DataSourceStore DataSources { get; }

    /// <summary>Cloud sign-in tokens (AWS IAM, Microsoft Entra ID, Google Cloud); tests replace its clock, HTTP handler and Azure credential.</summary>
    public Core.Connections.Cloud.CloudTokens Cloud { get; }

    /// <summary>HTTP of the Microsoft Entra ID, Azure, Fabric, Power BI and GitHub clients (tests route it to a local stub).</summary>
    public HttpMessageHandler CloudHandler
    {
        get => _cloudHandler ??= new SocketsHttpHandler();
        set
        {
            _cloudHandler = value;
            _azure = null;
            _entra = null;
        }
    }

    private HttpMessageHandler? _cloudHandler;

    /// <summary>Opens a URL in the system browser (sign-in pages, the Azure and Fabric portals); tests record it instead.</summary>
    public Func<string, bool> Launch { get; set; } = ExternalLauncher.Open;

    /// <summary>Waits between polls of sign-in and long-running cloud operations (tests wait no time).</summary>
    public Func<TimeSpan, CancellationToken, Task> CloudDelay { get; set; } = Task.Delay;

    /// <summary>Microsoft Entra ID sign-in (MSAL, its token cache in the secret store).</summary>
    public Core.CloudServices.IEntraSignIn Entra => _entra ??= new Core.CloudServices.MsalSignIn(() => _secrets, CloudHandler, url => Launch(url));

    private Core.CloudServices.IEntraSignIn? _entra;

    /// <summary>The linked Microsoft and GitHub accounts, and the Azure, Fabric and Power BI clients they give.</summary>
    public Core.CloudServices.AzureAccounts Azure => _azure ??= new Core.CloudServices.AzureAccounts(
        () => Settings.Current.Connectivity.Accounts, Settings.Save, () => _secrets, Entra, new Core.CloudServices.GitHubSignIn(CloudHandler) { Delay = CloudDelay }, CloudHandler)
    {
        Delay = CloudDelay,
    };

    private Core.CloudServices.AzureAccounts? _azure;

    /// <summary>The Docker engine (DOCKER_HOST, else the platform's socket); DUDE never starts Docker Desktop.</summary>
    public Func<Core.Containers.DockerEngine> Docker { get; set; }

    /// <summary>
    /// Asks whether to add a firewall rule for a cloud server that refused this computer (set by the main window); true
    /// when a rule was added and the connection is to be tried again.
    /// </summary>
    public Func<DataSource, Core.CloudServices.FirewallBlock, CancellationToken, Task<bool>>? FirewallPrompt { get; set; }

    /// <summary>The folder of the data source templates (the setting, else DUDE's settings folder).</summary>
    public string TemplatesFolder => Settings.Current.Connectivity.TemplatesFolder is { Length: > 0 } folder
        ? Core.Platform.PathInput.Expand(folder, Platform)
        : Paths.Config;

    /// <summary>The data source templates, read from <see cref="TemplatesFolder"/>.</summary>
    public DataSourceTemplates Templates => _templates ??= new DataSourceTemplates(TemplatesFolder);

    private DataSourceTemplates? _templates;

    /// <summary>The folder of a data source's own files: its setting, else one under DUDE's data folder.</summary>
    public string FilesFolderOf(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.FilesFolder is { Length: > 0 } folder
            ? Core.Platform.PathInput.Expand(folder, Platform)
            : Path.Combine(Paths.Data, "data-sources", source.Id.ToString("N"));
    }

    /// <summary>Every statement run, and the audit log.</summary>
    public QueryHistory History { get; }

    /// <summary>Read-only data sources unlocked for a while.</summary>
    public WriteUnlocks Unlocks { get; } = new();

    /// <summary>Which data source each SQL file is attached to.</summary>
    public Core.Files.ScriptAttachments ScriptAttachments => _attachments ??= new Core.Files.ScriptAttachments(Path.Combine(Paths.Data, "file-attachments.json"));

    private Core.Files.ScriptAttachments? _attachments;

    /// <summary>Where SQL bookmarks (scripts kept with their data source, database and schema) are saved.</summary>
    public string SqlBookmarksFolder => Path.Combine(Paths.Data, "sql-bookmarks");

    /// <summary>The SQL dialect of files that are not attached to a data source (Settings → Editor).</summary>
    public Sdk.Dialects.SqlDialect OfflineDialect => Settings.Current.Text.OfflineDialect == StandardSql.Name ? StandardSql.Dialect
        : Drivers.Get(Settings.Current.Text.OfflineDialect == "mysql" ? "mysql" : "postgresql").Dialect;

    /// <summary>The last console script of each data source.</summary>
    public RecentScripts RecentScripts => _recentScripts ??= new RecentScripts(Path.Combine(Paths.Data, "recent-scripts.json"));

    private RecentScripts? _recentScripts;

    /// <summary>The reference help of MySQL and MariaDB servers, kept per version.</summary>
    public ServerHelp ServerHelp => _serverHelp ??= new ServerHelp(this);

    private ServerHelp? _serverHelp;

    /// <summary>Snippets shared through MySQL and MariaDB servers.</summary>
    public ServerSnippets ServerSnippets => _serverSnippets ??= new ServerSnippets(this);

    private ServerSnippets? _serverSnippets;

    /// <summary>Text copied or cut in SQL editors, newest first (Ctrl+Shift+V pastes from it).</summary>
    public List<string> ClipboardStack { get; } = [];

    /// <summary>Earlier versions of each console's text.</summary>
    public LocalHistory LocalHistory => _localHistory ??= new LocalHistory(Path.Combine(Paths.Data, "local-history"), () => Settings.Current.Editor.LocalHistoryVersions);

    private LocalHistory? _localHistory;

    /// <summary>Open connections; rebuilt when the secret store changes.</summary>
    public ConnectionManager Connections { get; private set; }

    /// <summary>Asks the user for a password (set by the main window).</summary>
    public Func<PasswordRequest, CancellationToken, Task<PasswordAnswer?>>? PasswordPrompt { get; set; }

    /// <summary>Asks for the PIN before connecting (data source name → the PIN, or null when cancelled; set by the main window).</summary>
    public Func<string, CancellationToken, Task<string?>>? PinPrompt { get; set; }

    private bool _pinGiven;

    /// <summary>
    /// The PIN lock (Settings → Passwords, or the administrator's policy): before the first connection of the session
    /// the PIN is asked; a wrong or missing PIN stops the connection.
    /// </summary>
    internal async Task<bool> UnlockAsync(DataSource source, CancellationToken cancellationToken)
    {
        var security = Settings.Current.Security;
        if (_pinGiven || !security.RequirePin || security.PinHash is null)
        {
            return true;
        }

        var pin = PinPrompt is { } ask ? await ask(source.Name, cancellationToken).ConfigureAwait(false) : null;
        _pinGiven = pin is not null && Dude.Core.Secrets.PinLock.Verify(pin, security.PinHash);
        return _pinGiven;
    }

    /// <summary>Asks whether to trust an SSH host key seen for the first time (host, fingerprint).</summary>
    public Func<string, string, bool> TrustHostKey { get; set; } = (_, _) => false;

    private ShellCommandRunner Commands_ { get; }

    private ConnectionManager CreateConnections()
    {
        var connections = NewConnections();
        connections.OpenChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => RememberConnections(connections));
        return connections;
    }

    private ConnectionManager NewConnections() => new(
        Drivers,
        new CredentialResolver(_secrets, SessionSecrets, Platform, CommandRunner, (request, token) => PasswordPrompt is { } prompt ? prompt(request, token) : Task.FromResult<PasswordAnswer?>(null), Cloud)
        {
            SavingAllowed = () => Settings.Policy.Allows(Restriction.SavePasswords),

            // Built-in secret manager commands are not the user's text: they are not asked about.
            SecretManagers = new SecretManagers(Commands_, Platform),
        },
        CommandRunner, Platform, _secrets, DataSources.ConnectionTypes)
    {
        TrustNewHostKey = TrustNewHostKey,
        Unlock = UnlockAsync,
        HostKeySeen = OnHostKeySeen,
        SshConfig = SshConfig,
        Agent = SshAgent,
        WorkspaceDirectory = Workspaces.Current?.Directory,
        TrustedCertificates = () => [.. Settings.Current.Security.TrustedCertificateFiles],
        UseSystemCertificates = () => Settings.Current.Security.UseSystemCertificates,
        KnownHostsFile = Path.Combine(Paths.Data, "known_hosts"),
        DefaultProxy = host => GlobalProxy.For(Settings.Current.Proxy, host) is { } proxy ? new ProxyChoice(proxy, _secrets.Get(GlobalProxy.SecretKey)) : null,
        Aliases = () => ClientAliases.Merge(Settings.Current.Connectivity.ServerAliases, ClientAliases.Read(ClientAliasReader)),
        AzureClouds = () => Azure.Clouds,
        FirewallBlocked = (source, block, cancellationToken) => FirewallPrompt is { } ask ? ask(source, block, cancellationToken) : Task.FromResult(false),
    };

    /// <summary>The folders DUDE lists that it does not own (a server's log folder, a share); tests give their own.</summary>
    public IFileSystem FileSystem { get; set; } = new HostFileSystem();

    /// <summary>Reads the state of SQL Server's Windows services through WMI (none elsewhere); tests give their own.</summary>
    public IServiceStatusReader? ServiceStatusReader { get; set; } = SqlServerServices.ForThisMachine();

    /// <summary>Reads SQL Server's client aliases from the Windows registry (none elsewhere); tests give their own.</summary>
    public IClientAliasReader? ClientAliasReader { get; set; } = ClientAliases.ForThisMachine();

    /// <summary>~/.ssh/config, read once (host aliases, users, keys, jump hosts); the editor suggests its hosts.</summary>
    public SshConfig SshConfig
    {
        get => _sshConfig ??= SshConfig.Load(Platform.HomeDirectory);
        set => _sshConfig = value;
    }

    private SshConfig? _sshConfig;

    /// <summary>The running SSH agent, if any; the editor lists its keys.</summary>
    public SshAgent? SshAgent
    {
        get => _agent ??= SshAgent.FromEnvironment(Platform.GetEnvironmentVariable, Platform.Os == OsFamily.Windows);
        set => _agent = value;
    }

    private SshAgent? _agent;

    // Host keys seen for hops that have no saved fingerprint, by fingerprint, until the user trusts (or refuses) them.
    private readonly Dictionary<string, (DataSource Source, int Hop)> _unknownHostKeys = new(StringComparer.Ordinal);

    private void OnHostKeySeen(DataSource source, int hop, string fingerprint)
    {
        var effective = ConnectionManager.Effective(source, DataSources);
        if (hop < effective.Ssh.Hops.Count && effective.Ssh.Hops[hop].HostKeyFingerprint is null)
        {
            lock (_unknownHostKeys)
            {
                _unknownHostKeys[fingerprint] = (source, hop);
            }
        }
    }

    private bool TrustNewHostKey(string host, string fingerprint)
    {
        var trusted = TrustHostKey(host, fingerprint);
        (DataSource Source, int Hop) seen;
        lock (_unknownHostKeys)
        {
            if (!_unknownHostKeys.Remove(fingerprint, out seen))
            {
                return trusted;
            }
        }

        if (trusted)
        {
            // SSH asks from a worker thread; the data source store belongs to the UI thread.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => RememberHostKey(seen.Source, seen.Hop, fingerprint));
        }

        return trusted;
    }

    /// <summary>
    /// Saves a host key the user trusted on the hop it belongs to: the data source's own SSH settings, or its shared
    /// network profile. A data source not saved yet (a connection test from a new editor) is only reported.
    /// </summary>
    public void RememberHostKey(DataSource source, int hop, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(source);
        static SshSettings With(SshSettings ssh, int hop, string fingerprint) =>
            ssh with { Hops = [.. ssh.Hops.Select((h, i) => i == hop ? h with { HostKeyFingerprint = fingerprint } : h)] };

        if (DataSources.NetworkProfile(source.NetworkProfileId) is { } profile)
        {
            DataSources.SaveNetworkProfile(profile with { Ssh = With(profile.Ssh, hop, fingerprint) });
        }
        else if (DataSources.Find(source.Id) is { } saved && !DataSources.IsReadOnly(saved))
        {
            DataSources.Save(saved with { Ssh = With(saved.Ssh, hop, fingerprint) });
        }

        HostKeyRemembered?.Invoke(this, new HostKeyRemembered(source.Id, hop, fingerprint));
    }

    /// <summary>PowerShell 7 and PowerShell Editor Services for the PowerShell editor.</summary>
    public PowerShellLanguage PowerShell { get; }

    private HashSet<Guid> _openSources = [];

    /// <summary>Raised after the recent connections changed.</summary>
    public event EventHandler RecentConnectionsChanged = delegate { };

    /// <summary>Puts the data sources just connected to first among the recent connections.</summary>
    private void RememberConnections(ConnectionManager connections)
    {
        var open = connections.Open.Select(c => c.Source.Id).ToHashSet();
        var opened = open.Except(_openSources).ToList();
        _openSources = open;
        if (opened.Count == 0)
        {
            return;
        }

        foreach (var id in opened)
        {
            Core.Connections.RecentConnections.Touch(Settings.Current.RecentConnections, id, DateTimeOffset.Now);
        }

        Settings.Save();
        RecentConnectionsChanged(this, EventArgs.Empty);
    }

    /// <summary>Raised after the recent models changed (a model opened, engineered or synchronised, or one removed).</summary>
    public event EventHandler? RecentModelsChanged;

    /// <summary>Puts a model first among the recent ones, with the data source it was just used with (if any).</summary>
    public void RememberModel(string path, string? dataSource = null)
    {
        Core.Settings.RecentModel.Remember(Settings.Current.RecentModels, path, DateTimeOffset.Now, dataSource);
        Settings.Save();
        RecentModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Takes a model off the recent ones (its file stays).</summary>
    public void ForgetModel(string path)
    {
        Settings.Current.RecentModels.RemoveAll(m => string.Equals(m.Path, path, StringComparison.Ordinal));
        Settings.Save();
        RecentModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        PowerShell.Dispose();
        Monitor.Dispose();
        Connections.DisposeAsync().AsTask().GetAwaiter().GetResult();
        History.Dispose();
        ClientEvents.Dispose();
        LoggerFactory.Dispose();
        Logs.Dispose();
        Tiles.Dispose();
    }
}
