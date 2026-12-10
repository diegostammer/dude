using System.Globalization;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>
/// Parses and builds MySQL connection strings: URLs (<c>mysql://</c>, <c>mariadb://</c>), JDBC URLs
/// (<c>jdbc:mysql://</c>, <c>jdbc:mariadb://</c>) and <c>key=value;</c> connection strings (<c>Server=…;Database=…</c>).
/// Unknown parameters are kept as driver properties.
/// </summary>
public static class MySqlUrl
{
    public const string DriverId = "mysql";

    public const int DefaultPort = 3306;

    /// <summary>Where Unix servers put their socket when nothing else is said.</summary>
    public const string DefaultSocket = "/var/run/mysqld/mysqld.sock";

    private static readonly string[] Schemes = ["jdbc:mysql://", "jdbc:mariadb://", "mysql://", "mariadb://"];

    public static ConnectionSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        var scheme = Schemes.FirstOrDefault(s => trimmed.StartsWith(s, StringComparison.OrdinalIgnoreCase));
        return scheme switch
        {
            null when trimmed.Contains('=', StringComparison.Ordinal) => FromPairs(ParseKeyValue(trimmed), jdbc: false),
            null => throw new FormatException("Not a MySQL URL or connection string: expected mysql://, jdbc:mysql://, jdbc:mariadb:// or key=value pairs."),
            _ => ParseUrlBody(trimmed[scheme.Length..], jdbc: scheme.StartsWith("jdbc", StringComparison.OrdinalIgnoreCase)),
        };
    }

    /// <summary>Builds a mysql:// URL without the password; driver properties become query parameters.</summary>
    public static string Build(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var url = new StringBuilder("mysql://");
        if (!string.IsNullOrEmpty(settings.User))
        {
            url.Append(Uri.EscapeDataString(settings.User)).Append('@');
        }

        var query = new List<string>();
        if (settings.Transport == Transport.Socket)
        {
            url.Append("localhost");
            query.Add("socket=" + Uri.EscapeDataString(settings.SocketPath ?? DefaultSocket));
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
            query.Add("ssl-mode=" + SslModeName(settings.Tls.Mode));
        }

        AddIf(query, "ssl-ca", settings.Tls.RootCertificate);
        AddIf(query, "ssl-cert", settings.Tls.ClientCertificate);
        AddIf(query, "ssl-key", settings.Tls.ClientKey);
        AddIf(query, "tls-version", settings.Tls.MinimumProtocol);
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
            AddIf(query, "application-name", settings.ApplicationName ?? string.Empty);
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

    /// <summary>The ssl-mode names of the mysql client.</summary>
    public static string SslModeName(TlsMode mode) => mode switch
    {
        TlsMode.Disable => "DISABLED",
        TlsMode.Allow or TlsMode.Prefer => "PREFERRED",
        TlsMode.Require => "REQUIRED",
        TlsMode.VerifyCa => "VERIFY_CA",
        _ => "VERIFY_IDENTITY",
    };

    /// <summary>The ssl-mode spellings of the mysql client, Connector/J, MariaDB Connector/J, libpq and MySqlConnector.</summary>
    private static readonly Dictionary<string, TlsMode> SslModes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["disabled"] = TlsMode.Disable,
        ["disable"] = TlsMode.Disable,
        ["none"] = TlsMode.Disable,
        ["allow"] = TlsMode.Allow,
        ["preferred"] = TlsMode.Prefer,
        ["prefer"] = TlsMode.Prefer,
        ["trust"] = TlsMode.Require,
        ["required"] = TlsMode.Require,
        ["require"] = TlsMode.Require,
        ["verify_ca"] = TlsMode.VerifyCa,
        ["verify-ca"] = TlsMode.VerifyCa,
        ["verifyca"] = TlsMode.VerifyCa,
        ["verify_identity"] = TlsMode.VerifyFull,
        ["verify-identity"] = TlsMode.VerifyFull,
        ["verify-full"] = TlsMode.VerifyFull,
        ["verifyfull"] = TlsMode.VerifyFull,
    };

    public static TlsMode ParseSslMode(string value) =>
        SslModes.TryGetValue(value.Trim(), out var mode) ? mode : throw new FormatException($"Unknown ssl-mode '{value}'.");

    private static void AddIf(List<string> query, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            query.Add(key + "=" + Uri.EscapeDataString(value));
        }
    }

    private static ConnectionSettings ParseUrlBody(string body, bool jdbc)
    {
        // body: [user[:password]@][host[:port]][/db][?query]
        var pairs = new List<KeyValuePair<string, string>>();
        var queryStart = body.IndexOf('?', StringComparison.Ordinal);
        var main = queryStart < 0 ? body : body[..queryStart];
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

        var slash = main.IndexOf('/', StringComparison.Ordinal);
        var authority = slash < 0 ? main : main[..slash];
        var database = slash < 0 ? null : Uri.UnescapeDataString(main[(slash + 1)..]);
        var at = authority.LastIndexOf('@');
        var result = new List<KeyValuePair<string, string>>();
        if (at >= 0)
        {
            var credentials = authority[..at];
            authority = authority[(at + 1)..];
            var colon = credentials.IndexOf(':', StringComparison.Ordinal);
            result.Add(new("user", Uri.UnescapeDataString(colon < 0 ? credentials : credentials[..colon])));
            if (colon >= 0)
            {
                result.Add(new("password", Uri.UnescapeDataString(credentials[(colon + 1)..])));
            }
        }

        if (authority.Length > 0)
        {
            var (host, port) = SplitHostPort(Uri.UnescapeDataString(authority));
            result.Add(new("host", host));
            if (port is { Length: > 0 })
            {
                result.Add(new("port", port));
            }
        }

        if (!string.IsNullOrEmpty(database))
        {
            result.Add(new("database", database));
        }

        result.AddRange(pairs);
        return FromPairs(result, jdbc);
    }

    private static (string Host, string? Port) SplitHostPort(string entry)
    {
        if (entry.StartsWith('['))
        {
            var close = entry.IndexOf(']', StringComparison.Ordinal);
            if (close < 0)
            {
                throw new FormatException($"Unclosed IPv6 address in '{entry}'.");
            }

            var rest = entry[(close + 1)..];
            return (entry[1..close], rest.StartsWith(':') ? rest[1..] : null);
        }

        var colon = entry.LastIndexOf(':');
        return colon < 0 ? (entry, null) : (entry[..colon], entry[(colon + 1)..]);
    }

    /// <summary>Splits "key=value;key2=value2" text; values may be quoted with ' or " (a doubled quote stands for one).</summary>
    internal static List<KeyValuePair<string, string>> ParseKeyValue(string text)
    {
        var result = new List<KeyValuePair<string, string>>();
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ';'))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            var eq = text.IndexOf('=', i);
            if (eq < 0)
            {
                throw new FormatException($"Missing '=' after '{text[i..].Trim()}'.");
            }

            var key = text[i..eq].Trim();
            i = eq + 1;
            while (i < text.Length && text[i] == ' ')
            {
                i++;
            }

            var value = new StringBuilder();
            if (i < text.Length && text[i] is '\'' or '"')
            {
                var quote = text[i++];
                var closed = false;
                while (i < text.Length)
                {
                    var c = text[i++];
                    if (c != quote)
                    {
                        value.Append(c);
                    }
                    else if (i < text.Length && text[i] == quote)
                    {
                        value.Append(quote);
                        i++;
                    }
                    else
                    {
                        closed = true;
                        break;
                    }
                }

                if (!closed)
                {
                    throw new FormatException($"Unterminated quoted value for '{key}'.");
                }
            }
            else
            {
                var end = text.IndexOf(';', i);
                end = end < 0 ? text.Length : end;
                value.Append(text[i..end].TrimEnd());
                i = end;
            }

            result.Add(new(key, value.ToString()));
        }

        return result;
    }

    /// <summary>Connection timeouts: JDBC drivers count milliseconds, everything else seconds.</summary>
    private static int Seconds(string value, bool milliseconds)
    {
        var number = int.Parse(value, CultureInfo.InvariantCulture);
        return milliseconds ? (number + 999) / 1000 : number;
    }

    private static ConnectionSettings FromPairs(IEnumerable<KeyValuePair<string, string>> pairs, bool jdbc)
    {
        var settings = new ConnectionSettings { DriverId = DriverId };
        var tls = new TlsSettings();
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool? useSsl = null;
        var explicitMode = false;
        foreach (var (key, value) in pairs)
        {
            switch (key.ToLowerInvariant().Replace('_', '-').Replace(" ", string.Empty, StringComparison.Ordinal))
            {
                case "host":
                case "server":
                case "datasource":
                case "address":
                case "addr":
                    settings = value.StartsWith('/') ? settings with { Transport = Transport.Socket, SocketPath = value } : settings with { Host = value };
                    break;
                case "socket":
                case "localsocket":
                    settings = settings with { Transport = Transport.Socket, SocketPath = value };
                    break;
                case "pipe":
                case "pipename":
                    settings = settings with { Transport = Transport.Socket, SocketPath = @"\\.\pipe\" + value };
                    break;
                case "port":
                    settings = settings with { Port = int.Parse(value, CultureInfo.InvariantCulture) };
                    break;
                case "database":
                case "initialcatalog":
                case "dbname":
                    settings = settings with { Database = value };
                    break;
                case "user":
                case "userid":
                case "uid":
                case "username":
                    settings = settings with { User = value };
                    break;
                case "password":
                case "pwd":
                    settings = settings with { Password = value };
                    break;
                case "ssl-mode":
                case "sslmode":
                    tls = tls with { Mode = ParseSslMode(value) };
                    explicitMode = true;
                    break;
                case "usessl":
                case "ssl":
                case "requiressl":
                    useSsl = value is "" || bool.Parse(value);
                    break;
                case "ssl-ca":
                case "sslca":
                case "serversslcert":
                case "cacertificatefile":
                    tls = tls with { RootCertificate = value };
                    break;
                case "ssl-cert":
                case "sslcert":
                case "certificatefile":
                    tls = tls with { ClientCertificate = value };
                    break;
                case "ssl-key":
                case "sslkey":
                    tls = tls with { ClientKey = value };
                    break;
                case "certificatepassword":
                    tls = tls with { ClientKeyPassword = value };
                    break;
                case "tls-version":
                case "tlsversion":
                case "enabledsslprotocolsuites":
                case "enabledtlsprotocols":
                case "tlsversions":
                    tls = tls with { MinimumProtocol = MinimumProtocol(value) };
                    break;
                case "ssl-cipher":
                case "tlsciphersuites":
                case "enabledsslciphersuites":
                    properties["tls_cipher_list"] = value;
                    break;
                case "connect-timeout":
                case "connecttimeout":
                case "connectiontimeout":
                case "logintimeout":
                    settings = settings with { ConnectTimeoutSeconds = Seconds(value, jdbc) };
                    break;
                case "command-timeout":
                case "defaultcommandtimeout":
                case "sockettimeout":
                    settings = settings with { CommandTimeoutSeconds = Seconds(value, jdbc) };
                    break;
                case "application-name":
                case "applicationname":
                    settings = settings with { ApplicationName = value };
                    break;
                case "compress":
                case "usecompression":
                case "compression":
                    properties["compression"] = value is "" ? "true" : value.ToLowerInvariant();
                    break;
                case "sessionvariables":
                    properties["init_command"] = "SET " + value;
                    break;
                case "allowpublickeyretrieval":
                    properties["allow_public_key_retrieval"] = value.ToLowerInvariant();
                    break;
                case "serverrsapublickeyfile":
                    properties["server_rsa_public_key_file"] = value;
                    break;
                default:
                    properties[key] = value;
                    break;
            }
        }

        // useSSL=true (Connector/J) asks for TLS unless an explicit ssl mode said more; useSSL=false turns it off.
        if (useSsl is { } ssl && !explicitMode)
        {
            tls = tls with { Mode = ssl ? TlsMode.Require : TlsMode.Disable };
        }

        return settings with { Tls = tls, Properties = properties };
    }

    /// <summary>"TLSv1.2,TLSv1.3" or "1.2" to the lowest version named.</summary>
    private static string MinimumProtocol(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => v.Replace("TLSv", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("TLS", string.Empty, StringComparison.OrdinalIgnoreCase).TrimStart(' ', 'v'))
            .Order(StringComparer.Ordinal)
            .First();
}
