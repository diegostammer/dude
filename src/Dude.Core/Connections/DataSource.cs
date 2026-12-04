using System.Text.Json.Serialization;
using Dude.Sdk.Connections;
using Dude.Sdk.Sessions;

namespace Dude.Core.Connections;

/// <summary>Where a data source's password comes from when connecting.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PasswordSource>))]
public enum PasswordSource
{
    /// <summary>The secret store (OS keychain or DUDE's vault), per <see cref="PasswordStorage"/>.</summary>
    Saved,

    /// <summary>Asked every time the connection opens.</summary>
    Prompt,

    /// <summary>PostgreSQL's password file (~/.pgpass, %APPDATA%\postgresql\pgpass.conf, or PGPASSFILE).</summary>
    PgPass,

    /// <summary>Printed by a shell command (cloud IAM tokens, password managers, vault CLIs).</summary>
    Command,

    /// <summary>Read from an environment variable.</summary>
    Environment,

    /// <summary>No password (trust, peer, certificate or Kerberos authentication).</summary>
    None,

    /// <summary>Read from a secret manager (AWS, Azure, Google Cloud, HashiCorp Vault): see <see cref="DataSource.Secret"/>.</summary>
    SecretManager,
}

/// <summary>How long a typed password is kept.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PasswordStorage>))]
public enum PasswordStorage
{
    /// <summary>Saved in the secret store until changed.</summary>
    Forever,

    /// <summary>Kept in memory until DUDE exits.</summary>
    UntilRestart,

    /// <summary>Never kept: prompt on every connect.</summary>
    Never,
}

/// <summary>How strictly DUDE guards statements on a data source, mildest first.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SafeModeLevel>))]
public enum SafeModeLevel
{
    /// <summary>No confirmations.</summary>
    Off,

    /// <summary>Confirm statements that destroy data without a filter (DELETE/UPDATE without WHERE, DROP, TRUNCATE).</summary>
    ConfirmDestructive,

    /// <summary>Confirm every statement that changes data or structure.</summary>
    ConfirmChanges,

    /// <summary>
    /// Production protection: reads run, UPDATE, DELETE, MERGE and TRUNCATE are refused, every other change is confirmed.
    /// </summary>
    ProtectData,

    /// <summary>Only reading statements may run; edits in grids are disabled.</summary>
    ReadOnly,
}

/// <summary>Authentication to an SSH server.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SshAuth>))]
public enum SshAuth
{
    Password,
    KeyFile,
    Agent,
}

/// <summary>One SSH hop. Several hops form a jump chain (ProxyJump).</summary>
public sealed record SshHop
{
    /// <summary>Host name or an alias from ~/.ssh/config.</summary>
    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 22;

    public string? User { get; init; }

    public SshAuth Auth { get; init; } = SshAuth.KeyFile;

    /// <summary>Private key file (may start with ~).</summary>
    public string? KeyFile { get; init; }

    /// <summary>Expected host key fingerprint ("SHA256:…"); null trusts on first use and records it.</summary>
    public string? HostKeyFingerprint { get; init; }
}

/// <summary>An SSH tunnel: a chain of hops ending at the server that can reach the database.</summary>
public sealed record SshSettings
{
    public bool Enabled { get; init; }

    public IReadOnlyList<SshHop> Hops { get; init; } = [];

    /// <summary>Seconds between keep-alive packets (0 = off).</summary>
    public int KeepAliveSeconds { get; init; } = 30;

    public int TimeoutSeconds { get; init; } = 15;

    /// <summary>Read host aliases, users, keys and jump hosts from ~/.ssh/config.</summary>
    public bool UseSshConfig { get; init; } = true;

    /// <summary>Fixed local port (0 = any free port), and whether other machines may use the tunnel.</summary>
    public int LocalPort { get; init; }

    public bool ExposeToNetwork { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<ProxyKind>))]
public enum ProxyKind
{
    None,
    Socks5,
    Http,
}

/// <summary>A SOCKS5 or HTTP CONNECT proxy in front of the database or the first SSH hop.</summary>
public sealed record ProxySettings
{
    public ProxyKind Kind { get; init; }

    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 1080;

    public string? User { get; init; }
}

/// <summary>
/// A command that opens a local port to the database before connecting: kubectl port-forward, AWS SSM, Cloud SQL
/// Auth Proxy, Cloudflare Access, or anything else. ${localPort} in the command is replaced by a free port.
/// </summary>
public sealed record TunnelCommand
{
    public bool Enabled { get; init; }

    public string Command { get; init; } = string.Empty;

    /// <summary>Text on the command's output that means the port is ready (empty: wait until the port accepts connections).</summary>
    public string? ReadyText { get; init; }

    public int StartTimeoutSeconds { get; init; } = 30;

    public static TunnelCommand Kubernetes(string resource, string? kubeNamespace, int remotePort) => new()
    {
        Enabled = true,
        Command = $"kubectl port-forward {(kubeNamespace is null ? string.Empty : $"-n {kubeNamespace} ")}{resource} ${{localPort}}:{remotePort}",
        ReadyText = "Forwarding from",
    };

    public static TunnelCommand AwsSsm(string instanceId, string remoteHost, int remotePort) => new()
    {
        Enabled = true,
        Command = $"aws ssm start-session --target {instanceId} --document-name AWS-StartPortForwardingSessionToRemoteHost --parameters host={remoteHost},portNumber={remotePort},localPortNumber=${{localPort}}",
        ReadyText = "Waiting for connections",
    };

    public static TunnelCommand CloudSqlProxy(string instanceConnectionName) => new()
    {
        Enabled = true,
        Command = $"cloud-sql-proxy --port ${{localPort}} {instanceConnectionName}",
        ReadyText = "ready for new connections",
    };
}

/// <summary>Lifecycle commands run around connecting (connection hooks and before-connection tasks).</summary>
public sealed record ConnectionHooks
{
    public string? BeforeConnect { get; init; }

    public string? AfterConnect { get; init; }

    public string? BeforeDisconnect { get; init; }

    public string? AfterDisconnect { get; init; }
}

/// <summary>A reusable SSH/proxy/tunnel setup shared by several data sources (global or per workspace).</summary>
public sealed record NetworkProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public SshSettings Ssh { get; init; } = new();

    public ProxySettings Proxy { get; init; } = new();

    public TunnelCommand Tunnel { get; init; } = new();
}

/// <summary>A reusable user name and password shared by several data sources.</summary>
public sealed record CredentialProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public string? User { get; init; }

    public PasswordSource PasswordSource { get; init; } = PasswordSource.Saved;
}

/// <summary>
/// A saved connection ("data source"): where the server is, how to authenticate and reach it, and how DUDE should
/// behave on it. Secrets are not part of it: saved passwords live in the secret store under <see cref="SecretKey"/>.
/// </summary>
public sealed record DataSource
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name { get; init; } = string.Empty;

    public string DriverId { get; init; } = "postgresql";

    /// <summary>Folder path, "/"-separated (e.g. "Production/EU"); empty for the top level.</summary>
    public string Folder { get; init; } = string.Empty;

    public string? Comment { get; init; }

    /// <summary>Longer notes shown in the connection's information panel.</summary>
    public string? Notes { get; init; }

    /// <summary>Accent colour (#RRGGBB) for tabs, editor and tree; null uses the connection type's colour.</summary>
    public string? Color { get; init; }

    /// <summary>An emoji or icon name shown next to the name.</summary>
    public string? Icon { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public bool Starred { get; init; }

    /// <summary>Name of a <see cref="ConnectionType"/> (Development, Test, Production or a custom one).</summary>
    public string ConnectionType { get; init; } = ConnectionTypes.Development;

    public Transport Transport { get; init; } = Transport.Tcp;

    public string Host { get; init; } = "localhost";

    public int? Port { get; init; }

    public string? SocketPath { get; init; }

    public string? Database { get; init; }

    public string? User { get; init; }

    /// <summary>Use the user and password source of a shared <see cref="CredentialProfile"/>.</summary>
    public Guid? CredentialProfileId { get; init; }

    public PasswordSource PasswordSource { get; init; } = PasswordSource.Saved;

    public PasswordStorage PasswordStorage { get; init; } = PasswordStorage.Forever;

    /// <summary>Command for <see cref="PasswordSource.Command"/>, or variable name for <see cref="PasswordSource.Environment"/>.</summary>
    public string? PasswordCommand { get; init; }

    /// <summary>The secret for <see cref="PasswordSource.SecretManager"/>.</summary>
    public SecretReference Secret { get; init; } = new();

    public TlsSettings Tls { get; init; } = new();

    /// <summary>
    /// Connect with this URL instead of the host, port, database and TLS fields ("URL only"); the user and password
    /// still come from the data source. Supports ${variables}.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>Tell the server the client is DUDE (PostgreSQL's application_name); off sends no name.</summary>
    public bool SendApplicationName { get; init; } = true;

    public SshSettings Ssh { get; init; } = new();

    public ProxySettings Proxy { get; init; } = new();

    public TunnelCommand Tunnel { get; init; } = new();

    /// <summary>Use the SSH, proxy and tunnel of a shared <see cref="NetworkProfile"/> instead of this data source's own.</summary>
    public Guid? NetworkProfileId { get; init; }

    public ConnectionHooks Hooks { get; init; } = new();

    public Dictionary<string, string> Properties { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What may not be done on this connection, each switched off separately.</summary>
    public ConnectionRestrictions Restrictions { get; init; } = new();

    /// <summary>How consoles explain statements on this connection by default.</summary>
    public ExplainDefaults Explain { get; init; } = new();

    /// <summary>Default transaction mode for new consoles; null uses the connection type's.</summary>
    public TransactionMode? TransactionMode { get; init; }

    public IsolationLevel IsolationLevel { get; init; } = IsolationLevel.Default;

    /// <summary>Statement guard; null uses the connection type's.</summary>
    public SafeModeLevel? SafeMode { get; init; }

    /// <summary>Read-only flag (toolbar toggle); stricter than any safe mode.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>SQL run on every new session (supports ${variables}).</summary>
    public string? StartupScript { get; init; }

    /// <summary>Default schema for new consoles.</summary>
    public string? DefaultSchema { get; init; }

    /// <summary>Show only <see cref="Database"/> in the explorer instead of every database on the server.</summary>
    public bool SingleDatabase { get; init; }

    /// <summary>Schemas the explorer loads; empty loads all.</summary>
    public IReadOnlyList<string> VisibleSchemas { get; init; } = [];

    /// <summary>Seconds between keep-alive pings (0 = off).</summary>
    public int KeepAliveSeconds { get; init; } = 300;

    /// <summary>Disconnect after this many idle minutes (0 = never).</summary>
    public int IdleDisconnectMinutes { get; init; }

    /// <summary>Roll back an open transaction left idle this many minutes (0 = never), with a warning first.</summary>
    public int IdleTransactionMinutes { get; init; }

    public int ConnectTimeoutSeconds { get; init; } = 15;

    public int QueryTimeoutSeconds { get; init; }

    /// <summary>How Format lays out SQL in this data source's consoles; null uses the default style.</summary>
    public Dude.Sql.Formatting.FormatOptions? CodeStyle { get; init; }

    /// <summary>Show a confirmation before scripts or command-line jobs connect to this data source.</summary>
    public bool ConfirmScriptConnections { get; init; }

    public DateTimeOffset Created { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Supplied by the administrator (a file in the provisioning folder, see <see cref="DataSourceStore.LoadProvisioned"/>):
    /// the user can connect with it but not change, move or delete it.
    /// </summary>
    [JsonIgnore]
    public bool Managed { get; init; }

    /// <summary>Key of the saved password in the secret store.</summary>
    [JsonIgnore]
    public string SecretKey => $"datasource:{Id:N}:password";

    /// <summary>Key of the SSH password or key passphrase of hop <paramref name="index"/>.</summary>
    public string SshSecretKey(int index) => $"datasource:{Id:N}:ssh:{index}";

    /// <summary>The full folder path plus name, e.g. "Production/EU/orders".</summary>
    [JsonIgnore]
    public string Path => Folder.Length == 0 ? Name : $"{Folder}/{Name}";

    /// <summary>A copy with a new id and a "(copy)" name, keeping everything else.</summary>
    public DataSource Duplicate(string? name = null) => this with
    {
        Id = Guid.NewGuid(),
        Name = name ?? $"{Name} (copy)",
        Managed = false,
        Created = DateTimeOffset.UtcNow,
        Properties = new Dictionary<string, string>(Properties, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>Separate blocks on one connection: editing data in grids, changing structure, running scripts, importing.</summary>
public sealed record ConnectionRestrictions
{
    public bool NoDataEdits { get; init; }

    public bool NoStructureChanges { get; init; }

    /// <summary>Only single statements run; whole scripts and files are refused.</summary>
    public bool NoScripts { get; init; }

    public bool NoImport { get; init; }
}

/// <summary>The EXPLAIN options a console starts with on a connection.</summary>
public sealed record ExplainDefaults
{
    public bool Buffers { get; init; }

    public bool Verbose { get; init; }

    public bool Settings { get; init; }
}
