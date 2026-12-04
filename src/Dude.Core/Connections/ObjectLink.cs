using System.Globalization;

namespace Dude.Core.Connections;

/// <summary>
/// A link to a data source or one of its objects ("dude://open?kind=table&amp;source=Shop&amp;schema=sales&amp;name=orders"),
/// to share with teammates or keep as a favourite. Host details can be left out; opening a link finds the most
/// similar local data source.
/// </summary>
public sealed record ObjectLink(string Kind, string Source)
{
    public const string Scheme = "dude";

    /// <summary>A link to the data source itself.</summary>
    public const string DataSourceKind = "datasource";

    public string? Host { get; init; }

    public int? Port { get; init; }

    public string? Database { get; init; }

    public string? Schema { get; init; }

    public string? Name { get; init; }

    /// <summary>The link of a data source, optionally to one object (table, view…) in a schema.</summary>
    public static ObjectLink For(DataSource source, string kind = DataSourceKind, string? schema = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ObjectLink(kind, source.Name) { Host = source.Host, Port = source.Port, Database = source.Database, Schema = schema, Name = name };
    }

    /// <summary>The URI; without <paramref name="includeHost"/> the host and port stay out of it.</summary>
    public string ToUri(bool includeHost = true)
    {
        var parts = new List<(string Key, string? Value)>
        {
            ("kind", Kind), ("source", Source),
            ("host", includeHost ? Host : null), ("port", includeHost ? Port?.ToString(CultureInfo.InvariantCulture) : null),
            ("database", Database), ("schema", Schema), ("name", Name),
        };
        return $"{Scheme}://open?" + string.Join('&', parts.Where(p => p.Value is not null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));
    }

    /// <summary>Reads a link; null when the text is not a DUDE link.</summary>
    public static ObjectLink? Parse(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Scheme || uri.Host != "open")
        {
            return null;
        }

        var values = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.Last()[1]), StringComparer.Ordinal);
        if (!values.TryGetValue("kind", out var kind) || !values.TryGetValue("source", out var source))
        {
            return null;
        }

        return new ObjectLink(kind, source)
        {
            Host = values.GetValueOrDefault("host"),
            Port = values.TryGetValue("port", out var port) && int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null,
            Database = values.GetValueOrDefault("database"),
            Schema = values.GetValueOrDefault("schema"),
            Name = values.GetValueOrDefault("name"),
        };
    }

    /// <summary>
    /// How well a local data source fits the link: the same server (host and port) counts most, then the database,
    /// then the name. 0 means it does not fit at all.
    /// </summary>
    public int Similarity(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var score = 0;
        if (Host is not null && string.Equals(Host, source.Host, StringComparison.OrdinalIgnoreCase) && (Port is null || Port == source.Port))
        {
            score += 4;
        }

        if (Database is not null && string.Equals(Database, source.Database, StringComparison.Ordinal))
        {
            score += 2;
        }

        if (string.Equals(Source, source.Name, StringComparison.OrdinalIgnoreCase))
        {
            score += 1;
        }

        return score;
    }

    /// <summary>The local data source most similar to the link, or null when none fits.</summary>
    public DataSource? BestMatch(IEnumerable<DataSource> sources) =>
        sources.Select(s => (Source: s, Score: Similarity(s))).Where(m => m.Score > 0).OrderByDescending(m => m.Score).Select(m => m.Source).FirstOrDefault();
}
