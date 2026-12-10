using System.Text;
using Dude.Drivers.MySql;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

public sealed class ShapefileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dude-shp-" + Guid.NewGuid().ToString("N"));

    public ShapefileTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string PathOf(string name) => Path.Combine(_folder, name);

    private static readonly IReadOnlyList<IReadOnlyList<(double X, double Y)>> Square = [[(0, 0), (0, 10), (10, 10), (10, 0), (0, 0)]];

    [Fact]
    [Feature("EXPL-0169")]
    public void Points_are_read_with_every_kind_of_attribute_their_encoding_and_srid()
    {
        var path = PathOf("cities.shp");
        ShapefileWriter.Write(path, 1,
            [new("NAME", 'C', 12), new("SMALL", 'N', 5), new("BIG", 'N', 12), new("SHARE", 'F', 8, 3), new("OK", 'L', 1), new("ON", 'D', 8), new("MEMO", 'M', 4)],
            [
                new(["Évora", "12", "123456789012", "0.5", "T", "20240229", "memo"], [[(-7.9, 38.5)]]),
                new(["gone", "1", "1", "1", "F", "20240101", "memo"], [[(0, 0)]], Deleted: true),
                new(["", "x", "", "", "?", "2024", "memo"], [[(1.5, 2.25)]]),
                new(["no", "", "", "", "n", "", "memo"], [[(3, 4)]]),
                new(["yes", "", "", "", "y", "", "memo"], null),
                new(["false", "", "", "", "f", "", "memo"], [[(5, 6)]]),
                new(["true", "", "", "", "t", "", "memo"], [[(7, 8)]]),
                new(["YES", "", "", "", "Y", "", "memo"], [[(7, 8)]]),
                new(["NO", "", "", "", "N", "", "memo"], [[(7, 8)]]),
            ],
            """PROJCS["ETRS89 / Portugal TM06",GEOGCS["ETRS89",AUTHORITY["EPSG","4258"]],UNIT["metre",1],AUTHORITY["EPSG","3763"]]""", "UTF-8", Encoding.UTF8);
        var file = Shapefile.Read(path);
        file.ShapeType.ShouldBe(1);
        file.GeometryType.ShouldBe("POINT");
        file.Srid.ShouldBe(3763);
        file.Projection!.ShouldStartWith("PROJCS");
        file.Fields.Select(f => f.SqlType).ShouldBe(["VARCHAR(12)", "INT", "BIGINT", "DECIMAL(8,3)", "BOOLEAN", "DATE", "VARCHAR(4)"]);
        file.Records.Count.ShouldBe(8, "the deleted record is left out");
        file.Records.Skip(6).Select(r => r.Values[4]).ShouldBe([true, false]);
        file.Records[0].Values.ShouldBe(["Évora", 12m, 123456789012m, 0.5m, true, new DateOnly(2024, 2, 29), "memo"]);
        file.Records[0].Wkt.ShouldBe("POINT(-7.9 38.5)");
        file.Records[1].Values.Take(6).ShouldBe([null, null, null, null, null, null], "blank, unreadable numbers, logicals and dates are NULL");
        file.Records[1].Wkt.ShouldBe("POINT(1.5 2.25)");
        file.Records[2].Values[4].ShouldBe(false);
        file.Records[3].Values[4].ShouldBe(true);
        file.Records[3].Wkt.ShouldBeNull();
        file.Records[4].Values[4].ShouldBe(false);
        file.Records[5].Values[4].ShouldBe(true);
    }

    [Fact]
    [Feature("EXPL-0169")]
    public void Lines_polygons_multipoints_and_z_shapes_become_wkt()
    {
        var lines = PathOf("roads.shp");
        ShapefileWriter.Write(lines, 3, [], [new([], [[(0, 0), (1, 1)]]), new([], [[(0, 0), (1, 1)], [(2, 2), (3, 3)]])]);
        var read = Shapefile.Read(lines);
        read.GeometryType.ShouldBe("MULTILINESTRING");
        read.Records.Select(r => r.Wkt).ShouldBe(["LINESTRING(0 0, 1 1)", "MULTILINESTRING((0 0, 1 1), (2 2, 3 3))"]);

        // Outer rings run clockwise, holes counter-clockwise; a leading counter-clockwise ring still starts a polygon.
        var areas = PathOf("areas.shp");
        IReadOnlyList<(double X, double Y)> hole = [(2, 2), (4, 2), (4, 4), (2, 4), (2, 2)];
        IReadOnlyList<(double X, double Y)> other = [(20, 20), (20, 30), (30, 30), (30, 20), (20, 20)];
        ShapefileWriter.Write(areas, 15, [], [new([], Square), new([], [Square[0], hole]), new([], [Square[0], other]), new([], [hole])]);
        read = Shapefile.Read(areas);
        read.GeometryType.ShouldBe("MULTIPOLYGON");
        read.Records.Select(r => r.Wkt).ShouldBe(
        [
            "POLYGON((0 0, 0 10, 10 10, 10 0, 0 0))",
            "POLYGON((0 0, 0 10, 10 10, 10 0, 0 0), (2 2, 4 2, 4 4, 2 4, 2 2))",
            "MULTIPOLYGON(((0 0, 0 10, 10 10, 10 0, 0 0)), ((20 20, 20 30, 30 30, 30 20, 20 20)))",
            "POLYGON((2 2, 4 2, 4 4, 2 4, 2 2))",
        ]);

        var points = PathOf("trees.shp");
        ShapefileWriter.Write(points, 28, [], [new([], [[(1, 2), (3, 4)]])]);
        read = Shapefile.Read(points);
        read.GeometryType.ShouldBe("MULTIPOINT");
        read.Records.Single().Wkt.ShouldBe("MULTIPOINT((1 2), (3 4))");

        var z = PathOf("wells.shp");
        ShapefileWriter.Write(z, 11, [], [new([], [[(5, 6)]])]);
        Shapefile.Read(z).Records.Single().Wkt.ShouldBe("POINT(5 6)");
        foreach (var type in new[] { 13, 23, 18, 21, 25, 5, 8, 3, 1 })
        {
            ShapefileWriter.Write(z, type, [], [new([], [[(5, 6), (7, 8)]])]);
            Shapefile.Read(z).GeometryType.ShouldNotBe("GEOMETRY");
        }
    }

    [Fact]
    [Feature("EXPL-0169")]
    public void Missing_attribute_files_and_broken_files_are_handled()
    {
        // No .dbf: no attributes; a .dbf shorter than the .shp: empty attributes for the rest.
        var path = PathOf("bare.shp");
        ShapefileWriter.Write(path, 1, [new("N", 'C', 3)], [new(["a"], [[(1, 1)]]), new(["b"], [[(2, 2)]])]);
        var dbf = File.ReadAllBytes(Path.ChangeExtension(path, ".dbf"));
        File.WriteAllBytes(Path.ChangeExtension(path, ".dbf"), dbf[..^5]); // the last record cut short
        var read = Shapefile.Read(path);
        read.Records.Select(r => r.Values[0]).ShouldBe(["a", null]);
        read.Srid.ShouldBeNull();
        read.Projection.ShouldBeNull();
        File.Delete(Path.ChangeExtension(path, ".dbf"));
        read = Shapefile.Read(path);
        read.Fields.ShouldBeEmpty();
        read.Records.Count.ShouldBe(2);
        read.Records[0].Values.ShouldBeEmpty();

        File.WriteAllBytes(Path.ChangeExtension(path, ".dbf"), new byte[10]);
        Should.Throw<InvalidDataException>(() => Shapefile.Read(path)).Message.ShouldContain(".dbf");
        File.Delete(Path.ChangeExtension(path, ".dbf"));

        File.WriteAllText(path, "not a shapefile");
        Should.Throw<InvalidDataException>(() => Shapefile.Read(path)).Message.ShouldContain("header");
        var bytes = new byte[100];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, 1);
        File.WriteAllBytes(path, bytes);
        Should.Throw<InvalidDataException>(() => Shapefile.Read(path));

        ShapefileWriter.Write(path, 1, [], [new([], [[(1, 1)]])]);
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..^4]);
        Should.Throw<InvalidDataException>(() => Shapefile.Read(path)).Message.ShouldContain("ends inside");

        foreach (var type in new[] { 0, -1, 2 })
        {
            ShapefileWriter.Write(path, type, [], []);
            Shapefile.Read(path).GeometryType.ShouldBe("GEOMETRY");
        }

        ShapefileWriter.Write(path, 31, [], []);
        Shapefile.Read(path).GeometryType.ShouldBe("GEOMETRY", "the header says multipatch");
        ShapefileWriter.Write(path, 31, [], [new([], [[(1, 1)]])]);
        Should.Throw<InvalidDataException>(() => Shapefile.Read(path)).Message.ShouldContain("31");

        // A header longer than its field list (as some writers pad it) still reads.
        ShapefileWriter.Write(path, 1, [new("N", 'C', 3)], [new(["abc"], [[(1, 1)]])]);
        var padded = File.ReadAllBytes(Path.ChangeExtension(path, ".dbf")).ToList();
        var headerLength = BitConverter.ToInt16([.. padded.GetRange(8, 2)]);
        padded.InsertRange(headerLength, new byte[32]);
        var array = padded.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(8), (short)(headerLength + 32));
        File.WriteAllBytes(Path.ChangeExtension(path, ".dbf"), array);
        Shapefile.Read(path).Records.Single().Values.ShouldBe(["abc"]);
    }

    [Fact]
    [Feature("EXPL-0169")]
    public void Projections_and_code_pages_are_recognised()
    {
        Shapefile.SridOf(null).ShouldBeNull();
        Shapefile.SridOf(ShapefileWriter.Wgs84).ShouldBe(4326);
        Shapefile.SridOf("""GEOGCS["WGS 84",DATUM["WGS_1984"],AUTHORITY["EPSG","4326"]]""").ShouldBe(4326);
        Shapefile.SridOf("""PROJCS["Somewhere",GEOGCS["Local"]]""").ShouldBeNull();
        Shapefile.EncodingOf(" utf8 ").WebName.ShouldBe("utf-8");
        Shapefile.EncodingOf("65001").WebName.ShouldBe("utf-8");
        Shapefile.EncodingOf("ASCII").ShouldBe(Encoding.ASCII);
        Shapefile.EncodingOf("US-ASCII").ShouldBe(Encoding.ASCII);
        Shapefile.EncodingOf("1252").ShouldBe(Encoding.Latin1);
        new ShapefileField("X", 'C', 0, 0).SqlType.ShouldBe("VARCHAR(1)");
        new ShapefileField("X", 'N', 99, 40).SqlType.ShouldBe("DECIMAL(65,30)");
        new ShapefileField("X", 'F', 9, 0).SqlType.ShouldBe("INT");
        new ShapefileField("X", 'F', 19, 0).SqlType.ShouldBe("BIGINT");
        new ShapefileField("X", 'N', 6, 2).SqlType.ShouldBe("DECIMAL(6,2)");
        new ShapefileField("X", 'F', 12, 2).SqlType.ShouldBe("DECIMAL(12,2)");
        new ShapefileField("X", 'M', 10, 0).SqlType.ShouldBe("VARCHAR(10)");
    }

    [Fact]
    [Feature("EXPL-0169")]
    public void The_sql_creates_the_table_and_inserts_the_features_in_batches()
    {
        var path = PathOf("sites.shp");
        ShapefileWriter.Write(path, 1, [new("NAME", 'C', 10), new("ID", 'N', 4)],
            [new(["a", "1"], [[(1, 2)]]), new(["b's", "2"], null), new(["c", "3"], [[(3, 4)]])]);
        var file = Shapefile.Read(path);
        var my = MySqlDialect.Instance;
        var options = new ShapefileImportOptions("geo", "sites", "shape", 4326, SpatialIndex: true, ColumnSrid: true, LongLatAxis: true, BatchSize: 1);
        ShapefileImport.CreateTable(file, my, options).ShouldBe("CREATE TABLE geo.sites (\n  `NAME` VARCHAR(10),\n  `ID` INT,\n  `shape` GEOMETRY NOT NULL SRID 4326,\n  SPATIAL INDEX (`shape`)\n)");
        ShapefileImport.Inserts(file, my, options, ["NAME", "ID"], skipEmpty: true).ShouldBe(
        [
            "INSERT INTO geo.sites (`NAME`, `ID`, `shape`) VALUES\n('a', 1, ST_GeomFromText('POINT(1 2)', 4326, 'axis-order=long-lat'))",
            "INSERT INTO geo.sites (`NAME`, `ID`, `shape`) VALUES\n('c', 3, ST_GeomFromText('POINT(3 4)', 4326, 'axis-order=long-lat'))",
        ]);

        var plain = new ShapefileImportOptions("geo", "sites", "g", 0, SpatialIndex: false, BatchSize: 10);
        var withoutKey = Shapefile.Read(WriteNamed());
        ShapefileImport.CreateTable(withoutKey, my, plain).ShouldBe("CREATE TABLE geo.sites (\n  `id` INT AUTO_INCREMENT PRIMARY KEY,\n  `NAME` VARCHAR(10),\n  `g` GEOMETRY\n)");
        ShapefileImport.Inserts(file, my, plain, [null, "id"], skipEmpty: false).ShouldBe(
            ["INSERT INTO geo.sites (`id`, `g`) VALUES\n(1, ST_GeomFromText('POINT(1 2)', 0)),\n(2, NULL),\n(3, ST_GeomFromText('POINT(3 4)', 0))"]);
        ShapefileImport.MatchColumns(file, ["id", "name", "shape"], "name").ShouldBe([null, "id"]);
        ShapefileImport.MatchColumns(file, ["Name"], "shape").ShouldBe(["Name", null]);
    }

    private string WriteNamed()
    {
        var path = PathOf("named.shp");
        ShapefileWriter.Write(path, 1, [new("NAME", 'C', 10)], [new(["x"], [[(0, 0)]])]);
        return path;
    }
}
