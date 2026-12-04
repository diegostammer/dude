using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

namespace Dude.Tools.Values;

/// <summary>Kinds of simple features.</summary>
public enum ShapeKind
{
    Point,
    Line,
    Polygon,
}

/// <summary>One simple shape: a point, a line, or a polygon's rings (outer first), as (x, y) = (longitude, latitude).</summary>
public sealed record Shape(ShapeKind Kind, IReadOnlyList<IReadOnlyList<(double X, double Y)>> Parts);

/// <summary>
/// Reads spatial values as shapes for the map view: WKT and EWKT text, GeoJSON (geometries, features and collections),
/// and (E)WKB as bytes or hex text, as PostGIS sends geometry and geography without a spatial type mapping.
/// </summary>
public static class Geometry
{
    /// <summary>The shapes of a value, or null when it is not a spatial value.</summary>
    public static IReadOnlyList<Shape>? Parse(object? value)
    {
        try
        {
            return value switch
            {
                byte[] bytes => Wkb(bytes),
                string text when text.TrimStart().StartsWith('{') => GeoJson(text),
                string text when CellValues.ParseHex(text) is { Length: >= 5 } bytes && text.Length % 2 == 0 => Wkb(bytes),
                string text => Wkt(text),
                _ => null,
            };
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>A value as WKT (geometry hex shown readably); null when it is not spatial.</summary>
    public static string? ToWkt(object? value) => Parse(value) is { Count: > 0 } shapes ? Wkt(shapes) : null;

    /// <summary>WKT of shapes: a single shape as itself, several as a GEOMETRYCOLLECTION.</summary>
    public static string Wkt(IReadOnlyList<Shape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        static string Coords(IEnumerable<(double X, double Y)> points) => string.Join(", ", points.Select(p => $"{p.X.ToString("R", CultureInfo.InvariantCulture)} {p.Y.ToString("R", CultureInfo.InvariantCulture)}"));
        static string One(Shape s) => s.Kind switch
        {
            ShapeKind.Point => $"POINT ({Coords(s.Parts[0])})",
            ShapeKind.Line => $"LINESTRING ({Coords(s.Parts[0])})",
            _ => $"POLYGON ({string.Join(", ", s.Parts.Select(r => "(" + Coords(r) + ")"))})",
        };
        return shapes.Count == 1 ? One(shapes[0]) : $"GEOMETRYCOLLECTION ({string.Join(", ", shapes.Select(One))})";
    }

    /// <summary>The bounding box of shapes: (min x, min y, max x, max y).</summary>
    public static (double MinX, double MinY, double MaxX, double MaxY) Bounds(IEnumerable<Shape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var points = shapes.SelectMany(s => s.Parts).SelectMany(p => p).ToList();
        return points.Count == 0 ? (0, 0, 0, 0) : (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));
    }

    // ---- WKT ------------------------------------------------------------------------------------

    private static List<Shape>? Wkt(string text)
    {
        var body = text.Trim();
        if (body.StartsWith("SRID=", StringComparison.OrdinalIgnoreCase))
        {
            body = body[(body.IndexOf(';', StringComparison.Ordinal) + 1)..];
        }

        var reader = new WktReader(body);
        var shapes = reader.Geometry();
        return reader.AtEnd ? shapes : null;
    }

    private sealed class WktReader(string text)
    {
        private int _at;

        public bool AtEnd
        {
            get
            {
                Skip();
                return _at == text.Length;
            }
        }

        private void Skip()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }
        }

        private string Word()
        {
            Skip();
            var start = _at;
            while (_at < text.Length && char.IsLetter(text[_at]))
            {
                _at++;
            }

            return text[start.._at].ToUpperInvariant();
        }

        private bool Take(char c)
        {
            Skip();
            if (_at < text.Length && text[_at] == c)
            {
                _at++;
                return true;
            }

            return false;
        }

        private void Expect(char c)
        {
            if (!Take(c))
            {
                throw new FormatException($"Expected '{c}' at {_at}.");
            }
        }

        private (double, double) Point()
        {
            var numbers = new List<double>();
            while (true)
            {
                Skip();
                var start = _at;
                while (_at < text.Length && (char.IsDigit(text[_at]) || text[_at] is '-' or '+' or '.' or 'e' or 'E'))
                {
                    _at++;
                }

                if (start == _at)
                {
                    break;
                }

                numbers.Add(double.Parse(text[start.._at], NumberStyles.Float, CultureInfo.InvariantCulture));
            }

            return numbers.Count >= 2 ? (numbers[0], numbers[1]) : throw new FormatException("A point needs two coordinates.");
        }

        private List<(double, double)> Points()
        {
            Expect('(');
            var points = new List<(double, double)>();
            do
            {
                // MULTIPOINT may wrap each point in parentheses.
                var wrapped = Take('(');
                points.Add(Point());
                if (wrapped)
                {
                    Expect(')');
                }
            }
            while (Take(','));
            Expect(')');
            return points;
        }

        private List<IReadOnlyList<(double, double)>> Rings()
        {
            Expect('(');
            var rings = new List<IReadOnlyList<(double, double)>>();
            do
            {
                rings.Add(Points());
            }
            while (Take(','));
            Expect(')');
            return rings;
        }

        public List<Shape> Geometry()
        {
            var kind = Word();
            var next = Word(); // Z, M or ZM (the map uses x and y only), or EMPTY
            if (next is not ("" or "Z" or "M" or "ZM" or "EMPTY"))
            {
                throw new FormatException($"Unexpected {next}.");
            }

            if (next == "EMPTY" || Word() == "EMPTY")
            {
                return [];
            }

            switch (kind)
            {
                case "POINT":
                    return [new Shape(ShapeKind.Point, [Points()])];
                case "LINESTRING":
                    return [new Shape(ShapeKind.Line, [Points()])];
                case "POLYGON":
                    return [new Shape(ShapeKind.Polygon, Rings())];
                case "MULTIPOINT":
                    return [.. Points().Select(p => new Shape(ShapeKind.Point, [[p]]))];
                case "MULTILINESTRING":
                    return [.. Rings().Select(l => new Shape(ShapeKind.Line, [l]))];
                case "MULTIPOLYGON":
                    Expect('(');
                    var polygons = new List<Shape>();
                    do
                    {
                        polygons.Add(new Shape(ShapeKind.Polygon, Rings()));
                    }
                    while (Take(','));
                    Expect(')');
                    return polygons;
                case "GEOMETRYCOLLECTION":
                    Expect('(');
                    var all = new List<Shape>();
                    do
                    {
                        all.AddRange(Geometry());
                    }
                    while (Take(','));
                    Expect(')');
                    return all;
                default:
                    throw new FormatException($"Unknown geometry {kind}.");
            }
        }
    }

    // ---- GeoJSON ----------------------------------------------------------------------------------

    private static List<Shape> GeoJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        return GeoJson(document.RootElement);
    }

    private static (double, double) P(JsonElement p) => (p[0].GetDouble(), p[1].GetDouble());

    private static List<(double, double)> Line(JsonElement l) => [.. l.EnumerateArray().Select(P)];

    private static List<IReadOnlyList<(double, double)>> Rings(JsonElement r) => [.. r.EnumerateArray().Select(l => (IReadOnlyList<(double, double)>)Line(l))];

    private static JsonElement Coordinates(JsonElement e) => e.GetProperty("coordinates");

    /// <summary>Readers of each GeoJSON type.</summary>
    private static readonly Dictionary<string, Func<JsonElement, List<Shape>>> GeoJsonTypes = new(StringComparer.Ordinal)
    {
        ["Point"] = e => [new Shape(ShapeKind.Point, [[P(Coordinates(e))]])],
        ["LineString"] = e => [new Shape(ShapeKind.Line, [Line(Coordinates(e))])],
        ["Polygon"] = e => [new Shape(ShapeKind.Polygon, Rings(Coordinates(e)))],
        ["MultiPoint"] = e => [.. Coordinates(e).EnumerateArray().Select(p => new Shape(ShapeKind.Point, [[P(p)]]))],
        ["MultiLineString"] = e => [.. Coordinates(e).EnumerateArray().Select(l => new Shape(ShapeKind.Line, [Line(l)]))],
        ["MultiPolygon"] = e => [.. Coordinates(e).EnumerateArray().Select(p => new Shape(ShapeKind.Polygon, Rings(p)))],
        ["GeometryCollection"] = e => [.. e.GetProperty("geometries").EnumerateArray().SelectMany(GeoJson)],
        ["Feature"] = e => GeoJson(e.GetProperty("geometry")),
        ["FeatureCollection"] = e => [.. e.GetProperty("features").EnumerateArray().SelectMany(GeoJson)],
    };

    private static List<Shape> GeoJson(JsonElement e) =>
        GeoJsonTypes.TryGetValue(e.GetProperty("type").GetString()!, out var read) ? read(e) : throw new FormatException("Unknown GeoJSON type.");

    // ---- WKB --------------------------------------------------------------------------------------

    private static List<Shape> Wkb(byte[] bytes)
    {
        var at = 0;
        var shapes = Wkb(bytes, ref at);
        return at == bytes.Length ? shapes : throw new FormatException("Bytes after the geometry.");
    }

    private static List<Shape> Wkb(byte[] bytes, ref int at)
    {
        var little = bytes[at++] == 1;
        uint UInt(ref int at)
        {
            var span = bytes.AsSpan(at, 4);
            at += 4;
            return little ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);
        }

        double Double(ref int at)
        {
            var span = bytes.AsSpan(at, 8);
            at += 8;
            return little ? BinaryPrimitives.ReadDoubleLittleEndian(span) : BinaryPrimitives.ReadDoubleBigEndian(span);
        }

        var type = UInt(ref at);
        var iso = (type & 0x0FFFFFFF) / 1000; // ISO codes: 1000s for Z, 2000s for M, 3000s for ZM
        var hasZ = (type & 0x80000000) != 0 || iso is 1 or 3;
        var hasM = (type & 0x40000000) != 0 || iso is 2 or 3;
        if ((type & 0x20000000) != 0)
        {
            at += 4; // SRID
        }

        var extra = (hasZ ? 1 : 0) + (hasM ? 1 : 0);
        (double, double) Point(ref int at)
        {
            var p = (Double(ref at), Double(ref at));
            at += 8 * extra;
            return p;
        }

        List<(double, double)> Points(ref int at)
        {
            var count = (int)UInt(ref at);
            var points = new List<(double, double)>(count);
            for (var i = 0; i < count; i++)
            {
                points.Add(Point(ref at));
            }

            return points;
        }

        switch ((type & 0x0FFFFFFF) % 1000)
        {
            case 1:
                return [new Shape(ShapeKind.Point, [[Point(ref at)]])];
            case 2:
                return [new Shape(ShapeKind.Line, [Points(ref at)])];
            case 3:
                var rings = (int)UInt(ref at);
                var parts = new List<IReadOnlyList<(double, double)>>();
                for (var i = 0; i < rings; i++)
                {
                    parts.Add(Points(ref at));
                }

                return [new Shape(ShapeKind.Polygon, parts)];
            case 4 or 5 or 6 or 7:
                var count = (int)UInt(ref at);
                var shapes = new List<Shape>();
                for (var i = 0; i < count; i++)
                {
                    shapes.AddRange(Wkb(bytes, ref at));
                }

                return shapes;
            default:
                throw new FormatException($"Unknown WKB type {type}.");
        }
    }
}
