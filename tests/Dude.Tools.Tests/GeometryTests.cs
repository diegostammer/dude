using System.Buffers.Binary;
using Dude.Tools.Values;

namespace Dude.Tools.Tests;

public class GeometryTests
{
    private static byte[] PointWkb(bool little, uint type, double x, double y, int extraDoubles = 0, uint? srid = null)
    {
        var bytes = new List<byte> { (byte)(little ? 1 : 0) };
        void U(uint v)
        {
            var b = new byte[4];
            if (little) BinaryPrimitives.WriteUInt32LittleEndian(b, v); else BinaryPrimitives.WriteUInt32BigEndian(b, v);
            bytes.AddRange(b);
        }

        void D(double v)
        {
            var b = new byte[8];
            if (little) BinaryPrimitives.WriteDoubleLittleEndian(b, v); else BinaryPrimitives.WriteDoubleBigEndian(b, v);
            bytes.AddRange(b);
        }

        U(type);
        if (srid is { } s)
        {
            U(s);
        }

        D(x);
        D(y);
        for (var i = 0; i < extraDoubles; i++)
        {
            D(0);
        }

        return [.. bytes];
    }

    [Fact]
    [Feature("GRID-0060", "GRID-0071", "GRID-0080", "GRID-0150", "GRID-0235")]
    public void WKT_is_read_in_every_shape()
    {
        Geometry.Parse("POINT(1 2)").ShouldHaveSingleItem().ShouldBe(new Shape(ShapeKind.Point, [[(1, 2)]]), new ShapeComparer());
        Geometry.Parse("SRID=4326;POINT Z (1 2 3)")![0].Parts[0][0].ShouldBe((1d, 2d));
        Geometry.Parse("linestring (0 0, 1 1e1)")![0].Parts[0].ShouldBe([(0d, 0d), (1d, 10d)]);
        Geometry.Parse("POLYGON ((0 0, 1 0, 1 1, 0 0), (0.2 0.2, 0.3 0.2, 0.2 0.3, 0.2 0.2))")![0].Parts.Count.ShouldBe(2);
        Geometry.Parse("MULTIPOINT ((1 2), 3 4)")!.Count.ShouldBe(2);

        // Curves are drawn as short segments through their points.
        var arc = Geometry.Parse("CIRCULARSTRING (0 0, 1 1, 2 0)")!.ShouldHaveSingleItem();
        arc.Kind.ShouldBe(ShapeKind.Line);
        arc.Parts[0].Count.ShouldBe(33);
        arc.Parts[0][16].X.ShouldBe(1, 1e-9);
        arc.Parts[0][16].Y.ShouldBe(1, 1e-9);
        arc.Parts[0][^1].X.ShouldBe(2, 1e-9);
        var ccw = Geometry.Parse("CIRCULARSTRING (2 0, 1 1, 0 0)")![0].Parts[0];
        ccw[16].Y.ShouldBe(1, 1e-9);
        var below = Geometry.Parse("CIRCULARSTRING (0 0, 1 -1, 2 0)")![0].Parts[0];
        below[16].Y.ShouldBe(-1, 1e-9);
        Geometry.Parse("CIRCULARSTRING (0 0, 1 0, 2 0)")![0].Parts[0].ShouldBe([(0d, 0d), (1d, 0d), (2d, 0d)]);
        Geometry.Parse("COMPOUNDCURVE (CIRCULARSTRING (0 0, 1 1, 2 0), (2 0, 3 0))")![0].Parts[0].Count.ShouldBe(34);
        var surface = Geometry.Parse("CURVEPOLYGON (CIRCULARSTRING (0 0, 4 0, 4 4, 0 4, 0 0), (1 1, 2 1, 2 2, 1 1), COMPOUNDCURVE ((1 3, 2 3), (2 3, 1 3)))")!.ShouldHaveSingleItem();
        (surface.Kind, surface.Parts.Count, surface.Parts[0].Count, surface.Parts[2].Count).ShouldBe((ShapeKind.Polygon, 3, 65, 3));
        Geometry.Parse("COMPOUNDCURVE (FOO (1 1))").ShouldBeNull();
        Geometry.Parse("COMPOUNDCURVE (").ShouldBeNull();
        Geometry.Parse("MULTILINESTRING ((0 0, 1 1), (2 2, 3 3))")!.Select(s => s.Kind).ShouldBe([ShapeKind.Line, ShapeKind.Line]);
        Geometry.Parse("MULTIPOLYGON (((0 0, 1 0, 0 1, 0 0)), ((5 5, 6 5, 5 6, 5 5)))")!.Count.ShouldBe(2);
        Geometry.Parse("GEOMETRYCOLLECTION (POINT (1 1), LINESTRING M (0 0 1, 1 1 2))")!.Count.ShouldBe(2);
        Geometry.Parse("POINT EMPTY").ShouldBeEmpty();
        Geometry.Parse("POINT ZM EMPTY").ShouldBeEmpty();
        Geometry.Parse("POINT (1)").ShouldBeNull();
        Geometry.Parse("POINT Q (1 2)").ShouldBeNull();
        Geometry.Parse("CIRCLE (1 2)").ShouldBeNull();
        Geometry.Parse("POINT (1 2").ShouldBeNull();
        Geometry.Parse("POINT (1 2) extra").ShouldBeNull();
        Geometry.Parse("plain text").ShouldBeNull();
        Geometry.Parse(42).ShouldBeNull();
        Geometry.Parse(null).ShouldBeNull();
    }

    [Fact]
    [Feature("GRID-0060", "GRID-0150")]
    public void GeoJSON_geometries_features_and_collections_are_read()
    {
        Geometry.Parse("""{"type":"Point","coordinates":[1,2]}""")![0].Kind.ShouldBe(ShapeKind.Point);
        Geometry.Parse("""{"type":"LineString","coordinates":[[0,0],[1,1]]}""")![0].Kind.ShouldBe(ShapeKind.Line);
        Geometry.Parse("""{"type":"Polygon","coordinates":[[[0,0],[1,0],[0,1],[0,0]]]}""")![0].Kind.ShouldBe(ShapeKind.Polygon);
        Geometry.Parse("""{"type":"MultiPoint","coordinates":[[0,0],[1,1]]}""")!.Count.ShouldBe(2);
        Geometry.Parse("""{"type":"MultiLineString","coordinates":[[[0,0],[1,1]]]}""")!.Count.ShouldBe(1);
        Geometry.Parse("""{"type":"MultiPolygon","coordinates":[[[[0,0],[1,0],[0,1],[0,0]]]]}""")!.Count.ShouldBe(1);
        Geometry.Parse("""{"type":"GeometryCollection","geometries":[{"type":"Point","coordinates":[1,2]}]}""")!.Count.ShouldBe(1);
        Geometry.Parse("""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"Point","coordinates":[1,2]}}]}""")!.Count.ShouldBe(1);
        Geometry.Parse("""{"type":"Circle"}""").ShouldBeNull();
        Geometry.Parse("""{"type":"Point"}""").ShouldBeNull();
        Geometry.Parse("""{"nope":1}""").ShouldBeNull();
        Geometry.Parse("{ broken").ShouldBeNull();
    }

    [Fact]
    [Feature("GRID-0250")]
    public void MySQL_geometry_bytes_are_read_after_their_SRID()
    {
        // SRID 0 and 4326 in four little-endian bytes, then a WKB point (5 6).
        var point = Convert.FromHexString("010100000000000000000014400000000000001840");
        Geometry.Parse((byte[])[0, 0, 0, 0, .. point]).ShouldHaveSingleItem().Parts[0][0].ShouldBe((5d, 6d));
        Geometry.Parse((byte[])[0xE6, 0x10, 0, 0, .. point]).ShouldHaveSingleItem().Parts[0][0].ShouldBe((5d, 6d));

        // Not geometry either way: too short, no byte order after the SRID, a broken body.
        Geometry.Parse((byte[])[9, 9, 9, 9, 9]).ShouldBeNull();
        Geometry.Parse((byte[])[9, 9, 9, 9, 7, 1, 0, 0, 0, 1]).ShouldBeNull();
        Geometry.Parse((byte[])[0, 0, 0, 0, 1, 2, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F]).ShouldBeNull("a line claiming more points than there are bytes");
    }

    [Fact]
    [Feature("GRID-0071", "GRID-0080")]
    public void WKB_and_EWKB_are_read_from_bytes_and_hex()
    {
        Geometry.Parse(PointWkb(true, 1, 1, 2))![0].Parts[0][0].ShouldBe((1d, 2d));
        Geometry.Parse(PointWkb(false, 1, 3, 4))![0].Parts[0][0].ShouldBe((3d, 4d));
        Geometry.Parse(Convert.ToHexString(PointWkb(true, 0x20000001, 5, 6, srid: 4326)))![0].Parts[0][0].ShouldBe((5d, 6d));
        Geometry.Parse(PointWkb(true, 0x80000001, 1, 2, 1))![0].Kind.ShouldBe(ShapeKind.Point);
        Geometry.Parse(PointWkb(true, 0x40000001, 1, 2, 1)).ShouldNotBeNull();
        Geometry.Parse(PointWkb(true, 1001, 1, 2, 1)).ShouldNotBeNull();
        Geometry.Parse(PointWkb(true, 2001, 1, 2, 1)).ShouldNotBeNull();
        Geometry.Parse(PointWkb(true, 3001, 1, 2, 2)).ShouldNotBeNull();
        Geometry.Parse(PointWkb(true, 9, 1, 2)).ShouldBeNull();
        Geometry.Parse((byte[])[.. PointWkb(true, 1, 1, 2), 0]).ShouldBeNull();

        // A line, a polygon and a multi-geometry, written by hand.
        byte[] line = [1, 2, 0, 0, 0, 2, 0, 0, 0, .. BitConverter.GetBytes(0d), .. BitConverter.GetBytes(0d), .. BitConverter.GetBytes(1d), .. BitConverter.GetBytes(1d)];
        Geometry.Parse(line)![0].Kind.ShouldBe(ShapeKind.Line);
        byte[] polygon = [1, 3, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, .. BitConverter.GetBytes(0d), .. BitConverter.GetBytes(0d)];
        Geometry.Parse(polygon)![0].Kind.ShouldBe(ShapeKind.Polygon);
        byte[] multi = [1, 4, 0, 0, 0, 2, 0, 0, 0, .. PointWkb(true, 1, 1, 1), .. PointWkb(true, 1, 2, 2)];
        Geometry.Parse(multi)!.Count.ShouldBe(2);
    }

    [Fact]
    public void Shapes_print_as_WKT_and_have_bounds()
    {
        Geometry.ToWkt("POINT(1 2)").ShouldBe("POINT (1 2)");
        Geometry.ToWkt("MULTIPOLYGON (((0 0, 1 0, 0 1, 0 0)))").ShouldBe("POLYGON ((0 0, 1 0, 0 1, 0 0))");
        Geometry.ToWkt("GEOMETRYCOLLECTION (POINT (1 1), LINESTRING (0 0, 1.5 1))").ShouldBe("GEOMETRYCOLLECTION (POINT (1 1), LINESTRING (0 0, 1.5 1))");
        Geometry.ToWkt("POINT EMPTY").ShouldBeNull();
        Geometry.ToWkt("text").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => Geometry.Wkt(null!));
        Geometry.Bounds(Geometry.Parse("LINESTRING (0 5, 3 -1)")!).ShouldBe((0d, -1d, 3d, 5d));
        Geometry.Bounds([]).ShouldBe((0d, 0d, 0d, 0d));
        Should.Throw<ArgumentNullException>(() => Geometry.Bounds(null!));
    }

    private sealed class ShapeComparer : IEqualityComparer<Shape>
    {
        public bool Equals(Shape? x, Shape? y) => x!.Kind == y!.Kind && x.Parts.Zip(y.Parts).All(p => p.First.SequenceEqual(p.Second));

        public int GetHashCode(Shape obj) => 0;
    }
}
