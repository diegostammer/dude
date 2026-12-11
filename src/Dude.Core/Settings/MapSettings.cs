using System.Globalization;
using System.Text.Json.Serialization;

namespace Dude.Core.Settings;

/// <summary>
/// What the map of spatial values shows under the shapes: DUDE's own offline vector map (land and a grid of meridians
/// and parallels), and the tile layers the user adds. DUDE has no tile service of its own: with no layer, nothing is
/// fetched.
/// </summary>
public sealed class MapSettings
{
    /// <summary>Draws the built-in vector map (it also shows where a tile could not be loaded).</summary>
    public bool ShowVectorMap { get; set; } = true;

    /// <summary>The user's tile layers, bottom first.</summary>
    public List<TileLayer> Layers { get; set; } = [];
}

/// <summary>A layer of map tiles from a tile server in the Web Mercator grid ({z}/{x}/{y}).</summary>
public sealed class TileLayer
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    /// <summary>The address of a tile: {z}, {x} and {y} are replaced by the tile's zoom and column and row, {s} by a subdomain.</summary>
    public string UrlTemplate { get; set; } = string.Empty;

    /// <summary>The subdomains {s} takes in turn, comma-separated ("a,b,c").</summary>
    public string Subdomains { get; set; } = string.Empty;

    /// <summary>The credit the tile server asks for, shown on the map.</summary>
    public string Attribution { get; set; } = string.Empty;

    public int MinZoom { get; set; }

    public int MaxZoom { get; set; } = 19;

    /// <summary>From 0 (invisible) to 1 (opaque).</summary>
    public double Opacity { get; set; } = 1;

    public bool Visible { get; set; } = true;

    /// <summary>The header an API key is sent in (e.g. "X-Api-Key"); the key itself is kept in the secret store.</summary>
    public string? ApiKeyHeader { get; set; }

    /// <summary>Key of the layer's API key in the secret store.</summary>
    [JsonIgnore]
    public string SecretKey => $"map-layer:{Id:N}:key";

    /// <summary>The address of tile <paramref name="x"/>, <paramref name="y"/> at zoom <paramref name="z"/>.</summary>
    public string Url(int z, int x, int y)
    {
        var subdomains = Subdomains.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var subdomain = subdomains.Length == 0 ? string.Empty : subdomains[(x + y) % subdomains.Length];
        return UrlTemplate
            .Replace("{z}", z.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{x}", x.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{y}", y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{s}", subdomain, StringComparison.Ordinal);
    }
}
