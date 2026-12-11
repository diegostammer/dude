using System.Globalization;

namespace Dude.Core.Connections;

/// <summary>A name that stands for a server: data sources whose host is the name connect to the alias's host and port.</summary>
public sealed class ServerAlias
{
    public string Name { get; set; } = string.Empty;

    /// <summary>The server (for SQL Server also server\instance).</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>The port; none keeps the data source's.</summary>
    public int? Port { get; set; }

    /// <summary>The driver the alias is for (SQL Server's client aliases); none for every engine.</summary>
    public string? DriverId { get; set; }

    /// <summary>
    /// How SQL Server's client reaches the server: none for TCP, <see cref="ClientAliases.NamedPipes"/> (the host is the
    /// pipe's path) or <see cref="ClientAliases.SharedMemory"/>.
    /// </summary>
    public string? Protocol { get; set; }

    /// <summary>Where the alias was read: none for DUDE's own, <see cref="ClientAliases.Registry"/> for the Windows client's.</summary>
    public string? Origin { get; set; }
}

/// <summary>Server aliases: written one per line as <c>[driver:]name = host[,port]</c>, and applied to data sources.</summary>
public static class ServerAliases
{
    /// <summary>The aliases of the lines; a line without "=" or a name or host, or with a bad port, is a problem.</summary>
    public static (IReadOnlyList<ServerAlias> Aliases, IReadOnlyList<string> Problems) Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var aliases = new List<ServerAlias>();
        var problems = new List<string>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? string.Empty : line[..equals].Trim();
            var target = equals < 0 ? string.Empty : line[(equals + 1)..].Trim();
            var colon = name.IndexOf(':', StringComparison.Ordinal);
            var driver = colon < 0 ? null : name[..colon].Trim();
            name = colon < 0 ? name : name[(colon + 1)..].Trim();
            var comma = target.LastIndexOf(',');
            var host = comma < 0 ? target : target[..comma].Trim();
            int? port = null;
            if (comma >= 0)
            {
                if (!int.TryParse(target[(comma + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number is < 1 or > 65535)
                {
                    problems.Add(line);
                    continue;
                }

                port = number;
            }

            if (name.Length == 0 || host.Length == 0)
            {
                problems.Add(line);
                continue;
            }

            aliases.Add(new ServerAlias { Name = name, Host = host, Port = port, DriverId = string.IsNullOrEmpty(driver) ? null : driver });
        }

        return (aliases, problems);
    }

    /// <summary>The aliases as lines, as <see cref="Parse"/> reads them.</summary>
    public static string Format(IEnumerable<ServerAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return string.Join('\n', aliases.Select(a =>
            $"{(a.DriverId is null ? string.Empty : a.DriverId + ":")}{a.Name} = {a.Host}{(a.Port is { } port ? "," + port.ToString(CultureInfo.InvariantCulture) : string.Empty)}"));
    }

    /// <summary>
    /// The data source pointed at its alias's server when its host is an alias (for its engine or every engine): over
    /// TCP to the alias's host and port, through the alias's named pipe, or by shared memory.
    /// </summary>
    public static DataSource Apply(DataSource source, IEnumerable<ServerAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(aliases);
        if (source.Transport != Sdk.Connections.Transport.Tcp
            || aliases.FirstOrDefault(a => a.Name.Equals(source.Host, StringComparison.OrdinalIgnoreCase) && (a.DriverId is null || a.DriverId == source.DriverId)) is not { } alias)
        {
            return source;
        }

        return alias.Protocol switch
        {
            ClientAliases.NamedPipes => source with { Transport = Sdk.Connections.Transport.Socket, SocketPath = alias.Host },
            ClientAliases.SharedMemory => source with
            {
                Host = alias.Host,
                Properties = new Dictionary<string, string>(source.Properties, StringComparer.OrdinalIgnoreCase) { [ClientAliases.SharedMemoryProperty] = "true" },
            },
            _ => source with { Host = alias.Host, Port = alias.Port ?? source.Port },
        };
    }
}
