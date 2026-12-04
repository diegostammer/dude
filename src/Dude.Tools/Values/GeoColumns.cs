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
}
