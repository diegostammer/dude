using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlExplorerMoreUiTests(MySqlServerUi my) : MySqlExplorerMoreUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbExplorerMoreUiTests(MySqlServerUi my) : MySqlExplorerMoreUiTestsBase(my, mariaDb: true);

/// <summary>
/// More of the explorer on MySQL and MariaDB, as a user drives it: statements for rows with the rows that refer to
/// them, names inserted by a double-click, databases created, changed and dropped, the schema and table inspectors,
/// and the open nodes remembered for the next session.
/// </summary>
public abstract class MySqlExplorerMoreUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const string Shop = """
        CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40), referrer INT, FOREIGN KEY (referrer) REFERENCES customers (id));
        CREATE TABLE orders (id INT PRIMARY KEY, customer_id INT, FOREIGN KEY (customer_id) REFERENCES customers (id));
        CREATE TABLE items (id INT PRIMARY KEY, order_id INT, qty INT, FOREIGN KEY (order_id) REFERENCES orders (id));
        CREATE TABLE notes (id INT, body TEXT) PARTITION BY HASH (id) PARTITIONS 2;
        CREATE TRIGGER items_qty BEFORE INSERT ON items FOR EACH ROW SET NEW.qty = IFNULL(NEW.qty, 1);
        INSERT INTO customers VALUES (1, 'ada', NULL), (2, 'grace', NULL);
        INSERT INTO orders VALUES (10, 1), (11, 1), (20, 2);
        INSERT INTO items VALUES (100, 10, 1), (101, 11, 2), (200, 20, 3);
        """;

    private static void ViewOption(User u, params string[] path)
    {
        u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
        foreach (var item in path)
        {
            u.Click(u.Find<MenuItem>(item));
        }

        Harness.Pump();
    }

    [AvaloniaFact]
    [Feature("EXPL-0159", "EXPL-0156")]
    public async Task Mysql_rows_are_selected_and_deleted_with_their_referencing_rows_and_double_clicks_insert_names()
    {
        var db = await My.NewDatabaseAsync("refs", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));

            // The generator writes the rows of a key, then the rows that refer to them, table after table.
            u.ChooseFromMenu(u.TreeRow("customers"), T("Generate.Menu"));
            var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            await Until(() => generator.Sql.Length > 0, "the statement");
            u.Pick(T("Generate.Kind"), T("Generate.SelectWithReferences"));
            var orders = $"customer_id IN (SELECT id FROM {db}.customers WHERE id = :id)";
            var items = $"order_id IN (SELECT id FROM {db}.orders WHERE {orders})";
            generator.Sql.ShouldBe($"SELECT *\nFROM {db}.customers\nWHERE id = :id;\nSELECT *\nFROM {db}.orders\nWHERE {orders};\nSELECT *\nFROM {db}.items\nWHERE {items};");
            u.Pick(T("Generate.Kind"), T("Generate.DeleteWithReferences"));
            generator.Sql.ShouldBe($"DELETE FROM {db}.items\nWHERE {items};\nDELETE FROM {db}.orders\nWHERE {orders};\nDELETE FROM {db}.customers\nWHERE id = :id;");
            h.Screenshot(MariaDb ? "mariadb-delete-with-references" : "mysql-delete-with-references");

            // The deletes run in that order: the customer goes with its orders and their items, the others stay.
            await My.SqlAsync(generator.Sql.Replace(":id", "1", StringComparison.Ordinal), db);
            (await My.ScalarAsync("SELECT CAST(CONCAT((SELECT COUNT(*) FROM customers), '/', (SELECT COUNT(*) FROM orders), '/', (SELECT COUNT(*) FROM items)) AS CHAR)", db)).ShouldBe("1/1/1");

            // Double-clicking can insert names: a table opens a console with its name, a column goes in at the caret.
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickInsert"));
            h.Services.Settings.Current.Explorer.DoubleClick.ShouldBe(Dude.Core.Settings.ExplorerDoubleClick.InsertName);
            u.DoubleClick(u.TreeRow("orders"));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            await Until(() => console.Text.Contains("orders", StringComparison.Ordinal), "the table name");
            console.Text.ShouldBe($"{db}.orders");
            u.Open("orders");
            u.OpenGroup(h, "orders", T("Explorer.Columns"));
            u.DoubleClick(u.TreeRow("customer_id"));
            await Until(() => console.Text.Contains("customer_id", StringComparison.Ordinal), "the column name");
            h.ViewModel.Factory.ActiveDocument.ShouldBe(console, "the name goes into the open console");
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "orders").IsExpanded.ShouldBeTrue("a double-click that inserts does not fold the row");
            ViewOption(u, T("Explorer.DoubleClick"), T("Explorer.DoubleClickOpen"));
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0161")]
    public async Task Mysql_databases_are_created_with_a_character_set_changed_and_dropped_from_the_tree()
    {
        var name = $"dude_new_{Guid.NewGuid():N}"[..20];
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");

            // A new database: name, character set and collation.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.NewObject"), T("Design.Kind.database"));
            var form = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();
            form.CanRun.ShouldBeFalse("a name is required");
            u.Fill(T("Design.Field.name"), name);
            u.Fill(T("Design.Field.charset"), "latin1");
            u.Fill(T("Design.Field.collation"), "latin1_swedish_ci");
            form.Sql.ShouldBe($"CREATE DATABASE `{name}` CHARACTER SET latin1 COLLATE latin1_swedish_ci;");
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !form.IsRunning && form.Status.Length > 0, "the statement to run");
            form.StatusIsError.ShouldBeFalse(form.Status);
            (await My.ScalarAsync($"SELECT DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{name}'", null)).ShouldBe("latin1_swedish_ci");
            await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading) && h.Nodes().Any(n => n.Label == name), "the new database");

            // Changing its collation: the form starts from what the server has.
            u.ChooseFromMenu(u.TreeRow(name), T("Explorer.EditObject"));
            var edit = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();
            u.Fill(T("Design.Field.charset"), "utf8mb4");
            u.Fill(T("Design.Field.collation"), "utf8mb4_bin");
            edit.Sql.ShouldBe($"ALTER DATABASE `{name}` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;");
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !edit.IsRunning && edit.Status.Length > 0, "the change");
            edit.StatusIsError.ShouldBeFalse(edit.Status);
            (await My.ScalarAsync($"SELECT DEFAULT_COLLATION_NAME FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{name}'", null)).ShouldBe("utf8mb4_bin");

            // Dropping asks first.
            await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading) && h.Nodes().Any(n => n.Label == name), "the database after the reload");
            u.ChooseFromSubmenu(u.TreeRow(name), T("Explorer.ObjectActions"), T("Design.Action.drop"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            h.ViewModel.Confirm.Message.ShouldContain($"DROP DATABASE `{name}`;");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !h.ViewModel.Factory.Explorer.RunObjectActionCommand.IsRunning && h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), "the drop");
            (await My.ScalarAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{name}'", null)).ShouldBe(0L);
        }
        finally
        {
            await My.SqlAsync($"DROP DATABASE IF EXISTS `{name}`", null);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0164", "EXPL-0165")]
    public async Task Mysql_schema_and_table_inspectors_show_the_catalog_analyze_and_create_indexes()
    {
        var db = await My.NewDatabaseAsync("insp", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);

            // The schema inspector: its pages, one per part of the catalog.
            u.ChooseFromMenu(u.TreeRow(db), T("Inspector.Open"));
            var schema = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlInspectorViewModel>();
            await Until(() => schema.Tabs.Count > 0 && !schema.IsBusy, "the schema inspector");
            schema.Title.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Inspector.SchemaTitle"), db));
            schema.Tabs.Select(t => t.Key).ShouldBe(["Info", "Tables", "Indexes", "ForeignKeys", "Triggers", "Views", "Routines", "Events", "Ddl"]);
            schema.SelectedTab!.Table.Rows.ShouldContain(r => r[0] == "TABLES" && r[1] == "4");
            u.Click(u.Find<TabItem>(T("Inspector.ForeignKeys")));
            schema.SelectedTab.Key.ShouldBe("ForeignKeys");
            schema.SelectedTab.Table.Rows.Select(r => r[0]).ShouldBe(["customers", "items", "orders"]);
            u.Click(u.Find<TabItem>(T("Inspector.Triggers")));
            schema.SelectedTab.Table.Rows.Single()[1].ShouldBe("items_qty");
            u.Click(u.Find<TabItem>(T("Inspector.Ddl")));
            u.Click(u.Find<TextBox>(T("Inspector.Ddl")));
            u.Find<TextBox>(T("Inspector.Ddl")).Text.ShouldStartWith($"CREATE DATABASE `{db}`");

            // Analyze every table of the schema.
            u.Click(u.Find<Button>(T("Inspector.Analyze")));
            await Until(() => !schema.IsBusy && schema.Status is not null, "the analysis");
            schema.StatusIsError.ShouldBeFalse(schema.Status);
            schema.Status!.ShouldContain($"{db}.items");
            schema.SelectedTab!.Key.ShouldBe("Ddl", "the page stays after the reload");

            // A table of the Tables page opens in the table inspector; without a choice the user is told.
            u.Click(u.Find<TabItem>(T("Inspector.Tables")));
            u.Click(u.Find<Button>(T("Inspector.InspectTable")));
            schema.Status.ShouldBe(T("Inspector.ChooseTable"));
            var tables = u.Find<DataGrid>(T("Inspector.Tables"));
            u.ClickCell(tables, schema.SelectedTab!.Table.Rows.ToList().FindIndex(r => r[0] == "notes"), "TABLE_NAME");
            u.Click(u.Find<Button>(T("Inspector.InspectTable")));
            var table = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlInspectorViewModel>();
            table.ShouldNotBe(schema);
            await Until(() => table.Tabs.Count > 0 && !table.IsBusy, "the table inspector");
            table.Title.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Inspector.TableTitle"), $"{db}.notes"));
            table.Tabs.Select(t => t.Key).ShouldBe(["Info", "Columns", "Indexes", "ForeignKeys", "Triggers", "Partitions", "Ddl"]);
            u.Click(u.Find<TabItem>(T("Inspector.Partitions")));
            table.SelectedTab!.Table.Rows.Select(r => r[0]).ShouldBe(["p0", "p1"]);

            // From the tree: the table inspector of items, its columns, and a new index designed for it.
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("items"), T("Inspector.Open"));
            var items = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlInspectorViewModel>();
            await Until(() => items.Tabs.Count > 0 && !items.IsBusy, "the items inspector");
            u.Click(u.Find<TabItem>(T("Inspector.Columns")));
            items.SelectedTab!.Table.Rows.Select(r => r[0]).ShouldBe(["id", "order_id", "qty"]);
            h.Screenshot(MariaDb ? "mariadb-table-inspector" : "mysql-table-inspector");
            u.Click(u.Find<Button>(T("Inspector.Analyze")));
            await Until(() => !items.IsBusy && items.Status is not null, "the analysis of items");
            items.Status.ShouldBe($"{db}.items: OK");
            u.Click(u.Find<Button>(T("Inspector.CreateIndex")));
            var index = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();
            u.Fill(T("Design.Field.name"), "items_qty_ix");
            u.Fill(T("Design.Field.indexColumns"), "qty");
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !index.IsRunning && index.Status.Length > 0, "the index");
            index.StatusIsError.ShouldBeFalse(index.Status);
            h.ViewModel.Factory.OpenDocument(items);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !items.IsBusy && items.Tabs.FirstOrDefault(t => t.Key == "Indexes")?.Table.Rows.Any(r => r[0] == "items_qty_ix") == true, "the new index");

            // An empty schema has nothing to analyze.
            await My.SqlAsync($"CREATE DATABASE `{db}_e`", null);
            try
            {
                var empty = new MySqlInspectorViewModel(h.Services, schema.Source, db + "_e", null);
                await empty.AnalyzeAsync();
                empty.Status.ShouldBe(T("Inspector.NothingToAnalyze"));
                var unknown = new MySqlInspectorViewModel(h.Services, schema.Source, db, "ghost");
                unknown.CreateIndex();
                unknown.Status.ShouldBe(T("Inspector.TableNotLoaded"), "a table the explorer does not know");
            }
            finally
            {
                await My.SqlAsync($"DROP DATABASE `{db}_e`", null);
            }
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0168")]
    public async Task Mysql_the_tree_opens_the_nodes_that_were_open_in_the_last_session()
    {
        var db = await My.NewDatabaseAsync("open", Shop);
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                My.Add(h);
                await u.ExpandSource(h, "Shop");
                u.Open(db);
                u.Open(T("Explorer.Tables"));
                u.Open("orders");
            }

            // The next start: opening the data source opens the same nodes again.
            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                var source = await u.ExpandSource(h, "Shop");
                await Until(() => h.Nodes().Any(n => n.Label == "orders" && n.IsExpanded), "the nodes open in the last session");
                h.Nodes().Single(n => n.Label == db).IsExpanded.ShouldBeTrue();
                h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "customers").IsExpanded.ShouldBeFalse();

                // Folding a node is remembered too; a node under a folded one is not shown open.
                u.ToggleExpanded("orders");
                u.ToggleExpanded(db);
                Harness.Pump();
            }

            using (var h = new Harness(root: root))
            {
                var u = new User(h);
                await u.ExpandSource(h, "Shop");
                Harness.Pump();
                h.Nodes().Single(n => n.Label == db).IsExpanded.ShouldBeFalse();
                File.ReadAllText(Path.Combine(h.Services.Paths.Config, "explorer-expanded.json")).ShouldNotContain("orders");
            }
        }
        finally
        {
            await My.DropDatabaseAsync(db);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0169")]
    public async Task Mysql_a_shapefile_is_loaded_into_a_new_table_with_its_srid_and_spatial_index_or_into_an_existing_table()
    {
        var db = await My.NewDatabaseAsync("shp", "CREATE TABLE zones (id INT AUTO_INCREMENT PRIMARY KEY, Name VARCHAR(20), kind VARCHAR(10), area GEOMETRY);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            My.Add(h);
            var version = (string)(await My.ScalarAsync("SELECT VERSION()", null))!;
            var mysql8 = !version.Contains("MariaDB", StringComparison.Ordinal) && int.Parse(version.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture) >= 8;

            // Points with attributes of each dBase type, a UTF-8 name, a deleted record and one without a shape; WGS 84 in the .prj.
            var cities = Path.Combine(h.Root, "Cities.shp");
            ShapefileWriter.Write(cities, 1,
                [new("NAME", 'C', 20), new("POP", 'N', 10), new("AREA", 'N', 8, 2), new("CAPITAL", 'L', 1), new("FOUNDED", 'D', 8)],
                [
                    new(["Lisboa", "545000", "100.05", "T", "11470101"], [[(-9.1393, 38.7223)]]),
                    new(["Gone", "1", "1", "F", ""], [[(0, 0)]], Deleted: true),
                    new(["Évora", "53000", "1307.08", "F", ""], [[(-7.9097, 38.5714)]]),
                    new(["Nowhere", "", "", "?", "bad"], null),
                ],
                ShapefileWriter.Wgs84, "UTF-8", System.Text.Encoding.UTF8);

            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.SchemaTools"), T("Shapefile.Open"));
            var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ShapefileImportViewModel>();
            await Until(() => !import.IsBusy && import.Tables.Count == 1, "the tables");

            // Nothing chosen yet; a file that is not a shapefile says so.
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            import.Status.ShouldBe(T("Shapefile.NoFile"));
            var junk = Path.Combine(h.Root, "junk.shp");
            await File.WriteAllTextAsync(junk, "not a shapefile", TestContext.Current.CancellationToken);
            u.Fill(T("Shapefile.File"), junk);
            import.StatusIsError.ShouldBeTrue();
            import.Status!.ShouldStartWith(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Shapefile.Unreadable"), string.Empty));

            // A new table: named after the file, the SRID from the .prj, a spatial index.
            dialogs.Files.Enqueue([cities]);
            u.Click(u.Find<Button>(T("Shapefile.Browse")));
            import.FilePath.ShouldBe(cities);
            import.FileSummary!.ShouldContain("3 ");
            import.FileSummary!.ShouldContain("NAME VARCHAR(20), POP BIGINT, AREA DECIMAL(8,2), CAPITAL BOOLEAN, FOUNDED DATE");
            import.Srid.ShouldBe(4326);
            u.Number(T("Shapefile.Srid"), 4326); // the one in the .prj, typed again
            import.NewTable.ShouldBe("cities");
            u.Fill(T("Shapefile.NewTableName"), string.Empty);
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            import.Status.ShouldBe(T("Shapefile.NoTable"));
            u.Fill(T("Shapefile.NewTableName"), "cities");
            u.Fill(T("Shapefile.GeometryColumn"), "location");
            h.Screenshot(MariaDb ? "mariadb-shapefile-import" : "mysql-shapefile-import");
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            await Until(() => !import.IsBusy && import.Status is not null, "the import");
            import.StatusIsError.ShouldBeFalse(import.Status);
            import.Status.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Shapefile.Done"), 2, "cities", 1));
            import.Tables.ShouldBe(["cities", "zones"]);
            (await My.ScalarAsync("SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_NAME = 'cities' AND INDEX_TYPE = 'SPATIAL' AND TABLE_SCHEMA = '" + db + "'", null)).ShouldBe(1L);
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(NAME, ':', POP, ':', AREA, ':', CAPITAL, ':', IFNULL(FOUNDED, '-'), ':', ST_SRID(location)) ORDER BY id) FROM cities", db))
                .ShouldBe("Lisboa:545000:100.05:1:1147-01-01:4326,Évora:53000:1307.08:0:-:4326");
            var x = mysql8 ? "ST_Longitude(location)" : "ST_X(location)";
            (await My.ScalarAsync($"SELECT ROUND({x}, 4) FROM cities WHERE NAME = 'Lisboa'", db)).ShouldBe(-9.1393);

            // Polygons (one with a hole, one of two parts) into an existing table: attributes by name, the geometry column picked.
            var zones = Path.Combine(h.Root, "zones.shp");
            ShapefileWriter.Write(zones, 5, [new("NAME", 'C', 10), new("COLOR", 'C', 10)],
            [
                new(["square", "red"], [[(0, 0), (0, 10), (10, 10), (10, 0), (0, 0)], [(2, 2), (4, 2), (4, 4), (2, 4), (2, 2)]]),
                new(["pair", "blue"], [[(20, 20), (20, 30), (30, 30), (30, 20), (20, 20)], [(40, 40), (40, 50), (50, 50), (50, 40), (40, 40)]]),
                new(["empty", "none"], null),
            ]);
            u.Fill(T("Shapefile.File"), zones);
            import.Srid.ShouldBe(0, "no .prj");
            u.Pick(T("Shapefile.Into"), T("Shapefile.ExistingTable"));
            u.Pick(T("Shapefile.ExistingTableName"), "zones");
            await Until(() => import.GeometryColumns.Count == 1, "the geometry columns");
            import.GeometryColumn.ShouldBe("area");
            u.Pick(T("Shapefile.GeometryColumnPick"), "area");
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            await Until(() => !import.IsBusy && import.Status!.Contains("zones", StringComparison.Ordinal), "the second import");
            import.Status.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Shapefile.Done"), 3, "zones", 0));
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(Name, ':', IFNULL(kind, '-'), ':', IFNULL(ST_GeometryType(area), 'NULL')) ORDER BY id) FROM zones", db))
                .ShouldBe("square:-:POLYGON,pair:-:MULTIPOLYGON,empty:-:NULL");
            (await My.ScalarAsync("SELECT ST_NumInteriorRings(area) FROM zones WHERE Name = 'square'", db)).ShouldBe(1L);

            // A server error (a table that exists) shows in the tab.
            u.Pick(T("Shapefile.Into"), T("Shapefile.NewTable"));
            u.Fill(T("Shapefile.NewTableName"), "zones");
            u.Check(T("Shapefile.SpatialIndex"), false);
            import.SpatialIndex.ShouldBeFalse();
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            await Until(() => !import.IsBusy && import.StatusIsError, "the error");

            // An existing table without a geometry column: none is offered; no table picked: the user is told.
            await My.SqlAsync("CREATE TABLE plain (id INT)", db);
            await import.RefreshAsync();
            import.Tables.ShouldContain("plain");
            u.Pick(T("Shapefile.Into"), T("Shapefile.ExistingTable"));
            u.Pick(T("Shapefile.ExistingTableName"), "plain");
            await Until(() => import.GeometryColumns.Count == 0, "no geometry columns");
            import.ExistingTable = null;
            u.Click(u.Find<Button>(T("Shapefile.Import")));
            import.Status.ShouldBe(T("Shapefile.NoTable"));

            // Opened from a table: that table is the one loaded into.
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("zones"), T("Explorer.SchemaTools"), T("Shapefile.Open"));
            var intoZones = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ShapefileImportViewModel>();
            intoZones.ShouldNotBe(import);
            await Until(() => !intoZones.IsBusy && intoZones.Tables.Count == 3, "the tables of the second import tab (plain too)");
            (intoZones.Target.Value, intoZones.ExistingTable).ShouldBe((true, "zones"));
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
