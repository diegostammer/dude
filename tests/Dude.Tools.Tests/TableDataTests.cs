using System.Text;
using Dude.Drivers.MySql;
using Dude.Drivers.PostgreSql;
using Dude.Sdk.Sessions;
using Dude.Tools.Export;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

/// <summary>Table data written as DUDE's own file or as INSERT statements, and read back by the import.</summary>
public sealed class TableDataTests
{
    private static readonly ColumnInfo[] Columns =
    [
        new() { Ordinal = 0, Name = "id", TypeName = "bigint" },
        new() { Ordinal = 1, Name = "name", TypeName = "text" },
        new() { Ordinal = 2, Name = "price", TypeName = "numeric" },
        new() { Ordinal = 3, Name = "ok", TypeName = "bool" },
        new() { Ordinal = 4, Name = "data", TypeName = "bytea" },
        new() { Ordinal = 5, Name = "when", TypeName = "timestamp" },
    ];

    private static readonly object?[][] Rows =
    [
        [1L, "Ann \"the\" 'first'\nline", 9.5m, true, new byte[] { 0, 1, 255 }, new DateTime(2026, 1, 2, 10, 30, 0)],
        [2, null, null, false, null, new DateTime(2026, 1, 2)],
    ];

    [Fact]
    [Feature("IOEX-0007")]
    public async Task Dude_table_data_round_trips_typed_values()
    {
        ExportSettings.Extension(ExportFormat.Dude).ShouldBe(".dudedata");
        var text = await RowExporter.ToTextAsync(Columns, Rows, new ExportOptions { Format = ExportFormat.Dude });
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[0].ShouldBe("{\"format\":\"dude-table-data\",\"version\":1,\"columns\":[{\"name\":\"id\",\"type\":\"bigint\"},{\"name\":\"name\",\"type\":\"text\"},{\"name\":\"price\",\"type\":\"numeric\"},{\"name\":\"ok\",\"type\":\"bool\"},{\"name\":\"data\",\"type\":\"bytea\"},{\"name\":\"when\",\"type\":\"timestamp\"}]}");
        lines[1].ShouldBe("[1,\"Ann \\\"the\\\" 'first'\\nline\",9.5,true,{\"base64\":\"AAH/\"},\"2026-01-02 10:30:00\"]");
        lines[2].ShouldBe("[2,null,null,false,null,\"2026-01-02\"]");

        var back = TableDataFile.Read(text);
        back.Columns.ShouldBe(["id", "name", "price", "ok", "data", "when"]);
        back.Rows[0].ShouldBe([1L, "Ann \"the\" 'first'\nline", 9.5m, true, new byte[] { 0, 1, 255 }, "2026-01-02 10:30:00"]);
        back.Rows[1].ShouldBe([2L, null, null, false, null, "2026-01-02"]);

        var some = await RowExporter.ToTextAsync(Columns, Rows, new ExportOptions { Format = ExportFormat.Dude, Columns = [1], MaxRows = 1 });
        TableDataFile.Read(some).Rows.Single().ShouldBe(["Ann \"the\" 'first'\nline"]);
    }

    [Fact]
    [Feature("IOEX-0007")]
    public async Task Dude_table_data_keeps_every_kind_of_value()
    {
        var odd = new[] { new ColumnInfo { Ordinal = 0, Name = "v", TypeName = "any" } };
        object?[][] values =
        [
            [DBNull.Value], [1.25d], [double.NaN], [2.5f], [float.PositiveInfinity], [(byte)3], [(short)-4], [5u], [ulong.MaxValue],
            [new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(-3))], [Guid.Empty], [new object()],
        ];
        var text = await RowExporter.ToTextAsync(odd, values, new ExportOptions { Format = ExportFormat.Dude });
        TableDataFile.Read(text).Rows.Select(r => r[0]).ShouldBe(
        [
            null, 1.25m, "NaN", 2.5m, "Infinity", 3L, -4L, 5L, 18446744073709551615m,
            "2026-03-04 05:06:07-03:00", "00000000-0000-0000-0000-000000000000", "System.Object",
        ]);
        TableDataFile.Read("{\"format\":\"dude-table-data\",\"columns\":[{\"name\":\"v\"}]}\n[1e400]\n[[1]]\n[{\"other\":1}]\n").Rows.Select(r => r[0]).ShouldBe(
            [double.PositiveInfinity, "[1]", "{\"other\":1}"]);
    }

    [Fact]
    [Feature("IOEX-0007")]
    public void Dude_table_data_refuses_what_it_cannot_read()
    {
        Should.Throw<ArgumentNullException>(() => TableDataFile.Read(null!));
        Should.Throw<FormatException>(() => TableDataFile.Read(" \n ")).Message.ShouldContain("empty");
        Should.Throw<FormatException>(() => TableDataFile.Read("[1]")).Message.ShouldContain("not DUDE table data");
        Should.Throw<FormatException>(() => TableDataFile.Read("{\"x\":1}")).Message.ShouldContain("not DUDE table data");
        Should.Throw<FormatException>(() => TableDataFile.Read("{\"format\":\"other\"}")).Message.ShouldContain("not DUDE table data");
        Should.Throw<FormatException>(() => TableDataFile.Read("{\"format\":\"dude-table-data\",\"version\":2,\"columns\":[]}")).Message.ShouldContain("newer");
        Should.Throw<FormatException>(() => TableDataFile.Read("{\"format\":\"dude-table-data\",\"version\":1,\"columns\":[{\"name\":\"a\"}]}\n[1,2]")).Message.ShouldContain("Row 1 has 2 values for 1 columns");
    }

    [Fact]
    [Feature("IOEX-0007")]
    public async Task Insert_files_written_by_the_export_read_back_in_both_dialects()
    {
        foreach (var (dialect, escapes) in new[] { (MySqlDialect.Instance as Dude.Sdk.Dialects.SqlDialect, true), (PostgresDialect.Instance, false) })
        {
            var text = await RowExporter.ToTextAsync(Columns, Rows, new ExportOptions { Format = ExportFormat.SqlInsert, TableName = "shop.items", RowsPerInsert = 1 }, dialect);
            var back = SqlInsertReader.Read(text, escapes);
            back.Columns.ShouldBe(["id", "name", "price", "ok", "data", "when"]);
            back.Rows[0].ShouldBe([1L, "Ann \"the\" 'first'\nline", 9.5m, true, new byte[] { 0, 1, 255 }, "2026-01-02 10:30:00"], dialect.GetType().Name);
            back.Rows[1].ShouldBe([2L, null, null, false, null, "2026-01-02"]);
        }
    }

    [Fact]
    [Feature("IOEX-0007")]
    public void Insert_files_from_dumps_skip_other_statements_and_keep_expressions()
    {
        var dump = new StringBuilder()
            .Append("-- a dump\n# mysql comment\n/* block */ SET NAMES utf8mb4;\nLOCK TABLES `t` WRITE, \"x;y\" READ;\nCREATE TABLE t (a INT, b TEXT);\n")
            .Append("INSERT IGNORE INTO `shop`.`t` (`a`, \"b\", [c], d$1) VALUES (1, 'it\\'s', N'n', -2.5e3), (+3, E'e', 0xCAFE, X'00');\n")
            .Append("REPLACE LOW_PRIORITY INTO t VALUES (NOW(), CAST('1' AS INT), 'x'::text, 12abc);\n")
            .Append("INSERT INTO t (a,b,c,d) VALUES ('a''b' , 'tab\\tnl\\nnul\\0bs\\bz\\Zcr\\rq\\q', 'x'::text, 'y')\n")
            .Append("-- trailing comment without newline")
            .ToString();
        var data = SqlInsertReader.Read(dump, backslashEscapes: true);
        data.Columns.ShouldBe(["a", "b", "c", "d$1"]);
        data.Rows[0].ShouldBe([1L, "it's", "n", -2500m]);
        data.Rows[1].ShouldBe([3L, "e", new byte[] { 0xCA, 0xFE }, new byte[] { 0 }]);
        data.Rows[2].ShouldBe(["NOW()", "CAST('1' AS INT)", "x", "12abc"]);
        data.Rows[3].ShouldBe(["a'b", "tab\tnl\nnul\0bs\bz\u001acr\rqq", "x", "y"]);

        SqlInsertReader.Read("insert into t values (1, 'a\\b', '\\xff'::bytea, '\\xzz'::bytea, '\\xabc'::BYTEA, 'plain'::bytea);", backslashEscapes: false).ShouldSatisfyAllConditions(
            d => d.Columns.ShouldBe(["column1", "column2", "column3", "column4", "column5", "column6"]),
            d => d.Rows.Single().ShouldBe([1L, "a\\b", new byte[] { 0xff }, "\\xzz", "\\xabc", "plain"]));
        SqlInsertReader.Read("INSERT INTO t VALUES (1e999, 79228162514264337593543950336.5, .5, 1E+3, 1-2, - 1, n'x', e'y', EXP(1), x'ff', xy)", false).Rows.Single().ShouldBe(
            [double.PositiveInfinity, 7.922816251426434E+28, 0.5m, 1000m, "1-2", "- 1", "x", "y", "EXP(1)", new byte[] { 0xff }, "xy"]);
        Should.Throw<FormatException>(() => SqlInsertReader.Read("/* unterminated", false)).Message.ShouldContain("no INSERT statements");
    }

    [Fact]
    [Feature("IOEX-0007")]
    public void Insert_files_that_are_not_valid_say_where()
    {
        Should.Throw<ArgumentNullException>(() => SqlInsertReader.Read(null!, true));
        Should.Throw<FormatException>(() => SqlInsertReader.Read("SELECT 1;", true)).Message.ShouldContain("no INSERT statements");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("SET x = 'a;b'", true)).Message.ShouldContain("no INSERT statements");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT", true)).Message.ShouldContain("Expected INTO");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t", true)).Message.ShouldContain("Expected VALUES");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t VALUES (1", true)).Message.ShouldContain("Expected ')'");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t VALUES (N", true)).Message.ShouldContain("Expected ')'");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT t VALUES (1)", true)).Message.ShouldContain("Expected INTO");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t SELECT 1", true)).Message.ShouldContain("Expected VALUES");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO (a) VALUES (1)", true)).Message.ShouldContain("Expected a name");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t (a VALUES (1)", true)).Message.ShouldContain("Expected ')'");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t VALUES 1", true)).Message.ShouldContain("Expected '('");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t (a) VALUES (1, 2)", true)).Message.ShouldContain("Row 1 has 2 values for 1 columns");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t VALUES ('open", true)).Message.ShouldContain("no end");
        Should.Throw<FormatException>(() => SqlInsertReader.Read("INSERT INTO t VALUES ('a\\", true)).Message.ShouldContain("no end");
    }
}
