using System.Globalization;

namespace Dude.Tools.Values;

/// <summary>
/// The Web Mercator projection of tile maps (EPSG:3857) in world units: the whole world is the square from 0 to 1,
/// x growing to the east and y to the south; at zoom z it is 2^z tiles of 256 pixels across.
/// </summary>
public static class WebMercator
{
    /// <summary>The latitude where the square world ends.</summary>
    public const double MaxLatitude = 85.05112878;

    public const int TileSize = 256;

    /// <summary>The point of a longitude and latitude (latitudes beyond the square are taken at its edge).</summary>
    public static (double X, double Y) Project(double longitude, double latitude)
    {
        var lat = Math.Clamp(latitude, -MaxLatitude, MaxLatitude) * Math.PI / 180;
        return ((longitude + 180) / 360, (1 - (Math.Log(Math.Tan(lat) + (1 / Math.Cos(lat))) / Math.PI)) / 2);
    }

    /// <summary>The longitude and latitude of a point.</summary>
    public static (double Longitude, double Latitude) Unproject(double x, double y) =>
        ((x * 360) - 180, Math.Atan(Math.Sinh(Math.PI * (1 - (2 * y)))) * 180 / Math.PI);

    /// <summary>Whether every coordinate of the shapes can be a longitude and latitude (within ±180 and ±90).</summary>
    public static bool IsGeographic(IEnumerable<Shape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        return shapes.SelectMany(s => s.Parts).SelectMany(p => p).All(p => Math.Abs(p.X) <= 180 && Math.Abs(p.Y) <= 90);
    }

    /// <summary>The tiles of zoom <paramref name="zoom"/> (column, row) that cover a rectangle of the world, row by row.</summary>
    public static IEnumerable<(int X, int Y)> Tiles(int zoom, double left, double top, double right, double bottom)
    {
        var count = 1 << zoom;
        int Cell(double value) => Math.Clamp((int)Math.Floor(value * count), 0, count - 1);
        for (var y = Cell(top); y <= Cell(bottom); y++)
        {
            for (var x = Cell(left); x <= Cell(right); x++)
            {
                yield return (x, y);
            }
        }
    }
}

/// <summary>
/// DUDE's offline vector map: the land of the world (Natural Earth's 1:110m land outlines, public domain) and a grid of
/// meridians and parallels.
/// </summary>
public static class WorldMap
{
    private static readonly Lazy<IReadOnlyList<IReadOnlyList<(double X, double Y)>>> LandRings = new(LoadLand);

    /// <summary>The outline of each land mass, as (longitude, latitude) rings.</summary>
    public static IReadOnlyList<IReadOnlyList<(double X, double Y)>> Land => LandRings.Value;

    /// <summary>Meridians and parallels every <paramref name="step"/> degrees, each a line of two (longitude, latitude) points.</summary>
    public static IEnumerable<IReadOnlyList<(double X, double Y)>> Graticule(double step)
    {
        for (var longitude = -180.0; longitude <= 180; longitude += step)
        {
            yield return [(longitude, -WebMercator.MaxLatitude), (longitude, WebMercator.MaxLatitude)];
        }

        for (var latitude = -90 + step; latitude < 90; latitude += step)
        {
            yield return [(-180, latitude), (180, latitude)];
        }
    }

    private static IReadOnlyList<IReadOnlyList<(double X, double Y)>> LoadLand()
    {
        using var stream = typeof(WorldMap).Assembly.GetManifestResourceStream("Dude.Tools.Values.world-land.txt")!;
        using var reader = new StreamReader(stream);
        var rings = new List<IReadOnlyList<(double X, double Y)>>();
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            rings.Add([.. line.Split(' ').Select(pair => pair.Split(',')).Select(xy => (double.Parse(xy[0], CultureInfo.InvariantCulture), double.Parse(xy[1], CultureInfo.InvariantCulture)))]);
        }

        return rings;
    }
}
