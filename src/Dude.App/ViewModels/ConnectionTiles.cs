using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>A data source on the welcome page: its name, where it connects and with which driver.</summary>
public sealed record ConnectionTile(DataSource Source, string Title, string Detail, string Driver)
{
    /// <summary>Pinned on the welcome page: the data source is starred.</summary>
    public bool IsPinned => Source.Starred;

    /// <summary>The pin button's accessible name ("Pin Shop" or "Unpin Shop").</summary>
    public string PinName => Dude.App.Localization.Loc.Instance.Format(IsPinned ? "Welcome.Unpin" : "Welcome.Pin", Title);
}

/// <summary>Tiles under a heading: a folder, or the prefix of names such as "Team/Shop" ("" for the rest).</summary>
public sealed record ConnectionTileGroup(string Title, IReadOnlyList<ConnectionTile> Tiles)
{
    public bool HasTitle => Title.Length > 0;
}

/// <summary>Groups data sources into tiles, as the welcome page shows them.</summary>
public static class ConnectionTiles
{
    /// <summary>The group and title of a data source: its folder and name, or the parts of a "Group/Name" name.</summary>
    public static (string Group, string Title) Split(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Folder.Length > 0)
        {
            return (source.Folder, source.Name);
        }

        var at = source.Name.IndexOf('/', StringComparison.Ordinal);
        return at > 0 && at < source.Name.Length - 1 ? (source.Name[..at].Trim(), source.Name[(at + 1)..].Trim()) : (string.Empty, source.Name);
    }

    /// <summary>Where the data source connects: user@host:port, or its database file.</summary>
    public static string Detail(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Host.Length == 0)
        {
            return source.Database ?? string.Empty;
        }

        var user = source.User is { Length: > 0 } name ? name + "@" : string.Empty;
        return source.Port is > 0 ? $"{user}{source.Host}:{source.Port}" : user + source.Host;
    }

    /// <summary>The groups of tiles whose name, group, address or driver contains <paramref name="filter"/>: ungrouped first, then by group.</summary>
    public static IReadOnlyList<ConnectionTileGroup> Groups(IEnumerable<DataSource> sources, string filter, DriverRegistry drivers)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(filter);
        var text = filter.Trim();
        return
        [
            .. sources
                .Select(s => (Split: Split(s), Tile: new ConnectionTile(s, Split(s).Title, Detail(s), drivers.All.FirstOrDefault(d => d.Info.Id == s.DriverId)?.Info.Name ?? s.DriverId)))
                .Where(t => text.Length == 0 || new[] { t.Split.Group, t.Tile.Title, t.Tile.Detail, t.Tile.Driver }.Any(v => v.Contains(text, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(t => t.Split.Group, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key.Length > 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ConnectionTileGroup(g.Key, [.. g.Select(t => t.Tile).OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase)])),
        ];
    }
}
