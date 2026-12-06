using System.Net;
using System.Text.RegularExpressions;

namespace Dude.Core.CloudServices;

/// <summary>Web pages of Azure and Fabric resources: the Azure portal, the Fabric portal and the Fabric Database Hub.</summary>
public static class AzureLinks
{
    /// <summary>The Azure portal page of a resource, in the tenant it belongs to.</summary>
    public static string Portal(AzureCloud cloud, string tenant, string resourceId)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        return $"{AzureCloud.Slash(cloud.Portal)}#@{tenant}/resource{resourceId}/overview";
    }

    /// <summary>The Fabric portal page of a workspace item (null where the cloud has no Fabric portal).</summary>
    public static string? Fabric(AzureCloud cloud, FabricItem item)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ArgumentNullException.ThrowIfNull(item);
        if (cloud.FabricPortal.Length == 0)
        {
            return null;
        }

        var segment = item.Kind switch
        {
            FabricItemKind.SqlDatabase => "sqldatabases",
            FabricItemKind.Warehouse => "datawarehouses",
            FabricItemKind.SqlEndpoint => "lakewarehouses",
            _ => "datamarts",
        };
        return $"{AzureCloud.Slash(cloud.FabricPortal)}groups/{item.WorkspaceId}/{segment}/{item.Id}";
    }

    /// <summary>The Fabric Database Hub (null where the cloud has no Fabric portal).</summary>
    public static string? DatabaseHub(AzureCloud cloud)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        return cloud.DatabaseHub.Length == 0 ? null : cloud.DatabaseHub;
    }
}

/// <summary>A server firewall turned a connection away: the server's host and the client address it saw.</summary>
public sealed record FirewallBlock(string Host, string? ClientIp);

/// <summary>
/// Recognises a connection refused by an Azure server's firewall: Azure SQL's error 40615 ("Client with IP address …
/// is not allowed to access the server"), the same message from Azure Database for MySQL, and Azure Database for
/// PostgreSQL's "no pg_hba.conf entry for host …" from a server in Azure.
/// </summary>
public static partial class AzureFirewall
{
    /// <summary>Whether <paramref name="host"/> is an Azure database server with a firewall (every cloud's SQL, PostgreSQL and MySQL suffixes).</summary>
    public static bool IsAzureHost(string host, IEnumerable<AzureCloud> clouds)
    {
        ArgumentNullException.ThrowIfNull(host);
        return (clouds ?? []).Any(c => (c.SqlSuffix.Length > 0 && host.EndsWith("." + c.SqlSuffix, StringComparison.OrdinalIgnoreCase))
            || (c.OpenSourceSuffix.Length > 0 && (host.EndsWith(".postgres." + c.OpenSourceSuffix, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith(".mysql." + c.OpenSourceSuffix, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>The block <paramref name="error"/> (or an inner exception) reports for <paramref name="host"/>, else null.</summary>
    public static FirewallBlock? Blocked(Exception error, string host, IEnumerable<AzureCloud> clouds)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!IsAzureHost(host, clouds))
        {
            return null;
        }

        for (var e = error; e is not null; e = e.InnerException)
        {
            var sql = SqlOrMySql().Match(e.Message);
            if (sql.Success)
            {
                return new FirewallBlock(host, Address(sql.Groups[1].Value));
            }

            var pg = PostgreSql().Match(e.Message);
            if (pg.Success)
            {
                return new FirewallBlock(host, Address(pg.Groups[1].Value));
            }
        }

        return null;
    }

    private static string? Address(string text) => IPAddress.TryParse(text, out var address) ? address.ToString() : null;

    [GeneratedRegex(@"Client with IP address '([^']*)' is not allowed", RegexOptions.IgnoreCase)]
    private static partial Regex SqlOrMySql();

    [GeneratedRegex(@"no pg_hba\.conf entry for host ""([^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex PostgreSql();

    /// <summary>A firewall rule name from what the user typed: Azure allows letters, digits, '-', '_' and '.'.</summary>
    public static string RuleName(string description)
    {
        var name = new string([.. (description ?? string.Empty).Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-')]).Trim('-', '.');
        return name.Length == 0 ? "DUDE-client" : name[..Math.Min(name.Length, 128)];
    }

    /// <summary>Whether <paramref name="start"/>..<paramref name="end"/> is a valid IPv4 range.</summary>
    public static bool IsRange(string start, string end) =>
        IPAddress.TryParse(start, out var from) && IPAddress.TryParse(end, out var to)
        && from.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && to.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        && Number(from) <= Number(to);

    private static uint Number(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}
