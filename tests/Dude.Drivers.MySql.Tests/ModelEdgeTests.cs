using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Truncated and unusual input for the script reader, and the rarer paths of the SQL writers and the designer.</summary>
public sealed class ModelEdgeTests
{
    private static MySqlModelSql Sql => MySqlModelSql.Instance;

    private static MySqlDesigner D => MySqlDesigner.Instance;

    [Fact]
    [Feature("MODL-0059")]
    public void The_statement_splitter_survives_unfinished_quotes_comments_and_delimiters()
    {
        MySqlModelSql.Statements("SELECT 1;\nDELIMITER $$").ShouldBe(["SELECT 1"]);
        MySqlModelSql.Statements("SELECT `a\\`;").ShouldBe(["SELECT `a\\`"]);
        MySqlModelSql.Statements("SELECT 'it\\'s';SELECT 'open").ShouldBe(["SELECT 'it\\'s'", "SELECT 'open"]);
        MySqlModelSql.Statements("SELECT 1 -- the end").ShouldBe(["SELECT 1"]);
        MySqlModelSql.Statements("SELECT 1 /*").ShouldBe(["SELECT 1"]);
        MySqlModelSql.Statements("SELECT 1 /* open").ShouldBe(["SELECT 1"]);
        MySqlModelSql.Statements("SELECT 1 /*!40101").ShouldBe(["SELECT 1"]);
        MySqlModelSql.Statements("SELECT /* c */ 1").ShouldBe(["SELECT  1"]);
    }

    [Fact]
    [Feature("MODL-0059")]
    public void Reading_tolerates_unfinished_and_unusual_definitions()
    {
        static DataModel Read(string script) => Sql.ImportScript(script, "db");
        Read("CREATE TABLE t (a INT DEFAULT (1").Schemas[0].Tables[0].Columns.Single().Default.ShouldBe("(1)");
        Read("CREATE TABLE t (a INT").Schemas[0].Tables[0].Columns.Single().Name.ShouldBe("a");
        Read("CREATE TABLE t (a INT, FOREIGN KEY (a").Schemas[0].Tables[0].ForeignKeys.Single().Columns.ShouldBe(["a"]);
        Read("CREATE TABLE t (a INT, FOREIGN KEY (a))").Schemas[0].Tables[0].ForeignKeys.Single().ReferencedTable.ShouldBeEmpty();
        Read("CREATE TABLE t (a INT, INDEX ())").Schemas[0].Tables[0].Indexes.Single().Name.ShouldBe("index");
        Read("CREATE TABLE t (a INT, INDEX i (a").Schemas[0].Tables[0].Indexes.Single().Columns.Single().Column.ShouldBe("a");
        var columns = Read("CREATE TABLE t (a CHAR(1) CHARACTER SET latin1, b CHAR(1) CHARSET utf8mb4, c INT NOT NULL (9))").Schemas[0].Tables[0].Columns;
        columns.Select(c => c.Charset).ShouldBe(["latin1", "utf8mb4", null]);
        Read("CREATE TABLE t (a INT) PARTITION BY HASH PARTITIONS 2").Schemas[0].Tables[0].Partitioning!.ShouldSatisfyAllConditions(p => p.Method.ShouldBe("HASH"), p => p.Count.ShouldBe(2));
        Read("CREATE TABLE t (a INT) PARTITION BY RANGE (a) (PARTITION p0 VALUES LESS THAN (1)").Schemas[0].Tables[0].Partitioning!.Partitions.Single().Name.ShouldBe("p0");
        Read("CREATE TABLE t (a INT) PARTITION BY RANGE (a) (PARTITION p0 COMMENT 'x'").Schemas[0].Tables[0].Partitioning!.Partitions.Single().Comment.ShouldBe("x");
        Read("CREATE USER 'a'@'h', 'b'@ 'k', c@localhost, 'd'@localhost").Users.Select(u => $"{u.Name}@{u.Host}").ShouldBe(["a@h", "b@k", "c@localhost", "d@localhost"]);
        Read("CREATE TABLE t (a INT DEFAULT ())").Schemas[0].Tables[0].Columns.Single().Default.ShouldBe("()");
        Read("CREATE TABLE t (a INT); INSERT INTO t VALUES (1, (2").Schemas[0].Tables[0].Inserts.Single().ShouldBe(["1", "(2"]);
        Read("CREATE TABLE t (a INT); INSERT INTO t VALUES (1").Schemas[0].Tables[0].Inserts.Single().ShouldBe(["1"]);
        Read("CREATE VIEW v AS").Schemas[0].Views.Single().Definition.ShouldBeEmpty();
        Read("CREATE TABLE t (a INT); CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW").Schemas[0].Tables[0].Triggers.Single().Body.ShouldBeEmpty();
        MySqlDesigner.Reformat("select `db`.'x'", "db").ShouldBe("SELECT db.'x'");
        MySqlDesigner.Reformat("select plain, abs(1)", null).ShouldBe("SELECT plain, ABS(1)");
    }

    [Fact]
    [Feature("MODL-0061", "DSGN-0071")]
    public void Writers_cover_virtual_columns_spatial_indexes_remote_keys_empty_options_and_partition_changes()
    {
        var target = new Version(8, 0);
        MySqlModelSql.ColumnSql(null, new ModelColumn { Name = "v", Type = "INT", Generated = "1" }, target).ShouldBe("`v` INT GENERATED ALWAYS AS (1) VIRTUAL NULL");
        MySqlModelSql.IndexSql(new ModelIndex { Name = "g", Kind = IndexKind.Spatial, Columns = [new() { Column = "p" }] }, target).ShouldBe("SPATIAL INDEX `g` (`p`)");
        MySqlModelSql.ForeignKeySql("s", new ModelForeignKey { Name = "k", Columns = ["a"], ReferencedSchema = "o", ReferencedTable = "t", ReferencedColumns = ["b"] })
            .ShouldBe("CONSTRAINT `k` FOREIGN KEY (`a`) REFERENCES `o`.`t` (`b`)");
        MySqlModelSql.CreateView("s", new ModelView { Name = "v", Definition = "SELECT 1;", CheckOption = string.Empty }).ShouldEndWith("AS\nSELECT 1");
        MySqlModelSql.CreateView("s", new ModelView { Name = "v", Definition = "SELECT 1" }).ShouldEndWith("AS\nSELECT 1");

        var before = new ModelTable { Name = "t", Columns = [new() { Name = "a", Type = "INT" }] };
        var partitioned = ModelCopy(before);
        partitioned.Partitioning = new ModelPartitioning { Method = "HASH", Expression = "a", Count = 2 };
        Sql.AlterScript("s", before, partitioned, new AlterOptions()).ShouldBe("ALTER TABLE `s`.`t`\n  PARTITION BY HASH (a) PARTITIONS 2;");
        Sql.AlterScript("s", partitioned, ModelCopy(partitioned), new AlterOptions()).ShouldBeEmpty();
        Sql.AlterScript("s", partitioned, ModelCopy(before), new AlterOptions()).ShouldBe("ALTER TABLE `s`.`t`\n  REMOVE PARTITIONING;");
    }

    private static ModelTable ModelCopy(ModelTable table) => new()
    {
        Name = table.Name,
        Columns = [.. table.Columns.Select(c => new ModelColumn { Name = c.Name, Type = c.Type, OldName = c.Name })],
        Partitioning = table.Partitioning is { } p ? new ModelPartitioning { Method = p.Method, Expression = p.Expression, Count = p.Count } : null,
    };

    [Fact]
    [Feature("DSGN-0090", "DSGN-0073")]
    public void The_designer_handles_unusual_metadata()
    {
        var schema = new DbObject(ObjectKind.Schema, "s");
        D.NewForm(MySqlDesigner.Index, schema).Values()["indexColumns"].ShouldBeEmpty();
        D.EditForm(new DbObject(ObjectKind.Function, "f")).ShouldBeNull();
        D.EditForm(new DbObject(ObjectKind.Index, "i")).ShouldBeNull();
        var editable = Enum.GetValues<ObjectKind>().Where(k => D.EditForm(new DbObject(k, "x") { Subtype = "event" }) is not null).ToList();
        editable.ShouldBe([ObjectKind.Schema, ObjectKind.Table, ObjectKind.View, ObjectKind.Trigger, ObjectKind.Job], ignoreOrder: true);
        var odd = schema.Add(new DbObject(ObjectKind.View, "v"));
        odd.Properties["security"] = "SOMEONE";
        var security = D.EditForm(odd)!.Fields.Single(f => f.Id == "security");
        security.Choices![0].ShouldBe("SOMEONE");
        MySqlDesigner.Reformat(
            "select concat(`a`) from (`t` right join `u` on(1)) inner join `v` cross join `w` where 1 group by `a` having 1 order by `a` limit 1 union select 1 union all select 2",
            null).ShouldBe(
            "SELECT CONCAT(a)\nFROM (t\nRIGHT JOIN u ON (1))\nINNER JOIN v\nCROSS JOIN w\nWHERE 1\nGROUP BY a\nHAVING 1\nORDER BY a\nLIMIT 1\nUNION SELECT 1\nUNION ALL SELECT 2");
        var lonelyTable = new DbObject(ObjectKind.Table, "t");
        D.Actions(lonelyTable.Add(new DbObject(ObjectKind.Index, "i"))).Single().Sql.ShouldBe("DROP INDEX `i` ON ``.`t`;");
        D.Templates(new DbObject(ObjectKind.Database, "def")).First(t => t.Id == "view").Sql.ShouldContain("database_name.table_name");
    }
}
