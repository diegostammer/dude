using System.Globalization;
using Dude.Sdk;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>PostgreSQL through Npgsql, including products that speak its protocol (CockroachDB, YugabyteDB, Redshift, …).</summary>
public sealed class PostgresDriver : IDriver
{
    public static PostgresDriver Instance { get; } = new();

    public DriverInfo Info { get; } = new()
    {
        Id = PostgresUrl.DriverId,
        Name = "PostgreSQL",
        DefaultPort = PostgresUrl.DefaultPort,
        DefaultDatabase = "postgres",
        DefaultUser = "postgres",
        UrlSchemes = ["postgresql", "postgres", "jdbc:postgresql"],
        CompatibleProducts =
        [
            "TimescaleDB", "CockroachDB", "YugabyteDB", "Amazon Redshift", "Amazon Aurora PostgreSQL", "Amazon RDS for PostgreSQL",
            "Google Cloud SQL for PostgreSQL", "AlloyDB", "Azure Database for PostgreSQL", "Supabase", "Neon", "Citus", "Greenplum",
            "EDB Postgres Advanced Server", "ParadeDB", "PgBouncer",
        ],
        ClientVersion = typeof(NpgsqlConnection).Assembly.GetName().Version!.ToString(3),
        SupportsSocket = true,
        Properties =
        [
            new("search_path", DriverPropertyType.Text, null, "Schemas searched for unqualified names, e.g. \"app, public\".") { Category = "Session" },
            new("options", DriverPropertyType.Text, null, "Server settings sent at connect, e.g. \"-c statement_timeout=5min\".") { Category = "Session" },
            new("target_session_attrs", DriverPropertyType.Choice, "any", "Which of several hosts to use.") { Choices = ["any", "read-write", "read-only", "primary", "standby", "prefer-standby"], Category = "Network" },
            new("keepalives_idle", DriverPropertyType.Number, "0", "Seconds between TCP keep-alive probes (0 = operating system default).") { Category = "Network" },
            new("krbsrvname", DriverPropertyType.Text, "postgres", "Kerberos service name for GSSAPI authentication.") { Category = "Security" },
            new("gssencmode", DriverPropertyType.Choice, "prefer", "GSS encryption.") { Choices = ["disable", "prefer", "require"], Category = "Security" },
            new("sslnegotiation", DriverPropertyType.Choice, "postgres", "Start TLS directly (PostgreSQL 17+) or after the PostgreSQL handshake.") { Choices = ["postgres", "direct"], Category = "Security" },
            new("pgbouncer", DriverPropertyType.Boolean, "false", "Behind PgBouncer in transaction or statement mode: no prepared statements, no session state.") { Category = "Pooling" },
            new("read_buffer_size", DriverPropertyType.Number, "8192", "Client read buffer in bytes.") { Category = "Performance" },
        ],
    };

    public SqlDialect Dialect => PostgresDialect.Instance;

    public Sdk.Editing.DmlBuilder CreateDmlBuilder() => new PostgresDmlBuilder();

    /// <summary>pg_dump, pg_restore, psql and pg_dumpall.</summary>
    public Sdk.Backup.INativeBackupTools BackupTools => PostgresBackupTools.Instance;

    /// <summary>Databases, schemas, materialized views, functions, triggers, partitioned tables and partitions.</summary>
    public Sdk.Design.IObjectDesigner Designer => PostgresDesigner.Instance;

    /// <summary>PL/pgSQL routines, through the pldebugger extension.</summary>
    public Sdk.Debugging.IRoutineDebugger Debugger => PostgresDebugger.Instance;

    public Sdk.Routines.IRoutineCaller RoutineCaller => PostgresRoutineCaller.Instance;

    public ConnectionSettings ParseUrl(string url) => PostgresUrl.Parse(url);

    public string BuildUrl(ConnectionSettings settings) => PostgresUrl.Build(settings);

    public async Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        var builder = ConnectionString(settings);
        var dataSource = new NpgsqlDataSourceBuilder(builder.ConnectionString);
        dataSource.EnableUnmappedTypes(); // user-defined enums and ranges read as text and ranges instead of failing
        PostgresTls.Apply(dataSource, settings.Tls);
        var source = dataSource.Build();
        var connection = source.CreateConnection();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return await PostgresSession.CreateAsync(source, connection, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            await source.DisposeAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }
    }

    /// <summary>Maps DUDE settings to an Npgsql connection string. Pooling is off: a DUDE session is one server session.</summary>
    public static NpgsqlConnectionStringBuilder ConnectionString(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Pooling = false,
            IncludeErrorDetail = true,
            Database = settings.Database,
            Username = settings.User,
            Password = settings.Password,
            Timeout = Math.Clamp(settings.ConnectTimeoutSeconds, 0, 1024),
            CommandTimeout = Math.Max(0, settings.CommandTimeoutSeconds),
            ApplicationName = settings.ApplicationName,
            SslMode = settings.Tls.Mode switch
            {
                TlsMode.Disable => SslMode.Disable,
                TlsMode.Allow => SslMode.Allow,
                TlsMode.Prefer => SslMode.Prefer,
                TlsMode.Require => SslMode.Require,
                TlsMode.VerifyCa => SslMode.VerifyCA,
                _ => SslMode.VerifyFull,
            },
            RootCertificate = settings.Tls.RootCertificate,
            SslCertificate = settings.Tls.ClientCertificate,
            SslKey = settings.Tls.ClientKey,
            SslPassword = settings.Tls.ClientKeyPassword,
        };

        if (settings.Transport == Transport.Socket)
        {
            builder.Host = settings.SocketPath;
            builder.Port = settings.PortOr(PostgresUrl.DefaultPort);
        }
        else if (settings.Host.Contains(',', StringComparison.Ordinal))
        {
            // Several hosts: libpq lists hosts and ports separately; Npgsql wants host:port pairs.
            var hosts = settings.Host.Split(',');
            var ports = (settings.Property("port") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
            builder.Host = string.Join(',', hosts.Select((h, i) => $"{h}:{(i < ports.Length ? ports[i] : settings.PortOr(PostgresUrl.DefaultPort).ToString(CultureInfo.InvariantCulture))}"));
        }
        else
        {
            builder.Host = settings.Host;
            builder.Port = settings.PortOr(PostgresUrl.DefaultPort);
        }

        foreach (var (key, value) in settings.Properties)
        {
            switch (key.ToLowerInvariant())
            {
                case "port":
                    break;
                case "search_path":
                    builder.SearchPath = value;
                    break;
                case "application_name":
                    builder.ApplicationName = value;
                    break;
                case "options":
                    builder.Options = value;
                    break;
                case "target_session_attrs":
                    builder.TargetSessionAttributes = value;
                    break;
                case "keepalives_idle":
                    builder.KeepAlive = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "krbsrvname":
                    builder.KerberosServiceName = value;
                    break;
                case "gssencmode":
                    builder.GssEncryptionMode = value.ToLowerInvariant() switch
                    {
                        "disable" => GssEncryptionMode.Disable,
                        "require" => GssEncryptionMode.Require,
                        _ => GssEncryptionMode.Prefer,
                    };
                    break;
                case "sslnegotiation":
                    builder.SslNegotiation = value.Equals("direct", StringComparison.OrdinalIgnoreCase) ? SslNegotiation.Direct : SslNegotiation.Postgres;
                    break;
                case "pgbouncer":
                    if (bool.Parse(value))
                    {
                        builder.NoResetOnClose = true;
                        builder.MaxAutoPrepare = 0;
                    }

                    break;
                case "read_buffer_size":
                    builder.ReadBufferSize = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                default:
                    // Anything else Npgsql understands (its own spelling) passes through; unknown keys fail early with a clear message.
                    try
                    {
                        builder[key] = value;
                    }
                    catch (ArgumentException e)
                    {
                        throw new ArgumentException($"Unknown PostgreSQL driver property '{key}'.", e);
                    }

                    break;
            }
        }

        return builder;
    }
}
