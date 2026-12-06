using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// SQL Server's CLR types read from their serialized bytes (the format of the MS-SSCLRT specification), since their
/// classes are not part of the client: geography and geometry as WKT (longitude before latitude, as SQL Server writes
/// geography text), hierarchyid as its path ("/1/2.5/"). Grids show them as text, the map draws the WKT, and edits send
/// the text back (SQL Server converts it to the type).
/// </summary>
internal static class SqlServerClrTypes
{
    /// <summary>The text of a CLR type's bytes; null when the type is not one of these or the bytes do not decode.</summary>
    public static string? Text(string typeName, byte[] bytes) => typeName switch
    {
        "geography" => Spatial(bytes, geography: true),
        "geometry" => Spatial(bytes, geography: false),
        "hierarchyid" => HierarchyId(bytes),
        _ => null,
    };

    // ---- geography and geometry --------------------------------------------------------------

    private const byte HasZ = 0x01;
    private const byte HasM = 0x02;
    private const byte SinglePoint = 0x08;
    private const byte SingleLineSegment = 0x10;

    /// <summary>OpenGIS types of the shapes, by their code in the format.</summary>
    private static readonly string[] ShapeTypes =
        ["", "POINT", "LINESTRING", "POLYGON", "MULTIPOINT", "MULTILINESTRING", "MULTIPOLYGON", "GEOMETRYCOLLECTION", "CIRCULARSTRING", "COMPOUNDCURVE", "CURVEPOLYGON", "FULLGLOBE"];

    private sealed record SpatialValue(double[] X, double[] Y, double[]? Z, double[]? M, int[] Figures, (int Parent, int Figure, int Type)[] Shapes)
    {
        /// <summary>The segments of compound curves (version 2): 0 line, 1 arc, 2 a line starting a part, 3 an arc starting a part.</summary>
        public byte[] Segments { get; init; } = [];

        /// <summary>What each figure is (version 2): 1 a line string, 2 a circular string, 3 a compound curve; a curve polygon's rings need it.</summary>
        public byte[] FigureKinds { get; init; } = [];
    }

    /// <summary>WKT of a serialized geography or geometry as SQL Server writes it (z and m as third and fourth numbers); null when the bytes are not one.</summary>
    internal static string? Spatial(byte[] bytes, bool geography)
    {
        try
        {
            return Wkt(ReadSpatial(bytes, geography));
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    private static SpatialValue ReadSpatial(byte[] bytes, bool geography)
    {
        var at = 4; // the SRID
        var version = bytes[at++];
        if (version is not (1 or 2))
        {
            throw new InvalidOperationException("Unknown serialization version.");
        }

        var flags = bytes[at++];
        int Int()
        {
            var value = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at, 4));
            at += 4;
            return value;
        }

        double Double()
        {
            var value = BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(at, 8));
            at += 8;
            return value;
        }

        var count = (flags & SinglePoint) != 0 ? 1 : (flags & SingleLineSegment) != 0 ? 2 : Int();
        var (x, y) = (new double[count], new double[count]);
        for (var i = 0; i < count; i++)
        {
            // Geography stores latitude first; WKT writes longitude first.
            var (first, second) = (Double(), Double());
            (x[i], y[i]) = geography ? (second, first) : (first, second);
        }

        double[]? Values(byte flag)
        {
            if ((flags & flag) == 0)
            {
                return null;
            }

            var values = new double[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = Double();
            }

            return values;
        }

        var (z, m) = (Values(HasZ), Values(HasM));
        if ((flags & (SinglePoint | SingleLineSegment)) != 0)
        {
            return new SpatialValue(x, y, z, m, [0], [(-1, 0, (flags & SinglePoint) != 0 ? 1 : 2)]);
        }

        var figures = new int[Int()];
        var kinds = new byte[figures.Length];
        for (var i = 0; i < figures.Length; i++)
        {
            kinds[i] = bytes[at++];
            figures[i] = Int();
        }

        var shapes = new (int, int, int)[Int()];
        for (var i = 0; i < shapes.Length; i++)
        {
            shapes[i] = (Int(), Int(), bytes[at++]);
        }

        var segments = version == 2 && at < bytes.Length ? bytes.AsSpan(at + 4, Int()).ToArray() : [];
        return new SpatialValue(x, y, z, m, figures, shapes) { Segments = segments, FigureKinds = kinds };
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Wkt(SpatialValue value)
    {
        string Point(int i) => string.Join(' ', new[] { Number(value.X[i]), Number(value.Y[i]) }
            .Concat(value.Z is { } z ? [double.IsNaN(z[i]) ? "NULL" : Number(z[i])] : value.M is not null ? ["NULL"] : [])
            .Concat(value.M is { } m ? [double.IsNaN(m[i]) ? "NULL" : Number(m[i])] : []));
        int FigureEnd(int figure) => figure + 1 < value.Figures.Length ? value.Figures[figure + 1] : value.X.Length;
        string Points(int from, int to) => "(" + string.Join(", ", Enumerable.Range(from, to - from).Select(Point)) + ")";
        string Figure(int figure) => Points(value.Figures[figure], FigureEnd(figure));

        // A compound curve's parts: runs of line segments "(…)" and of arcs "CIRCULARSTRING (…)", which share their end points.
        var segment = 0;
        string Compound(int figure)
        {
            var parts = new List<string>();
            var (at, end) = (value.Figures[figure], FigureEnd(figure) - 1);
            while (at < end)
            {
                var arc = value.Segments[segment] is 1 or 3;
                var from = at;
                do
                {
                    at += arc ? 2 : 1;
                    segment++;
                }
                while (at < end && value.Segments[segment] is 0 or 1);
                parts.Add((arc ? "CIRCULARSTRING " : string.Empty) + Points(from, at + 1));
            }

            return "(" + string.Join(", ", parts) + ")";
        }

        // A shape's figures run up to the next shape that has figures (shapes come depth first); a collection's are its members'.
        int ShapeFigureEnd(int shape)
        {
            for (var next = shape + 1; next < value.Shapes.Length; next++)
            {
                if (value.Shapes[next].Figure >= 0)
                {
                    return value.Shapes[next].Figure;
                }
            }

            return value.Figures.Length;
        }

        string Body(int shape)
        {
            var (_, first, type) = value.Shapes[shape];
            var children = Enumerable.Range(shape + 1, value.Shapes.Length - shape - 1).Where(c => value.Shapes[c].Parent == shape).ToList();
            if (type is 4 or 5 or 6 or 7 or 9 && children.Count > 0)
            {
                // Multi-shapes list their members without the member type; collections and compound shapes with it.
                return "(" + string.Join(", ", children.Select(c => type is 4 or 5 or 6 ? Body(c) : Shape(c))) + ")";
            }

            if (first < 0 || type == 11)
            {
                return type == 11 ? string.Empty : "EMPTY";
            }

            if (type == 9)
            {
                return Compound(first);
            }

            if (type == 10)
            {
                // A curve polygon's rings say what they are: a line string, a circular string or a compound curve.
                return "(" + string.Join(", ", Enumerable.Range(first, ShapeFigureEnd(shape) - first).Select(f => value.FigureKinds[f] switch
                {
                    2 => "CIRCULARSTRING " + Figure(f),
                    3 => "COMPOUNDCURVE " + Compound(f),
                    _ => Figure(f),
                })) + ")";
            }

            var figures = Enumerable.Range(first, ShapeFigureEnd(shape) - first).Select(Figure).ToList();
            return type is 1 or 2 or 8 ? figures[0] : "(" + string.Join(", ", figures) + ")";
        }

        string Shape(int shape)
        {
            var body = Body(shape);
            var name = ShapeTypes[value.Shapes[shape].Type];
            return body.Length == 0 ? name : $"{name} {body}";
        }

        return Shape(0);
    }

    // ---- hierarchyid -------------------------------------------------------------------------

    /// <summary>
    /// How a hierarchyid label's numbers are written, from the format's table: fixed bits, then "x" for the bits of the
    /// number's offset from <c>Min</c>, with fixed separators between groups, and "T" for the bit that ends the label (1)
    /// or says a dotted part follows (0). The prefix before the first x picks the range.
    /// </summary>
    private static readonly (long Min, string Pattern)[] Patterns =
    [
        (0, "01xxT"),
        (4, "100xxT"),
        (8, "101xxxT"),
        (16, "110xx0x1xxxT"),
        (80, "1110xxx0xxx0x1xxxT"),
        (1104, "11110xxxxx0xxx0x1xxxT"),
        (5200, "111110xxxxxxxxxxxxxxxxxxx0xxxxxx0xxx0x1xxxT"),
        (4294972496, "111111xxxxxxxxxxxxxx0xxxxxxxxxxxxxxxxxxxxx0xxxxxx0xxx0x1xxxT"),
        (-8, "00111xxxT"),
        (-72, "0010xx0x1xxxT"),
        (-4168, "000110xxxxx0xxx0x1xxxT"),
        (-4294971464, "000101xxxxxxxxxxxxxxxxxxx0xxxxxx0xxx0x1xxxT"),
        (-281479271682120, "000100xxxxxxxxxxxxxx0xxxxxxxxxxxxxxxxxxxxx0xxxxxx0xxx0x1xxxT"),
    ];

    /// <summary>The path of a serialized hierarchyid ("/" for the root); null when the bits match no label.</summary>
    internal static string? HierarchyId(byte[] bytes)
    {
        var bits = bytes.Length * 8;
        bool Bit(int i) => (bytes[i / 8] & (0x80 >> (i % 8))) != 0;
        bool RestIsZero(int from) => Enumerable.Range(from, bits - from).All(i => !Bit(i));
        var path = new StringBuilder("/");
        var at = 0;
        while (at < bits && !RestIsZero(at))
        {
            var match = Patterns.FirstOrDefault(p =>
            {
                var prefix = p.Pattern[..p.Pattern.IndexOf('x', StringComparison.Ordinal)];
                return at + p.Pattern.Length <= bits && prefix.Select((c, i) => Bit(at + i) == (c == '1')).All(same => same);
            });
            if (match.Pattern is null)
            {
                return null;
            }

            long offset = 0;
            var last = false;
            foreach (var c in match.Pattern)
            {
                var bit = Bit(at++);
                if (c == 'x')
                {
                    offset = (offset << 1) | (bit ? 1L : 0L);
                }
                else if (c == 'T')
                {
                    last = bit;
                }
            }

            // A number followed by a dotted part is stored one higher.
            var number = match.Min + offset - (last ? 0 : 1);
            path.Append(number.ToString(CultureInfo.InvariantCulture)).Append(last ? '/' : '.');
        }

        return path.ToString();
    }
}
