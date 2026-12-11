using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dude.Tools.Import;

/// <summary>A dBase attribute column of a shapefile: its name, type letter (C, N, F, L, D…), width and decimals.</summary>
public sealed record ShapefileField(string Name, char Type, int Length, int Decimals)
{
    /// <summary>A SQL type that holds the column's values.</summary>
    public string SqlType => Type switch
    {
        'N' or 'F' when Decimals == 0 && Length < 10 => "INT",
        'N' or 'F' when Decimals == 0 => "BIGINT",
        'N' or 'F' => $"DECIMAL({Math.Min(Length, 65)},{Math.Min(Decimals, 30)})",
        'L' => "BOOLEAN",
        'D' => "DATE",
        _ => $"VARCHAR({Math.Max(Length, 1)})",
    };
}

/// <summary>One feature: its attribute values (by field) and its geometry as WKT (null for a null shape).</summary>
public sealed record ShapefileRecord(IReadOnlyList<object?> Values, string? Wkt);

/// <summary>
/// An ESRI shapefile read from its .shp (geometries), .dbf (attributes), .prj (coordinate system) and .cpg (text
/// encoding) files: points, multipoints, lines and polygons, with or without Z and M (which are dropped).
/// </summary>
public sealed partial class Shapefile
{
    private Shapefile(int shapeType, IReadOnlyList<ShapefileField> fields, IReadOnlyList<ShapefileRecord> records, int? srid, string? projection)
    {
        ShapeType = shapeType;
        Fields = fields;
        Records = records;
        Srid = srid;
        Projection = projection;
    }

    /// <summary>The shape type of the file's header (1 point, 3 line, 5 polygon, 8 multipoint; +10 Z, +20 M).</summary>
    public int ShapeType { get; }

    public IReadOnlyList<ShapefileField> Fields { get; }

    public IReadOnlyList<ShapefileRecord> Records { get; }

    /// <summary>The SRID the .prj file names (an EPSG authority, or WGS 84), or null.</summary>
    public int? Srid { get; }

    /// <summary>The .prj file's text, or null when there is none.</summary>
    public string? Projection { get; }

    /// <summary>The geometry type the records have, as SQL names it (POINT, MULTILINESTRING, …; GEOMETRY when mixed or unknown).</summary>
    public string GeometryType => Base(ShapeType) switch
    {
        1 => "POINT",
        3 => "MULTILINESTRING",
        5 => "MULTIPOLYGON",
        8 => "MULTIPOINT",
        _ => "GEOMETRY",
    };

    /// <summary>The plain shape type of a type with Z (+10) or M (+20) values: 1, 3, 5 or 8 (0 for a null shape, -1 for others such as multipatch).</summary>
    private static int Base(int type) => type == 0 ? 0 : Known.Contains(type) ? type % 10 : -1;

    /// <summary>The shape types read: point, line, polygon and multipoint, plain, with Z and with M.</summary>
    private static readonly HashSet<int> Known = [1, 3, 5, 8, 11, 13, 15, 18, 21, 23, 25, 28];

    [GeneratedRegex(@"AUTHORITY\[\s*""EPSG""\s*,\s*""?(\d+)""?\s*\]\s*\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Authority();

    [GeneratedRegex(@"^\s*GEOGCS\[\s*""(GCS_WGS_1984|WGS 84|WGS84)""", RegexOptions.IgnoreCase)]
    private static partial Regex Wgs84();

    /// <summary>The SRID of a projection's WKT: its outermost EPSG authority, or 4326 for plain WGS 84; null when unknown.</summary>
    public static int? SridOf(string? projection) =>
        projection is null ? null
        : Authority().Match(projection.Trim()) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
        : Wgs84().IsMatch(projection) ? 4326
        : null;

    /// <summary>Reads the shapefile whose .shp file is <paramref name="path"/> (the .dbf, .prj and .cpg beside it are optional).</summary>
    public static Shapefile Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var shp = File.ReadAllBytes(path);
        string Beside(string extension) => Path.ChangeExtension(path, extension);
        var projection = File.Exists(Beside(".prj")) ? File.ReadAllText(Beside(".prj")) : null;
        var encoding = File.Exists(Beside(".cpg")) ? EncodingOf(File.ReadAllText(Beside(".cpg"))) : Encoding.Latin1;
        var (fields, rows) = File.Exists(Beside(".dbf")) ? ReadDbf(File.ReadAllBytes(Beside(".dbf")), encoding) : ([], []);
        var (shapeType, geometries) = ReadShp(shp);
        // A record deleted in the .dbf is left out with its shape; a .shp longer than the .dbf gets empty attributes.
        var records = geometries.Select((g, i) => (Row: i < rows.Count ? rows[i] : new object?[fields.Count], Wkt: g))
            .Where(x => x.Row is not null).Select(x => new ShapefileRecord(x.Row!, x.Wkt)).ToList();
        return new Shapefile(shapeType, fields, records, SridOf(projection), projection);
    }

    /// <summary>The encoding a .cpg file names (UTF-8, or a code page such as 1252 or 8859-1); Latin-1 when unknown.</summary>
    public static Encoding EncodingOf(string codePage)
    {
        ArgumentNullException.ThrowIfNull(codePage);
        var name = codePage.Trim().ToUpperInvariant();
        return name switch
        {
            "UTF-8" or "UTF8" or "65001" => new UTF8Encoding(false),
            "ASCII" or "US-ASCII" => Encoding.ASCII,
            _ => Encoding.Latin1,
        };
    }

    private static (int ShapeType, List<string?> Geometries) ReadShp(byte[] data)
    {
        if (data.Length < 100 || BinaryPrimitives.ReadInt32BigEndian(data) != 9994)
        {
            throw new InvalidDataException("Not a shapefile (.shp): the header is missing.");
        }

        var shapeType = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(32));
        var geometries = new List<string?>();
        var at = 100;
        while (at + 8 <= data.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at + 4)) * 2;
            if (at + 8 + length > data.Length)
            {
                throw new InvalidDataException("The shapefile (.shp) ends inside a record.");
            }

            geometries.Add(Geometry(data.AsSpan(at + 8, length)));
            at += 8 + length;
        }

        return (shapeType, geometries);
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static (double X, double Y) Point(ReadOnlySpan<byte> data, int at) =>
        (BinaryPrimitives.ReadDoubleLittleEndian(data[at..]), BinaryPrimitives.ReadDoubleLittleEndian(data[(at + 8)..]));

    private static string Text((double X, double Y) p) => $"{Number(p.X)} {Number(p.Y)}";

    private static string Ring(IEnumerable<(double X, double Y)> points) => "(" + string.Join(", ", points.Select(Text)) + ")";

    /// <summary>One record's geometry as WKT: polygons group each clockwise (outer) ring with the counter-clockwise holes after it.</summary>
    private static string? Geometry(ReadOnlySpan<byte> record)
    {
        var raw = BinaryPrimitives.ReadInt32LittleEndian(record);
        var type = Base(raw);
        switch (type)
        {
            case 0:
                return null;
            case 1:
                return $"POINT({Text(Point(record, 4))})";
            case 8:
                var count = BinaryPrimitives.ReadInt32LittleEndian(record[36..]);
                var points = new List<string>();
                for (var i = 0; i < count; i++)
                {
                    points.Add(Ring([Point(record, 40 + (i * 16))]));
                }

                return "MULTIPOINT(" + string.Join(", ", points) + ")";
            case 3 or 5:
                var partCount = BinaryPrimitives.ReadInt32LittleEndian(record[36..]);
                var pointCount = BinaryPrimitives.ReadInt32LittleEndian(record[40..]);
                var starts = new int[partCount + 1];
                for (var i = 0; i < partCount; i++)
                {
                    starts[i] = BinaryPrimitives.ReadInt32LittleEndian(record[(44 + (i * 4))..]);
                }

                starts[partCount] = pointCount;
                var first = 44 + (partCount * 4);
                var parts = new List<List<(double X, double Y)>>();
                for (var i = 0; i < partCount; i++)
                {
                    var part = new List<(double X, double Y)>();
                    for (var p = starts[i]; p < starts[i + 1]; p++)
                    {
                        part.Add(Point(record, first + (p * 16)));
                    }

                    parts.Add(part);
                }

                return type == 3 ? Lines(parts) : Polygons(parts);
            default:
                throw new InvalidDataException($"Shape type {raw} is not supported.");
        }
    }

    private static string Lines(List<List<(double X, double Y)>> parts) =>
        parts.Count == 1 ? "LINESTRING" + Ring(parts[0]) : "MULTILINESTRING" + Rings(parts);

    /// <summary>Rings or line parts in parentheses. The one place that makes a delegate of Ring, so its cached delegate is made once and reused, whichever geometry comes first.</summary>
    private static string Rings(List<List<(double X, double Y)>> parts) => "(" + string.Join(", ", parts.Select(Ring)) + ")";

    /// <summary>The ring's signed area: negative when it runs clockwise (an outer ring in a shapefile).</summary>
    private static double Area(List<(double X, double Y)> ring)
    {
        var sum = 0.0;
        for (var i = 0; i < ring.Count - 1; i++)
        {
            sum += (ring[i].X * ring[i + 1].Y) - (ring[i + 1].X * ring[i].Y);
        }

        return sum / 2;
    }

    private static string Polygons(List<List<(double X, double Y)>> rings)
    {
        var polygons = new List<List<List<(double X, double Y)>>>();
        foreach (var ring in rings)
        {
            if (Area(ring) <= 0 || polygons.Count == 0)
            {
                polygons.Add([ring]);
            }
            else
            {
                polygons[^1].Add(ring);
            }
        }

        return polygons.Count == 1 ? "POLYGON" + Rings(polygons[0]) : "MULTIPOLYGON(" + string.Join(", ", polygons.Select(Rings)) + ")";
    }

    private static (List<ShapefileField> Fields, List<object?[]?> Rows) ReadDbf(byte[] data, Encoding encoding)
    {
        if (data.Length < 32)
        {
            throw new InvalidDataException("The attribute file (.dbf) is too short.");
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        var headerLength = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(8));
        var recordLength = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(10));
        var fields = new List<ShapefileField>();
        for (var at = 32; at + 32 <= headerLength && data[at] != 0x0D; at += 32)
        {
            var name = Encoding.ASCII.GetString(data, at, 11).TrimEnd('\0', ' ');
            fields.Add(new ShapefileField(name, (char)data[at + 11], data[at + 16], data[at + 17]));
        }

        var rows = new List<object?[]?>();
        for (var r = 0; r < count; r++)
        {
            var at = headerLength + (r * recordLength);
            if (at + recordLength > data.Length)
            {
                break;
            }

            var deleted = data[at] == (byte)'*';
            var row = new object?[fields.Count];
            var offset = at + 1;
            for (var f = 0; f < fields.Count; f++)
            {
                row[f] = Value(fields[f], encoding.GetString(data, offset, fields[f].Length).Trim().TrimEnd('\0'));
                offset += fields[f].Length;
            }

            rows.Add(deleted ? null : row);
        }

        return (fields, rows);
    }

    /// <summary>A dBase value: numbers as decimals, logicals as booleans, dates as dates; blanks (and unreadable values) are null.</summary>
    private static object? Value(ShapefileField field, string text) => text.Length == 0 ? null : field.Type switch
    {
        'N' or 'F' => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null,
        'L' => text[0] switch
        {
            'T' or 't' or 'Y' or 'y' => true,
            'F' or 'f' or 'N' or 'n' => false,
            _ => null,
        },
        'D' => DateOnly.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
        _ => text,
    };
}
