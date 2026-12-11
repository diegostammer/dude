using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Tools.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A MySQL schema comparison at its edges, on a scripted server: an engine without model SQL, a live side without a data
/// source or whose server refuses, rows copied or a copy that fails, scripts and model files with the schema named, not
/// named or missing, and a SQL Server comparison without a data source.
/// </summary>
public class MySqlCompareEdgeTests
{
    private static DataSource Saved(Harness h, string name) =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = "catalog", Host = "localhost", PasswordSource = PasswordSource.None });

    [AvaloniaFact]
    [Feature("CMPR-0001")]
    public void An_engine_without_model_sql_has_no_comparison()
    {
        var plain = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(plain));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        Should.Throw<ArgumentException>(() => new SchemaCompareViewModel(h.Services, source, "s"));
    }

    [AvaloniaFact]
    [Feature("CMPR-0001", "CMPR-0004")]
    public async Task Live_schemas_are_compared_with_their_rows_and_failures_are_reported()
    {
        var driver = new CatalogDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));

        // No data source of the engine: the live side has none.
        var lone = new SchemaCompareViewModel(h.Services, new DataSource { Name = "Unsaved", DriverId = "catalog", Host = "localhost" }, "shop");
        lone.Left.Source.ShouldBeNull();
        await lone.CompareAsync();
        (lone.Status, lone.StatusIsError).ShouldBe((T("SchemaCompare.NoSource"), true));

        // The same schema on both sides: the same; with a table more on the source, a difference.
        var source = Saved(h, "Shop");
        driver.Tables["t"] = ["id"];
        var compare = new SchemaCompareViewModel(h.Services, source, "shop");
        compare.Right.Schema = "shop";
        await compare.CompareAsync();
        compare.Status.ShouldBe(T("SchemaCompare.Same"), compare.Status);

        // The source's rows copied: a chunk of rows, other events left alone; then a copy the server refuses.
        compare.CopyData = true;
        driver.Rows = sql => sql.StartsWith("SELECT * FROM", StringComparison.Ordinal)
            ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "id", TypeName = "int" }]), new RowsChunk(0, [[1], [null], [DBNull.Value]])]
            : [];
        await compare.CompareAsync();
        compare.StatusIsError.ShouldBeFalse(compare.Status);
        driver.Rows = sql => sql.StartsWith("SELECT * FROM", StringComparison.Ordinal)
            ? [new RequestCompleted(TimeSpan.Zero, new ServerMessage(MessageSeverity.Error, "SELECT denied"), false)]
            : [];
        await compare.CompareAsync();
        (compare.Status, compare.StatusIsError).ShouldBe(("SELECT denied", true));
        driver.Rows = _ => [];
        compare.CopyData = false;

        // A table more on the source.
        compare.Left.Kind = compare.Left.Kinds.Single(k => k.Value == SchemaSideKind.Script);
        compare.Left.File = Path.Combine(h.Root, "more.sql");
        await File.WriteAllTextAsync(compare.Left.File, "CREATE TABLE t (id INT NULL);\nCREATE TABLE u (id INT NULL);", TestContext.Current.CancellationToken);
        compare.Left.Schema = "shop";
        await compare.CompareAsync();
        compare.Status.ShouldBe(Dude.App.Localization.Loc.Instance.Format("SchemaCompare.Found", compare.Differences.Count), compare.Status);

        // A server that refuses the connection.
        driver.Refuses = true;
        await compare.CompareAsync();
        (compare.Status, compare.StatusIsError).ShouldBe(("The server refuses new connections.", true));
    }

    [AvaloniaFact]
    [Feature("CMPR-0001")]
    public async Task Scripts_and_model_files_give_the_schema_named_the_first_or_none()
    {
        var driver = new CatalogDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var compare = new SchemaCompareViewModel(h.Services, Saved(h, "Shop"), "shop");
        var model = new DataModel { Engine = "mysql" };
        model.Schemas.Add(new ModelSchema { Name = "first" });
        model.Schemas.Add(new ModelSchema { Name = "second" });
        var file = Path.Combine(h.Root, "m.dudemodel");
        ModelFile.Save(model, file);
        var empty = Path.Combine(h.Root, "empty.dudemodel");
        ModelFile.Save(new DataModel { Engine = "mysql" }, empty);
        var script = Path.Combine(h.Root, "s.sql");
        await File.WriteAllTextAsync(script, "CREATE TABLE t (id INT NULL);", TestContext.Current.CancellationToken);
        foreach (var side in new[] { compare.Left, compare.Right })
        {
            side.Kind = side.Kinds.Single(k => k.Value == SchemaSideKind.Model);
            side.File = file;
        }

        // Named on one side, not on the other (the first schema).
        compare.Left.Schema = "second";
        compare.Right.Schema = string.Empty;
        await compare.CompareAsync();
        compare.StatusIsError.ShouldBeFalse(compare.Status);
        compare.Report.ShouldContain("second");
        compare.Report.ShouldContain("first");

        // A script read without a schema name; a model file without schemas.
        compare.Left.Kind = compare.Left.Kinds.Single(k => k.Value == SchemaSideKind.Script);
        compare.Left.File = script;
        compare.Left.Schema = " ";
        compare.Right.File = empty;
        await compare.CompareAsync();
        (compare.Status, compare.StatusIsError).ShouldBe((Dude.App.Localization.Loc.Instance.Format("SchemaCompare.NoSchema", "empty.dudemodel"), true));
    }

    [AvaloniaFact]
    [Feature("CMPR-0001")]
    public async Task A_sql_server_comparison_without_a_data_source_says_so()
    {
        using var h = new Harness();
        var compare = SchemaCompareViewModel.ForSqlServer(h.Services);
        compare.Left.Kinds.Select(k => k.Value).ShouldContain(SchemaSideKind.Dacpac);
        await compare.CompareAsync();
        await Until(() => !compare.IsBusy, "the comparison");
        (compare.Status, compare.StatusIsError).ShouldBe((T("SchemaCompare.NoSource"), true));
    }
}
