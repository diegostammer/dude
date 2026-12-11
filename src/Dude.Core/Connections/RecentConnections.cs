namespace Dude.Core.Connections;

/// <summary>A data source connected to, and when.</summary>
public sealed class RecentConnection
{
    public Guid DataSourceId { get; set; }

    public DateTimeOffset At { get; set; }
}

/// <summary>The list of recent connections: the latest first, each data source once, at most <see cref="Limit"/>.</summary>
public static class RecentConnections
{
    public const int Limit = 60;

    /// <summary>Puts a data source first in the list (connected to at <paramref name="at"/>) and drops what is beyond the limit.</summary>
    public static void Touch(List<RecentConnection> recent, Guid dataSourceId, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(recent);
        recent.RemoveAll(r => r.DataSourceId == dataSourceId);
        recent.Insert(0, new RecentConnection { DataSourceId = dataSourceId, At = at });
        if (recent.Count > Limit)
        {
            recent.RemoveRange(Limit, recent.Count - Limit);
        }
    }

    /// <summary>The data sources of the list that still exist, with when each was used, in the order asked for.</summary>
    public static IReadOnlyList<(DataSource Source, DateTimeOffset At)> Of(IEnumerable<RecentConnection> recent, IEnumerable<DataSource> sources, Settings.RecentSort sort)
    {
        ArgumentNullException.ThrowIfNull(recent);
        ArgumentNullException.ThrowIfNull(sources);
        var byId = sources.ToDictionary(s => s.Id);
        var found = recent.Where(r => byId.ContainsKey(r.DataSourceId)).Select(r => (Source: byId[r.DataSourceId], r.At));
        return sort == Settings.RecentSort.Name
            ? [.. found.OrderBy(r => r.Source.Name, StringComparer.CurrentCultureIgnoreCase)]
            : [.. found.OrderByDescending(r => r.At)];
    }
}
