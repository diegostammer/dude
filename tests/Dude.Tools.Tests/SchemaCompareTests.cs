using Dude.Drivers.MySql;
using Dude.Sdk.Editing;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Grid;
using Dude.Tools.Modeling;
using Dude.Tools.Values;

namespace Dude.Tools.Tests;

public sealed class SchemaCompareTests
{
    private static ModelColumn Column(string name, string type = "INT", bool notNull = false) => new() { Name = name, Type = type, NotNull = notNull };

    private static ModelSchema Source() => new()
    {
        Name = "shop",
        Tables =
        [
            new()
            {
                Name = "customers",
                Columns = [Column("id", notNull: true), Column("name", "VARCHAR(40)", true), new() { Name = "points", Type = "int", Unsigned = true, Default = "0" }],
                Indexes = [new() { Name = "PRIMARY", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] }, new() { Name = "by_name", Columns = [new() { Column = "name", Length = 10, Descending = true }] }],
                ForeignKeys = [new() { Name = "ext", Columns = ["id"], ReferencedSchema = "elsewhere", ReferencedTable = "x", ReferencedColumns = ["id"] }],
            },
            new()
            {
                Name = "orders",
                Columns = [new() { Name = "id", NotNull = true, AutoIncrement = true }, Column("customer_id"), new() { Name = "twice", Type = "INT", Generated = "customer_id * 2" }],
                ForeignKeys = [new() { Name = "orders_customer", Columns = ["customer_id"], ReferencedSchema = "shop", ReferencedTable = "customers", ReferencedColumns = ["id"], OnDelete = "CASCADE", OnUpdate = "RESTRICT" }],
                Inserts = [["1", "NULL", "2"]],
            },
            new() { Name = "fresh", Columns = [Column("id")], Inserts = [["7"]] },
        ],
        Views = [new() { Name = "names", Definition = "select `shop`.`customers`.`name` AS `name` from `shop`.`customers`" }, new() { Name = "changed", Definition = "SELECT 1" }],
        Routines = [new() { Name = "hello", Kind = "procedure", Definition = "BEGIN SELECT 1; END" }, new() { Name = "hello", Kind = "function", Definition = "CREATE FUNCTION `shop`.hello() RETURNS INT RETURN 1" }, new() { Name = "same", Kind = "function", Definition = "RETURN 2" }],
    };

    private static ModelSchema Target() => new()
    {
        Name = "copy",
        Tables =
        [
            new()
            {
                Name = "Customers",
                Columns = [Column("id", notNull: true), Column("name", "varchar(20)"), Column("old")],
                Indexes = [new() { Name = "pk", Kind = IndexKind.Primary, Columns = [new() { Column = "id" }] }],
                ForeignKeys = [new() { Name = "ext", Columns = ["id"], ReferencedSchema = "elsewhere", ReferencedTable = "x", ReferencedColumns = ["id"] }],
            },
            new()
            {
                Name = "orders",
                Columns = [new() { Name = "id", NotNull = true, AutoIncrement = true }, Column("customer_id"), new() { Name = "twice", Type = "INT", Generated = "customer_id * 2" }],
                ForeignKeys = [new() { Name = string.Empty, Columns = ["customer_id"], ReferencedSchema = "copy", ReferencedTable = "customers", ReferencedColumns = ["id"] }],
            },
            new() { Name = "legacy", Columns = [Column("id")] },
        ],
        Views = [new() { Name = "names", Definition = "SELECT  `copy`.`customers`.`name` AS `name` FROM `copy`.`customers`" }, new() { Name = "changed", Definition = "SELECT 2" }, new() { Name = "old_view" }],
        Routines = [new() { Name = "hello", Kind = "procedure", Definition = "BEGIN SELECT 2; END" }, new() { Name = "same", Kind = "FUNCTION", Definition = "return 2" }, new() { Name = "gone", Kind = "procedure" }],
    };

    [Fact]
    [Feature("CMPR-0065")]
    public void Schemas_are_compared_object_by_object_with_what_differs_in_tables()
    {
        var differences = SchemaCompare.Compare(Source(), Target());
        differences.Select(d => $"{d.Change} {d.Kind} {d.Name}").ShouldBe(
        [
            "Changed table customers", "Missing table fresh", "Extra table legacy", "Changed table orders",
            "Changed view changed", "Extra view old_view",
            "Missing function hello",
            "Extra procedure gone", "Changed procedure hello",
        ]);
        differences[0].Details.ShouldBe(
        [
            "+ index by_name: Index (name(10) DESC)",
            "~ column name: VARCHAR(20) NULL → VARCHAR(40) NOT NULL",
            "- column old: INT NULL",
            "+ column points: INT UNSIGNED NULL DEFAULT 0",
        ], ignoreOrder: true);
        differences[3].Details.ShouldBe(["- foreign key customer_id: (customer_id) → customers (id)", "+ foreign key orders_customer: (customer_id) → customers (id) ON DELETE CASCADE ON UPDATE RESTRICT"]);
        SchemaCompare.Compare(Source(), Source()).ShouldBeEmpty();

        var report = SchemaCompare.Report(differences, "Shop: shop", "model: copy");
        report.ShouldStartWith("Schema comparison\nSource: Shop: shop\nTarget: model: copy\nMissing in target: 2, only in target: 3, different: 4\n");
        report.ShouldContain("\nChanged table customers\n  ");
        report.ShouldContain("\nExtra procedure gone\n");
    }

    [Fact]
    [Feature("CMPR-0065")]
    public void Names_of_the_own_schema_are_dropped_from_definitions()
    {
        SchemaCompare.Unqualified("select `shop`.`t`.`a` from `Shop` . `t`, \"shop\".u, shop.v, shopping.w", "shop").ShouldBe("select `t`.`a` from `t`, u, v, shopping.w");
    }

    [Fact]
    [Feature("CMPR-0063", "CMPR-0060")]
    public void The_sync_script_alters_or_recreates_and_drops_extras_when_asked()
    {
        var sql = MySqlModelSql.Instance;
        var my = MySqlDialect.Instance;
        var alter = SchemaCompare.SyncScript(Source(), Target(), sql, my, new SyncOptions());
        alter.ShouldContain("ALTER TABLE `copy`.`Customers`");
        alter.ShouldContain("ADD COLUMN `points`");
        alter.ShouldContain("DROP COLUMN `old`");
        alter.ShouldContain("REFERENCES `copy`.`customers`", Case.Sensitive);
        alter.ShouldNotContain("`shop`");
        alter.ShouldContain("CREATE TABLE IF NOT EXISTS `copy`.`fresh`");
        alter.ShouldContain("VIEW `copy`.`changed`");
        alter.ShouldContain("PROCEDURE");
        alter.ShouldContain("DROP FUNCTION IF EXISTS `copy`.`hello`");
        alter.ShouldContain("CREATE FUNCTION hello()");
        alter.ShouldNotContain("legacy");
        alter.ShouldNotContain("INSERT INTO");
        var more = Source();
        more.Routines.Add(new() { Name = "added", Kind = "procedure", Definition = "BEGIN SELECT 3; END" });
        SchemaCompare.SyncScript(more, Target(), sql, my, new SyncOptions()).ShouldContain("SELECT 3");

        var recreate = SchemaCompare.SyncScript(Source(), Target(), sql, my, new SyncOptions(SyncMode.Recreate, DropExtra: true, CopyData: true));
        recreate.ShouldStartWith("DROP TABLE IF EXISTS `copy`.`legacy`;\n\nDROP VIEW IF EXISTS `copy`.`old_view`;\n\nDROP PROCEDURE IF EXISTS `copy`.`gone`;");
        recreate.ShouldContain("DROP TABLE IF EXISTS `copy`.`customers`;");
        recreate.ShouldNotContain("ALTER TABLE");
        recreate.ShouldContain("INSERT INTO `copy`.`fresh`");
        SchemaCompare.SyncScript(Source(), Source(), sql, my, new SyncOptions(DropExtra: true)).ShouldBeEmpty();
    }

    [Fact]
    [Feature("CMPR-0064")]
    public void Columns_are_mapped_by_name_case_and_spelling_and_differences_become_statements()
    {
        DataCompare.MapColumns(["id", "Full_Name", "city", "note", "zip"], ["PersonId", "fullname", "City", "id", "Note", "note"]).ShouldBe(
            [("id", "id"), ("Full_Name", "fullname"), ("city", "City"), ("note", "note"), ("zip", null)]);

        var my = MySqlDialect.Instance;
        string[] columns = ["id", "name", "city"];
        IReadOnlyList<object?>[] left = [[1, "ada", "london"], [2, "grace", "arlington"], [null, "nobody", null]];
        IReadOnlyList<object?>[] right = [[1, "ada", "paris"], [3, "ken", "x"], [null, "nobody", "y"]];
        var (differences, same) = DataCompare.Compare(columns, left, right, ["id"]);
        same.ShouldBe(0);
        DataCompare.SyncStatements(my, "db.people", columns, ["PersonId", "full name", "City"], ["id"], differences, left, deleteExtra: true).ShouldBe(
        [
            "UPDATE db.people SET City = 'london' WHERE PersonId = 1;",
            "INSERT INTO db.people (PersonId, `full name`, City) VALUES (2, 'grace', 'arlington');",
            "UPDATE db.people SET City = NULL WHERE PersonId IS NULL;",
            "DELETE FROM db.people WHERE PersonId = 3;",
        ]);
        DataCompare.SyncStatements(my, "t", columns, columns, ["id"], differences, left, deleteExtra: false).Count.ShouldBe(3);
    }

    [Fact]
    [Feature("DATA-0051", "GRID-0182", "UIUX-0089")]
    public void Bulk_updates_csv_rows_and_map_addresses_are_written()
    {
        var my = MySqlDialect.Instance;
        TableDataSql.BulkUpdate(new TableRef("db", "t"), "full name", "'x'", "  id > 1 ", my).ShouldBe("UPDATE db.t SET `full name` = 'x' WHERE id > 1");
        TableDataSql.BulkUpdate(new TableRef("db", "t"), "c", "UPPER(c)", " ", my).ShouldBe("UPDATE db.t SET c = UPPER(c)");

        static ColumnInfo Col(int ordinal, string name, bool generated = false) => new() { Ordinal = ordinal, Name = name, TypeName = "text", IsGenerated = generated };
        var buffer = new EditBuffer(new TableRef("db", "t"), [Col(0, "id"), Col(1, "note"), Col(2, "stamp", generated: true)], new RowIdentity(["id"], true));
        buffer.Load([[1, "a", "s"]]);
        var named = buffer.CsvRows("NOTE,other,ID\nhi,x,5\n");
        named.Single().ShouldBe(new Dictionary<int, string?> { [1] = "hi", [0] = "5" });
        var plain = buffer.CsvRows("7;seven;x;extra\n");
        plain.Single().Keys.ShouldBe([0, 1, 2, 3]);
        var added = buffer.AddRows([.. named, .. plain]);
        added.Count.ShouldBe(2);
        buffer.Rows.Count.ShouldBe(3);
        added[1].Values[1].ShouldBe("seven");
        added[1].Values[2].ShouldBeNull("generated columns are left out");
        buffer.Undo();
        buffer.Rows.Count.ShouldBe(1, "one undo takes them all");

        GeoColumns.MapUrl(" ", "POINT(10 20)").ShouldBe("https://www.openstreetmap.org/?mlat=20&mlon=10#map=15/20/10");
        GeoColumns.MapUrl("{LAT},{lon},{zoom}", "POLYGON((0 0, 0 2, 4 2, 4 0, 0 0))").ShouldBe("1,2,15");
        GeoColumns.MapUrl("x", null).ShouldBeNull();
        GeoColumns.MapUrl("x", (IReadOnlyList<Shape>?)[new Shape(ShapeKind.Point, [[]])]).ShouldBeNull();
    }
}
