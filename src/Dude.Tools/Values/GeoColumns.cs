using Dude.Sdk.Sessions;

namespace Dude.Tools.Values;

/// <summary>Finds what a result can put on a map: spatial columns, or a latitude and a longitude column.</summary>
public static class GeoColumns
{
    private static readonly HashSet<Type> NumberTypes = [typeof(short), typeof(int), typeof(long), typeof(decimal), typeof(double), typeof(float)];

    /// <summary>True for spatial types (PostGIS geometry and geography, and domains named so).</summary>
    public static bool IsSpatial(ColumnInfo column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.TypeName.Contains("geometry", StringComparison.OrdinalIgnoreCase) || column.TypeName.Contains("geography", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The ordinals of a numeric latitude column (lat, latitude, …_lat) and longitude column (lon, lng, longitude, …_lon), or null.</summary>
    public static (int Latitude, int Longitude)? LatitudeLongitude(IEnumerable<ColumnInfo> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var numeric = columns.Where(c => NumberTypes.Contains(c.ClrType)).ToList();
        return numeric.Find(c => Named(c.Name, "lat", "latitude")) is { } latitude && numeric.Find(c => Named(c.Name, "lon", "lng", "longitude")) is { } longitude
            ? (latitude.Ordinal, longitude.Ordinal)
            : null;
    }

    private static bool Named(string name, params string[] words) =>
        Array.Exists(words, w => name.Equals(w, StringComparison.OrdinalIgnoreCase) || name.EndsWith("_" + w, StringComparison.OrdinalIgnoreCase));

    /// <summary>A point (x = longitude, y = latitude), or null when either is missing or out of range.</summary>
    public static Shape? Point(object? latitude, object? longitude) =>
        Grid.ValueDisplay.Number(latitude) is { } y && Grid.ValueDisplay.Number(longitude) is { } x && Math.Abs(y) <= 90 && Math.Abs(x) <= 180
            ? new Shape(ShapeKind.Point, [[((double)x, (double)y)]])
            : null;

    /// <summary>The online map DUDE opens points in unless the user configures another.</summary>
    public const string DefaultMapUrl = "https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map={zoom}/{lat}/{lon}";

    /// <summary>
    /// The map address for a spatial value: <paramref name="template"/> with {lat} and {lon} replaced by the point (the
    /// centre of a line or polygon's bounds) and {zoom} by a street-level zoom; null when the value holds no shape.
    /// </summary>
    public static string? MapUrl(string template, object? value) => MapUrl(template, Geometry.Parse(value));

    /// <summary>The map address for <paramref name="shapes"/> (see <see cref="MapUrl(string, object?)"/>); null when there is no point.</summary>
    public static string? MapUrl(string template, IReadOnlyList<Shape>? shapes)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (shapes is null || shapes.SelectMany(s => s.Parts).All(p => p.Count == 0))
        {
            return null;
        }

        var (minX, minY, maxX, maxY) = Geometry.Bounds(shapes);
        string Number(double n) => Math.Round(n, 7).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (template.Trim().Length == 0 ? DefaultMapUrl : template.Trim())
            .Replace("{lat}", Number((minY + maxY) / 2), StringComparison.OrdinalIgnoreCase)
            .Replace("{lon}", Number((minX + maxX) / 2), StringComparison.OrdinalIgnoreCase)
            .Replace("{zoom}", "15", StringComparison.OrdinalIgnoreCase);
    }
}
