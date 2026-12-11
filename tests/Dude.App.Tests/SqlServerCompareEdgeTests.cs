using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server schema comparison between project files, without a server: a side without its data source, a database
/// that cannot be reached, a project that does not build, the script named after the target project, updates applied with or without a listener, a saved
/// comparison of a .dacpac read back, and DacFx declined.
/// </summary>
public class SqlServerCompareEdgeTests
{
    private static SqlProject Project(string root, string name, params (string File, string Sql)[] files)
    {
        var project = SqlProject.Create(Path.Combine(root, name), name, SqlPlatform.ForMajorVersion(16));
        project.Save();
        foreach (var (file, sql) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(project.PathOf(file))!);
            File.WriteAllText(project.PathOf(file), sql);
        }

        return project;
    }

    private static async Task Idle(SchemaCompareViewModel compare) => await Until(() => !compare.IsBusy, "the comparison");

    private static void Sides(SchemaCompareViewModel compare, SqlProject left, SqlProject right)
    {
        compare.Left.Kind = compare.Left.Kinds.First(k => k.Value == SchemaSideKind.Project);
        compare.Left.File = left.FilePath;
        compare.Right.Kind = compare.Right.Kinds.First(k => k.Value == SchemaSideKind.Project);
        compare.Right.File = right.FilePath;
        compare.Right.Schema = string.Empty;
    }

    [AvaloniaFact]
    [Feature("CMPR-0001", "CMPR-0004")]
    public async Task Projects_are_compared_scripted_and_updated_without_a_server()
    {
        using var h = new Harness();
        var shop = Project(h.Root, "Shop", ("Tables/Orders.sql", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY, Note NVARCHAR(20) NULL);"));
        var copy = Project(h.Root, "Copy");

        // A live side without a data source stops the comparison.
        var compare = SchemaCompareViewModel.ForSqlServer(h.Services);
        compare.Left.Source.ShouldBeNull("there is no SQL Server data source");
        await compare.CompareAsync();
        await Idle(compare);
        (compare.Status, compare.StatusIsError).ShouldBe((T("SchemaCompare.NoSource"), true));

        // A project file that is not there is reported.
        Sides(compare, shop, copy);
        compare.Left.File = Path.Combine(h.Root, "Missing", "Missing.sqlproj");
        await compare.CompareAsync();
        await Idle(compare);
        compare.StatusIsError.ShouldBeTrue();

        // Project to project: the script is named after the target project; the update writes its files.
        Sides(compare, shop, copy);
        await compare.CompareAsync();
        await Idle(compare);
        compare.StatusIsError.ShouldBeFalse(compare.Status);
        compare.SqlDifferences.ShouldNotBeEmpty();
        await compare.GenerateSqlScriptAsync();
        await Idle(compare);
        compare.StatusIsError.ShouldBeFalse(compare.Status);
        compare.Script.ShouldContain("Copy");
        compare.Status.ShouldBe(T("SqlCmp.Scripted"));
        await compare.ApplyAsync();
        await Idle(compare);
        compare.Status.ShouldBe(T("SqlCmp.Applied"), compare.Status);
        Directory.EnumerateFiles(copy.Folder, "*.sql", SearchOption.AllDirectories).ShouldNotBeEmpty();

        // Again with a listener for the changed project.
        File.WriteAllText(shop.PathOf("Tables/Lines.sql"), "CREATE TABLE dbo.Lines (Id INT NOT NULL PRIMARY KEY);");
        var changed = new List<string>();
        compare.ProjectChanged = changed.Add;
        await compare.CompareAsync();
        await Idle(compare);
        await compare.ApplyAsync();
        await Idle(compare);
        changed.ShouldBe([copy.FilePath]);
    }

    [AvaloniaFact]
    [Feature("CMPR-0001")]
    public async Task A_database_that_cannot_be_reached_is_reported_and_leaves_no_differences()
    {
        using var h = new Harness();
        var u = new User(h);
        var gone = h.Services.DataSources.Save(new Core.Connections.DataSource
        {
            Name = "Gone",
            DriverId = SqlServerTools.DriverId,
            Host = "127.0.0.1",
            Port = 1,
            User = "sa",
            PasswordSource = Core.Connections.PasswordSource.None,
            Properties = new Dictionary<string, string> { ["Connect Timeout"] = "1" },
        });
        var shop = Project(h.Root, "Shop", ("Tables/Orders.sql", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY);"));
        var compare = h.ViewModel.OpenSqlCompare();
        compare.Left.Kind = compare.Left.Kinds.First(k => k.Value == SchemaSideKind.Project);
        compare.Left.File = shop.FilePath;
        compare.Right.Kind = compare.Right.Kinds.First(k => k.Value == SchemaSideKind.Live);
        compare.Right.Source = gone;
        compare.Right.Schema = "shop";
        u.Click(u.Find<Avalonia.Controls.Button>(T("SchemaCompare.Run")));
        await Idle(compare);
        compare.StatusIsError.ShouldBeTrue(compare.Status);
        compare.SqlDifferences.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("CMPR-0088")]
    public async Task A_saved_comparison_of_a_dacpac_reads_back_and_a_declined_licence_runs_nothing()
    {
        using var h = new Harness();
        var shop = Project(h.Root, "Shop", ("Tables/Orders.sql", "CREATE TABLE dbo.Orders (Id INT NOT NULL PRIMARY KEY);"));
        var compare = SchemaCompareViewModel.ForSqlServer(h.Services, shop);
        var dacpac = (await SqlProjectBuilder.BuildAsync(shop, new DacFxLibrary(Path.Combine(h.Root, "vendor")), TestContext.Current.CancellationToken)).Dacpac.ShouldNotBeNull();
        compare.Right.Kind = compare.Right.Kinds.First(k => k.Value == SchemaSideKind.Dacpac);
        compare.Right.File = dacpac;
        var scmp = Path.Combine(h.Root, "saved" + SqlSchemaComparison.Extension);
        compare.SaveFile = (_, _) => Task.FromResult<string?>(scmp);
        await compare.SaveComparisonAsync();
        await Idle(compare);
        File.Exists(scmp).ShouldBeTrue(compare.Status);
        var reopened = SchemaCompareViewModel.ForSqlServer(h.Services, scmp: scmp);
        reopened.Right.Kind.Value.ShouldBe(SchemaSideKind.Dacpac);
        reopened.Right.File.ShouldBe(dacpac);
        reopened.Left.Kind.Value.ShouldBe(SchemaSideKind.Project);

        // DacFx not installed and its licence declined: nothing runs.
        var kept = SqlServerTools.Library;
        try
        {
            SqlServerTools.Library = new DacFxLibrary(Path.Combine(h.Root, "no-dacfx"), useBundled: false);
            h.Services.ConfirmAction = null;
            await reopened.CompareAsync();
            await Idle(reopened);
            (reopened.Status, reopened.StatusIsError).ShouldBe((T("SqlTools.Declined"), true));
        }
        finally
        {
            SqlServerTools.Library = kept;
        }
    }
}
