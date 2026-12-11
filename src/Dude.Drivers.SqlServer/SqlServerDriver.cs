using System.Globalization;
using Dude.Sdk;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;

namespace Dude.Drivers.SqlServer;

/// <summary>Microsoft SQL Server and Azure SQL through Microsoft.Data.SqlClient (TDS 7.4 and TDS 8.0).</summary>
public sealed class SqlServerDriver : IDriver
{
    public const string InstanceName = "instance";
    public const string Encrypt = "encrypt";
    public const string HostNameInCertificate = "host_name_in_certificate";
    public const string ServerCertificate = "server_certificate";
    public const string Authentication = "authentication";
    public const string ApplicationIntent = "application_intent";
    public const string MultiSubnetFailover = "multi_subnet_failover";
    public const string ServerSpn = "server_spn";
    public const string FailoverPartner = "failover_partner";
    public const string PacketSize = "packet_size";
    public const string ColumnEncryption = "column_encryption";
    public const string AttestationUrl = "enclave_attestation_url";
    public const string AttestationProtocol = "attestation_protocol";
    public const string Workstation = "workstation_id";
    public const string Language = "language";
    public const string AdminConnection = "admin_connection";
    public const string SharedMemory = "shared_memory";
    public const string LockTimeout = "lock_timeout";
    public const string InitCommand = "init_command";
    public const string ApplicationName = "application_name";
    public const string Pooling = "pooling";

    /// <summary>The default instance's named pipe on this computer.</summary>
    public const string DefaultPipe = @"\\.\pipe\sql\query";

    /// <summary>Login failed because the password must be changed first (error 18488).</summary>
    internal const int MustChangePassword = 18488;

    /// <summary>Properties the driver applies itself after connecting (the rest go to the connection string).</summary>
    private static readonly HashSet<string> SessionProperties = new(StringComparer.OrdinalIgnoreCase) { LockTimeout, InitCommand };

    public static SqlServerDriver Instance { get; } = new();

    public DriverInfo Info { get; } = new()
    {
        Id = SqlServerUrl.DriverId,
        Name = "SQL Server",
        DefaultPort = SqlServerUrl.DefaultPort,
        DefaultUser = "sa",
        DefaultDatabase = "master",
        UrlSchemes = ["sqlserver", "mssql", "jdbc:sqlserver"],
        CompatibleProducts =
        [
            "Azure SQL Database", "Azure SQL Managed Instance", "Azure Synapse Analytics", "Azure SQL Edge", "Microsoft Fabric",
            "Amazon RDS for SQL Server", "Google Cloud SQL for SQL Server", "Babelfish for Aurora PostgreSQL",
        ],
        ClientVersion = typeof(SqlConnection).Assembly.GetName().Version!.ToString(3),
        SupportsSocket = true,
        Properties =
        [
            new(InstanceName, DriverPropertyType.Text, null, "Named instance (e.g. SQLEXPRESS): its port comes from the SQL Server Browser service (UDP 1434) unless a port is set.") { Category = "Network" },
            new(Encrypt, DriverPropertyType.Choice, null,
                "Encryption: empty follows the TLS mode; optional encrypts only the login unless the server forces encryption; mandatory encrypts everything; strict uses TDS 8.0 (TLS before any TDS data, always verifying the certificate).")
            {
                Category = "Security",
                Choices = ["optional", "mandatory", "strict"],
                ConfirmChoices = ["optional"],
            },
            new(HostNameInCertificate, DriverPropertyType.Text, null, "The host name the server certificate must carry, when it differs from the server name connected to.") { Category = "Security" },
            new(ServerCertificate, DriverPropertyType.File, null, "The server's certificate (PEM or DER): the server must present exactly this one; the certificate chain is not checked.") { Category = "Security" },
            new(Authentication, DriverPropertyType.Choice, SqlServerAuth.Sql,
                "How to sign in: sql (SQL Server login), windows (this computer's account: SSPI on Windows, a Kerberos ticket elsewhere), or a Microsoft Entra ID method (password, interactive, device code, service principal = client id and secret, managed identity, default, integrated, workload identity).")
            {
                Category = "Authentication",
                Choices = [.. SqlServerAuth.All],
            },
            new(ServerSpn, DriverPropertyType.Text, null, "Kerberos service principal of the server, e.g. MSSQLSvc/db.example.com:1433, when it cannot be derived from the host name.") { Category = "Authentication" },
            new(ApplicationIntent, DriverPropertyType.Choice, "read-write", "read-only routes the session to a readable secondary replica of an availability group (or Azure SQL read scale-out).")
            {
                Category = "High availability",
                Choices = ["read-write", "read-only"],
            },
            new(MultiSubnetFailover, DriverPropertyType.Boolean, "false", "Try every address of an availability group listener in parallel, for faster failover across subnets.") { Category = "High availability" },
            new(FailoverPartner, DriverPropertyType.Text, null, "The mirroring partner to connect to when the principal server is not available.") { Category = "High availability" },
            new(PacketSize, DriverPropertyType.Number, "8000", "Bytes per network packet (512 to 32767).") { Category = "Network" },
            new(Pooling, DriverPropertyType.Boolean, "false",
                "Keep the server connection of a closed session in the client's pool so the next one (a tool, a test, a reconnect) reuses it without logging in again; Clear connection pools closes the idle ones.") { Category = "Network" },
            new(AdminConnection, DriverPropertyType.Boolean, "false", "Use the dedicated administrator connection (sysadmin only; one at a time).") { Category = "Network" },
            new(SharedMemory, DriverPropertyType.Boolean, "false",
                "Connect through shared memory (lpc:) to an instance on this computer, without the network: SqlClient speaks it on Windows only.") { Category = "Network", WindowsOnly = true },
            new(ColumnEncryption, DriverPropertyType.Boolean, "false", "Always Encrypted: decrypt encrypted columns and encrypt parameters for them (needs access to the column master keys).") { Category = "Always Encrypted" },
            new(AttestationProtocol, DriverPropertyType.Choice, null, "Secure enclave attestation protocol for Always Encrypted with secure enclaves.")
            {
                Category = "Always Encrypted",
                Choices = ["AAS", "HGS", "None"],
            },
            new(AttestationUrl, DriverPropertyType.Text, null, "Secure enclave attestation URL (Azure Attestation or Host Guardian Service).") { Category = "Always Encrypted" },
            new(ApplicationName, DriverPropertyType.Text, null, "The application name the server shows for the session (APP_NAME()); empty sends DUDE's own.") { Category = "Session" },
            new(Workstation, DriverPropertyType.Text, null, "The workstation name the server shows for the session (HOST_NAME()).") { Category = "Session" },
            new(Language, DriverPropertyType.Text, null, "Session language for messages and date formats, e.g. us_english, Deutsch.") { Category = "Session" },
            new(LockTimeout, DriverPropertyType.Number, "-1", "Milliseconds a statement waits for a lock before failing (-1 = wait forever).") { Category = "Session" },
            new(InitCommand, DriverPropertyType.Text, null, "A statement run after connecting, e.g. \"SET ARITHABORT ON\".") { Category = "Session" },
        ],
    };

    public SqlDialect Dialect => SqlServerDialect.Instance;

    public Sdk.Editing.DmlBuilder CreateDmlBuilder() => new SqlServerDmlBuilder();

    public Sdk.Design.IObjectDesigner Designer => SqlServerDesigner.Instance;

    public Sdk.Modeling.IModelSql ModelSql => SqlServerModelSql.Instance;

    public ConnectionSettings ParseUrl(string url) => SqlServerUrl.Parse(url);

    public string BuildUrl(ConnectionSettings settings) => SqlServerUrl.Build(settings);

    /// <summary>Closes every idle pooled connection (sessions opened with the pooling property).</summary>
    public void ClearPools() => SqlConnection.ClearAllPools();

    /// <summary>The instances SQL Server Browser services on the network and on this machine list.</summary>
    public Task<IReadOnlyList<DiscoveredServer>> DiscoverAsync(TimeSpan wait, CancellationToken cancellationToken = default) => SqlServerBrowser.FindAsync(wait, cancellationToken);

    /// <summary>
    /// Named pipes and shared memory are Windows transports: from another operating system SqlClient refuses them (and a
    /// password typed for them would be wasted), so they fail before one is asked for.
    /// </summary>
    public string? CannotConnectHere(ConnectionSettings settings) => CannotConnectFrom(settings, OperatingSystem.IsWindows());

    internal static string? CannotConnectFrom(ConnectionSettings settings, bool windows)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return windows ? null
            : settings.Transport == Transport.Socket ? "named pipes connect only from Windows; on this computer connect over TCP (host and port)."
            : settings.Property(SharedMemory) is { } shared && bool.Parse(shared) ? "shared memory connects only from Windows; on this computer connect over TCP (host and port)."
            : null;
    }

    public async Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        var builder = ConnectionString(settings);
        var connection = new SqlConnection(builder.ConnectionString);
        if (IsTokenSignIn(settings))
        {
            connection.AccessToken = settings.Password ?? throw new ArgumentException("An Entra ID token is required: set the data source's password source to Azure Entra.");
        }

        try
        {
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqlException e) when (e.Number == MustChangePassword)
            {
                if (settings.NewPassword is not { } replacement)
                {
                    throw new PasswordExpiredException($"The password of {settings.User} has expired or must be changed: the server demands a new one before anything else.", e);
                }

                await Task.Run(() => SqlConnection.ChangePassword(builder.ConnectionString, replacement), cancellationToken).ConfigureAwait(false);
                await connection.DisposeAsync().ConfigureAwait(false);
                builder.Password = replacement;
                connection = new SqlConnection(builder.ConnectionString);
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            return await SqlServerSession.CreateAsync(connection, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }
    }

    /// <summary>Whether the session signs in with an access token of DUDE's (it is not part of the connection string).</summary>
    public static bool IsTokenSignIn(ConnectionSettings settings) =>
        string.Equals(settings.Property(Authentication), SqlServerAuth.EntraToken, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps DUDE settings to a SqlClient connection string. Pooling is off (a DUDE session is one server session) and
    /// statements have no client timeout (timeouts cancel through a token, like the user would).
    /// </summary>
    public static SqlConnectionStringBuilder ConnectionString(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var authentication = settings.Property(Authentication) is { Length: > 0 } chosen ? chosen.ToLowerInvariant() : SqlServerAuth.Sql;
        var method = SqlServerAuth.Method(authentication);
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = DataSource(settings),
            Pooling = false,
            MultipleActiveResultSets = false,

            // No silent reconnect of a broken session: it would lose the session's state (transaction, SET options,
            // temporary tables) without DUDE knowing. A passthrough ConnectRetryCount property can turn it back on.
            ConnectRetryCount = 0,
            ConnectTimeout = Math.Clamp(settings.ConnectTimeoutSeconds, 1, 65535),
            CommandTimeout = 0,
            ApplicationName = settings.ApplicationName ?? string.Empty,
        };

        ApplyTls(builder, settings);
        if (authentication == SqlServerAuth.Windows)
        {
            builder.IntegratedSecurity = true;
        }
        else
        {
            if (method is { } entra)
            {
                builder.Authentication = entra;
            }

            if (SqlServerAuth.UsesUser(authentication))
            {
                builder.UserID = settings.User ?? string.Empty;
            }

            if (SqlServerAuth.UsesPassword(authentication))
            {
                builder.Password = settings.Password ?? string.Empty;
            }
        }

        if (settings.Database is { Length: > 0 } database)
        {
            builder.InitialCatalog = database;
        }

        foreach (var (name, value) in settings.Properties)
        {
            switch (name.ToLowerInvariant())
            {
                case var session when SessionProperties.Contains(session):
                case InstanceName or Encrypt or HostNameInCertificate or ServerCertificate or Authentication or AdminConnection or SharedMemory:
                    break;
                case ApplicationIntent:
                    builder.ApplicationIntent = value.Equals("read-only", StringComparison.OrdinalIgnoreCase) ? Microsoft.Data.SqlClient.ApplicationIntent.ReadOnly : Microsoft.Data.SqlClient.ApplicationIntent.ReadWrite;
                    break;
                case MultiSubnetFailover:
                    builder.MultiSubnetFailover = bool.Parse(value);
                    break;
                case Pooling:
                    builder.Pooling = bool.Parse(value);
                    break;
                case ServerSpn:
                    builder.ServerSPN = value;
                    break;
                case FailoverPartner:
                    builder.FailoverPartner = value;
                    break;
                case PacketSize:
                    builder.PacketSize = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case ColumnEncryption:
                    builder.ColumnEncryptionSetting = bool.Parse(value) ? SqlConnectionColumnEncryptionSetting.Enabled : SqlConnectionColumnEncryptionSetting.Disabled;
                    break;
                case AttestationProtocol:
                    builder.AttestationProtocol = Enum.Parse<SqlConnectionAttestationProtocol>(value, ignoreCase: true);
                    break;
                case AttestationUrl:
                    builder.EnclaveAttestationUrl = value;
                    break;
                case ApplicationName:
                    builder.ApplicationName = value;
                    break;
                case Workstation:
                    builder.WorkstationID = value;
                    break;
                case Language:
                    builder.CurrentLanguage = value;
                    break;
                default:
                    // Anything else SqlClient understands (its own spelling) passes through; unknown keys fail early with a clear message.
                    try
                    {
                        builder[name] = value;
                    }
                    catch (ArgumentException e)
                    {
                        throw new ArgumentException($"Unknown SQL Server driver property '{name}'.", e);
                    }

                    break;
            }
        }

        return builder;
    }

    /// <summary>
    /// [admin:|np:|lpc:]host[\instance][,port]: a named pipe for socket transport, the dedicated administrator connection
    /// when asked for, shared memory to an instance of this computer (no port: it does not use the network), an instance
    /// name when one is set (with a port only if one is given; SQL Browser finds it otherwise).
    /// </summary>
    internal static string DataSource(ConnectionSettings settings)
    {
        if (settings.Transport == Transport.Socket)
        {
            return "np:" + (settings.SocketPath ?? DefaultPipe);
        }

        var admin = settings.Property(AdminConnection) is { } flag && bool.Parse(flag) ? "admin:" : string.Empty;
        var host = settings.Host.Contains(':', StringComparison.Ordinal) ? $"[{settings.Host}]" : settings.Host;
        var instance = settings.Property(InstanceName) is { Length: > 0 } name ? "\\" + name : string.Empty;
        if (settings.Property(SharedMemory) is { } shared && bool.Parse(shared))
        {
            return "lpc:" + host + instance;
        }

        var port = settings.Port is > 0 ? "," + settings.Port.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return admin + host + instance + port;
    }

    /// <summary>
    /// The TLS mode as SqlClient's options: disable, allow and prefer are optional encryption (SQL Server still encrypts
    /// the login); require is mandatory without checking the certificate; verify-ca and verify-full are mandatory and
    /// checked (SqlClient always checks the host name too). The encrypt property overrides the mode (strict: TDS 8.0).
    /// </summary>
    internal static void ApplyTls(SqlConnectionStringBuilder builder, ConnectionSettings settings)
    {
        var encrypt = settings.Property(Encrypt)?.ToLowerInvariant() switch
        {
            null or "" => settings.Tls.Mode is TlsMode.Disable or TlsMode.Allow or TlsMode.Prefer ? SqlConnectionEncryptOption.Optional : SqlConnectionEncryptOption.Mandatory,
            "optional" => SqlConnectionEncryptOption.Optional,
            "mandatory" => SqlConnectionEncryptOption.Mandatory,
            "strict" => SqlConnectionEncryptOption.Strict,
            var other => throw new ArgumentException($"Unknown encrypt value '{other}': expected optional, mandatory or strict."),
        };
        builder.Encrypt = encrypt;
        builder.TrustServerCertificate = settings.Tls.Mode is TlsMode.Disable or TlsMode.Allow or TlsMode.Prefer or TlsMode.Require;
        if (settings.Property(HostNameInCertificate) is { Length: > 0 } hostName)
        {
            builder.HostNameInCertificate = hostName;
        }

        if (settings.Property(ServerCertificate) is { Length: > 0 } certificate)
        {
            builder.ServerCertificate = certificate;
        }
    }

    /// <summary>The statements that set up a new session from the driver properties (lock timeout, init command).</summary>
    internal static IReadOnlyList<string> SessionSetup(ConnectionSettings settings)
    {
        var statements = new List<string>();
        if (settings.Property(LockTimeout) is { Length: > 0 } timeout)
        {
            statements.Add("SET LOCK_TIMEOUT " + int.Parse(timeout, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        }

        if (settings.Property(InitCommand) is { Length: > 0 } command)
        {
            statements.Add(command);
        }

        return statements;
    }
}
