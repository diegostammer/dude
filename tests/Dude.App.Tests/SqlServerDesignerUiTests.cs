using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server objects made, changed and dropped with the designer as a user does: databases, schemas (a new name moves
/// the objects), views, synonyms, sequences, procedures, functions, triggers and indexes (filtered, included columns,
/// columnstore) from the tree's "New" menu, views, triggers and indexes changed from "Edit", the actions of tables,
/// indexes and triggers; templates opened in a console.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDesignerUiTests(SqlServerUi ms)
{
    private const string Orders = "CREATE TABLE dbo.orders (id int PRIMARY KEY, qty int NOT NULL); INSERT dbo.orders VALUES (1, 5), (2, 50);";

    private static DesignDocumentViewModel Form(Harness h) => h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DesignDocumentViewModel>();

    private static async Task Run(User u, DesignDocumentViewModel form)
    {
        u.Click(u.Find<Button>(T("Design.Run")));
        await Until(() => !form.IsRunning && form.Status.Length > 0, "the statement to run");
        form.StatusIsError.ShouldBeFalse(form.Status);
    }

    /// <summary>Opens a row's "Edit" form (its text is read first when the tree has not loaded it).</summary>
    private static async Task<DesignDocumentViewModel> Edit(Harness h, User u, string row)
    {
        u.ChooseFromMenu(u.TreeRow(row), T("Explorer.EditObject"));
        await Until(() => h.ViewModel.Factory.ActiveDocument is DesignDocumentViewModel { Form.Target.Name: var name } && name == row, "the form of " + row);
        return Form(h);
    }

    /// <summary>Waits until the tree has loaded again and shows a row, then opens it.</summary>
    private static async Task OpenShown(Harness h, User u, string label)
    {
        await Shows(h, label);
        u.Open(label);
    }

    /// <summary>Waits until the tree has loaded again and holds a row.</summary>
    private static Task Shows(Harness h, string label) =>
        Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading) && h.Nodes().Any(n => n.Label == label), label + " in the explorer");

    /// <summary>Picks an entry of a row's "Actions" sub-menu once the tree shows the row again; destructive ones are confirmed.</summary>
    private static async Task Act(Harness h, User u, string row, string action, bool confirm = false)
    {
        await Until(() => h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading) && h.Nodes().Any(n => n.Label == row), row + " in the explorer");
        u.ChooseFromSubmenu(u.TreeRow(row), T("Explorer.ObjectActions"), T("Design.Action." + action));
        if (confirm)
        {
            u.Click(u.Find<Button>("ConfirmYes"));
        }

        await Until(() => !h.ViewModel.Factory.Explorer.RunObjectActionCommand.IsRunning && h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), "the action " + action);
        h.Services.Notifications.History.ShouldNotContain(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error);
    }

    [AvaloniaFact]
    [Feature("DSGN-0116", "DSGN-0093")]
    public async Task Databases_schemas_views_and_routines_are_made_with_the_designer()
    {
        var db = await ms.NewDatabaseAsync("dsgn", Orders);
        var other = $"dsgn2_{Guid.NewGuid():N}"[..14];
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");

            // A database with its collation, and a schema of this one.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.NewObject"), T("Design.Kind.database"));
            u.Fill(T("Design.Field.name"), other);
            u.Fill(T("Design.Field.collation"), "Latin1_General_100_CS_AS");
            Form(h).Sql.ShouldBe($"CREATE DATABASE [{other}] COLLATE Latin1_General_100_CS_AS;");
            await Run(u, Form(h));
            (await ms.ScalarAsync($"SELECT collation_name FROM sys.databases WHERE name = '{other}'", "master")).ShouldBe("Latin1_General_100_CS_AS");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.NewObject"), T("Design.Kind.schema"));
            u.Fill(T("Design.Field.name"), "sales");
            u.Fill(T("Design.Field.owner"), "dbo");
            h.Screenshot("mssql-design-schema");
            await Run(u, Form(h));

            // A schema-bound view with its check option, then its text changed.
            await OpenShown(h, u, "dbo");
            u.ChooseFromSubmenu(u.TreeRow("dbo"), T("Explorer.NewObject"), T("Design.Kind.view"));
            u.Fill(T("Design.Field.name"), "big_orders");
            u.Check(T("Design.Field.schemaBinding"));
            u.Check(T("Design.Field.checkOption"));
            u.TypeInto(u.Find<TextBox>(T("Design.Field.query")), "SELECT id, qty FROM dbo.orders WHERE qty > 10");
            Form(h).Sql.ShouldBe("CREATE VIEW dbo.big_orders WITH SCHEMABINDING AS\nSELECT id, qty FROM dbo.orders WHERE qty > 10\nWITH CHECK OPTION;");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT CONCAT(OBJECTPROPERTY(OBJECT_ID('dbo.big_orders'), 'IsSchemaBound'), (SELECT COUNT(*) FROM dbo.big_orders))", db)).ShouldBe("11");
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Views"));
            var edit = await Edit(h, u, "big_orders");
            edit.Values()["definition"].ShouldStartWith("CREATE OR ALTER VIEW dbo.big_orders WITH SCHEMABINDING AS");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.definition")), "CREATE OR ALTER VIEW dbo.big_orders AS SELECT id FROM dbo.orders WHERE qty > 100");
            await Run(u, edit);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.big_orders", db)).ShouldBe(0);

            // A sequence, a procedure run as its owner and a function.
            await OpenShown(h, u, "dbo");
            u.ChooseFromSubmenu(u.TreeRow("dbo"), T("Explorer.NewObject"), T("Design.Kind.sequence"));
            u.Fill(T("Design.Field.name"), "tickets");
            u.Fill(T("Design.Field.start"), "10");
            u.Fill(T("Design.Field.minValue"), "10");
            u.Fill(T("Design.Field.maxValue"), "20");
            u.Check(T("Design.Field.cycle"));
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT CONCAT(NEXT VALUE FOR dbo.tickets, '/', (SELECT is_cycling FROM sys.sequences WHERE name = 'tickets'))", db)).ShouldBe("10/1");
            u.ChooseFromSubmenu(u.TreeRow("dbo"), T("Explorer.NewObject"), T("Design.Kind.procedure"));
            u.Fill(T("Design.Field.name"), "count_big");
            u.Fill(T("Design.Field.arguments"), "@min int");
            u.Pick(T("Design.Field.security"), "OWNER");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.body")), "SELECT COUNT(*) FROM dbo.orders WHERE qty > @min;");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT execute_as_principal_id FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.count_big')", db)).ShouldBe(-2);
            u.ChooseFromSubmenu(u.TreeRow("dbo"), T("Explorer.NewObject"), T("Design.Kind.function"));
            u.Fill(T("Design.Field.name"), "twice");
            u.Fill(T("Design.Field.arguments"), "@n int");
            u.Fill(T("Design.Field.returns"), "int");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.body")), "BEGIN\n    RETURN @n * 2;\nEND");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT dbo.twice(4)", db)).ShouldBe(8);

            // A synonym in the new schema; a new name for the schema moves it (in batches of their own).
            await Shows(h, "sales");
            u.ChooseFromSubmenu(u.TreeRow("sales"), T("Explorer.NewObject"), T("Design.Kind.synonym"));
            u.Fill(T("Design.Field.name"), "all_orders");
            u.Fill(T("Design.Field.synonymFor"), "dbo.orders");
            await Run(u, Form(h));
            await Shows(h, "sales");
            await Edit(h, u, "sales");
            u.Fill(T("Design.Field.name"), "sales2");
            Form(h).Sql.ShouldContain("GO\nALTER SCHEMA [sales2] TRANSFER sales.all_orders;\nDROP SCHEMA [sales];");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT CONCAT(COUNT(*), SCHEMA_ID('sales')) FROM sales2.all_orders", db)).ShouldBe("2");

            // Dropping asks first.
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Views"));
            await Act(h, u, "big_orders", "drop", confirm: true);
            (await ms.ScalarAsync("SELECT OBJECT_ID('dbo.big_orders')", db)).ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.DropDatabaseAsync(other);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0028", "DSGN-0093")]
    public async Task Triggers_indexes_and_table_actions_on_sql_server()
    {
        var db = await ms.NewDatabaseAsync("dsgi", Orders);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));

            // A trigger for inserts and updates, disabled from its actions and changed as its text.
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.NewObject"), T("Design.Kind.trigger"));
            u.Fill(T("Design.Field.name"), "orders_touch");
            u.Pick(T("Design.Field.timing"), "AFTER");
            u.Pick(T("Design.Field.event"), "INSERT, UPDATE");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.trigger_events WHERE object_id = OBJECT_ID('dbo.orders_touch')", db)).ShouldBe(2);
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            await OpenShown(h, u, "orders");
            u.OpenGroup(h, "orders", T("Explorer.Triggers"));
            await Act(h, u, "orders_touch", "disable");
            (await ms.ScalarAsync("SELECT is_disabled FROM sys.triggers WHERE name = 'orders_touch'", db)).ShouldBe(true);
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            await OpenShown(h, u, "orders");
            u.OpenGroup(h, "orders", T("Explorer.Triggers"));
            (await Edit(h, u, "orders_touch")).Values()["definition"].ShouldStartWith("CREATE OR ALTER TRIGGER dbo.orders_touch ON dbo.orders");
            u.TypeInto(u.Find<TextBox>(T("Design.Field.definition")), "CREATE OR ALTER TRIGGER dbo.orders_touch ON dbo.orders AFTER DELETE AS SET NOCOUNT ON;");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT type_desc FROM sys.trigger_events WHERE object_id = OBJECT_ID('dbo.orders_touch')", db)).ShouldBe("DELETE");

            // A filtered index with an included column, made a filtered columnstore one, rebuilt and disabled.
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.NewObject"), T("Design.Kind.index"));
            u.Fill(T("Design.Field.name"), "ix_qty");
            u.Fill(T("Design.Field.indexColumns"), "qty DESC");
            u.Fill(T("Design.Field.include"), "id");
            u.Fill(T("Design.Field.condition"), "qty > 0");
            u.Check(T("Design.Field.online"));
            Form(h).Sql.ShouldBe("CREATE NONCLUSTERED INDEX ix_qty ON dbo.orders (qty DESC) INCLUDE (id) WHERE qty > 0 WITH (ONLINE = ON);");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT CONCAT(has_filter, type_desc) FROM sys.indexes WHERE name = 'ix_qty'", db)).ShouldBe("1NONCLUSTERED");
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            await OpenShown(h, u, "orders");
            u.OpenGroup(h, "orders", T("Explorer.Indexes"));
            (await Edit(h, u, "ix_qty")).Values()["include"].ShouldBe("id");
            u.Pick(T("Design.Field.indexKind"), "NONCLUSTERED COLUMNSTORE");
            u.Fill(T("Design.Field.indexColumns"), "qty");
            u.Check(T("Design.Field.online"), false);
            Form(h).Sql.ShouldBe("DROP INDEX ix_qty ON dbo.orders;\nCREATE NONCLUSTERED COLUMNSTORE INDEX ix_qty ON dbo.orders (qty) WHERE ([qty]>(0));");
            await Run(u, Form(h));
            (await ms.ScalarAsync("SELECT type_desc FROM sys.indexes WHERE name = 'ix_qty'", db)).ShouldBe("NONCLUSTERED COLUMNSTORE");
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            await OpenShown(h, u, "orders");
            u.OpenGroup(h, "orders", T("Explorer.Indexes"));
            await Act(h, u, "ix_qty", "rebuild");
            await Act(h, u, "ix_qty", "reorganize");
            await Act(h, u, "ix_qty", "disable");
            (await ms.ScalarAsync("SELECT is_disabled FROM sys.indexes WHERE name = 'ix_qty'", db)).ShouldBe(true);

            // The table's upkeep, then emptying it (asked first).
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            foreach (var action in new[] { "rebuild", "reorganize", "updateStatistics", "check" })
            {
                await Act(h, u, "orders", action);
            }

            await Act(h, u, "orders", "truncate", confirm: true);
            (await ms.ScalarAsync("SELECT COUNT(*) FROM dbo.orders", db)).ShouldBe(0);

            // Templates open in a console of the data source.
            await OpenShown(h, u, "dbo");
            await OpenShown(h, u, T("Explorer.Tables"));
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.Templates"), T("Design.Template.trigger"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldContain("CREATE OR ALTER TRIGGER dbo.trigger_name ON dbo.orders");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
