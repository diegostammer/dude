using System.Globalization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.Services;

/// <summary>A server group of a Central Management Server: its id and its path below the top group ("" for the top).</summary>
public sealed record CentralGroup(int Id, string Path);

/// <summary>
/// SQL Server Central Management Servers: an instance whose msdb holds server registrations in groups that a whole team
/// sees. The registrations come in as data sources (one folder per group, below the server's name) and data sources are
/// registered in one of its groups.
/// </summary>
public static class CentralServers
{
    /// <summary>The server groups of Database Engine registrations.</summary>
    internal const string GroupsSql = "SELECT server_group_id, name, parent_id FROM msdb.dbo.sysmanagement_shared_server_groups WHERE server_type = 0";

    /// <summary>The Database Engine registrations.</summary>
    internal const string ServersSql = "SELECT server_group_id, name, server_name, description FROM msdb.dbo.sysmanagement_shared_registered_servers WHERE server_type = 0 ORDER BY name";

    /// <summary>The groups from their rows (id, name, parent id), each with its path; the top group is "".</summary>
    public static IReadOnlyList<CentralGroup> Groups(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var all = rows.ToDictionary(r => (int)r[0]!, r => (Name: (string)r[1]!, Parent: r[2] as int?));
        string PathOf(int id) => all[id].Parent is { } parent && all.ContainsKey(parent) ? Join(PathOf(parent), all[id].Name) : string.Empty;
        return [.. all.Keys.Select(id => new CentralGroup(id, PathOf(id))).OrderBy(g => g.Path, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// The registrations (rows of group id, name, server name, description) as data sources found on <paramref name="central"/>:
    /// in a folder named after it and the group, signing in as it does.
    /// </summary>
    public static IReadOnlyList<FoundDatabase> Servers(DataSource central, IReadOnlyList<CentralGroup> groups, IEnumerable<object?[]> rows, string? password)
    {
        ArgumentNullException.ThrowIfNull(central);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(rows);
        var paths = groups.ToDictionary(g => g.Id, g => g.Path);
        return [.. rows.Select(r =>
        {
            var folder = Join(central.Name, paths.GetValueOrDefault((int)r[0]!, string.Empty));
            var (host, port) = Address((string)r[2]!);
            var source = new DataSource
            {
                Name = (string)r[1]!,
                Folder = folder,
                DriverId = SqlServerTools.DriverId,
                Host = host,
                Port = port,
                User = central.User,
                PasswordSource = central.PasswordSource,
                CredentialProfileId = central.CredentialProfileId,
                Tls = central.Tls,
                Comment = r[3] as string is { Length: > 0 } text ? text : null,
            };
            return new FoundDatabase(source, folder, password);
        })];
    }

    /// <summary>The host and port of a registered server name ("tcp:host\instance,port").</summary>
    public static (string Host, int? Port) Address(string server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var text = server.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) ? server[4..] : server;
        var comma = text.LastIndexOf(',');
        return comma > 0 && int.TryParse(text[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? (text[..comma].Trim(), port)
            : (text.Trim(), null);
    }

    /// <summary>The T-SQL that registers <paramref name="source"/> in a group (by the server's own procedure).</summary>
    public static string RegisterSql(int group, DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var server = source.Port is { } port ? $"{source.Host},{port.ToString(CultureInfo.InvariantCulture)}" : source.Host;
        return $"""
            DECLARE @id int;
            EXEC msdb.dbo.sp_sysmanagement_add_shared_registered_server @name = {S(source.Name)}, @server_group_id = {group.ToString(CultureInfo.InvariantCulture)},
              @server_name = {S(server)}, @description = {S(source.Comment ?? string.Empty)}, @server_type = 0, @server_id = @id OUTPUT;
            """;
    }

    /// <summary>Reads the groups and registrations of <paramref name="central"/>.</summary>
    internal static async Task<(IReadOnlyList<CentralGroup> Groups, IReadOnlyList<FoundDatabase> Servers)> ReadAsync(AppServices services, DataSource central)
    {
        await using var connection = await services.Connections.OpenAsync(central, services.DataSources, role: SessionRole.Introspection).ConfigureAwait(true);
        var groups = Groups(await ObjectSql.QueryAsync(connection.Session, GroupsSql).ConfigureAwait(true));
        var password = central.PasswordSource == PasswordSource.Saved ? services.Secrets.Get(central.SecretKey) : null;
        return (groups, Servers(central, groups, await ObjectSql.QueryAsync(connection.Session, ServersSql).ConfigureAwait(true), password));
    }

    /// <summary>Registers data sources in a group of <paramref name="central"/>.</summary>
    internal static async Task RegisterAsync(AppServices services, DataSource central, int group, IEnumerable<DataSource> sources)
    {
        await using var connection = await services.Connections.OpenAsync(central, services.DataSources).ConfigureAwait(true);
        foreach (var source in sources)
        {
            await ObjectSql.QueryAsync(connection.Session, RegisterSql(group, source)).ConfigureAwait(true);
        }
    }

    private static string Join(string parent, string name) => parent.Length == 0 ? name : name.Length == 0 ? parent : parent + "/" + name;
}
