using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;

namespace Dude.App.Tests;

/// <summary>
/// What the main window gives its tabs: SQL Server tools, plans, scripting and comparisons save and open files through
/// the platform's chooser when there is one and get nothing without it; tabs they open are wired by their kind; a data
/// file dropped where no import opens is ignored.
/// </summary>
public class ShellWiringMoreTests
{
    private const string Showplan = """<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>""";

    private static DataSource SqlServer(Harness h) => h.Services.DataSources.Save(new DataSource
    {
        Name = "Ms",
        DriverId = "sqlserver",
        Host = "127.0.0.1",
        Port = 1,
        Database = "db",
        PasswordSource = PasswordSource.None,
    });

    private static FakeFileDialogs Dialogs(Harness h, string? saveAs = null, IReadOnlyList<string>? files = null, string? folder = null)
    {
        var dialogs = new FakeFileDialogs();
        dialogs.SaveAs.Enqueue(saveAs);
        dialogs.Files.Enqueue(files ?? []);
        dialogs.Folders.Enqueue(folder);
        h.ViewModel.FileDialogs = dialogs;
        return dialogs;
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Sql_server_tools_and_plans_choose_files_through_the_chooser_and_their_tabs_are_wired_by_kind()
    {
        using var h = new Harness();
        var source = SqlServer(h);
        var tool = h.ViewModel.WireSqlServer(new TSqltViewModel(h.Services, source));

        // Without a chooser: nothing saved or picked.
        h.ViewModel.FileDialogs = null;
        (await tool.SaveFile!("Save", "a.txt")).ShouldBeNull();
        (await tool.PickFiles!("Open", false)).ShouldBeEmpty();

        // With one: its answers.
        Dialogs(h, saveAs: "/tmp/a.txt", files: ["/tmp/b.sql"]);
        (await tool.SaveFile!("Save", "a.txt")).ShouldBe("/tmp/a.txt");
        (await tool.PickFiles!("Open", false)).ShouldBe(["/tmp/b.sql"]);

        // Tabs a tool opens: a plan gets the file choosers, another tool the window's wiring, any other tab opens as it is.
        var plan = new SqlPlanViewModel("plan", Showplan);
        tool.OpenDocument!(plan);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(plan);
        h.ViewModel.FileDialogs = null;
        (await plan.SaveFile!("Save", "p.sqlplan")).ShouldBeNull();
        (await plan.PickFiles!("Open", true)).ShouldBeEmpty();
        Dialogs(h, saveAs: "/tmp/p.sqlplan", files: ["/tmp/q.sqlplan"]);
        (await plan.SaveFile!("Save", "p.sqlplan")).ShouldBe("/tmp/p.sqlplan");
        (await plan.PickFiles!("Open", true)).ShouldBe(["/tmp/q.sqlplan"]);
        var other = new TSqltViewModel(h.Services, source);
        tool.OpenDocument!(other);
        other.SaveFile.ShouldNotBeNull();
        var file = new FileDocumentViewModel("f", null);
        tool.OpenDocument!(file);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(file);

        // Insights open the backup tab of the database chosen, or of none.
        var insights = (InsightsViewModel)h.ViewModel.SqlServerDocument(InsightsViewModel.KindName, source)!;
        insights.OpenAdmin!("backup", null);
        insights.OpenAdmin!("backup", "db");
        h.ViewModel.Factory.OpenDocuments.OfType<MsBackupViewModel>().ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task A_sql_server_comparison_and_imports_choose_files_through_the_chooser_when_there_is_one()
    {
        using var h = new Harness();
        var compare = h.ViewModel.OpenSqlCompare();
        h.ViewModel.FileDialogs = null;
        (await compare.SaveFile!("Save", "c.scmp")).ShouldBeNull();
        Dialogs(h, saveAs: "/tmp/c.scmp");
        (await compare.SaveFile!("Save", "c.scmp")).ShouldBe("/tmp/c.scmp");

        // The import wizard's file: nothing without a chooser; a file to read or to write with one.
        var source = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var import = h.ViewModel.OpenImport(source, "public", "t");
        h.ViewModel.FileDialogs = null;
        (await import.PickFile!(new FileChoice("Open", false, string.Empty, ["*.csv"]))).ShouldBeNull();
        Dialogs(h, files: ["/tmp/rows.csv"]);
        (await import.PickFile!(new FileChoice("Open", false, string.Empty, ["*.csv"]))).ShouldBe("/tmp/rows.csv");
        Dialogs(h, saveAs: "/tmp/out.csv");
        (await import.PickFile!(new FileChoice("Save", true, "out.csv", ["*.csv"]))).ShouldBe("/tmp/out.csv");

        // A data file dropped where no import opens (not on a table or schema, no import tab active) is ignored.
        h.ViewModel.OpenSettings();
        (await h.ViewModel.ImportFileAsync(null, "/tmp/rows.csv")).ShouldBeNull();

        // Dropped while the import tab is active: that import reads it.
        var rows = Path.Combine(h.Root, "rows.csv");
        await File.WriteAllTextAsync(rows, "a,b\n1,2\n", TestContext.Current.CancellationToken);
        h.ViewModel.Factory.Show(import);
        (await h.ViewModel.ImportFileAsync(null, rows)).ShouldBeSameAs(import);
        import.FilePath.ShouldBe(rows);
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Sql_server_scripting_picks_files_and_folders_through_the_chooser_when_there_is_one()
    {
        using var h = new Harness();
        var explorer = h.ViewModel.Factory.Explorer;
        var source = SqlServer(h);
        var node = new DataSourceNode(explorer, source);
        var db = new DbObject(ObjectKind.Database, "db");
        var model = db.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "t"));
        node.Adopt(db);
        var table = new ObjectNode(node, "db", model);
        node.Children.Add(table); // in the tree: its data source is the selected one
        explorer.Selected = table;
        explorer.GenerateSqlServerScripts();
        explorer.GenerateSqlServerScripts(); // asked again: the window wires the new tab the same way
        var scripts = h.ViewModel.Factory.OpenDocuments.OfType<MsScriptsViewModel>().Last();
        h.ViewModel.FileDialogs = null;
        (await scripts.PickFile!(new FileRequest("Save", true, "s.sql"))).ShouldBeNull();
        (await scripts.PickFolder!("Folder")).ShouldBeNull();
        Dialogs(h, saveAs: "/tmp/s.sql", folder: "/tmp/out");
        (await scripts.PickFile!(new FileRequest("Save", true, "s.sql"))).ShouldBe("/tmp/s.sql");
        (await scripts.PickFolder!("Folder")).ShouldBe("/tmp/out");
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task Comparisons_reports_and_data_searches_get_files_and_metadata_from_the_window_when_it_has_them()
    {
        var catalog = new CatalogDriver();
        using var h = new Harness(s => s.Drivers.Register(catalog));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Cat", DriverId = "catalog", Host = "localhost", PasswordSource = PasswordSource.None });
        var explorer = h.ViewModel.Factory.Explorer;
        var root = explorer.Roots.OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
        var shop = new DbObject(ObjectKind.Database, "shop");
        var schema = shop.Add(new DbObject(ObjectKind.Schema, "shop"));
        root.Adopt(shop);
        var schemaNode = new ObjectNode(root, null, schema);
        root.Children.Add(schemaNode);

        // A schema comparison asked from the explorer saves through the chooser, or not at all without one.
        explorer.Selected = schemaNode;
        explorer.CompareSchemas();
        var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaCompareViewModel>();
        h.ViewModel.FileDialogs = null;
        (await compare.SaveFile!("Save", "a.sql")).ShouldBeNull();
        Dialogs(h, saveAs: "/tmp/a.sql");
        (await compare.SaveFile!("Save", "a.sql")).ShouldBe("/tmp/a.sql");

        // Reports save through the chooser too.
        var reports = h.ViewModel.Factory.DocumentCreator!(MySqlReportsViewModel.KindName, $"{MySqlReportsViewModel.KindName}:{source.Id:N}").ShouldBeOfType<MySqlReportsViewModel>();
        h.ViewModel.FileDialogs = null;
        (await reports.SaveFile!("Save", "r.html")).ShouldBeNull();
        Dialogs(h, saveAs: "/tmp/r.html");
        (await reports.SaveFile!("Save", "r.html")).ShouldBe("/tmp/r.html");

        // A data search reads the explorer's metadata and server while the data source is there, nothing once it is gone.
        var search = h.ViewModel.Factory.DocumentCreator!(FindInDataViewModel.KindName, $"{FindInDataViewModel.KindName}:{source.Id:N}:x").ShouldBeOfType<FindInDataViewModel>();
        search.Server!().ShouldBeNull("not connected yet");
        search.Columns().ShouldBeEmpty();
        h.Services.DataSources.Remove(source.Id);
        search.Server!().ShouldBeNull();
        search.Columns().ShouldBeEmpty();
    }
}
