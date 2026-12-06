using System.Data.Common;
using System.Globalization;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Parses and builds SQL Server connection strings: URLs (<c>sqlserver://</c>, <c>mssql://</c>), JDBC URLs
/// (<c>jdbc:sqlserver://host\instance:port;databaseName=…</c>) and ADO.NET connection strings
/// (<c>Server=tcp:host\instance,port;Database=…</c>). Keywords are read in any of their spellings; what is not a
/// connection setting becomes a driver property.
/// </summary>
public static class SqlServerUrl
{
    public const string DriverId = "sqlserver";

    public const int DefaultPort = 1433;

    private static readonly string[] UrlSchemes = ["sqlserver://", "mssql://"];

    private const string JdbcScheme = "jdbc:sqlserver://";

    /// <summary>The spellings of every keyword DUDE reads itself (ADO.NET, JDBC, URL), and the setting each one fills.</summary>
    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["user"] = "user",
        ["user id"] = "user",
        ["userid"] = "user",
        ["uid"] = "user",
        ["username"] = "user",
        ["password"] = "password",
        ["pwd"] = "password",
        ["server"] = "host",
        ["data source"] = "host",
        ["datasource"] = "host",
        ["address"] = "host",
        ["addr"] = "host",
        ["network address"] = "host",
        ["servername"] = "host",
        ["host"] = "host",
        ["port"] = "port",
        ["portnumber"] = "port",
        ["database"] = "database",
        ["databasename"] = "database",
        ["initial catalog"] = "database",
        ["instance"] = "instance",
        ["instancename"] = "instance",
        ["encrypt"] = "encrypt",
        ["trustservercertificate"] = "trust",
        ["trust server certificate"] = "trust",
        ["hostnameincertificate"] = SqlServerDriver.HostNameInCertificate,
        ["host name in certificate"] = SqlServerDriver.HostNameInCertificate,
        ["servercertificate"] = SqlServerDriver.ServerCertificate,
        ["server certificate"] = SqlServerDriver.ServerCertificate,
        ["connect timeout"] = "connect-timeout",
        ["connection timeout"] = "connect-timeout",
        ["timeout"] = "connect-timeout",
        ["logintimeout"] = "connect-timeout",
        ["connect-timeout"] = "connect-timeout",
        ["connecttimeout"] = "connect-timeout",
        ["command timeout"] = "command-timeout",
        ["querytimeout"] = "command-timeout",
        ["command-timeout"] = "command-timeout",
        ["commandtimeout"] = "command-timeout",
        ["application name"] = "application-name",
        ["applicationname"] = "application-name",
        ["app"] = "application-name",
        ["application-name"] = "application-name",
        ["integrated security"] = "integrated",
        ["integratedsecurity"] = "integrated",
        ["trusted_connection"] = "integrated",
        ["authenticationscheme"] = "scheme",
        ["authentication"] = SqlServerDriver.Authentication,
        ["applicationintent"] = SqlServerDriver.ApplicationIntent,
        ["application intent"] = SqlServerDriver.ApplicationIntent,
        ["multisubnetfailover"] = SqlServerDriver.MultiSubnetFailover,
        ["multi subnet failover"] = SqlServerDriver.MultiSubnetFailover,
        ["serverspn"] = SqlServerDriver.ServerSpn,
        ["server spn"] = SqlServerDriver.ServerSpn,
        ["failoverpartner"] = SqlServerDriver.FailoverPartner,
        ["failover partner"] = SqlServerDriver.FailoverPartner,
        ["packetsize"] = SqlServerDriver.PacketSize,
        ["packet size"] = SqlServerDriver.PacketSize,
        ["columnencryptionsetting"] = SqlServerDriver.ColumnEncryption,
        ["column encryption setting"] = SqlServerDriver.ColumnEncryption,
        ["enclaveattestationurl"] = SqlServerDriver.AttestationUrl,
        ["enclave attestation url"] = SqlServerDriver.AttestationUrl,
        ["enclaveattestationprotocol"] = SqlServerDriver.AttestationProtocol,
        ["attestation protocol"] = SqlServerDriver.AttestationProtocol,
        ["workstationid"] = SqlServerDriver.Workstation,
        ["workstation id"] = SqlServerDriver.Workstation,
        ["wsid"] = SqlServerDriver.Workstation,
        ["current language"] = SqlServerDriver.Language,
        ["language"] = SqlServerDriver.Language,
    };

    /// <summary>JDBC options that have no meaning for this client (statement pooling, Java trust stores, …): they are dropped.</summary>
    private static readonly HashSet<string> JdbcOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "sendStringParametersAsUnicode", "selectMethod", "responseBuffering", "lastUpdateCount", "xopenStates", "disableStatementPooling",
        "statementPoolingCacheSize", "useBulkCopyForBatchInsert", "trustStore", "trustStorePassword", "trustStoreType", "sendTimeAsDatetime",
        "useFmtOnly", "cancelQueryTimeout", "socketTimeout", "lockTimeout", "jaasConfigurationName", "realm", "serverPreparedStatementDiscardThreshold",
        "enablePrepareOnFirstPreparedStatementCall", "prepareMethod", "delayLoadingLobs", "sendTemporalDataTypesAsStringForBulkCopy", "keyStoreAuthentication",
        "keyStoreLocation", "keyStoreSecret", "keyStorePrincipalId", "msiClientId", "aadSecurePrincipalId", "aadSecurePrincipalSecret", "accessToken",
        "accessTokenCallbackClass", "gsscredential", "fips", "fipsProvider", "sslProtocol", "maxResultBuffer", "replication", "datetimeParameterType",
        "clientCertificate", "clientKey", "clientKeyPassword", "socketFactoryClass", "socketFactoryConstructorArg", "useDefaultGSSCredential",
    };

    /// <summary>The JDBC and ADO.NET names of the authentication methods, and DUDE's.</summary>
    private static readonly Dictionary<string, string> AuthenticationNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SqlPassword"] = SqlServerAuth.Sql,
        ["Sql Password"] = SqlServerAuth.Sql,
        ["NotSpecified"] = SqlServerAuth.Sql,
        ["ActiveDirectoryPassword"] = SqlServerAuth.EntraPassword,
        ["Active Directory Password"] = SqlServerAuth.EntraPassword,
        ["ActiveDirectoryInteractive"] = SqlServerAuth.EntraInteractive,
        ["Active Directory Interactive"] = SqlServerAuth.EntraInteractive,
        ["ActiveDirectoryDeviceCodeFlow"] = SqlServerAuth.EntraDeviceCode,
        ["Active Directory Device Code Flow"] = SqlServerAuth.EntraDeviceCode,
        ["ActiveDirectoryServicePrincipal"] = SqlServerAuth.EntraServicePrincipal,
        ["Active Directory Service Principal"] = SqlServerAuth.EntraServicePrincipal,
        ["ActiveDirectoryManagedIdentity"] = SqlServerAuth.EntraManagedIdentity,
        ["Active Directory Managed Identity"] = SqlServerAuth.EntraManagedIdentity,
        ["ActiveDirectoryMSI"] = SqlServerAuth.EntraManagedIdentity,
        ["Active Directory MSI"] = SqlServerAuth.EntraManagedIdentity,
        ["ActiveDirectoryDefault"] = SqlServerAuth.EntraDefault,
        ["Active Directory Default"] = SqlServerAuth.EntraDefault,
        ["ActiveDirectoryIntegrated"] = SqlServerAuth.EntraIntegrated,
        ["Active Directory Integrated"] = SqlServerAuth.EntraIntegrated,
        ["ActiveDirectoryWorkloadIdentity"] = SqlServerAuth.EntraWorkloadIdentity,
        ["Active Directory Workload Identity"] = SqlServerAuth.EntraWorkloadIdentity,
    };

    public static ConnectionSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.StartsWith(JdbcScheme, StringComparison.OrdinalIgnoreCase))
        {
            return ParseJdbc(trimmed[JdbcScheme.Length..]);
        }

        var scheme = UrlSchemes.FirstOrDefault(s => trimmed.StartsWith(s, StringComparison.OrdinalIgnoreCase));
        return scheme switch
        {
            null when trimmed.Contains('=', StringComparison.Ordinal) => FromPairs(ParseKeyValue(trimmed), jdbc: false),
            null => throw new FormatException("Not a SQL Server URL or connection string: expected sqlserver://, jdbc:sqlserver:// or key=value pairs."),
            _ => ParseUrlBody(trimmed[scheme.Length..]),
        };
    }

    /// <summary>Builds a sqlserver:// URL without the password; driver properties become query parameters.</summary>
    public static string Build(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var url = new StringBuilder("sqlserver://");
        if (!string.IsNullOrEmpty(settings.User))
        {
            url.Append(Uri.EscapeDataString(settings.User)).Append('@');
        }

        var query = new List<string>();
        if (settings.Transport == Transport.Socket)
        {
            url.Append("localhost");
            query.Add("pipe=" + Uri.EscapeDataString(settings.SocketPath ?? SqlServerDriver.DefaultPipe));
        }
        else
        {
            url.Append(settings.Host.Contains(':', StringComparison.Ordinal) ? $"[{settings.Host}]" : settings.Host);
            if (settings.Port is > 0 and not DefaultPort)
            {
                url.Append(':').Append(settings.Port.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        url.Append('/');
        if (!string.IsNullOrEmpty(settings.Database))
        {
            url.Append(Uri.EscapeDataString(settings.Database));
        }

        if (settings.Tls.Mode != TlsMode.Prefer)
        {
            query.Add("tls=" + TlsName(settings.Tls.Mode));
        }

        if (settings.ConnectTimeoutSeconds != 15)
        {
            query.Add("connect-timeout=" + settings.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        }

        if (settings.CommandTimeoutSeconds > 0)
        {
            query.Add("command-timeout=" + settings.CommandTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        }

        if (settings.ApplicationName is not "DUDE")
        {
            query.Add("application-name=" + Uri.EscapeDataString(settings.ApplicationName ?? string.Empty));
        }

        foreach (var (key, value) in settings.Properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            query.Add(Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(value));
        }

        if (query.Count > 0)
        {
            url.Append('?').Append(string.Join('&', query));
        }

        return url.ToString();
    }

    /// <summary>DUDE's names of the TLS modes, as sqlserver:// URLs write them.</summary>
    public static string TlsName(TlsMode mode) => mode switch
    {
        TlsMode.Disable => "disable",
        TlsMode.Allow => "allow",
        TlsMode.Prefer => "prefer",
        TlsMode.Require => "require",
        TlsMode.VerifyCa => "verify-ca",
        _ => "verify-full",
    };

    private static readonly Dictionary<string, TlsMode> TlsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["disable"] = TlsMode.Disable,
        ["allow"] = TlsMode.Allow,
        ["prefer"] = TlsMode.Prefer,
        ["require"] = TlsMode.Require,
        ["verify-ca"] = TlsMode.VerifyCa,
        ["verify-full"] = TlsMode.VerifyFull,
    };

    /// <summary>Key/value pairs of an ADO.NET connection string, in order (quoting and escaping as ADO.NET reads them).</summary>
    internal static List<KeyValuePair<string, string>> ParseKeyValue(string text)
    {
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = text;
        }
        catch (ArgumentException e)
        {
            throw new FormatException($"Not a valid connection string: {e.Message}", e);
        }

        return [.. builder.Keys.Cast<string>().Select(k => new KeyValuePair<string, string>(k, Convert.ToString(builder[k], CultureInfo.InvariantCulture)!))];
    }

    /// <summary>jdbc:sqlserver://[serverName[\instanceName][:portNumber]][;property=value[;property=value]]</summary>
    private static ConnectionSettings ParseJdbc(string body)
    {
        var parts = JdbcParts(body);
        var pairs = new List<KeyValuePair<string, string>>();
        var authority = parts.Count == 0 || parts[0].Contains('=', StringComparison.Ordinal) ? string.Empty : parts[0];
        if (authority.Length > 0)
        {
            AddAuthority(pairs, authority);
        }

        foreach (var part in parts.Skip(authority.Length > 0 ? 1 : 0))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            var key = (eq < 0 ? part : part[..eq]).Trim();
            var value = eq < 0 ? string.Empty : part[(eq + 1)..].Trim();

            if (!JdbcOnly.Contains(key))
            {
                pairs.Add(new(key, value));
            }
        }

        return FromPairs(pairs, jdbc: true);
    }

    /// <summary>
    /// The ";"-separated parts of a JDBC URL body. A value in braces may hold ";" and "}" (doubled as "}}"): the braces go,
    /// the doubled brace becomes one.
    /// </summary>
    internal static List<string> JdbcParts(string body)
    {
        var parts = new List<string>();
        var part = new StringBuilder();
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '{' && i > 0 && body[i - 1] == '=')
            {
                for (i++; i < body.Length; i++)
                {
                    if (body[i] == '}')
                    {
                        if (i + 1 < body.Length && body[i + 1] == '}')
                        {
                            part.Append('}');
                            i++;
                            continue;
                        }

                        break;
                    }

                    part.Append(body[i]);
                }
            }
            else if (c == ';')
            {
                Add();
            }
            else
            {
                part.Append(c);
            }
        }

        Add();
        return parts;

        void Add()
        {
            if (part.Length > 0)
            {
                parts.Add(part.ToString());
                part.Clear();
            }
        }
    }

    /// <summary>sqlserver://[user[:password]@][host[\instance][:port]][/database][?key=value&amp;…]</summary>
    private static ConnectionSettings ParseUrlBody(string body)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        var queryStart = body.IndexOf('?', StringComparison.Ordinal);
        var main = queryStart < 0 ? body : body[..queryStart];
        var slash = main.IndexOf('/', StringComparison.Ordinal);
        var authority = slash < 0 ? main : main[..slash];
        var database = slash < 0 ? null : Uri.UnescapeDataString(main[(slash + 1)..]);
        var at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            var credentials = authority[..at];
            authority = authority[(at + 1)..];
            var colon = credentials.IndexOf(':', StringComparison.Ordinal);
            pairs.Add(new("user", Uri.UnescapeDataString(colon < 0 ? credentials : credentials[..colon])));
            if (colon >= 0)
            {
                pairs.Add(new("password", Uri.UnescapeDataString(credentials[(colon + 1)..])));
            }
        }

        if (authority.Length > 0)
        {
            AddAuthority(pairs, Uri.UnescapeDataString(authority));
        }

        if (!string.IsNullOrEmpty(database))
        {
            pairs.Add(new("database", database));
        }

        if (queryStart >= 0)
        {
            foreach (var part in body[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=', StringComparison.Ordinal);
                var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
                var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
                pairs.Add(new(key, value));
            }
        }

        return FromPairs(pairs, jdbc: false);
    }

    /// <summary>host[\instance][:port] of a URL ([::1] for IPv6 addresses).</summary>
    private static void AddAuthority(List<KeyValuePair<string, string>> pairs, string authority)
    {
        string host;
        string? port = null;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']', StringComparison.Ordinal);
            host = close < 0 ? authority[1..] : authority[1..close];
            var rest = close < 0 ? string.Empty : authority[(close + 1)..];
            port = rest.StartsWith(':') ? rest[1..] : null;
        }
        else
        {
            var colon = authority.LastIndexOf(':');
            host = colon < 0 ? authority : authority[..colon];
            port = colon < 0 ? null : authority[(colon + 1)..];
        }

        var backslash = host.IndexOf('\\', StringComparison.Ordinal);
        if (backslash >= 0)
        {
            pairs.Add(new("instance", host[(backslash + 1)..]));
            host = host[..backslash];
        }

        pairs.Add(new("host", host));
        if (port is { Length: > 0 })
        {
            pairs.Add(new("port", port));
        }
    }

    /// <summary>
    /// The settings that pairs describe. "host" may be an ADO.NET data source (<c>tcp:host\instance,port</c>,
    /// <c>np:\\host\pipe\sql\query</c>); encrypt and trustServerCertificate together give the TLS mode.
    /// </summary>
    private static ConnectionSettings FromPairs(IEnumerable<KeyValuePair<string, string>> pairs, bool jdbc)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var settings = new ConnectionSettings { DriverId = DriverId };
        string? encrypt = null;
        bool? trust = null;
        TlsMode? tls = null;
        foreach (var (rawKey, value) in pairs)
        {
            var key = Synonyms.TryGetValue(rawKey, out var known) ? known : rawKey;
            switch (key.ToLowerInvariant())
            {
                case "user":
                    settings = settings with { User = value };
                    break;
                case "password":
                    settings = settings with { Password = value };
                    break;
                case "host":
                    settings = DataSource(settings, value, properties);
                    break;
                case "port":
                    settings = settings with { Port = int.Parse(value, CultureInfo.InvariantCulture) };
                    break;
                case "database":
                    settings = settings with { Database = value };
                    break;
                case "instance":
                    properties[SqlServerDriver.InstanceName] = value;
                    break;
                case "pipe":
                    settings = settings with { Transport = Transport.Socket, SocketPath = value };
                    break;
                case "encrypt":
                    encrypt = value.Trim().ToLowerInvariant();
                    break;
                case "trust":
                    trust = Flag(value);
                    break;
                case "tls":
                    tls = TlsNames.TryGetValue(value, out var mode) ? mode : throw new FormatException($"Unknown TLS mode '{value}'.");
                    break;
                case "connect-timeout":
                    settings = settings with { ConnectTimeoutSeconds = int.Parse(value, CultureInfo.InvariantCulture) };
                    break;
                case "command-timeout":
                    settings = settings with { CommandTimeoutSeconds = int.Parse(value, CultureInfo.InvariantCulture) };
                    break;
                case "application-name":
                    settings = settings with { ApplicationName = value.Length == 0 ? null : value };
                    break;
                case "integrated":
                    if (value.Equals("sspi", StringComparison.OrdinalIgnoreCase) || Flag(value))
                    {
                        properties[SqlServerDriver.Authentication] = SqlServerAuth.Windows;
                    }

                    break;
                case "scheme":
                    // JDBC's JavaKerberos and NTLM both mean the operating system's sign-in here (Kerberos on Linux and macOS).
                    properties[SqlServerDriver.Authentication] = SqlServerAuth.Windows;
                    break;
                case SqlServerDriver.Authentication:
                    properties[key] = AuthenticationNames.TryGetValue(value.Trim(), out var method) ? method
                        : SqlServerAuth.All.Contains(value, StringComparer.OrdinalIgnoreCase) ? value.ToLowerInvariant()
                        : throw new FormatException($"Unknown authentication method '{value}'.");
                    break;
                case SqlServerDriver.ColumnEncryption:
                    properties[key] = value.Equals("enabled", StringComparison.OrdinalIgnoreCase) || Flag(value) ? "true" : "false";
                    break;
                case SqlServerDriver.ApplicationIntent:
                    properties[key] = value.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal)
                        .Equals("readonly", StringComparison.OrdinalIgnoreCase) ? "read-only" : "read-write";
                    break;
                case SqlServerDriver.MultiSubnetFailover:
                    properties[key] = Flag(value) ? "true" : "false";
                    break;
                default:
                    properties[key] = value;
                    break;
            }
        }

        settings = settings with { Tls = settings.Tls with { Mode = tls ?? TlsFrom(encrypt, trust, properties, jdbc) } };
        return settings with { Properties = properties };
    }

    /// <summary>
    /// The TLS mode of encrypt and trustServerCertificate: optional (or false) → prefer; mandatory (or true) → verify-full,
    /// or require when the certificate is trusted unchecked; strict → verify-full plus the "encrypt" property. Without
    /// encrypt, ADO.NET and JDBC encrypt and verify (their default since 2022) and DUDE's own URLs prefer.
    /// </summary>
    internal static TlsMode TlsFrom(string? encrypt, bool? trust, Dictionary<string, string> properties, bool jdbc)
    {
        switch (encrypt)
        {
            case "strict":
                properties[SqlServerDriver.Encrypt] = "strict";
                return TlsMode.VerifyFull;
            case "false" or "no" or "optional":
                return TlsMode.Prefer;
            case "true" or "yes" or "mandatory":
                return trust == true ? TlsMode.Require : TlsMode.VerifyFull;
            case null:
                return trust == true ? TlsMode.Require : jdbc ? TlsMode.VerifyFull : TlsMode.Prefer;
            default:
                throw new FormatException($"Unknown encrypt value '{encrypt}': expected optional, mandatory or strict.");
        }
    }

    /// <summary>
    /// Reads an ADO.NET data source: an optional protocol (tcp:, np:, lpc:, admin:), the host (".", "(local)" and
    /// "(localdb)\…" included), an instance after "\" and a port after ",".
    /// </summary>
    internal static ConnectionSettings DataSource(ConnectionSettings settings, string value, Dictionary<string, string> properties)
    {
        var source = value.Trim();
        if (source.StartsWith("np:", StringComparison.OrdinalIgnoreCase))
        {
            return settings with { Transport = Transport.Socket, SocketPath = source[3..] };
        }

        var protocol = source.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 && source[..colon] is { } prefix
            && prefix.ToLowerInvariant() is "tcp" or "lpc" or "admin" ? prefix.ToLowerInvariant() : null;
        if (protocol is not null)
        {
            source = source[(protocol.Length + 1)..];
            if (protocol == "admin")
            {
                properties[SqlServerDriver.AdminConnection] = "true";
            }
            else if (protocol == "lpc")
            {
                properties[SqlServerDriver.SharedMemory] = "true";
            }
        }

        int? port = null;
        var comma = source.LastIndexOf(',');
        if (comma >= 0)
        {
            port = int.Parse(source[(comma + 1)..].Trim(), CultureInfo.InvariantCulture);
            source = source[..comma];
        }

        var backslash = source.IndexOf('\\', StringComparison.Ordinal);
        if (backslash >= 0 && !source.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase))
        {
            properties[SqlServerDriver.InstanceName] = source[(backslash + 1)..];
            source = source[..backslash];
        }

        source = source.Trim('[', ']');
        return settings with { Host = source is "." or "(local)" ? "localhost" : source, Port = port ?? settings.Port };
    }

    /// <summary>true/yes/1 (any case) is true; anything else false.</summary>
    internal static bool Flag(string value) => value.Trim().ToLowerInvariant() is "true" or "yes" or "1";
}
