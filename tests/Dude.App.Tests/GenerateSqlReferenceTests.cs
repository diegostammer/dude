using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>Statements that follow foreign keys (long chains, composite keys, other schemas, self references) and the DDL kinds a server writes.</summary>
public class GenerateSqlReferenceTests
{
    private static DbObject Key(string name, string table, IReadOnlyList<string> columns, string? schema = null, IReadOnlyList<string>? referenced = null) =>
        new(ObjectKind.ForeignKey, name) { Key = new KeyDetails(columns) { ReferencedTable = table, ReferencedSchema = schema, ReferencedColumns = referenced ?? columns } };

    [AvaloniaFact]
    public void References_are_followed_eight_tables_deep_through_composite_keys_and_not_round_in_circles()
    {
        var dialect = Dude.Drivers.PostgreSql.PostgresDriver.Instance.Dialect;
        var db = new DbObject(ObjectKind.Database, "db");
        var s = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var other = db.Add(new DbObject(ObjectKind.Schema, "o"));

        // t0 ← t1 ← … ← t11, each by its "up" column.
        var tables = Enumerable.Range(0, 12).Select(i => s.Add(new DbObject(ObjectKind.Table, "t" + i))).ToList();
        tables[0].Add(new DbObject(ObjectKind.Column, "id"));
        for (var i = 1; i < tables.Count; i++)
        {
            tables[i].Add(Key("fk" + i, "t" + (i - 1), ["up"], referenced: ["id"]));
        }

        // A composite key, a self reference, a key to a table of the same name in another schema, keys without a target.
        tables[0].Add(Key("self", "t0", ["parent"], referenced: ["id"]));
        tables[1].Add(Key("pair", "t0", ["a", "b"], schema: "s", referenced: ["x", "y"]));
        other.Add(new DbObject(ObjectKind.Table, "elsewhere")).Add(Key("far", "t0", ["z"], schema: "o"));
        tables[2].Add(new DbObject(ObjectKind.ForeignKey, "unread"));
        tables[2].Add(new DbObject(ObjectKind.ForeignKey, "dangling") { Key = new KeyDetails(["q"]) });

        var select = SqlGenerator.Statement(GeneratedStatement.SelectWithReferences, tables[0], dialect);
        select.ShouldContain("(a, b) IN (SELECT x, y FROM s.t0 WHERE");
        select.ShouldNotContain("elsewhere");
        select.ShouldNotContain("FROM s.t0\nWHERE parent IN");
        select.ShouldContain("FROM s.t8\n");
        select.ShouldNotContain("FROM s.t9\n", Case.Sensitive, "eight tables deep at most");
    }

    [AvaloniaFact]
    public async Task The_server_written_kinds_and_a_console_to_insert_into()
    {
        using var h = new Harness();
        var dialect = Dude.Drivers.SqlServer.SqlServerDialect.Instance;
        var view = new DbObject(ObjectKind.Database, "db").Add(new DbObject(ObjectKind.Schema, "dbo")).Add(new DbObject(ObjectKind.View, "v"));
        var generator = new GenerateSqlViewModel(new DataSource { Name = "Ms", DriverId = "sqlserver" }, view, dialect, () => Task.FromResult<string?>(null));
        generator.SelectedKind = new StatementChoice(GeneratedStatement.Ddl, SqlServer: true);
        await ExplorerUserExtensions.Until(() => generator.Sql.Length == 0, "no DDL");
        generator.SelectedKind = new StatementChoice(GeneratedStatement.Alter, SqlServer: true);
        await ExplorerUserExtensions.Until(() => generator.Sql.Length == 0, "no ALTER without DDL");
        generator.SelectedKind = new StatementChoice(GeneratedStatement.DropAndCreate, SqlServer: true);
        await ExplorerUserExtensions.Until(() => generator.Sql.StartsWith("DROP VIEW", StringComparison.Ordinal), "the drop");

        generator.ToCurrentConsole();
        generator.Status.ShouldBe(Loc.Instance["Generate.NoConsole"]);
        generator.InsertIntoConsole = (_, _) => false;
        generator.ToCurrentConsole();
        generator.Status.ShouldBe(Loc.Instance["Generate.NoConsole"]);
        generator.InsertIntoConsole = (_, _) => true;
        generator.ToCurrentConsole();
        generator.Status.ShouldBe(Loc.Instance["Generate.Inserted"]);
    }
}
