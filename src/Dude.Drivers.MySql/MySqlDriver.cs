using System.Globalization;
using Dude.Sdk;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>MySQL and MariaDB through MySqlConnector, including the products and services that speak their protocol.</summary>
public sealed class MySqlDriver : IDriver
{
    /// <summary>Properties the driver applies itself after connecting (the rest go to the connection string).</summary>
    private static readonly HashSet<string> SessionProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "sql_mode", "ansi_quotes", "time_zone", "init_command", MySqlCleartext.Property, MySqlKerberos.ConfigProperty, MySqlKerberos.CacheProperty,
        MySqlKerberos.KinitProperty, MySqlKerberos.KinitProgramProperty, MySqlAuthentication.Property,
    };

    public static MySqlDriver Instance { get; } = new();

    public DriverInfo Info { get; } = new()
    {
        Id = MySqlUrl.DriverId,
        Name = "MySQL",
        DefaultPort = MySqlUrl.DefaultPort,
        DefaultUser = "root",
        UrlSchemes = ["mysql", "mariadb", "jdbc:mysql", "jdbc:mariadb"],
        CompatibleProducts =
        [
            "MariaDB", "Percona Server", "Percona XtraDB Cluster", "TiDB", "SingleStore", "Amazon Aurora MySQL", "Amazon RDS for MySQL",
            "Amazon RDS for MariaDB", "Azure Database for MySQL", "Google Cloud SQL for MySQL", "PlanetScale", "Vitess",
        ],
        ClientVersion = typeof(MySqlConnection).Assembly.GetName().Version!.ToString(3),
        SupportsSocket = true,
        SchemasAreDatabases = true,
        Properties =
        [
            new("compression", DriverPropertyType.Boolean, "false", "Compress the client/server protocol (helps on slow links).") { Category = "Network" },
            new("keepalive", DriverPropertyType.Number, "0", "Seconds between TCP keep-alive probes (0 = operating system default).") { Category = "Network" },
            new("sql_mode", DriverPropertyType.Text, null, "SQL mode for the session, replacing the server's, e.g. \"STRICT_TRANS_TABLES,ONLY_FULL_GROUP_BY\".") { Category = "Session" },
            new("ansi_quotes", DriverPropertyType.Boolean, "false", "Treat double quotes as identifier quotes (adds ANSI_QUOTES to the SQL mode).") { Category = "Session" },
            new("time_zone", DriverPropertyType.Text, null, "Session time zone, e.g. \"+00:00\" or \"Europe/Berlin\".") { Category = "Session" },
            new("init_command", DriverPropertyType.Text, null, "A statement run after connecting, e.g. \"SET NAMES utf8mb4\".") { Category = "Session" },
            new("interactive", DriverPropertyType.Boolean, "false", "An interactive session: the server's interactive_timeout applies instead of wait_timeout.") { Category = "Session" },
            new("allow_public_key_retrieval", DriverPropertyType.Boolean, "false", "Let caching_sha2_password and sha256_password fetch the server's RSA key without TLS.") { Category = "Security" },
            new("server_rsa_public_key_file", DriverPropertyType.File, null, "The server's RSA public key (PEM), for password exchange without TLS.") { Category = "Security" },
            new("tls_cipher_list", DriverPropertyType.Text, null, "Allowed TLS cipher suites, comma-separated (IANA names, e.g. TLS_AES_256_GCM_SHA384).") { Category = "Security" },
            new(MySqlCleartext.Property, DriverPropertyType.Choice, "never",
                "Send the password as typed when the account asks for it (mysql_clear_password: PAM, LDAP): never; secure = only over TLS with a verified certificate, a socket, this computer or an SSH tunnel; always = over an unencrypted connection too.")
            {
                Category = "Security",
                Choices = ["never", "secure", "always"],
                ConfirmChoices = ["always"],
            },
            new(MySqlAuthentication.Property, DriverPropertyType.Choice, "auto",
                "How to sign in: auto = what the server asks for; ldap_simple = MySQL Enterprise LDAP user and password (sent as typed, TLS only); ldap_sasl = MySQL Enterprise LDAP over SASL (SCRAM-SHA-1, SCRAM-SHA-256 or GSSAPI/Kerberos); kerberos = MySQL Enterprise Kerberos with a ticket.")
            {
                Category = "Security",
                Choices = [.. MySqlAuthentication.Choices],
            },
            new("server_spn", DriverPropertyType.Text, null, "Kerberos service principal: of MariaDB's GSSAPI authentication, of the LDAP server for LDAP SASL GSSAPI (ldap/host), or to replace the one MySQL's Kerberos plugin names, e.g. mariadb/db.example.com.") { Category = "Kerberos" },
            new(MySqlKerberos.ConfigProperty, DriverPropertyType.File, null, "Kerberos configuration file (krb5.conf) for the GSSAPI sign-in; empty uses KRB5_CONFIG or the system's.") { Category = "Kerberos" },
            new(MySqlKerberos.CacheProperty, DriverPropertyType.File, null, "Kerberos ticket cache to sign in with; empty uses KRB5CCNAME or the default cache.") { Category = "Kerberos" },
            new(MySqlKerberos.KinitProperty, DriverPropertyType.Boolean, "false", "Get a Kerberos ticket with kinit for the user and password before connecting (into the ticket cache above).") { Category = "Kerberos" },
            new(MySqlKerberos.KinitProgramProperty, DriverPropertyType.File, "kinit", "The kinit program that gets the ticket.") { Category = "Kerberos" },
            new("allow_load_local_infile", DriverPropertyType.Boolean, "false", "Allow LOAD DATA LOCAL INFILE to read files from this computer.") { Category = "Security" },
        ],
    };

    public SqlDialect Dialect => MySqlDialect.Instance;

    public Sdk.Design.IObjectDesigner Designer => MySqlDesigner.Instance;

    public Sdk.Modeling.IModelSql ModelSql => MySqlModelSql.Instance;

    public Sdk.Editing.DmlBuilder CreateDmlBuilder() => new MySqlDmlBuilder();

    public Sdk.Backup.INativeBackupTools BackupTools => MySqlBackupTools.Instance;

    public ConnectionSettings ParseUrl(string url) => MySqlUrl.Parse(url);

    public string BuildUrl(ConnectionSettings settings) => MySqlUrl.Build(settings);

    public async Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        var builder = ConnectionString(settings);
        var method = MySqlAuthentication.MethodOf(settings);
        if (method == MySqlSignIn.LdapSimple)
        {
            MySqlAuthentication.CheckLdapSimple(settings);
        }

        // LDAP simple sends the password as typed over TLS (checked above), verified or not.
        var policy = method == MySqlSignIn.LdapSimple ? CleartextPolicy.Always : MySqlCleartext.PolicyOf(settings);
        IAsyncDisposable? relay = null;
        if (MySqlAuthentication.UsesProxy(method))
        {
            relay = await StartProxyAsync(settings, method, cancellationToken).ConfigureAwait(false);
            Proxied(builder, ((MySqlAuthProxy)relay).Port);
        }
        else if (policy == CleartextPolicy.Always && MySqlCleartext.NeedsRelay(settings))
        {
            var passthrough = MySqlRelay.Start(builder.Server, (int)builder.Port);
            builder.Server = "127.0.0.1";
            builder.Port = (uint)passthrough.Port;
            relay = passthrough;
        }

        var source = new MySqlDataSourceBuilder(builder.ConnectionString).UseLoggerFactory(new MySqlAuthenticationGuard(policy != CleartextPolicy.Never, settings.User));
        if (MySqlTls.NeedsOwnVerification(settings.Tls))
        {
            var roots = MySqlTls.Roots(settings.Tls);
            source.UseRemoteCertificateValidationCallback((_, certificate, _, errors) => MySqlTls.Verify(certificate, errors, settings.Tls, roots));
        }

        var dataSource = source.Build();
        var connection = dataSource.CreateConnection();
        try
        {
            // Through the proxy, the proxy sets the Kerberos environment for each sign-in itself.
            var kerberos = relay is MySqlAuthProxy ? null : await MySqlKerberos.PrepareAsync(settings, cancellationToken).ConfigureAwait(false);
            await using (kerberos)
            {
                try
                {
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (MySqlException e) when (e.Number == MySqlSession.MustChangePasswordLogin)
                {
                    // The server (disconnect_on_expired_password = ON) closes sessions of expired accounts at login, so a new
                    // password cannot be set from here.
                    throw new PasswordExpiredException(
                        $"The password of {settings.User} has expired and the server refuses to open a session to change it: ask an administrator to set a new one.", e);
                }
                catch (MySqlException e) when (e.Message.Contains($"'{MySqlCleartext.Plugin}' requires a secure connection", StringComparison.Ordinal))
                {
                    throw new CleartextRefusedException(MySqlCleartext.InsecureMessage(settings.User), e);
                }
                catch (System.Security.Authentication.AuthenticationException e)
                {
                    // GSSAPI (Kerberos) or SSPI refused: the library's own message names no cause.
                    throw new System.Security.Authentication.AuthenticationException(KerberosFailure(settings.User, e), e);
                }
            }

            return await MySqlSession.CreateAsync(connection, settings, [dataSource, .. relay is null ? Array.Empty<IAsyncDisposable>() : [relay]], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            await dataSource.DisposeAsync().ConfigureAwait(false);
            if (relay is not null)
            {
                await relay.DisposeAsync().ConfigureAwait(false);
            }

            throw e.Rethrow();
        }
    }

    /// <summary>
    /// The proxy that signs in with LDAP SASL or MySQL's Kerberos plugin; a ticket is got with kinit first when asked,
    /// and each sign-in runs with the data source's Kerberos configuration and ticket cache.
    /// </summary>
    private static async Task<MySqlAuthProxy> StartProxyAsync(ConnectionSettings settings, MySqlSignIn method, CancellationToken cancellationToken)
    {
        var kinit = await MySqlKerberos.PrepareAsync(settings, cancellationToken).ConfigureAwait(false);
        if (kinit is not null)
        {
            await kinit.DisposeAsync().ConfigureAwait(false);
        }

        var environment = settings.WithProperty(MySqlKerberos.KinitProperty, null);
        Func<IMySqlAuthExchange> exchange = method == MySqlSignIn.Kerberos
            ? () => new MySqlKerberosExchange(settings, GssContext)
            : () => new MySqlLdapSaslExchange(settings, GssContext);
        return MySqlAuthProxy.Start(settings, exchange, token => MySqlKerberos.EnterAsync(environment, token));
    }

    /// <summary>The Kerberos contexts the sign-in uses (tests replace it).</summary>
    internal static Func<string, IGssContext> GssContext { get; set; } = target => new NegotiateGssContext(target);

    /// <summary>MySqlConnector talks to the proxy on this computer, without TLS (the proxy has it) and without the password.</summary>
    private static void Proxied(MySqlConnectionStringBuilder builder, int port)
    {
        builder.ConnectionProtocol = MySqlConnectionProtocol.Tcp;
        builder.Server = "127.0.0.1";
        builder.Port = (uint)port;
        builder.SslMode = MySqlSslMode.None;
        builder.SslCa = string.Empty;
        builder.SslCert = string.Empty;
        builder.SslKey = string.Empty;
        builder.Password = string.Empty;
    }

    /// <summary>Why a Kerberos sign-in failed: the cause GSSAPI or SSPI gave (the inner exception), else the refusal itself.</summary>
    internal static string KerberosFailure(string? user, Exception refusal) =>
        $"Kerberos sign-in of {user} failed ({(refusal.InnerException ?? refusal).Message}): check the ticket (kinit), the Kerberos configuration and server_spn (service/host, e.g. mariadb/db.example.com).";

    /// <summary>Maps DUDE settings to a MySqlConnector connection string. Pooling is off: a DUDE session is one server session.</summary>
    public static MySqlConnectionStringBuilder ConnectionString(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var builder = new MySqlConnectionStringBuilder
        {
            Pooling = false,
            AllowUserVariables = true, // @variables in user SQL are the server's, not parameters
            TreatTinyAsBoolean = false, // TINYINT(1) holds numbers; show what is stored
            AllowZeroDateTime = true, // zero dates are read as MySqlDateTime and shown as text
            GuidFormat = MySqlGuidFormat.None, // CHAR(36) and BINARY(16) stay text and bytes
            UserID = settings.User ?? string.Empty,
            Password = settings.Password ?? string.Empty,
            ConnectionTimeout = (uint)Math.Clamp(settings.ConnectTimeoutSeconds, 1, 1024),
            DefaultCommandTimeout = 0, // timeouts cancel through a token, like the user would
            ApplicationName = settings.ApplicationName,
            SslMode = MySqlTls.NeedsOwnVerification(settings.Tls) ? MySqlSslMode.Required : settings.Tls.Mode switch
            {
                TlsMode.Disable => MySqlSslMode.None,
                TlsMode.Allow or TlsMode.Prefer => MySqlSslMode.Preferred,
                TlsMode.Require => MySqlSslMode.Required,
                TlsMode.VerifyCa => MySqlSslMode.VerifyCA,
                _ => MySqlSslMode.VerifyFull,
            },
            TlsVersion = MySqlTls.Versions(settings.Tls.MinimumProtocol),
            TlsCipherSuites = MySqlTls.CipherPolicySupported ? MySqlTls.DefaultCipherSuites : null,
        };

        if (!MySqlTls.NeedsOwnVerification(settings.Tls) && settings.Tls.RootCertificate is { } ca)
        {
            builder.SslCa = ca;
        }

        if (settings.Tls.ClientCertificate is { } certificate)
        {
            builder.SslCert = certificate;
        }

        if (settings.Tls.ClientKey is { } key)
        {
            builder.SslKey = key;
        }

        if (settings.Tls.ClientKeyPassword is { } keyPassword)
        {
            builder.CertificatePassword = keyPassword;
        }

        if (settings.Database is { Length: > 0 } database)
        {
            builder.Database = database;
        }

        if (settings.Transport == Transport.Socket)
        {
            var path = settings.SocketPath ?? MySqlUrl.DefaultSocket;
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // \\server\pipe\name: a Windows named pipe ("." is this computer).
                var parts = path.TrimStart('\\').Split('\\', 3);
                builder.ConnectionProtocol = MySqlConnectionProtocol.Pipe;
                builder.Server = parts[0];
                builder.PipeName = parts.Length == 3 ? parts[2] : "MYSQL";
            }
            else
            {
                builder.ConnectionProtocol = MySqlConnectionProtocol.UnixSocket;
                builder.Server = path;
            }
        }
        else
        {
            builder.Server = settings.Host;
            builder.Port = (uint)settings.PortOr(MySqlUrl.DefaultPort);
        }

        foreach (var (name, value) in settings.Properties)
        {
            switch (name.ToLowerInvariant())
            {
                case var session when SessionProperties.Contains(session):
                    break;
                case "compression":
                    builder.UseCompression = bool.Parse(value);
                    break;
                case "keepalive":
                    builder.Keepalive = uint.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "interactive":
                    builder.InteractiveSession = bool.Parse(value);
                    break;
                case "allow_public_key_retrieval":
                    builder.AllowPublicKeyRetrieval = bool.Parse(value);
                    break;
                case "server_rsa_public_key_file":
                    builder.ServerRsaPublicKeyFile = value;
                    break;
                case "tls_cipher_list":
                    builder.TlsCipherSuites = value;
                    builder.TlsVersion = MySqlTls.VersionsFor(builder.TlsVersion, value);
                    break;
                case "server_spn":
                    builder.ServerSPN = MySqlKerberos.ServicePrincipal(value);
                    break;
                case "allow_load_local_infile":
                    builder.AllowLoadLocalInfile = bool.Parse(value);
                    break;
                default:
                    // Anything else MySqlConnector understands (its own spelling) passes through; unknown keys fail early with a clear message.
                    try
                    {
                        builder[name] = value;
                    }
                    catch (ArgumentException e)
                    {
                        throw new ArgumentException($"Unknown MySQL driver property '{name}'.", e);
                    }

                    break;
            }
        }

        return builder;
    }

    /// <summary>The statements that set up a new session from the driver properties (SQL mode, time zone, init command).</summary>
    internal static IReadOnlyList<string> SessionSetup(ConnectionSettings settings)
    {
        var statements = new List<string>();
        var dialect = MySqlDialect.Instance;
        var mode = settings.Property("sql_mode");
        var ansi = settings.Property("ansi_quotes") is { } quotes && bool.Parse(quotes);
        if (mode is not null)
        {
            var modes = mode.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (ansi && !modes.Contains("ANSI_QUOTES", StringComparer.OrdinalIgnoreCase))
            {
                modes.Add("ANSI_QUOTES");
            }

            statements.Add($"SET SESSION sql_mode = {dialect.StringLiteral(string.Join(',', modes))}");
        }
        else if (ansi)
        {
            statements.Add("SET SESSION sql_mode = CONCAT_WS(',', NULLIF(@@SESSION.sql_mode, ''), 'ANSI_QUOTES')");
        }

        if (settings.Property("time_zone") is { Length: > 0 } zone)
        {
            statements.Add($"SET SESSION time_zone = {dialect.StringLiteral(zone)}");
        }

        if (settings.Property("init_command") is { Length: > 0 } command)
        {
            statements.Add(command);
        }

        return statements;
    }
}
