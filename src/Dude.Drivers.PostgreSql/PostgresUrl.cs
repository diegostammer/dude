using System.Globalization;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// Parses and builds PostgreSQL connection strings: URLs (<c>postgresql://</c>, <c>postgres://</c>), JDBC URLs
/// (<c>jdbc:postgresql://</c>, <c>jdbc:postgresql:db</c>) and libpq key/value strings (<c>host=… dbname=…</c>).
/// Unknown parameters are kept as driver properties.
/// </summary>
public static class PostgresUrl
{
    public const string DriverId = "postgresql";

    public const int DefaultPort = 5432;

    private static readonly string[] Schemes = ["jdbc:postgresql://", "jdbc:postgresql:", "postgresql://", "postgres://"];

    public static ConnectionSettings Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        var scheme = Schemes.FirstOrDefault(s => trimmed.StartsWith(s, StringComparison.OrdinalIgnoreCase));
        return scheme switch
        {
            null when trimmed.Contains('=', StringComparison.Ordinal) => FromPairs(ParseKeyValue(trimmed)),
            null => throw new FormatException("Not a PostgreSQL URL or connection string: expected postgresql://, jdbc:postgresql: or key=value pairs."),
            "jdbc:postgresql:" => ParseUrlBody("/" + trimmed[scheme.Length..], jdbc: true),
            _ => ParseUrlBody(trimmed[scheme.Length..], jdbc: scheme.StartsWith("jdbc", StringComparison.OrdinalIgnoreCase)),
        };
    }

    /// <summary>Builds a postgresql:// URL without the password; driver properties become query parameters.</summary>
    public static string Build(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var url = new StringBuilder("postgresql://");
        if (!string.IsNullOrEmpty(settings.User))
        {
            url.Append(Uri.EscapeDataString(settings.User)).Append('@');
        }

        var query = new List<string>();
        if (settings.Transport == Transport.Socket)
        {
            query.Add("host=" + Uri.EscapeDataString(settings.SocketPath ?? "/var/run/postgresql"));
        }
        else
        {
            url.Append(settings.Host.Contains(':', StringComparison.Ordinal) && !settings.Host.Contains(',', StringComparison.Ordinal) ? $"[{settings.Host}]" : settings.Host);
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
            query.Add("sslmode=" + SslModeName(settings.Tls.Mode));
        }

        AddIf(query, "sslrootcert", settings.Tls.RootCertificate);
        AddIf(query, "sslcert", settings.Tls.ClientCertificate);
        AddIf(query, "sslkey", settings.Tls.ClientKey);
        if (settings.ConnectTimeoutSeconds != 15)
        {
            query.Add("connect_timeout=" + settings.ConnectTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        }

        if (settings.ApplicationName is not "DUDE")
        {
            AddIf(query, "application_name", settings.ApplicationName ?? string.Empty);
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

    public static string SslModeName(TlsMode mode) => mode switch
    {
        TlsMode.Disable => "disable",
        TlsMode.Allow => "allow",
        TlsMode.Prefer => "prefer",
        TlsMode.Require => "require",
        TlsMode.VerifyCa => "verify-ca",
        _ => "verify-full",
    };

    /// <summary>The sslmode values libpq (and the JDBC driver's spelling) accept, case-insensitively.</summary>
    private static readonly Dictionary<string, TlsMode> SslModes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["disable"] = TlsMode.Disable,
        ["allow"] = TlsMode.Allow,
        ["prefer"] = TlsMode.Prefer,
        ["require"] = TlsMode.Require,
        ["verify-ca"] = TlsMode.VerifyCa,
        ["verifyca"] = TlsMode.VerifyCa,
        ["verify-full"] = TlsMode.VerifyFull,
        ["verifyfull"] = TlsMode.VerifyFull,
    };

    public static TlsMode ParseSslMode(string value) =>
        SslModes.TryGetValue(value.Trim(), out var mode) ? mode : throw new FormatException($"Unknown sslmode '{value}'.");

    private static void AddIf(List<string> query, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            query.Add(key + "=" + Uri.EscapeDataString(value));
        }
    }

    private static ConnectionSettings ParseUrlBody(string body, bool jdbc)
    {
        // body: [user[:password]@][hosts][/db][?query]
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
            var hosts = new List<string>();
            var ports = new List<string>();
            foreach (var entry in authority.Split(','))
            {
                var (host, port) = SplitHostPort(Uri.UnescapeDataString(entry));
                hosts.Add(host);
                ports.Add(port ?? string.Empty);
            }

            result.Add(new("host", string.Join(',', hosts)));
            if (ports.Any(p => p.Length > 0))
            {
                result.Add(new("port", string.Join(',', ports.Select(p => p.Length == 0 ? DefaultPort.ToString(CultureInfo.InvariantCulture) : p))));
            }
        }

        if (!string.IsNullOrEmpty(database))
        {
            result.Add(new("dbname", database));
        }

        foreach (var pair in pairs)
        {
            // JDBC spells some parameters differently.
            var key = jdbc ? pair.Key switch
            {
                "ssl" => pair.Value is "true" or "" ? "sslmode-jdbc-ssl" : "sslmode-jdbc-nossl",
                "sslfactory" => "sslfactory",
                "loginTimeout" or "connectTimeout" => "connect_timeout",
                "ApplicationName" => "application_name",
                "currentSchema" => "search_path",
                _ => pair.Key,
            } : pair.Key;
            result.Add(new(key, pair.Value));
        }

        return FromPairs(result);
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

            var host = entry[1..close];
            var rest = entry[(close + 1)..];
            return (host, rest.StartsWith(':') ? rest[1..] : null);
        }

        var colon = entry.LastIndexOf(':');
        return colon < 0 ? (entry, null) : (entry[..colon], entry[(colon + 1)..]);
    }

    /// <summary>Splits libpq key/value text, honouring single quotes and backslash escapes inside them.</summary>
    internal static List<KeyValuePair<string, string>> ParseKeyValue(string text)
    {
        var result = new List<KeyValuePair<string, string>>();
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            var keyStart = i;
            while (i < text.Length && text[i] != '=' && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var key = text[keyStart..i];
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length || text[i] != '=')
            {
                throw new FormatException($"Missing '=' after '{key}'.");
            }

            i++;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var value = new StringBuilder();
            if (i < text.Length && text[i] == '\'')
            {
                i++;
                var closed = false;
                while (i < text.Length)
                {
                    var c = text[i++];
                    if (c == '\\' && i < text.Length)
                    {
                        value.Append(text[i++]);
                    }
                    else if (c == '\'')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        value.Append(c);
                    }
                }

                if (!closed)
                {
                    throw new FormatException($"Unterminated quoted value for '{key}'.");
                }
            }
            else
            {
                while (i < text.Length && !char.IsWhiteSpace(text[i]))
                {
                    var c = text[i++];
                    value.Append(c == '\\' && i < text.Length ? text[i++] : c);
                }
            }

            result.Add(new(key, value.ToString()));
        }

        return result;
    }

    private static ConnectionSettings FromPairs(IEnumerable<KeyValuePair<string, string>> pairs)
    {
        var settings = new ConnectionSettings { DriverId = DriverId };
        var tls = new TlsSettings();
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var jdbcSsl = (bool?)null;
        foreach (var (key, value) in pairs)
        {
            switch (key.ToLowerInvariant())
            {
                case "host":
                case "hostaddr":
                    settings = value.StartsWith('/') || value.StartsWith('@')
                        ? settings with { Transport = Transport.Socket, SocketPath = value }
                        : settings with { Host = value };
                    break;
                case "port":
                    if (value.Contains(',', StringComparison.Ordinal))
                    {
                        properties["port"] = value;
                    }
                    else
                    {
                        settings = settings with { Port = int.Parse(value, CultureInfo.InvariantCulture) };
                    }

                    break;
                case "dbname":
                case "database":
                    settings = settings with { Database = value };
                    break;
                case "user":
                case "username":
                    settings = settings with { User = value };
                    break;
                case "password":
                    settings = settings with { Password = value };
                    break;
                case "sslmode":
                    tls = tls with { Mode = ParseSslMode(value) };
                    break;
                case "sslmode-jdbc-ssl":
                    jdbcSsl = true;
                    break;
                case "sslmode-jdbc-nossl":
                    jdbcSsl = false;
                    break;
                case "sslrootcert":
                    tls = tls with { RootCertificate = value };
                    break;
                case "sslcert":
                    tls = tls with { ClientCertificate = value };
                    break;
                case "sslkey":
                    tls = tls with { ClientKey = value };
                    break;
                case "sslpassword":
                    tls = tls with { ClientKeyPassword = value };
                    break;
                case "ssl_min_protocol_version":
                    tls = tls with { MinimumProtocol = value.Replace("TLSv", string.Empty, StringComparison.OrdinalIgnoreCase) };
                    break;
                case "connect_timeout":
                    settings = settings with { ConnectTimeoutSeconds = int.Parse(value, CultureInfo.InvariantCulture) };
                    break;
                case "application_name":
                    settings = settings with { ApplicationName = value };
                    break;
                default:
                    properties[key] = value;
                    break;
            }
        }

        // jdbc "ssl=true" means "require" unless an explicit sslmode said otherwise.
        if (jdbcSsl is true && tls.Mode == TlsMode.Prefer)
        {
            tls = tls with { Mode = TlsMode.Require };
        }
        else if (jdbcSsl is false && tls.Mode == TlsMode.Prefer)
        {
            tls = tls with { Mode = TlsMode.Disable };
        }

        return settings with { Tls = tls, Properties = properties };
    }
}
