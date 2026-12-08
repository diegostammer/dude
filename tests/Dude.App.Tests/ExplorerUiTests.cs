using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Npgsql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The database explorer end to end on a real server, as a user drives it: every object kind, all databases of a
/// server, system objects, DDL, refreshing one object, copying names and the properties panel.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class ExplorerUiTests(PostgresUi pg)
{
    /// <summary>Runs SQL on the test server outside DUDE (setting up what the user then looks at).</summary>
    internal static async Task Sql(PostgresUi pg, string sql, string database = "shop")
    {
        await using var connection = new NpgsqlConnection(Connection(pg, database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    internal static string Connection(PostgresUi pg, string database = "shop") =>
        $"Host={pg.Host};Port={pg.Port};Username=dude;Password={PostgresUi.Password};Database={database};Pooling=false";

    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    [AvaloniaFact]
    [Feature("EXPL-0091", "EXPL-0094", "EXPL-0081", "EXPL-0106", "CONN-0057", "CONN-0330", "EXPL-0038")]
    public async Task Explorer_shows_every_database_and_object_kind_and_system_objects_on_demand()
    {
        var schema = Unique("kinds");
        var database = Unique("otherdb");
        var server = Unique("srv");
        var publication = Unique("pub");
        var trigger = Unique("evt");
        await Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.widgets (id int PRIMARY KEY, name text);
            CREATE MATERIALIZED VIEW {schema}.widget_names AS SELECT name FROM {schema}.widgets;
            CREATE SEQUENCE {schema}.counter;
            CREATE PROCEDURE {schema}.tidy() LANGUAGE sql AS 'SELECT 1';
            CREATE AGGREGATE {schema}.total(int) (SFUNC = int4pl, STYPE = int);
            CREATE DOMAIN {schema}.positive AS int CHECK (VALUE > 0);
            CREATE EXTENSION IF NOT EXISTS postgres_fdw;
            CREATE SERVER {server} FOREIGN DATA WRAPPER postgres_fdw OPTIONS (dbname 'shop');
            CREATE USER MAPPING FOR dude SERVER {server};
            CREATE PUBLICATION {publication} FOR TABLE {schema}.widgets;
            CREATE FUNCTION {schema}.on_ddl() RETURNS event_trigger LANGUAGE plpgsql AS 'BEGIN END';
            CREATE EVENT TRIGGER {trigger} ON ddl_command_end EXECUTE FUNCTION {schema}.on_ddl();
            """);
        await Sql(pg, $"CREATE DATABASE {database}");
        await Sql(pg, "CREATE TABLE elsewhere (id int);", database);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var node = await u.ExpandSource(h, "Shop");

            // Every database of the server; the connected one is open, with its schemas and database objects.
            u.TreeRow(T("Explorer.Databases")).ShouldNotBeNull();
            u.TreeRow(T("Explorer.CurrentDatabase")).ShouldNotBeNull();
            u.TreeRow(database).ShouldNotBeNull();
            h.Nodes().OfType<DatabaseNode>().Any(d => d.Label == "template1").ShouldBeFalse("template databases are system objects");
            u.Open(schema);
            foreach (var group in new[] { "Explorer.Tables", "Explorer.MaterializedViews", "Explorer.Sequences", "Explorer.Procedures", "Explorer.Aggregates", "Explorer.Types" })
            {
                h.Nodes().OfType<GroupNode>().Any(g => g.Label == T(group) && g.Parent is ObjectNode { Label: var s } && s == schema).ShouldBeTrue(group);
            }

            foreach (var (group, item) in new[] { ("Explorer.ForeignServers", server), ("Explorer.Publications", publication), ("Explorer.EventTriggers", trigger), ("Explorer.Extensions", "postgres_fdw"), ("Explorer.Languages", "plpgsql"), ("Explorer.ForeignDataWrappers", "postgres_fdw") })
            {
                u.Open(T(group));
                u.TreeRow(item).ShouldNotBeNull(item);
            }

            u.Open(server);
            u.Open(T("Explorer.UserMappings"));
            u.TreeRow("dude").ShouldNotBeNull("a user mapping of the foreign server");
            h.Nodes().OfType<GroupNode>().Any(g => g.Label == T("Explorer.Tablespaces")).ShouldBeFalse("built-in tablespaces are system objects");
            h.Nodes().OfType<GroupNode>().Single(g => g.Label == T("Explorer.Roles")).Parent.ShouldBe(node, "roles belong to the server, beside the databases");
            h.Screenshot("explorer-object-kinds");

            // Another database loads on its own connection when opened.
            u.ToggleExpanded(database);
            var other = h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == database);
            await Until(() => !other.IsLoading && other.Model is not null, "the other database");
            u.Open("public");
            u.Open(T("Explorer.Tables"));
            u.TreeRow("elsewhere").ShouldNotBeNull();
            await Sql(pg, "CREATE TABLE later_one (id int);", database);
            u.ChooseFromMenu(u.TreeRow(database), T("Explorer.RefreshObject"));
            await Until(() => !other.IsLoading && h.Nodes().Any(n => n.Label == "later_one"), "the reloaded database");
            h.Services.Connections.Open.Count(c => c.Source.Id == node.Source.Id).ShouldBe(2);

            // System objects on demand: catalog schemas, template databases and built-in tablespaces.
            u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "pg_catalog"), "system schemas");
            h.Nodes().OfType<DatabaseNode>().Any(d => d.Label == "template1").ShouldBeTrue();
            h.Nodes().OfType<GroupNode>().Any(g => g.Label == T("Explorer.Tablespaces")).ShouldBeTrue();
            u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "pg_catalog") && h.Nodes().Any(n => n.Label == schema), "system schemas to go");

            // A data source limited to its own database shows its schemas directly.
            u.Click(u.Find<Button>(T("Explorer.CollapseAll")));
            var single = h.Services.DataSources.Save(h.Services.DataSources.Find(pg.Add(h, "Single").Id)! with { SingleDatabase = true });
            var singleNode = await u.ExpandSource(h, "Single");
            singleNode.Children.Any(c => c is GroupNode g && g.Label == T("Explorer.Databases")).ShouldBeFalse();
            singleNode.Children.OfType<ObjectNode>().Select(c => c.Label).ShouldContain(schema);
            singleNode.Source.Id.ShouldBe(single.Id);
        }
        finally
        {
            await Sql(pg, $"DROP EVENT TRIGGER {trigger}; DROP PUBLICATION {publication}; DROP SERVER {server} CASCADE; DROP SCHEMA {schema} CASCADE;");
            await Sql(pg, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0062", "EXPL-0063", "EXPL-0064", "EXPL-0128", "EXPL-0136", "EXPL-0059", "EXPL-0100", "EXPL-0030", "CONN-0176")]
    public async Task Objects_show_and_copy_their_DDL_refresh_alone_and_copy_their_names()
    {
        var schema = Unique("ddl");
        await Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.gadgets (id int PRIMARY KEY, label text NOT NULL);
            CREATE FUNCTION {schema}.twice(n int) RETURNS int LANGUAGE sql AS 'SELECT n * 2';
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));

            // Show DDL opens a read-only tab with the server's DDL; it copies and opens in a console.
            u.ChooseFromMenu(u.TreeRow("gadgets"), T("Explorer.ShowDdl"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the DDL tab");
            var ddl = (DefinitionDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            ddl.Text.ShouldContain($"CREATE TABLE {schema}.gadgets");
            ddl.Title.ShouldBe("gadgets (DDL)");
            var editor = h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.Name == "Editor");
            editor.IsReadOnly.ShouldBeTrue();
            editor.Text.ShouldBe(ddl.Text);
            u.Click(editor);
            u.Type("typing changes nothing");
            editor.Text.ShouldBe(ddl.Text);
            h.Screenshot("explorer-ddl-tab");
            u.Click(u.Find<Button>(T("Ddl.Copy")));
            (await h.ClipboardText()).ShouldBe(ddl.Text);
            u.Click(u.Find<Button>(T("Ddl.OpenInConsole")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(ddl.Text);

            // The DDL tab comes back with the session.
            h.ViewModel.Windows!.SaveSession();
            var restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
            var again = ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<DefinitionDocumentViewModel>().ShouldHaveSingleItem();
            again.Text.ShouldBe(ddl.Text);
            again.Title.ShouldBe(ddl.Title);
            restored.Close();

            // Copy DDL of a function; copy its qualified reference and its name.
            u.Open(T("Explorer.Functions"));
            u.ChooseFromSubmenu(u.TreeRow("twice"), T("Explorer.CopyMenu"), T("Explorer.CopyDdl"));
            await Until(() => h.ClipboardText().Result?.Contains("CREATE OR REPLACE FUNCTION", StringComparison.Ordinal) == true, "the function DDL");
            u.ChooseFromSubmenu(u.TreeRow("gadgets"), T("Explorer.CopyMenu"), T("Explorer.CopyReference"));
            (await h.ClipboardText()).ShouldBe($"{schema}.gadgets");
            u.ChooseFromSubmenu(u.TreeRow("gadgets"), T("Explorer.CopyMenu"), T("Explorer.CopyName"));
            (await h.ClipboardText()).ShouldBe("gadgets");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.CopyMenu"), T("Explorer.CopyName"));
            (await h.ClipboardText()).ShouldBe("Shop");

            // A database has DDL too; an object without DDL says so.
            u.ChooseFromSubmenu(u.TreeRow(T("Explorer.CurrentDatabase")), T("Explorer.CopyMenu"), T("Explorer.CopyDdl"));
            await Until(() => h.ClipboardText().Result?.StartsWith("CREATE DATABASE shop", StringComparison.Ordinal) == true, "the database DDL");
            u.Open(T("Explorer.Languages"));
            u.ChooseFromMenu(u.TreeRow("plpgsql"), T("Explorer.ShowDdl"));
            await Until(() => h.Services.Notifications.History.Any(n => n.Message == string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Explorer.NoDdl"), "plpgsql")), "the no-DDL message");

            // Refresh one object: a column added outside shows after refreshing the table, or one of its columns.
            u.Open("gadgets");
            u.Open(T("Explorer.Columns"));
            await Sql(pg, $"ALTER TABLE {schema}.gadgets ADD COLUMN weight numeric");
            var shop = h.SourceNode("Shop");
            var before = shop.Model;
            u.ChooseFromMenu(u.TreeRow("label"), T("Explorer.RefreshObject"));
            await Until(() => h.Nodes().Any(n => n.Label == "weight"), "the new column");
            shop.Model.ShouldBeSameAs(before, "only the table was reloaded");
            u.TreeRow("weight").ShouldNotBeNull("the table stays open after its refresh");
            h.ViewModel.Factory.Explorer.Selected!.Label.ShouldBe("label");

            // A table dropped outside disappears when refreshed; a schema and a role refresh alone too.
            await Sql(pg, $"CREATE TABLE {schema}.later (id int)");
            u.ChooseFromMenu(u.TreeRow(schema), T("Explorer.RefreshObject"));
            await Until(() => h.Nodes().Any(n => n.Label == "later"), "the table created outside");
            await Sql(pg, $"DROP TABLE {schema}.gadgets");
            u.ChooseFromMenu(u.TreeRow("gadgets"), T("Explorer.RefreshObject"));
            await Until(() => !h.Nodes().Any(n => n.Label == "gadgets"), "the dropped table to go");
            await Sql(pg, $"COMMENT ON ROLE dude IS 'refreshed {schema}'");
            u.Open(T("Explorer.Roles"));
            u.ChooseFromMenu(u.TreeRow("dude"), T("Explorer.RefreshObject"));
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Label == "dude" && n.Model.Comment == $"refreshed {schema}"), "the role comment");
        }
        finally
        {
            await Sql(pg, $"DROP SCHEMA {schema} CASCADE; COMMENT ON ROLE dude IS NULL;");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0179", "UIUX-0087")]
    public async Task Properties_panel_describes_the_selected_node_and_the_server()
    {
        var schema = Unique("props");
        await Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.boxes (id int PRIMARY KEY, size numeric(6,2) DEFAULT 1); COMMENT ON TABLE {schema}.boxes IS 'cardboard';");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h, folder: "Local");
            var rows = h.ViewModel.Factory.Properties.Rows;
            u.Click(u.Find<ToggleButton>(T("Properties.Title")));
            u.Click(u.TreeRow("Local"));
            rows.ShouldContain(new PropertyRow(T("DataSource.Folder"), "Local"));
            u.Click(u.TreeRow("Shop"));
            rows.ShouldContain(new PropertyRow(T("DataSource.Host"), pg.Host));
            await u.ExpandSource(h, "Shop");
            rows.ShouldContain(new PropertyRow(T("Properties.Server"), string.Empty, IsHeader: true));
            rows.ShouldContain(new PropertyRow(T("Properties.Product"), "PostgreSQL"));
            rows.Single(r => r.Name == T("Properties.Version")).Value.ShouldStartWith("18");
            h.Screenshot("explorer-properties-server");

            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("boxes"));
            rows.ShouldContain(new PropertyRow(T("Properties.Owner"), "dude"));
            rows.ShouldContain(new PropertyRow(T("DataSource.Comment"), "cardboard"));
            rows.ShouldContain(new PropertyRow(T("Properties.Reference"), $"{schema}.boxes"));
            u.Open("boxes");
            u.Open(T("Explorer.Columns"));
            u.Click(u.TreeRow("size"));
            rows.ShouldContain(new PropertyRow(T("Properties.DataType"), "numeric(6,2)"));
            rows.ShouldContain(new PropertyRow(T("Properties.Default"), "1"));
            u.Open(T("Explorer.Keys"));
            u.Click(u.TreeRow("boxes_pkey"));
            rows.ShouldContain(new PropertyRow(T("Properties.Columns"), "id"));
            u.Open(T("Explorer.Roles"));
            u.Click(u.TreeRow("dude"));
            rows.ShouldContain(new PropertyRow("superuser", "true"));
            rows.ShouldContain(new PropertyRow("login", "true"));
            u.Click(u.TreeRow(T("Explorer.CurrentDatabase")));
            rows.ShouldContain(new PropertyRow("encoding", "UTF8"));
            h.Screenshot("explorer-properties-object");

            // The rows can be picked to select and copy their text.
            u.Click(u.Find<ListBox>(T("Properties.Title")));
        }
        finally
        {
            await Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0079", "EXPL-0018", "CONN-0125", "CONN-0326", "EXPL-0117", "EXPL-0181", "EXPL-0101", "EXPL-0039", "EXPL-0174", "EXPL-0038")]
    public async Task Toolbar_menus_double_click_filter_and_keys_work_on_data_sources_and_objects()
    {
        using var h = new Harness();
        var u = new User(h);
        var explorer = h.ViewModel.Factory.Explorer;

        // With no data sources, the empty state offers to create one.
        var empty = h.Window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == T("Explorer.NewConnection"));
        u.Click(empty);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().IsNew.ShouldBeTrue();

        // Expanding a data source connects and shows its objects with row counts.
        var source = pg.Add(h);
        pg.Add(h, "Spare");
        var node = await u.ExpandSource(h, "Shop");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.TreeRow("orders").ShouldNotBeNull();
        u.TreeRow("~3 rows").ShouldNotBeNull();

        // Toolbar: edit, refresh, open console, disconnect act on the selected data source.
        u.Click(u.TreeRow("Shop"));
        u.Click(u.Find<Button>(T("Explorer.Edit")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().DataSourceId.ShouldBe(source.Id);
        u.Click(u.TreeRow("Shop"));
        var model = node.Model;
        u.Click(u.Find<Button>(T("Explorer.Refresh")));
        await Until(() => node is { IsLoading: false, Model: not null } && node.Model != model, "the refresh");
        u.Click(u.TreeRow("Shop"));
        u.Click(u.Find<Button>(T("Explorer.Console")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(source.Id);
        u.Click(u.TreeRow("Shop"));
        u.Click(u.Find<Button>(T("Explorer.Disconnect")));
        await Until(() => !node.IsConnected, "the disconnect");
        node.IsExpanded.ShouldBeFalse();

        // Double-click opens a table in the data editor; on other rows it opens and closes them.
        node = await u.ExpandSource(h, "Shop");
        u.Open("sales");
        var group = h.Nodes().OfType<GroupNode>().First(g => g.Label == T("Explorer.Views"));
        u.DoubleClick(u.TreeRow(T("Explorer.Views")));
        group.IsExpanded.ShouldBeTrue();
        u.DoubleClick(u.TreeRow(T("Explorer.Views")));
        group.IsExpanded.ShouldBeFalse();
        u.Open(T("Explorer.Tables"));
        u.DoubleClick(u.TreeRow("customers"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Name.ShouldBe("customers");
        h.Nodes().Single(n => n.Label == "customers").IsExpanded.ShouldBeFalse("opening a table does not unfold it");

        // Menu: Open and Query in console.
        u.ChooseFromMenu(u.TreeRow("notes"), T("Explorer.Open"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Name.ShouldBe("notes");
        u.ChooseFromMenu(u.TreeRow("notes"), T("Explorer.QueryInConsole"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe("SELECT * FROM sales.notes;");
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Refresh"));
        await Until(() => node is { IsLoading: false, Model: not null }, "the menu refresh");

        // Keys: Up and Down move, Right opens, Left closes.
        u.ToggleExpanded("Shop");
        u.Click(u.TreeRow("Spare"));
        explorer.Selected!.Label.ShouldBe("Spare");
        u.Press(PhysicalKey.ArrowUp);
        explorer.Selected!.Label.ShouldBe("Shop");
        u.Press(PhysicalKey.ArrowRight);
        node.IsExpanded.ShouldBeTrue();
        u.Press(PhysicalKey.ArrowLeft);
        node.IsExpanded.ShouldBeFalse();
        u.Press(PhysicalKey.ArrowDown);
        explorer.Selected!.Label.ShouldBe("Spare");

        // The menu disconnects too, and starts a new connection.
        u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Disconnect"));
        await Until(() => !node.IsConnected, "the disconnect from the menu");
        u.ChooseFromMenu(u.TreeRow("Spare"), T("Explorer.NewConnection"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().IsNew.ShouldBeTrue();

        // Typing in the filter narrows the data sources.
        u.TypeInto(T("Explorer.Filter"), "spa");
        explorer.Roots.Select(r => r.Label).ShouldBe(["Spare"]);
        u.TypeInto(T("Explorer.Filter"), string.Empty);
        explorer.Roots.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("CONN-0326", "CONN-0049", "CONN-0211", "CONN-0047", "UIUX-0131")]
    public async Task Duplicate_delete_password_prompt_and_appearance_dialog_answer_to_buttons_and_keys()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var source = pg.Add(h, "Asked", password: PasswordSource.Prompt);

        // The password prompt: masked typing, "Save password", Cancel and Escape.
        u.ToggleExpanded("Asked");
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password prompt");
        u.Click(u.Find<Button>(T("Common.Cancel")));
        var node = h.SourceNode("Asked");
        await Until(() => !node.IsLoading && node.Error is not null, "the cancelled connection");
        u.ToggleExpanded("Asked");
        u.ToggleExpanded("Asked");
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password prompt again");
        u.Press(PhysicalKey.Escape);
        await Until(() => !node.IsLoading && node.Error is not null, "the escaped connection");
        u.ToggleExpanded("Asked");
        u.ToggleExpanded("Asked");
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password prompt a third time");
        var box = h.Window.FindControl<TextBox>("PromptText")!;
        u.TypeInto(box, PostgresUi.Password);
        box.RevealPassword.ShouldBeFalse();
        u.Check(T("DataSource.SavePassword"), false);
        u.Check(T("DataSource.SavePassword"));
        u.Click(u.Find<Button>(T("Common.Ok")));
        await Until(() => node is { IsConnected: true, IsLoading: false }, "the connection");

        // Duplicate, then delete: No and Escape keep it, Yes deletes it.
        u.ChooseFromMenu(u.TreeRow("Asked"), T("Explorer.Duplicate"));
        var copy = store.All.Single(s => s.Id != source.Id);
        u.ChooseFromMenu(u.TreeRow(copy.Name), T("Explorer.Delete"));
        u.Click(u.Find<Button>("ConfirmNo"));
        store.Find(copy.Id).ShouldNotBeNull();
        u.ChooseFromMenu(u.TreeRow(copy.Name), T("Explorer.Delete"));
        u.Press(PhysicalKey.Escape);
        store.Find(copy.Id).ShouldNotBeNull();
        u.ChooseFromMenu(u.TreeRow(copy.Name), T("Explorer.Delete"));
        u.Click(u.Find<Button>("ConfirmYes"));
        store.Find(copy.Id).ShouldBeNull();

        // Colour and icon: "Default icon" goes back to the type's icon; Cancel keeps what was there.
        store.Save(store.Find(source.Id)! with { Icon = "Rocket" });
        u.ChooseFromMenu(u.TreeRow("Asked"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>(T("Appearance.DefaultIcon")));
        h.ViewModel.Appearance.PreviewIcon.ShouldBe("Database");
        u.Click(u.Find<Button>(T("Common.Cancel")));
        store.Find(source.Id)!.Icon.ShouldBe("Rocket");
        u.ChooseFromMenu(u.TreeRow("Asked"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>(T("Appearance.DefaultIcon")));
        u.Click("AppearanceOk");
        store.Find(source.Id)!.Icon.ShouldBeNull();
    }
}

/// <summary>Managing many data sources at once, as a user does it: bulk edit, favourites, order, passwords, export and import.</summary>
public class ExplorerDataSourceUiTests
{
    private static ExplorerToolViewModel Explorer(Harness h) => h.ViewModel.Factory.Explorer;

    private static void SelectTwo(User u, string first, string second)
    {
        u.Click(u.TreeRow(first));
        u.Click(u.TreeRow(second), modifiers: RawInputModifiers.Control);
    }

    [AvaloniaFact]
    [Feature("CONN-0186", "EXPL-0137", "EXPL-0218", "CONN-0257")]
    public void Several_selected_data_sources_change_type_read_only_folder_and_are_deleted_together()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var alpha = store.Save(new DataSource { Name = "alpha", Host = "a" });
        var beta = store.Save(new DataSource { Name = "beta", Host = "b" });
        var gamma = store.Save(new DataSource { Name = "gamma", Host = "c" });

        SelectTwo(u, "alpha", "beta");
        Explorer(h).SelectedSourceNodes.Select(n => n.Label).ShouldBe(["alpha", "beta"], ignoreOrder: true);
        h.Screenshot("explorer-multi-select");
        u.ChooseFromSubmenu(u.TreeRow("beta"), T("Explorer.Organise"), T("Explorer.SetType"), ConnectionTypes.Production);
        store.Find(alpha.Id)!.ConnectionType.ShouldBe(ConnectionTypes.Production);
        store.Find(beta.Id)!.ConnectionType.ShouldBe(ConnectionTypes.Production);
        store.Find(gamma.Id)!.ConnectionType.ShouldBe(ConnectionTypes.Development);

        SelectTwo(u, "alpha", "beta");
        u.ChooseFromSubmenu(u.TreeRow("beta"), T("Explorer.Organise"), T("Explorer.MakeReadOnly"));
        store.All.Where(s => s.ReadOnly).Select(s => s.Name).ShouldBe(["alpha", "beta"], ignoreOrder: true);
        SelectTwo(u, "alpha", "beta");
        u.ChooseFromSubmenu(u.TreeRow("alpha"), T("Explorer.Organise"), T("Explorer.MakeWritable"));
        store.All.Any(s => s.ReadOnly).ShouldBeFalse();

        SelectTwo(u, "alpha", "beta");
        u.ChooseFromMenu(u.TreeRow("alpha"), T("Explorer.MoveTo"));
        u.Answer("Team");
        store.InFolder("Team").Select(s => s.Name).ShouldBe(["alpha", "beta"], ignoreOrder: true);

        // Deleting several asks once; No and Escape keep them, Yes removes them all.
        SelectTwo(u, "alpha", "beta");
        u.ChooseFromMenu(u.TreeRow("alpha"), T("Explorer.Delete"));
        h.ViewModel.Confirm.Message.ShouldBe(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Explorer.DeleteManyConfirm"), 2));
        u.Press(PhysicalKey.Escape);
        store.All.Count.ShouldBe(3);
        SelectTwo(u, "alpha", "beta");
        u.ChooseFromMenu(u.TreeRow("alpha"), T("Explorer.Delete"));
        u.Click(u.Find<Button>("ConfirmYes"));
        store.All.ShouldHaveSingleItem().Name.ShouldBe("gamma");
    }

    [AvaloniaFact]
    [Feature("UIUX-0096", "EXPL-0054", "EXPL-0019", "CONN-0031")]
    public void Favourites_come_first_data_sources_reorder_by_dragging_and_saved_passwords_can_be_forgotten()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var one = store.Save(new DataSource { Name = "one" });
        store.Save(new DataSource { Name = "two" });
        var three = store.Save(new DataSource { Name = "three" });

        // Dropping a data source on another puts it just before that one.
        var data = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(Views.ExplorerToolView.NodeFormat, "source:" + three.Id.ToString("N"));
        data.Add(item);
        u.Drag(u.TreeRow("three"), data, u.TreeRow("one"));
        store.All.Select(s => s.Name).ShouldBe(["three", "one", "two"]);
        Explorer(h).Roots.Select(r => r.Label).ShouldBe(["three", "one", "two"]);

        // A starred data source shows a star and comes first; the star filter shows only favourites.
        u.ChooseFromSubmenu(u.TreeRow("two"), T("Explorer.Organise"), T("Explorer.Star"));
        store.Find(store.FindByName("two")!.Id)!.Starred.ShouldBeTrue();
        Explorer(h).Roots.Select(r => r.Label).ShouldBe(["two", "three", "one"]);
        u.TreeRow("two").GetVisualParent()!.GetVisualDescendants().OfType<Icon>().Any(i => i.Kind == "Star" && i.IsEffectivelyVisible).ShouldBeTrue();
        u.Click(u.Find<ToggleButton>(T("Explorer.OnlyFavourites")));
        Explorer(h).Roots.Select(r => r.Label).ShouldBe(["two"]);
        h.Screenshot("explorer-favourites");
        u.Click(u.Find<ToggleButton>(T("Explorer.OnlyFavourites")));
        Explorer(h).Roots.Count.ShouldBe(3);
        u.ChooseFromSubmenu(u.TreeRow("two"), T("Explorer.Organise"), T("Explorer.Unstar"));
        store.All.Any(s => s.Starred).ShouldBeFalse();

        // Double-clicking an empty folder opens and closes it.
        u.Click(u.Find<Button>(T("Explorer.NewFolder")));
        u.Answer("Empty");
        var empty = h.Nodes().OfType<FolderNode>().Single(f => f.Label == "Empty");
        var open = empty.IsExpanded;
        u.DoubleClick(u.TreeRow("Empty"));
        empty.IsExpanded.ShouldBe(!open);

        // Forgetting the saved password removes it from the secret store.
        h.Services.Secrets.Set(one.SecretKey, "hunter2");
        u.Click(u.TreeRow("one"));
        h.ViewModel.Factory.Explorer.SelectedSourceNodes.Select(n => n.Source.Id).ShouldBe([one.Id]);
        u.ChooseFromSubmenu(u.TreeRow("one"), T("Explorer.Organise"), T("Explorer.ForgetPassword"));
        h.Services.Secrets.Get(one.SecretKey).ShouldBeNull();
        h.Services.Notifications.History.ShouldContain(n => n.Message.Contains("one", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    [Feature("CONN-0052", "CONN-0124")]
    public async Task Data_sources_are_exported_and_imported_through_the_clipboard_and_zip_files_with_their_passwords()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        var crm = store.Save(new DataSource { Name = "crm", Host = "crm.example", Folder = "Work" });
        h.Services.Secrets.Set(crm.SecretKey, "s3cret-db");

        // The clipboard: copy, then paste as a new data source (without passwords).
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ExportClipboard"));
        (await h.ClipboardText()).ShouldNotBeNull().ShouldContain("crm.example");
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ImportClipboard"));
        await Until(() => store.All.Count == 2, "the pasted data source");
        var pasted = store.FindByName("crm (2)").ShouldNotBeNull();
        pasted.Host.ShouldBe("crm.example");
        h.Services.Secrets.Get(pasted.SecretKey).ShouldBeNull();
        await h.SetClipboardText("not a data source");
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ImportClipboard"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Severity == Core.Notifications.NotificationSeverity.Error), "the import error");
        await h.SetClipboardText(string.Empty);
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ImportClipboard"));
        await Until(() => h.Services.Notifications.History.Any(n => n.Message == T("Explorer.ClipboardEmpty")), "the empty clipboard warning");

        // A ZIP file chosen in the file chooser; a password puts the saved passwords in, encrypted.
        var file = Path.Combine(h.Root, "export.zip");
        string? chosen = null;
        Explorer(h).PickFile = _ => Task.FromResult(chosen);
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse("nothing is asked when the file chooser is cancelled");
        chosen = file;
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password question");
        h.ViewModel.Prompt.IsSecret.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        File.Exists(file).ShouldBeFalse("cancelling the password question cancels the export");
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password question");
        u.Answer("zip-pass");
        await Until(() => File.Exists(file), "the export file");

        store.Remove(crm.Id, h.Services.Secrets);
        store.Remove(pasted.Id);
        store.Save(new DataSource { Name = "other" });
        u.ChooseFromSubmenu(u.TreeRow("other"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the import password question");
        u.Answer("wrong");
        await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains("Wrong password", StringComparison.Ordinal)), "the wrong password error");
        store.FindByName("crm").ShouldBeNull();
        u.ChooseFromSubmenu(u.TreeRow("other"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the import password question");
        u.Answer("zip-pass");
        await Until(() => store.FindByName("crm") is not null, "the imported data source");
        var imported = store.FindByName("crm")!;
        imported.Folder.ShouldBe("Work");
        h.Services.Secrets.Get(imported.SecretKey).ShouldBe("s3cret-db");

        // Without a password the file has no saved passwords, and importing it asks nothing.
        var plain = Path.Combine(h.Root, "plain.zip");
        chosen = plain;
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ExportFile"));
        await Until(() => h.ViewModel.Prompt.IsOpen, "the password question");
        u.Answer(string.Empty);
        await Until(() => File.Exists(plain), "the export without passwords");
        u.ChooseFromSubmenu(u.TreeRow("crm"), T("Explorer.ImportExport"), T("Explorer.ImportFile"));
        await Until(() => store.FindByName("crm (2)") is not null, "the second import");
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        h.Services.Secrets.Get(store.FindByName("crm (2)")!.SecretKey).ShouldBeNull();
    }
}
