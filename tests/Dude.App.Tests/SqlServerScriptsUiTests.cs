using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server scripting tab as a user runs it: a whole database scripted (objects found by search, ticked and
/// unticked), with or without indexes, triggers, permissions and USE, as DROP and CREATE for an older or newer server,
/// with its data; the script run into another database; sent to the clipboard, a console, one file or one file per
/// object in an encoding; and SELECT, INSERT, UPDATE and DELETE statements of tables with quoting and qualification.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerScriptsUiTests(SqlServerUi ms)
{
    private const string Setup = """
        CREATE SCHEMA sales;
        GO
        CREATE TABLE dbo.customers (id int IDENTITY PRIMARY KEY, name nvarchar(50) NOT NULL, [order] int NULL);
        CREATE TABLE sales.orders (id int IDENTITY PRIMARY KEY, customer_id int NOT NULL REFERENCES dbo.customers (id), amount decimal(10, 2) NOT NULL, placed datetime2(0) NOT NULL);
        CREATE INDEX ix_orders_customer ON sales.orders (customer_id);
        INSERT dbo.customers (name, [order]) VALUES (N'Ana O''Neil', 1), (N'Bo', NULL);
        INSERT sales.orders (customer_id, amount, placed) VALUES (1, 12.50, '2026-01-02 03:04:05'), (2, 7.00, '2026-02-03 04:05:06');
        CREATE USER reader WITHOUT LOGIN;
        GRANT SELECT ON sales.orders TO reader;
        GO
        CREATE TRIGGER sales.trg_orders ON sales.orders AFTER INSERT AS SET NOCOUNT ON;
        GO
        CREATE VIEW sales.v_orders AS SELECT o.id, c.name, o.amount FROM sales.orders o JOIN dbo.customers c ON c.id = o.customer_id;
        GO
        CREATE PROCEDURE dbo.p_count AS SELECT COUNT(*) FROM sales.orders;
        """;

    [AvaloniaFact]
    [Feature("DSGN-0109", "DSGN-0110", "DSGN-0111", "DSGN-0112", "DSGN-0046")]
    public async Task A_database_is_scripted_with_options_to_every_output_and_tables_get_statement_templates()
    {
        var db = await ms.NewDatabaseAsync("scr", Setup);
        var copy = await ms.NewDatabaseAsync("scrcopy");
        var folder = Directory.CreateTempSubdirectory("dude-scripts").FullName;
        try
        {
            using var h = new Harness();
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsScripts.Open"));
            var scripts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsScriptsViewModel>();
            await Until(() => scripts.Generated > 0 && !scripts.IsBusy, "the script");
            scripts.Items.Select(i => i.Title).ShouldBe(["Table · dbo.customers", "Procedure · dbo.p_count", "Table · sales.orders", "View · sales.v_orders"], ignoreOrder: true);
            scripts.Items.ShouldAllBe(i => i.IsIncluded);
            scripts.Script.ShouldStartWith($"USE [{db}];\nGO\nIF SCHEMA_ID(N'sales') IS NULL EXEC (N'CREATE SCHEMA [sales]');\nGO\n");
            scripts.Script.ShouldContain("ix_orders_customer");
            scripts.Script.ShouldContain("CREATE TRIGGER sales.trg_orders");
            scripts.Script.IndexOf("customers", StringComparison.Ordinal).ShouldBeLessThan(scripts.Script.IndexOf("CREATE VIEW", StringComparison.Ordinal));
            h.Screenshot("mssql-generate-scripts");

            // Found by search, unticked and ticked again.
            u.Fill(T("MsScripts.Search"), "orders");
            scripts.Items.Where(i => i.IsShown).Select(i => i.Name).ShouldBe(["orders", "v_orders"], ignoreOrder: true);
            await Regenerated(u, scripts, () => u.Click(u.Find<Button>(T("MsScripts.ExcludeShown"))));
            scripts.Script.ShouldNotContain("CREATE VIEW");
            scripts.Status.ShouldBe(T("MsScripts.Count").Replace("{0}", "2", StringComparison.Ordinal));
            await Regenerated(u, scripts, () => u.Click(u.Find<Button>(T("MsScripts.IncludeShown"))));
            u.Fill(T("MsScripts.Search"), string.Empty);
            await Regenerated(u, scripts, () => u.Check("Procedure · dbo.p_count", false));
            scripts.Script.ShouldNotContain("p_count");

            // Without indexes and triggers, with permissions.
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Indexes"), false));
            scripts.Script.ShouldNotContain("ix_orders_customer");
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Triggers"), false));
            scripts.Script.ShouldNotContain("TRIGGER");
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Permissions")));
            scripts.Script.ShouldContain("GRANT SELECT ON [sales].[orders] TO [reader];");

            // DROP and CREATE for SQL Server 2014 and for 2022: drops first, in reverse order.
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Action"), "DROP AND CREATE"));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.TargetVersion"), "SQL Server 2014"));
            scripts.Script.ShouldContain("IF OBJECT_ID(N'[sales].[orders]') IS NOT NULL DROP TABLE [sales].[orders];");
            scripts.Script.IndexOf("DROP VIEW", StringComparison.Ordinal).ShouldBeLessThan(scripts.Script.IndexOf("DROP TABLE [sales].[orders]", StringComparison.Ordinal));
            scripts.Script.IndexOf("DROP TABLE [dbo].[customers]", StringComparison.Ordinal).ShouldBeLessThan(scripts.Script.IndexOf("CREATE TABLE", StringComparison.Ordinal));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.TargetVersion"), "SQL Server 2022"));
            scripts.Script.ShouldContain("DROP TABLE IF EXISTS [sales].[orders];");
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Action"), "DROP"));
            scripts.Script.ShouldNotContain("CREATE ");

            // Schema and data, without USE: run into another database, it holds the same rows.
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Action"), "CREATE"));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Content"), "SCHEMA AND DATA"));
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Use"), false));
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Permissions"), false));
            scripts.Script.ShouldContain("SET IDENTITY_INSERT [dbo].[customers] ON;");
            scripts.Script.ShouldContain("VALUES (1, N'Ana O''Neil', 1);");
            await ms.SqlAsync(scripts.Script, copy);
            (await ms.ScalarAsync("SELECT CONCAT((SELECT COUNT(*) FROM dbo.customers), '|', (SELECT SUM(amount) FROM sales.orders), '|', (SELECT COUNT(*) FROM sales.v_orders))", copy)).ShouldBe("2|19.50|2");
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Content"), "DATA"));
            scripts.Script.ShouldNotContain("CREATE TABLE");
            scripts.Script.ShouldContain("INSERT INTO [sales].[orders]");

            // Outputs: clipboard, console, one file in UTF-16, one file per object in UTF-8 with a byte order mark.
            u.Click(u.Find<Button>(T("Generate.ToClipboard")));
            (await h.ClipboardText()).ShouldBe(scripts.Script);
            u.Pick(T("MsScripts.Encoding"), "UTF-16");
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "all.sql"));
            u.Click(u.Find<Button>(T("Generate.ToFile")));
            await Until(() => File.Exists(Path.Combine(folder, "all.sql")) && scripts.Status!.Contains("all.sql", StringComparison.Ordinal), "the file");
            File.ReadAllBytes(Path.Combine(folder, "all.sql"))[..2].ShouldBe(new byte[] { 0xFF, 0xFE });
            File.ReadAllText(Path.Combine(folder, "all.sql")).ShouldBe(scripts.Script);
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Content"), "SCHEMA"));
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Use")));
            u.Pick(T("MsScripts.Encoding"), "UTF-8 BOM");
            dialogs.Folders.Enqueue(folder);
            u.Click(u.Find<Button>(T("MsScripts.ToFolder")));
            await Until(() => File.Exists(Path.Combine(folder, "sales.v_orders.sql")), "the files");
            Directory.GetFiles(folder, "*.*.sql").Select(Path.GetFileName).ShouldBe(["dbo.customers.sql", "sales.orders.sql", "sales.v_orders.sql"], ignoreOrder: true);
            File.ReadAllBytes(Path.Combine(folder, "sales.v_orders.sql"))[..3].ShouldBe(new byte[] { 0xEF, 0xBB, 0xBF });
            File.ReadAllText(Path.Combine(folder, "sales.v_orders.sql")).ShouldStartWith($"USE [{db}];\nGO\n");
            u.Click(u.Find<Button>(T("Generate.ToNewConsole")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(scripts.Script);
            u.Click(u.TabHeader(h, scripts));

            // Statement templates of tables: names bracketed or bare, qualified or not.
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Use"), false));
            u.Fill(T("MsScripts.Search"), "customers");
            await Regenerated(u, scripts, () => u.Click(u.Find<Button>(T("MsScripts.ExcludeShown"))));
            u.Fill(T("MsScripts.Search"), string.Empty);
            await Regenerated(u, scripts, () => u.Check("Table · sales.orders", false));
            await Regenerated(u, scripts, () => u.Check("View · sales.v_orders", false));
            await Regenerated(u, scripts, () => u.Check("Table · dbo.customers"));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "INSERT"));
            u.TryFind<ComboBox>(T("MsScripts.Action")).ShouldBeNull();
            scripts.Script.ShouldBe("INSERT INTO [dbo].[customers] ([name], [order])\nVALUES (:name, :order);\n");
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.QuoteAll"), false));
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Qualify"), false));
            scripts.Script.ShouldBe("INSERT INTO customers (name, [order])\nVALUES (:name, :order);\n");
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "UPDATE"));
            scripts.Script.ShouldBe("UPDATE customers\nSET name = :name, [order] = :order\nWHERE id = :id;\n");
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "DELETE"));
            scripts.Script.ShouldBe("DELETE FROM customers\nWHERE id = :id;\n");
            await Regenerated(u, scripts, () => u.Check(T("MsScripts.Qualify")));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "SELECT"));
            scripts.Script.ShouldBe("SELECT id, name, [order]\nFROM dbo.customers;\n");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            Directory.Delete(folder, true);
            await ms.DropDatabaseAsync(copy);
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0046")]
    public async Task Script_table_from_a_table_ticks_only_that_table()
    {
        var db = await ms.NewDatabaseAsync("scrt", Setup);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("customers"));
            u.ChooseFromSubmenu(u.TreeRow("customers"), T("Explorer.AdminMenu"), T("MsScripts.Open"));
            var scripts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsScriptsViewModel>();
            await Until(() => scripts.Generated > 0 && !scripts.IsBusy, "the script");
            scripts.Items.Where(i => i.IsIncluded).Select(i => i.Title).ShouldBe(["Table · dbo.customers"]);
            scripts.Items.Count.ShouldBe(4, "the whole database is offered");
            scripts.Script.ShouldContain("CREATE TABLE dbo.customers");
            scripts.Script.ShouldNotContain("orders");
            u.Click(u.Find<TextBox>(T("Ms.ScriptPreview")));
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "SELECT"));
            scripts.Script.ShouldBe($"USE [{db}];\nGO\nSELECT [id], [name], [order]\nFROM [dbo].[customers];\n");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0109", "DSGN-0110", "DSGN-0111", "DSGN-0046")]
    public async Task A_table_without_a_key_or_rows_keeps_its_disabled_trigger_and_grants_given_on()
    {
        var db = await ms.NewDatabaseAsync("scrn", """
            CREATE TABLE dbo.notes (txt nvarchar(20) NULL, at datetime2(0) NULL);
            CREATE USER editor WITHOUT LOGIN;
            GRANT SELECT ON dbo.notes TO editor WITH GRANT OPTION;
            GO
            CREATE TRIGGER dbo.trg_notes ON dbo.notes AFTER INSERT AS SET NOCOUNT ON;
            GO
            DISABLE TRIGGER dbo.trg_notes ON dbo.notes;
            """);
        try
        {
            using var h = new Harness();
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsScripts.Open"));
            var scripts = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsScriptsViewModel>();
            await Until(() => scripts.Generated > 0 && !scripts.IsBusy, "the script");
            scripts.Script.ShouldContain("DISABLE TRIGGER [dbo].[trg_notes] ON [dbo].[notes];");

            // Options changed quickly one after the other: the script is made once more, with all of them.
            var before = scripts.Generated;
            u.Check(T("MsScripts.Indexes"), false);
            u.Check(T("MsScripts.Use"), false);
            u.Check(T("MsScripts.Permissions"));
            await Until(() => scripts.Generated > before && !scripts.IsBusy, "the script with every option");
            scripts.Script.ShouldContain("GRANT SELECT ON [dbo].[notes] TO [editor] WITH GRANT OPTION;");
            scripts.Script.ShouldNotStartWith("USE ");

            // Asked again three times at once: only the last script is kept, the waiting middle one is not even made.
            before = scripts.Generated;
            await Task.WhenAll(scripts.RefreshAsync(), scripts.RefreshAsync(), scripts.RefreshAsync());
            scripts.Generated.ShouldBe(before + 1);

            // Its data: no rows, no INSERT.
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Content"), "DATA"));
            scripts.Script.ShouldNotContain("INSERT");

            // One file per object, the folder not chosen: nothing written.
            var status = scripts.Status;
            u.Click(u.Find<Button>(T("MsScripts.ToFolder")));
            Harness.Pump();
            scripts.Status.ShouldBe(status);

            // Without a key, an UPDATE sets every column and finds its row by all of them, as a DELETE does.
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "UPDATE"));
            scripts.Script.ShouldBe("UPDATE [dbo].[notes]\nSET [txt] = :txt, [at] = :at\nWHERE [txt] = :txt AND [at] = :at;\n");
            await Regenerated(u, scripts, () => u.Pick(T("MsScripts.Statement"), "DELETE"));
            scripts.Script.ShouldBe("DELETE FROM [dbo].[notes]\nWHERE [txt] = :txt AND [at] = :at;\n");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    /// <summary>Does what a user does and waits for the script to be made again.</summary>
    private static async Task Regenerated(User u, MsScriptsViewModel scripts, Action step)
    {
        var before = scripts.Generated;
        step();
        await Until(() => scripts.Generated > before && !scripts.IsBusy, "the script");
        scripts.StatusIsError.ShouldBeFalse(scripts.Status);
    }
}
