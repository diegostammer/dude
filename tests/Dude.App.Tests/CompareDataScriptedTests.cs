using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// Comparing the data of two tables on scripted servers: a key the server cannot tell (no catalog, a table named without
/// its schema, a table it does not have, a primary key without columns), a key typed that the tables do not share, and a
/// row whose key is NULL.
/// </summary>
public class CompareDataScriptedTests
{
    private static readonly ColumnInfo[] Columns = [new() { Ordinal = 0, Name = "id", TypeName = "int" }, new() { Ordinal = 1, Name = "v", TypeName = "text" }];

    // The right table is "b" (the only name with a b in "SELECT * FROM …"); everything else reads the left one.
    private static IReadOnlyList<ExecutionEvent> Rows(string sql) => !sql.Contains('b', StringComparison.Ordinal)
        ? [new ResultSetStarted(0, Columns), new RowsChunk(0, [[1, "x"], [null, "y"]])]
        : [new ResultSetStarted(0, Columns), new RowsChunk(0, [[1, "z"]])];

    private static DbObject Catalog(DbObject? primaryKey)
    {
        var database = new DbObject(ObjectKind.Database, "db");
        var table = database.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "a"));
        if (primaryKey is not null)
        {
            table.Add(primaryKey);
        }

        return database;
    }

    [AvaloniaFact]
    [Feature("GRID-0075")]
    public async Task Keys_the_server_cannot_tell_or_the_tables_do_not_share_stop_the_comparison()
    {
        var plain = new ScriptedDriver { Results = Rows };
        var catalog = new CatalogDriver("catalogdata") { Dialect = new SqlDialect { Name = "plain" }, Rows = Rows };
        using var h = new Harness(s =>
        {
            s.Drivers.Register(plain);
            s.Drivers.Register(catalog);
        });
        var scripted = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var inspected = h.Services.DataSources.Save(new DataSource { Name = "Inspected", DriverId = "catalogdata", Host = "localhost", PasswordSource = PasswordSource.None });

        // No catalog to read the key from; a table named without its schema; a table the catalog does not have; a primary
        // key without columns: no key, the comparison stops.
        foreach (var (source, left, primaryKey) in new (DataSource, TableRef, DbObject?)[]
        {
            (scripted, new TableRef("s", "a"), null),
            (inspected, new TableRef(null, "a"), null),
            (inspected, new TableRef("s", "gone"), null),
            (inspected, new TableRef("s", "a"), null),
            (inspected, new TableRef("s", "a"), new DbObject(ObjectKind.PrimaryKey, "pk")),
        })
        {
            catalog.Catalog = () => Catalog(primaryKey);
            var compare = new CompareDataViewModel(h.Services, source, left, new TableRef("s", "b"));
            await compare.CompareAsync();
            (compare.Summary, compare.SummaryIsError).ShouldBe((T("Compare.NoKey"), true), $"{source.Name} {left}");
        }

        // A key typed that only one table has.
        catalog.Catalog = () => Catalog(new DbObject(ObjectKind.PrimaryKey, "pk") { Key = new KeyDetails(["id"]) });
        var typed = new CompareDataViewModel(h.Services, inspected, new TableRef("s", "a"), new TableRef("s", "b")) { KeyColumns = "nope" };
        await typed.CompareAsync();
        (typed.Summary, typed.SummaryIsError).ShouldBe((T("Compare.NoKey"), true));

        // The primary key read, though the plain dialect quotes the names ("s"."a"): the row whose key is NULL is only on the left.
        var found = new CompareDataViewModel(h.Services, inspected, new TableRef("s", "a"), new TableRef("s", "b"));
        await found.CompareAsync();
        found.SummaryIsError.ShouldBeFalse(found.Summary);
        found.KeyColumns.ShouldBe("id");
        found.Differences.ShouldContain(d => d.Key == "NULL");
    }

    private static string T(string key) => Dude.App.Localization.Loc.Instance[key];
}
