using System.Globalization;
using Dude.Core.Connections;
using Dude.Sdk.Connections;

namespace Dude.Core.Cli;

/// <summary>A connection asked for on the command line: the data source (saved or new), its password and what to open.</summary>
public sealed record CommandLineConnection(DataSource Source, string? Password, bool IsNew, bool Save, bool OpenConsole);

/// <summary>
/// Turns command-line connection switches and dude:// links into a data source to connect: an ad-hoc definition
/// ("host=…|port=…|…"), a saved data source by name, either with switches overriding host, port, user, database, socket,
/// TLS and SSH.
/// </summary>
public static class CommandLineConnections
{
    /// <summary>Tag of data sources defined on the command line and not saved: they are removed at the next start.</summary>
    public const string TemporaryTag = "command-line";

    /// <summary>Reads "key=value|key=value" (keys ignore case; a value may contain '=').</summary>
    public static IReadOnlyDictionary<string, string> ParseSpec(string spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in spec.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                throw new FormatException($"'{part}' is not key=value.");
            }

            values[part[..equals].Trim()] = part[(equals + 1)..].Trim();
        }

        return values;
    }

    /// <summary>
    /// Folds dude:// links into the other options: dude://connect?host=…&amp;port=… connects ad hoc, dude://open?path=…
    /// opens a file, dude://focus brings the window forward. Unknown links are reported in <paramref name="errors"/>.
    /// </summary>
    public static CommandLineOptions ApplyUrls(CommandLineOptions options, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(errors);
        var result = options with { Urls = [] };
        foreach (var url in options.Urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Scheme.Equals("dude", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Not a DUDE link: {url}");
                continue;
            }

            var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : string.Empty, StringComparer.OrdinalIgnoreCase);
            switch (uri.Host.ToLowerInvariant())
            {
                case "connect":
                    result = result with { Connect = string.Join('|', query.Select(p => $"{p.Key}={p.Value}")) };
                    break;
                case "open" when query.TryGetValue("path", out var path):
                    result = result with { Files = [.. result.Files, path] };
                    break;
                case "focus":
                    result = result with { Focus = true };
                    break;
                default:
                    errors.Add($"Unknown DUDE link: {url}");
                    break;
            }
        }

        return result;
    }

    /// <summary>The connection the options ask for, or null when they ask for none.</summary>
    /// <exception cref="ArgumentException">A named data source does not exist or a value is invalid.</exception>
    public static CommandLineConnection? Resolve(CommandLineOptions options, IReadOnlyList<DataSource> saved, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(drivers);
        if (options.Connect is { } connect)
        {
            var spec = ParseSpec(connect);
            var source = FromSpec(spec, drivers);
            var password = options.Password ?? spec.GetValueOrDefault("password") ?? source.Password;
            return new CommandLineConnection(Override(source.Source, options), password, IsNew: true, Save: Flag(spec, "save"), options.OpenConsole || Flag(spec, "console"));
        }

        if (options.DataSource is { } name)
        {
            var found = saved.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || s.Id.ToString() == name || s.Id.ToString("N") == name)
                ?? throw new ArgumentException($"No data source is named '{name}'.");
            var changed = Override(found, options);
            return changed == found
                ? new CommandLineConnection(found, options.Password, IsNew: false, Save: false, options.OpenConsole)
                : new CommandLineConnection(changed with { Id = Guid.NewGuid(), Name = found.Name + " (command line)" }, options.Password, IsNew: true, Save: false, options.OpenConsole);
        }

        if (options.Host is not null || options.Socket is not null)
        {
            var source = Override(new DataSource { Name = string.Empty }, options);
            return new CommandLineConnection(source with { Name = DefaultName(source) }, options.Password, IsNew: true, Save: false, options.OpenConsole);
        }

        return null;
    }

    private static (DataSource Source, string? Password) FromSpec(IReadOnlyDictionary<string, string> spec, DriverRegistry drivers)
    {
        var source = new DataSource { DriverId = spec.GetValueOrDefault("driver") ?? "postgresql" };
        string? password = null;
        if (spec.TryGetValue("url", out var url))
        {
            var driver = drivers.ForUrl(url) ?? drivers.Get(source.DriverId);
            var settings = driver.ParseUrl(url);
            password = settings.Password;
            source = source with
            {
                DriverId = driver.Info.Id,
                Host = settings.Host,
                Port = settings.Port,
                Database = settings.Database,
                User = settings.User,
                Transport = settings.Transport,
                SocketPath = settings.SocketPath,
                Tls = settings.Tls,
                Properties = new Dictionary<string, string>(settings.Properties, StringComparer.OrdinalIgnoreCase),
            };
        }

        var properties = new Dictionary<string, string>(source.Properties, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in spec.Where(p => p.Key.StartsWith("prop.", StringComparison.OrdinalIgnoreCase)))
        {
            properties[key[5..]] = value;
        }

        source = source with
        {
            Host = spec.GetValueOrDefault("host") ?? source.Host,
            Port = spec.TryGetValue("port", out var port) ? ParsePort(port) : source.Port,
            Database = spec.GetValueOrDefault("database") ?? spec.GetValueOrDefault("db") ?? source.Database,
            User = spec.GetValueOrDefault("user") ?? source.User,
            Folder = spec.GetValueOrDefault("folder") ?? string.Empty,
            Tls = spec.GetValueOrDefault("ssl") is { } ssl ? source.Tls with { Mode = ParseTls(ssl) } : source.Tls,
            Properties = properties,
        };
        if (spec.GetValueOrDefault("socket") is { } socket)
        {
            source = source with { Transport = Transport.Socket, SocketPath = socket };
        }

        return (source with { Name = spec.GetValueOrDefault("name") ?? DefaultName(source) }, password);
    }

    /// <summary>The data source with the command line's host, port, user, database, socket, TLS and SSH switches applied.</summary>
    private static DataSource Override(DataSource source, CommandLineOptions options)
    {
        var result = source with
        {
            Host = options.Host ?? source.Host,
            Port = options.Port ?? source.Port,
            User = options.User ?? source.User,
            Database = options.Database ?? source.Database,
            Tls = options.Ssl is { } ssl ? source.Tls with { Mode = ParseTls(ssl) } : source.Tls,
        };
        if (options.Socket is { } socket)
        {
            result = result with { Transport = Transport.Socket, SocketPath = socket };
        }

        if (options.Ssh is { } ssh)
        {
            var at = ssh.LastIndexOf('@');
            var user = at > 0 ? ssh[..at] : null;
            var address = ssh[(at + 1)..];
            var colon = address.LastIndexOf(':');
            var hop = new SshHop
            {
                Host = colon > 0 ? address[..colon] : address,
                Port = colon > 0 ? ParsePort(address[(colon + 1)..]) : 22,
                User = user,
                KeyFile = options.SshKey,
                Auth = options.SshKey is null ? SshAuth.Agent : SshAuth.KeyFile,
            };
            result = result with { Ssh = source.Ssh with { Enabled = true, Hops = [hop] } };
        }

        return result == source ? source : result;
    }

    private static string DefaultName(DataSource source) =>
        source.Transport == Transport.Socket ? $"{source.SocketPath}/{source.Database}" : $"{source.Host}/{source.Database}";

    private static bool Flag(IReadOnlyDictionary<string, string> spec, string key) =>
        spec.TryGetValue(key, out var value) && value is "true" or "1" or "yes";

    private static int ParsePort(string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536
            ? port
            : throw new ArgumentException($"Invalid port '{text}'.");

    /// <summary>A TLS mode by its libpq name.</summary>
    public static TlsMode ParseTls(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim().ToLowerInvariant() switch
        {
            "disable" => TlsMode.Disable,
            "allow" => TlsMode.Allow,
            "prefer" => TlsMode.Prefer,
            "require" => TlsMode.Require,
            "verify-ca" => TlsMode.VerifyCa,
            "verify-full" => TlsMode.VerifyFull,
            _ => throw new ArgumentException($"Unknown TLS mode '{text}'."),
        };
    }
}
