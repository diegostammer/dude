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
using Dude.Drivers.PostgreSql;
using Microsoft.Extensions.Logging;

namespace Dude.App.Services;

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
        Notifications = new NotificationCenter(() => Settings.Current.Notifications);
        Workspaces = new WorkspaceManager(Settings);
        Search = new SearchEverywhere([]);
        Search.Add(new CommandSearchProvider(Commands, () => Keymap, () => Settings.Current.PreviewFeatures));
        DataSources = new DataSourceStore(Path.Combine(paths.Config, "data-sources.json"));
        History = new QueryHistory(Path.Combine(paths.Data, "history.db"));
        SavedTasks = new SavedTaskStore(Path.Combine(paths.Config, "tasks.json"));
        Commands_ = new ShellCommandRunner(platform);
        Connections = CreateConnections();
        Settings.Changed += (_, s) => Logs.MinimumLevel = s.LogLevel;
    }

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

    /// <summary>Set once the data sources an earlier command line left behind were removed (the first window does it).</summary>
    public bool CommandLineSourcesForgotten { get; set; }

    /// <summary>Saved backup and restore tasks, and the options each tool used last.</summary>
    public SavedTaskStore SavedTasks { get; }

    public WorkspaceManager Workspaces { get; }

    /// <summary>Secrets for this session; replaced by the vault once the password-storage choice is known.</summary>
    public ISecretStore Secrets
    {
        get => _secrets;
        set
        {
            _secrets = value;
            Connections = CreateConnections();
        }
    }

    private ISecretStore _secrets = new SessionSecretStore();

    /// <summary>Passwords kept only until DUDE exits.</summary>
    public ISecretStore SessionSecrets { get; } = new SessionSecretStore();

    /// <summary>Database drivers; PostgreSQL is built in.</summary>
    public DriverRegistry Drivers { get; } = new DriverRegistry().Register(PostgresDriver.Instance);

    /// <summary>The user's saved data sources.</summary>
    public DataSourceStore DataSources { get; }

    /// <summary>Every statement run, and the audit log.</summary>
    public QueryHistory History { get; }

    /// <summary>Open connections; rebuilt when the secret store changes.</summary>
    public ConnectionManager Connections { get; private set; }

    /// <summary>Asks the user for a password (set by the main window).</summary>
    public Func<PasswordRequest, CancellationToken, Task<PasswordAnswer?>>? PasswordPrompt { get; set; }

    /// <summary>Asks whether to trust an SSH host key seen for the first time (host, fingerprint).</summary>
    public Func<string, string, bool> TrustHostKey { get; set; } = (_, _) => false;

    private ShellCommandRunner Commands_ { get; }

    private ConnectionManager CreateConnections() => new(
        Drivers,
        new CredentialResolver(_secrets, SessionSecrets, Platform, Commands_, (request, token) => PasswordPrompt is { } prompt ? prompt(request, token) : Task.FromResult<PasswordAnswer?>(null)),
        Commands_, Platform, _secrets, DataSources.ConnectionTypes)
    {
        TrustNewHostKey = (host, fingerprint) => TrustHostKey(host, fingerprint),
        SshConfig = SshConfig.Load(Platform.HomeDirectory),
        Agent = SshAgent.FromEnvironment(Platform.GetEnvironmentVariable, Platform.Os == OsFamily.Windows),
        WorkspaceDirectory = Workspaces.Current?.Directory,
    };

    public void Dispose()
    {
        Connections.DisposeAsync().AsTask().GetAwaiter().GetResult();
        History.Dispose();
        LoggerFactory.Dispose();
        Logs.Dispose();
    }
}
