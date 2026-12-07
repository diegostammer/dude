using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Object designer forms end to end, from the explorer: new databases and schemas, materialized views with refresh,
/// functions and triggers (created, edited, dropped), partitioned tables and partitions (created, edited, detached),
/// and SQL templates opened in a console.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class DesignUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    private static DesignDocumentViewModel Form(Harness h) => h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();

    private static async Task Run(User u, DesignDocumentViewModel form)
    {
        u.Click(u.Find<Button>(T("Design.Run")));
        await Until(() => !form.IsRunning && form.Status.Length > 0, "the statement to run");
        form.StatusIsError.ShouldBeFalse(form.Status);
    }

    /// <summary>
    /// Right-clicks a row and picks an entry of its "Actions" sub-menu. Right after the explorer reloaded, the row may
    /// still be the one of the old tree: the user closes the menu and tries again.
    /// </summary>
    private static Task ChooseAction(User u, string row, string action) => ChooseFromRow(u, row, T("Explorer.ObjectActions"), action);

    /// <summary>Right-clicks a row and picks an entry of one of its sub-menus, trying again while the explorer reloads.</summary>
    private static async Task ChooseFromRow(User u, string row, string menu, string item)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                u.ChooseFromSubmenu(u.TreeRow(row), menu, item);
                return;
            }
            catch (InvalidOperationException) when (attempt < 5)
            {
                u.Press(Avalonia.Input.PhysicalKey.Escape);
                u.Press(Avalonia.Input.PhysicalKey.Escape);
                await Task.Delay(200);
                Harness.Pump();
            }
        }
    }

    /// <summary>Waits until an explorer action (and the reload after it) has finished.</summary>
    private static Task ActionDone(Harness h) =>
        Until(() => !h.ViewModel.Factory.Explorer.RunObjectActionCommand.IsRunning && h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), "the action");

    /// <summary>Waits until the explorer has reloaded and holds a node with this label (shown once its parents are opened).</summary>
    private static Task Shows(Harness h, string label) =>
        Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading) && h.Nodes().Any(n => n.Label == label), label + " in the explorer");

    [AvaloniaFact]
    [Feature("DSGN-0020")]
    public async Task Databases_and_schemas_are_created_from_the_tree_with_their_options()
    {
        var database = Unique("designed");
        var schema = Unique("crm");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.NewObject"), T("Design.Kind.database"));
            var form = Form(h);
            form.Title.ShouldBe(T("Design.NewTitle").Replace("{0}", T("Design.Kind.database"), StringComparison.Ordinal));
            form.CanRun.ShouldBeFalse("a name is required");
            u.Fill(T("Design.Field.name"), database);
            u.Fill(T("Design.Field.owner"), "dude");
            u.Fill(T("Design.Field.template"), "template0");
            u.Fill(T("Design.Field.encoding"), "UTF8");
            u.Fill(T("Design.Field.tablespace"), "pg_default");
            u.Fill(T("Design.Field.connectionLimit"), "3");
            u.Check(T("Design.Field.allowConnections"), false);
            u.Check(T("Design.Field.isTemplate"));
            u.Check(T("Design.Field.isTemplate"), false);
            form.Sql.ShouldBe($"CREATE DATABASE {database} OWNER dude TEMPLATE template0 ENCODING 'UTF8' TABLESPACE pg_default ALLOW_CONNECTIONS false CONNECTION LIMIT 3;");
            h.Screenshot("design-database");
            await Run(u, form);
            (await Scalar(pg, $"SELECT datconnlimit FROM pg_database WHERE datname = '{database}'")).ShouldBe(3);
            (await Scalar(pg, $"SELECT datallowconn FROM pg_database WHERE datname = '{database}'")).ShouldBe(false);

            // A schema in the connected database, with its owner and a comment; it also opens in a console.
            await ChooseFromRow(u, T("Explorer.CurrentDatabase"), T("Explorer.NewObject"), T("Design.Kind.schema")); // the tree reloads after the new database
            var schemaForm = Form(h);
            u.Fill(T("Design.Field.name"), schema);
            u.Fill(T("Design.Field.owner"), "dude");
            u.Fill(T("Design.Field.comment"), "customers");
            schemaForm.Sql.ShouldBe($"CREATE SCHEMA {schema} AUTHORIZATION dude;\nCOMMENT ON SCHEMA {schema} IS 'customers';");
            await Run(u, schemaForm);
            await Shows(h, schema);
            (await Scalar(pg, $"SELECT obj_description('{schema}'::regnamespace)")).ShouldBe("customers");
            h.ViewModel.Factory.Show(schemaForm);
            u.Click(T("Ddl.OpenInConsole"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(schemaForm.Sql);

            // Running it again fails with the server's message.
            h.ViewModel.Factory.Show(schemaForm);
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !schemaForm.IsRunning && schemaForm.StatusIsError, "the error");
            schemaForm.Status.ShouldContain("already exists");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA IF EXISTS {schema}");
            await DropDatabase(pg, database);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0087")]
    public async Task Materialized_views_are_created_and_refreshed_from_the_tree()
    {
        var schema = Unique("mv");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.sales (id int PRIMARY KEY, amount int); INSERT INTO {schema}.sales VALUES (1, 10), (2, 20);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.NewObject"), T("Design.Kind.materialized-view"));
            var form = Form(h);
            u.Fill(T("Design.Field.name"), "totals");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.query")), $"SELECT sum(amount) AS total FROM {schema}.sales");
            u.Fill(T("Design.Field.tablespace"), "pg_default");
            u.Check(T("Design.Field.withData"), false);
            form.Sql.ShouldBe($"CREATE MATERIALIZED VIEW {schema}.totals TABLESPACE pg_default AS\nSELECT sum(amount) AS total FROM {schema}.sales\nWITH NO DATA;");
            await Run(u, form);
            (await Scalar(pg, $"SELECT ispopulated FROM pg_matviews WHERE schemaname = '{schema}'")).ShouldBe(false);

            await Shows(h, schema); // the explorer refreshes after the run
            u.Open(schema);
            await Shows(h, T("Explorer.MaterializedViews"));
            u.Open(T("Explorer.MaterializedViews"));
            await ChooseAction(u, "totals", T("Design.Action.refresh"));
            await ActionDone(h);
            await UntilAsync(async () => await Scalar(pg, $"SELECT ispopulated FROM pg_matviews WHERE schemaname = '{schema}'") is true, "the refresh");
            (await Scalar(pg, $"SELECT total FROM {schema}.totals")).ShouldBe(30L);

            // Refreshing concurrently needs a unique index: the server's error is reported.
            await Shows(h, "totals");
            u.Open(schema);
            u.Open(T("Explorer.MaterializedViews"));
            await ChooseAction(u, "totals", T("Design.Action.refresh-concurrently"));
            await ActionDone(h);
            await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains("concurrently", StringComparison.Ordinal)), "the error");

            // Dropping asks first.
            await Shows(h, "totals");
            u.Open(schema);
            u.Open(T("Explorer.MaterializedViews"));
            await ChooseAction(u, "totals", T("Design.Action.drop"));
            h.ViewModel.Confirm.Message.ShouldContain($"DROP MATERIALIZED VIEW {schema}.totals;");
            u.Click(u.Find<Button>("ConfirmYes"));
            await ActionDone(h);
            await UntilAsync(async () => await Scalar(pg, $"SELECT count(*) FROM pg_matviews WHERE schemaname = '{schema}'") is 0L, "the drop");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0038")]
    public async Task Trigger_functions_and_triggers_are_created_edited_and_dropped()
    {
        var schema = Unique("trg");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.items (id int, touched timestamptz);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.NewObject"), T("Design.Kind.function"));
            var function = Form(h);
            u.Fill(T("Design.Field.name"), "touch");
            u.Fill(T("Design.Field.arguments"), string.Empty);
            u.Fill(T("Design.Field.returns"), "trigger");
            u.Pick(T("Design.Field.language"), "plpgsql");
            u.Pick(T("Design.Field.volatility"), "volatile");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.body")), "BEGIN\nNEW.touched := now();\nRETURN NEW;\nEND;");
            await Run(u, function);

            await Shows(h, schema);
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("items"), T("Explorer.NewObject"), T("Design.Kind.trigger"));
            var trigger = Form(h);
            u.Fill(T("Design.Field.name"), "touch_items");
            u.Pick(T("Design.Field.timing"), "BEFORE");
            u.Check(T("Design.Field.onUpdate"));
            u.Check(T("Design.Field.onDelete"));
            u.Check(T("Design.Field.onDelete"), false);
            u.Check(T("Design.Field.onTruncate"));
            u.Check(T("Design.Field.onTruncate"), false);
            u.Pick(T("Design.Field.level"), "ROW");
            u.Fill(T("Design.Field.condition"), "NEW.id IS NOT NULL");
            u.Pick(T("Design.Field.function"), $"{schema}.touch");
            trigger.Sql.ShouldBe($"CREATE TRIGGER touch_items BEFORE INSERT OR UPDATE ON {schema}.items FOR EACH ROW WHEN (NEW.id IS NOT NULL) EXECUTE FUNCTION {schema}.touch();");
            h.Screenshot("design-trigger");
            await Run(u, trigger);
            await ExplorerUiTests.Sql(pg, $"INSERT INTO {schema}.items (id) VALUES (1)");
            (await Scalar(pg, $"SELECT touched IS NOT NULL FROM {schema}.items")).ShouldBe(true);

            // Edit the trigger: it is dropped and created again with the new definition.
            await Shows(h, "items");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("items");
            u.Open(T("Explorer.Triggers"));
            u.ChooseFromMenu(u.TreeRow("touch_items"), T("Explorer.EditObject"));
            var edit = Form(h);
            edit.Title.ShouldBe(T("Design.EditTitle").Replace("{0}", "touch_items", StringComparison.Ordinal));
            u.Check(T("Design.Field.onInsert"), false);
            await Run(u, edit);
            (await Scalar(pg, $"SELECT pg_get_triggerdef(oid) FROM pg_trigger WHERE tgname = 'touch_items'")).ShouldBe(
                $"CREATE TRIGGER touch_items BEFORE UPDATE ON {schema}.items FOR EACH ROW WHEN ((new.id IS NOT NULL)) EXECUTE FUNCTION {schema}.touch()");

            // Edit the function's body, then drop the trigger.
            await Shows(h, schema);
            u.Open(schema);
            u.Open(T("Explorer.Functions"));
            u.ChooseFromMenu(u.TreeRow("touch"), T("Explorer.EditObject"));
            var editFunction = Form(h);
            editFunction.Values()["body"].ShouldContain("NEW.touched := now();");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.body")), "BEGIN\nRETURN NEW;\nEND;");
            await Run(u, editFunction);
            (await Scalar(pg, $"SELECT prosrc FROM pg_proc WHERE proname = 'touch' AND pronamespace = '{schema}'::regnamespace")).ShouldBe("\nBEGIN\nRETURN NEW;\nEND;\n");

            await Shows(h, schema);
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.Open("items");
            u.Open(T("Explorer.Triggers"));
            await ChooseAction(u, "touch_items", T("Design.Action.drop"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await ActionDone(h);
            await UntilAsync(async () => await Scalar(pg, "SELECT count(*) FROM pg_trigger WHERE tgname = 'touch_items'") is 0L, "the drop");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0009", "DSGN-0039")]
    public async Task Partitioned_tables_and_partitions_are_created_edited_detached_and_dropped()
    {
        var schema = Unique("part");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(schema), T("Explorer.NewObject"), T("Design.Kind.partitioned-table"));
            var table = Form(h);
            u.Fill(T("Design.Field.name"), "events");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.columns")), "id bigint NOT NULL,\nat date NOT NULL");
            u.Pick(T("Design.Field.strategy"), "RANGE");
            u.Fill(T("Design.Field.partitionKey"), "at");
            await Run(u, table);

            await Shows(h, schema);
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("events"), T("Explorer.NewObject"), T("Design.Kind.partition"));
            var partition = Form(h);
            u.Fill(T("Design.Field.name"), "events_2026");
            u.Fill(T("Design.Field.from"), "'2026-01-01'");
            u.Fill(T("Design.Field.to"), "'2027-01-01'");
            partition.Sql.ShouldBe($"CREATE TABLE {schema}.events_2026 PARTITION OF {schema}.events FOR VALUES FROM ('2026-01-01') TO ('2027-01-01');");
            h.Screenshot("design-partition");
            await Run(u, partition);

            await Shows(h, "events");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("events"), T("Explorer.NewObject"), T("Design.Kind.partition"));
            var rest = Form(h);
            u.Fill(T("Design.Field.name"), "events_rest");
            u.Check(T("Design.Field.default"));
            u.TryFind<TextBox>(T("Design.Field.from")).ShouldBeNull("a default partition has no bounds");
            await Run(u, rest);

            // Change the bounds of a partition (it is detached and attached again).
            await Shows(h, "events_2026");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("events_2026"), T("Explorer.EditObject"));
            var edit = Form(h);
            u.Fill(T("Design.Field.to"), "'2026-07-01'");
            await Run(u, edit);
            (await Scalar(pg, $"SELECT pg_get_expr(relpartbound, oid) FROM pg_class WHERE oid = '{schema}.events_2026'::regclass")).ShouldBe("FOR VALUES FROM ('2026-01-01') TO ('2026-07-01')");

            // Detach the default partition, then drop the partitioned table with what depends on it.
            await Shows(h, "events_rest");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            await ChooseAction(u, "events_rest", T("Design.Action.detach"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await ActionDone(h);
            await UntilAsync(async () => await Scalar(pg, $"SELECT relispartition FROM pg_class WHERE oid = '{schema}.events_rest'::regclass") is false, "the detach");
            await Shows(h, "events");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            await ChooseAction(u, "events", T("Design.Action.drop-cascade"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await ActionDone(h);
            await UntilAsync(async () => await Scalar(pg, $"SELECT count(*) FROM pg_class WHERE relname = 'events' AND relnamespace = '{schema}'::regnamespace") is 0L, "the drop");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("CODE-0036")]
    public async Task Sql_templates_open_in_a_console_with_the_selected_names()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Open("sales");
        u.Open(T("Explorer.Tables"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.Templates"), T("Design.Template.trigger"));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Id.ShouldBe(source.Id);
        console.Text.ShouldContain("BEFORE INSERT OR UPDATE ON sales.orders");
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.Templates"), T("Design.Template.function"));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldStartWith("CREATE OR REPLACE FUNCTION public.function_name");
    }

    [AvaloniaFact]
    public async Task A_form_run_reloads_the_explorer_only_where_its_data_source_is_open()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var explorer = h.ViewModel.Factory.Explorer;
        var node = h.Nodes().OfType<DataSourceNode>().Single(n => n.Source.Id == source.Id);
        node.IsExpanded.ShouldBeFalse();

        // The data source's row collapsed: the schema is made, the tree is left alone.
        async Task NewSchema(string name)
        {
            explorer.Selected = node;
            explorer.NewObject(Dude.Drivers.PostgreSql.PostgresDesigner.Schema);
            var form = Form(h);
            form.Fields.Single(f => f.Id == "name").Value = name;
            await form.RunCommand.ExecuteAsync(null);
            form.StatusIsError.ShouldBeFalse(form.Status);
        }

        var closed = Unique("ds_closed");
        await NewSchema(closed);
        node.IsLoading.ShouldBeFalse();
        node.IsExpanded.ShouldBeFalse("the tree is left alone");

        // The data source's row gone from the explorer: the form still runs.
        var gone = Unique("ds_gone");
        explorer.Selected = node;
        explorer.NewObject(Dude.Drivers.PostgreSql.PostgresDesigner.Schema);
        var unlisted = Form(h);
        unlisted.Fields.Single(f => f.Id == "name").Value = gone;
        explorer.Roots.Remove(node).ShouldBeTrue();
        await unlisted.RunCommand.ExecuteAsync(null);
        unlisted.StatusIsError.ShouldBeFalse(unlisted.Status);
        (await Scalar(pg, $"SELECT count(*) FROM pg_namespace WHERE nspname IN ('{closed}', '{gone}')")).ShouldBe(2L);
        await Scalar(pg, $"DROP SCHEMA {closed}; DROP SCHEMA {gone}");
    }

    [AvaloniaFact]
    public async Task A_form_nobody_listens_to_still_runs()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        var schema = Unique("ds_alone");
        var designer = Dude.Drivers.PostgreSql.PostgresDesigner.Instance;
        var design = new DesignDocumentViewModel(h.Services, source, designer, designer.NewForm(Dude.Drivers.PostgreSql.PostgresDesigner.Schema, null));
        design.Fields.Single(f => f.Id == "name").Value = schema;
        await design.RunCommand.ExecuteAsync(null);
        design.StatusIsError.ShouldBeFalse(design.Status);
        (await Scalar(pg, $"SELECT count(*) FROM pg_namespace WHERE nspname = '{schema}'")).ShouldBe(1L);
        await h.RunSql(source, $"DROP SCHEMA {schema}");
    }
}

[Collection(PostgresUiCollection.Name)]
public class NewSyntaxUiTests(PostgresUi pg)
{
    [AvaloniaFact]
    [Feature("CODE-0129")]
    public async Task PostgreSQL_18_virtual_columns_and_temporal_keys_show_in_the_DDL()
    {
        var schema = $"pg18_{Guid.NewGuid():N}"[..13];
        await ExplorerUiTests.Sql(pg, $"""
            CREATE EXTENSION IF NOT EXISTS btree_gist;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.rooms (
                id int,
                during daterange,
                price numeric NOT NULL,
                price_with_tax numeric GENERATED ALWAYS AS (price * 1.2) VIRTUAL,
                PRIMARY KEY (id, during WITHOUT OVERLAPS)
            );
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(ExplorerUserExtensions.T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("rooms"), ExplorerUserExtensions.T("Explorer.ShowDdl"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the DDL");
            var ddl = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DefinitionDocumentViewModel>().Text;
            ddl.ShouldContain("price_with_tax numeric GENERATED ALWAYS AS ((price * 1.2)) VIRTUAL");
            ddl.ShouldContain("WITHOUT OVERLAPS");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }
}
