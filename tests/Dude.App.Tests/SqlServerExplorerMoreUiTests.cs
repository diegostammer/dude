using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server explorer as a user works it: object dependencies in a tree of their own and named before a drop, a
/// rename typed in the row, double-click opening the designer, collapse all, the actions shown on a hovered row, linked
/// servers among the server objects, data sources dragged between folders, the properties window, folders per kind, the
/// expand timeout, and vector columns with their dimensions.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerExplorerMoreUiTests(SqlServerUi ms)
{
    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    private static bool Shown(User u, string label)
    {
        try
        {
            u.TreeRow(label);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Expands the data source on its database's dbo tables.</summary>
    private static async Task OpenTables(User u, Harness h, string db)
    {
        await u.ExpandSource(h, "Shop");
        await Until(() => Shown(u, db), "the database");
        u.Open("dbo");
        u.Open(T("Explorer.Tables"));
    }

    private static string Text(object? value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    [AvaloniaFact]
    [Feature("EXPL-0200", "EXPL-0205")]
    public async Task Dependencies_open_as_a_tree_and_a_drop_names_what_depends_on_the_object()
    {
        var db = await ms.NewDatabaseAsync("deps", """
            CREATE TABLE dbo.customers (id int PRIMARY KEY, name nvarchar(40));
            CREATE TABLE dbo.orders (id int PRIMARY KEY, customer int REFERENCES dbo.customers (id), total money);
            GO
            CREATE VIEW dbo.v_orders AS SELECT id, total FROM dbo.orders;
            GO
            CREATE PROCEDURE dbo.list_orders AS SELECT id FROM dbo.v_orders;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await OpenTables(u, h, db);

            // The objects that depend on the orders table, and the ones it depends on; each opens further.
            u.ChooseFromMenu(u.TreeRow("orders"), T("Deps.Menu"));
            var deps = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsDependenciesViewModel>();
            await Until(() => deps.Roots.Count == 2 && deps.Roots.All(r => r.Children.All(c => c.Label != T("Explorer.Loading"))), "the dependencies");
            deps.Roots[0].Children.Select(c => c.Label).ShouldBe(["dbo.v_orders"]);
            deps.Roots[0].Children[0].Detail.ShouldBe("view");
            deps.Roots[1].Children.Select(c => c.Label).ShouldBe(["dbo.customers"]);
            u.ToggleExpanded("dbo.v_orders");
            await Until(() => deps.Roots[0].Children[0].Children.Any(c => c.Label == "dbo.list_orders"), "what depends on the view");
            u.ToggleExpanded("dbo.customers");
            await Until(() => deps.Roots[1].Children[0].Children.Any(c => c.Label == T("Deps.None")), "nothing under the customers");
            h.Screenshot("mssql-dependencies");

            // Refresh reads them again from the start.
            await ms.SqlAsync("CREATE VIEW dbo.v_more AS SELECT id FROM dbo.orders;", db);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => deps.Roots.Count == 2 && deps.Roots[0].Children.Any(c => c.Label == "dbo.v_more"), "the dependencies again");

            // Dropping the customers: the confirmation names the orders table that refers to it; declined, it stays.
            u.ChooseFromSubmenu(u.TreeRow("customers"), T("Explorer.ChangeMenu"), T("Explorer.Drop"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the drop confirmation");
            h.ViewModel.Confirm.Message.ShouldContain(Dude.App.Localization.Loc.Instance.Format("Explorer.DropDependents", "dbo.orders (user table)"));
            u.Click("ConfirmNo");
            Harness.Pump();
            Text(await ms.ScalarAsync("SELECT COUNT(*) FROM sys.tables WHERE name = 'customers'", db)).ShouldBe("1");

            // A table nothing depends on: the confirmation names nobody.
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.ChangeMenu"), T("Explorer.Drop"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the drop confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("dbo.v_orders");
            u.Click("ConfirmNo");

            // The tab comes back with the session; a broken id brings nothing.
            var again = h.ViewModel.CreateDocument(MsDependenciesViewModel.KindName, deps.Id).ShouldBeOfType<MsDependenciesViewModel>();
            (again.Schema, again.Name, again.Source.Database).ShouldBe(("dbo", "orders", db));
            h.ViewModel.CreateDocument(MsDependenciesViewModel.KindName, $"{MsDependenciesViewModel.KindName}:{deps.Source.Id:N}:{db}:nodot").ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0204", "EXPL-0014", "EXPL-0007", "EXPL-0006", "EXPL-0005")]
    public async Task Rows_rename_in_place_open_the_designer_collapse_and_show_their_actions_on_hover()
    {
        var db = await ms.NewDatabaseAsync("rows", "CREATE TABLE dbo.items (id int PRIMARY KEY, label nvarchar(20));\nGO\nCREATE VIEW dbo.v_items AS SELECT id FROM dbo.items;");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await OpenTables(u, h, db);

            // Databases sit in their folder, objects in folders per kind; without folders they sit under the schema.
            h.Nodes().OfType<GroupNode>().Single(g => g.Label == T("Explorer.Databases")).Children.Select(c => c.Label).ShouldContain(db);
            var dbo = h.Nodes().OfType<ObjectNode>().First(n => n.Label == "dbo");
            dbo.Children.Select(c => c.Label).ShouldContain(T("Explorer.Tables"));
            ViewOption(u, T("Explorer.GroupByKind"));
            await Until(() => h.Nodes().OfType<ObjectNode>().First(n => n.Label == "dbo").Children.Any(c => c.Label == "items"), "the objects under the schema");
            h.Nodes().OfType<ObjectNode>().First(n => n.Label == "dbo").Children.Select(c => c.Label).ShouldNotContain(T("Explorer.Tables"));
            ViewOption(u, T("Explorer.GroupByKind"));
            await Until(() => Shown(u, T("Explorer.Tables")), "the folders again");
            u.Open(T("Explorer.Tables"));

            // F2 types a new name in the row; Enter renames the table on the server.
            u.Click(u.TreeRow("items"));
            u.Press(PhysicalKey.F2);
            var box = u.Find<TextBox>(T("Explorer.RenameInline"));
            box.Text.ShouldBe("items");
            u.SelectAllAndType("goods");
            u.Press(PhysicalKey.Enter);
            await Until(() => Text(ms.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name = 'goods'", db)) == "1", "the rename");
            await Until(() => Shown(u, "goods"), "the renamed row");

            // Escape leaves the name as it was.
            u.Click(u.TreeRow("goods"));
            u.Press(PhysicalKey.F2);
            u.SelectAllAndType("other");
            u.Press(PhysicalKey.Escape);
            Harness.Pump();
            Text(ms.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name = 'goods'", db)).ShouldBe("1");

            // Double-click set to open the designer: the table's designer opens.
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickDesigner"));
            h.Services.Settings.Current.Explorer.DoubleClick.ShouldBe(Core.Settings.ExplorerDoubleClick.OpenDesigner);
            u.DoubleClick(u.TreeRow("goods"));
            await Until(() => h.ViewModel.Factory.ActiveDocument?.GetType().Name.Contains("Design", StringComparison.Ordinal) == true, "the designer");
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickOpen"));

            // Collapse all closes every open row.
            u.Click(u.Find<Button>(T("Explorer.CollapseAll")));
            Harness.Pump();
            h.Nodes().Where(n => n.IsExpanded).ShouldBeEmpty();

            // Hovering the data source's row shows its actions: refresh, edit, delete (declined).
            var row = u.TreeRow("Shop");
            u.Hover(row, new Point(row.Bounds.Width / 2, row.Bounds.Height / 2));
            var actions = row.FindAncestorOfType<StackPanel>()!.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("rowActions"));
            actions.Opacity.ShouldBe(1);
            h.Screenshot("explorer-row-actions");
            u.Click(u.Find<Button>(T("Explorer.RowRefresh")));
            await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), "the refresh");
            u.Click(u.Find<Button>(T("Explorer.RowEdit")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
            u.Click(u.Find<Button>(T("Explorer.RowDelete")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the delete confirmation");
            u.Click("ConfirmNo");
            h.Services.DataSources.FindByName("Shop").ShouldNotBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0145", "EXPL-0002", "EXPL-0211")]
    public async Task Linked_servers_show_with_the_server_objects_and_connections_move_between_folders()
    {
        var linked = ("LINK_" + Guid.NewGuid().ToString("N")[..8]).ToUpperInvariant();
        var provider = ms.Major >= 15 ? "MSOLEDBSQL" : "SQLNCLI11";
        await ms.SqlAsync($"EXEC sp_addlinkedserver @server = N'{linked}', @srvproduct = N'', @provider = N'{provider}', @datasrc = N'localhost', @catalog = N'shop';", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h);
            h.Services.DataSources.Save(new Core.Connections.DataSource { Name = "Elsewhere", Folder = "Reporting" });
            await u.ExpandSource(h, "Shop");
            await Until(() => Shown(u, T("Explorer.ServerObjects")), "the server objects");
            u.Open(T("Explorer.ServerObjects"));
            u.Open(T("Explorer.LinkedServers"));

            // The linked server, and in the properties window what it points at.
            u.Click(u.Find<ToggleButton>(T("Properties.Title")));
            u.Click(u.TreeRow(linked));
            var rows = h.ViewModel.Factory.Properties.Rows;
            rows.ShouldContain(r => r.Value == "localhost");
            rows.ShouldContain(r => r.Value == provider);
            u.Click(u.TreeRow("Shop"));
            rows.ShouldContain(new PropertyRow(T("DataSource.Host"), ms.Host));
            h.Screenshot("mssql-linked-servers");

            // Dragged onto a folder, the data source moves into it.
            var data = new DataTransfer();
            var item = new DataTransferItem();
            item.Set(ExplorerToolView.NodeFormat, "source:" + source.Id.ToString("N"));
            data.Add(item);
            u.Drag(u.TreeRow("Shop"), data, u.TreeRow("Reporting"));
            await Until(() => h.Services.DataSources.Find(source.Id)!.Folder == "Reporting", "the move");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"EXEC sp_dropserver @server = N'{linked}', @droplogins = 'droplogins';", "master");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0008")]
    public async Task A_database_that_takes_too_long_to_open_stops_at_the_expand_timeout()
    {
        var db = await ms.NewDatabaseAsync("slow", "CREATE TABLE dbo.t (id int);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h);
            ViewOption(u, T("Explorer.ExpandTimeout"), T("Explorer.Expand60"));
            h.Services.Settings.Current.Explorer.ExpandTimeoutSeconds.ShouldBe(60);
            ViewOption(u, T("Explorer.ExpandTimeout"), T("Explorer.Expand30"));
            h.Services.Settings.Current.Explorer.ExpandTimeoutSeconds.ShouldBe(30);
            ViewOption(u, T("Explorer.ExpandTimeout"), T("Explorer.Expand15"));
            h.Services.Settings.Current.Explorer.ExpandTimeoutSeconds.ShouldBe(15);
            await u.ExpandSource(h, "Shop");
            await Until(() => Shown(u, db), "the other database");

            // A transaction elsewhere holds the database's catalog: reading it waits, and the explorer gives up.
            await using (var blocker = new SqlConnection(ms.ConnectionString(db)))
            {
                await blocker.OpenAsync(TestContext.Current.CancellationToken);
                await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync(TestContext.Current.CancellationToken);
                await using (var ddl = new SqlCommand("CREATE TABLE dbo.pending (id int); ALTER TABLE dbo.t ADD extra int;", blocker, transaction))
                {
                    await ddl.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }

                u.Open(db);
                var node = h.Nodes().OfType<DatabaseNode>().Single(d => d.Info.Name == db);
                await Until(() => node.Error is not null, "the timeout", seconds: 45);
                node.Error.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Explorer.ExpandTimedOut", 15));
                h.Screenshot("explorer-expand-timeout");
                await transaction.RollbackAsync(TestContext.Current.CancellationToken);
            }

            // Without the lock, opening it again loads it.
            ViewOption(u, T("Explorer.ExpandTimeout"), T("Explorer.ExpandUnlimited"));
            u.ToggleExpanded(db);
            u.ToggleExpanded(db);
            await Until(() => h.Nodes().OfType<DatabaseNode>().Single(d => d.Info.Name == db) is { Error: null, Model: not null }, "the database");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0209")]
    public async Task Vector_columns_show_their_dimensions_in_the_tree()
    {
        if (ms.Major < 17)
        {
            return; // the vector type came with SQL Server 2025
        }

        var db = await ms.NewDatabaseAsync("vec", "CREATE TABLE dbo.docs (id int PRIMARY KEY, embedding vector(3) NULL);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await OpenTables(u, h, db);
            u.Open("docs");
            u.Open(T("Explorer.Columns"));
            var column = h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "embedding");
            column.Detail.ShouldNotBeNull().ShouldContain("vector(3)");
            u.Click(u.Find<ToggleButton>(T("Properties.Title")));
            u.Click(u.TreeRow("embedding"));
            h.ViewModel.Factory.Properties.Rows.ShouldContain(new PropertyRow(T("Properties.DataType"), "vector(3)"));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    /// <summary>The rows of the details list in the order shown.</summary>
    private static List<string> Shown(DataGrid grid)
    {
        Harness.Pump();
        return [.. grid.GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsVisible && r.DataContext is DetailRow)
            .OrderBy(r => r.TranslatePoint(default, grid)!.Value.Y).Select(r => ((DetailRow)r.DataContext!).Name)];
    }

    [AvaloniaFact]
    [Feature("EXPL-0195", "EXPL-0196", "EXPL-0197", "EXPL-0198", "EXPL-0199", "EXPL-0010")]
    public async Task The_details_list_shows_a_nodes_children_moves_around_finds_and_acts_on_several_rows()
    {
        var db = await ms.NewDatabaseAsync("details", """
            CREATE TABLE dbo.a_orders (id int PRIMARY KEY, note nvarchar(20));
            CREATE TABLE dbo.a_items (id int PRIMARY KEY);
            CREATE TABLE dbo.b_other (id int PRIMARY KEY);
            INSERT INTO dbo.a_orders VALUES (1, N'x'), (2, N'y');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await OpenTables(u, h, db);

            // The tables folder in the details list: name, kind, rows and creation date.
            u.Click(u.TreeRow(T("Explorer.Tables")));
            u.Click(u.Find<Button>(T("Details.Title")));
            var details = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExplorerDetailsViewModel>();
            await Until(() => details.Rows.Count == 3, "the tables");
            var grid = h.Window.GetVisualDescendants().OfType<ExplorerDetailsView>().Single(v => v.IsEffectivelyVisible).FindControl<DataGrid>("Grid")!;
            grid.Columns.Select(c => (string)c.Header!).ShouldBe([T("Details.Column.Name"), T("Details.Column.Kind"), T("Details.Column.Rows"), T("Details.Column.Created")]);
            details.Rows.Single(r => r.Name == "a_orders").Created.ShouldNotBeEmpty();
            h.Screenshot("mssql-details");

            // Sorted by a header; columns chosen and moved.
            u.ClickHeader(grid, T("Details.Column.Name"));
            u.ClickHeader(grid, T("Details.Column.Name"));
            Shown(grid).ShouldBe(["b_other", "a_orders", "a_items"]);
            u.Click(u.Find<Button>(T("Details.Columns")));
            u.Click(u.Find<CheckBox>(T("Details.Column.Size")));
            u.Click(u.Find<CheckBox>(T("Details.Column.Created")));
            u.Press(PhysicalKey.Escape);
            grid.Columns.Select(c => (string)c.Header!).ShouldBe([T("Details.Column.Name"), T("Details.Column.Kind"), T("Details.Column.Rows"), T("Details.Column.Size")]);
            u.DragHeader(h, grid, T("Details.Column.Rows"), T("Details.Column.Name"));
            grid.Columns.OrderBy(c => c.DisplayIndex).First().Header.ShouldBe(T("Details.Column.Rows"));

            // Into a table, back, forward, up; then to what the tree shows.
            u.DoubleClick(grid.Cell(details.Rows.IndexOf(details.Rows.Single(r => r.Name == "a_orders")), "Name"));
            await Until(() => details.Location is ObjectNode { Label: "a_orders" }, "the table");
            details.Rows.Select(r => r.Name).ShouldContain(T("Explorer.Columns"));
            u.Click(u.Find<Button>(T("Details.Back")));
            await Until(() => details.Location?.Label == T("Explorer.Tables"), "back to the tables");
            u.Click(u.Find<Button>(T("Details.Forward")));
            await Until(() => details.Location?.Label == "a_orders", "forward to the table");
            u.Click(u.Find<Button>(T("Details.Up")));
            await Until(() => details.Location?.Label == T("Explorer.Tables"), "up to the tables");
            u.Click(u.TreeRow("dbo"));
            h.ViewModel.Factory.Show(details);
            u.Click(u.Find<Button>(T("Details.Sync")));
            await Until(() => details.Location?.Label == "dbo", "the schema");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => details.Location?.Label == "dbo" && details.Rows.Count > 0, "the schema listed again");

            // Names found below the schema, with where they are.
            u.TypeInto(u.Find<TextBox>(T("Details.Search")), "a_*");
            await Until(() => details.Rows.Count == 2, "the found tables");
            details.Rows.Select(r => r.Path).Distinct().ShouldBe([T("Explorer.Tables")]);
            grid.Columns.Select(c => (string)c.Header!).ShouldContain(T("Details.Column.Path"));

            // Both scripted, then dropped together.
            u.ClickCell(grid, 0, "Name");
            u.ClickCell(grid, 1, "Name", RawInputModifiers.Control);
            details.SelectedRows.Count.ShouldBe(2);
            u.Click(u.Find<Button>(T("Details.Script")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
            h.ViewModel.Factory.Show(details);
            await Until(() => h.Window.GetVisualDescendants().OfType<ExplorerDetailsView>().Any(v => v.IsEffectivelyVisible), "the details again");
            grid = h.Window.GetVisualDescendants().OfType<ExplorerDetailsView>().Single(v => v.IsEffectivelyVisible).FindControl<DataGrid>("Grid")!;
            u.ClickCell(grid, 0, "Name");
            u.ClickCell(grid, 1, "Name", RawInputModifiers.Control);
            u.Click(u.Find<Button>(T("Details.Drop")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the drop confirmation");
            h.ViewModel.Confirm.Message.ShouldContain("a_orders");
            h.ViewModel.Confirm.Message.ShouldContain("a_items");
            u.Click("ConfirmYes");
            await Until(() => Text(ms.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'a[_]%'", db)) == "0", "the drop");
            await Until(() => details.Rows.Count == 0 && h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), "the list again");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
