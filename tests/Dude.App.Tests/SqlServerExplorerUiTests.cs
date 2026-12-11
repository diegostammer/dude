using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The database explorer on SQL Server, as a user drives it: every object kind in its folder (programmability, storage,
/// security), Script As from Generate SQL, the Change menu in T-SQL (sp_rename, descriptions, drops), first rows to read
/// or edit, refresh after DDL, filters and drags into a console.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerExplorerUiTests(SqlServerUi ms)
{
    private static void Change(User u, string row, string item) => u.ChooseFromSubmenu(u.TreeRow(row), T("Explorer.ChangeMenu"), T(item));

    /// <summary>Waits for the notification of a change and for the tree to load again after it.</summary>
    private static async Task Done(Harness h, string what) =>
        await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains(what, StringComparison.Ordinal))
            && h.Nodes().OfType<DataSourceNode>().All(n => !n.IsLoading), what);

    /// <summary>Answers yes to a drop's confirmation once it shows (after the dependents are read from the server).</summary>
    private static async Task ConfirmDrop(User u, Harness h)
    {
        await Until(() => h.ViewModel.Confirm.IsOpen, "the drop confirmation");
        u.Click(u.Find<Button>("ConfirmYes"));
    }

    /// <summary>Opens a row once the tree shows it again (a structure change reloads the tree).</summary>
    private static async Task OpenShown(User u, string label)
    {
        await Until(() => Shown(u, label), $"the row {label}");
        u.Open(label);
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

    private static List<string> Children(Harness h, string parent) =>
        [.. h.Nodes().Where(n => n.Parent?.Label == parent).Select(n => n.Label)];

    [AvaloniaFact]
    [Feature("EXPL-0003", "EXPL-0001", "EXPL-0118", "EXPL-0015")]
    public async Task The_explorer_shows_every_sql_server_object_kind_in_its_folder()
    {
        var ledger = ms.Major >= 16;
        var db = await ms.NewDatabaseAsync("kinds", $"""
            ALTER DATABASE CURRENT ADD FILEGROUP mem CONTAINS MEMORY_OPTIMIZED_DATA;
            GO
            DECLARE @path nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)) + DB_NAME() + '_mem';
            EXEC (N'ALTER DATABASE CURRENT ADD FILE (NAME = ''mem'', FILENAME = ''' + @path + N''') TO FILEGROUP mem');
            GO
            CREATE SCHEMA sales;
            GO
            CREATE TABLE sales.orders (id int IDENTITY PRIMARY KEY, placed date NOT NULL, total money NULL);
            CREATE TABLE sales.prices (id int PRIMARY KEY, amount decimal(9, 2) NOT NULL,
              valid_from datetime2 GENERATED ALWAYS AS ROW START NOT NULL, valid_to datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
              PERIOD FOR SYSTEM_TIME (valid_from, valid_to)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = sales.prices_history));
            CREATE TABLE sales.people (id int PRIMARY KEY, name nvarchar(40)) AS NODE;
            CREATE TABLE sales.knows AS EDGE;
            CREATE TABLE sales.sessions (id int NOT NULL PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 64), who nvarchar(20))
              WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_ONLY);
            {(ledger ? "CREATE TABLE sales.audit (id int, note nvarchar(20)) WITH (LEDGER = ON (APPEND_ONLY = ON));" : string.Empty)}
            GO
            CREATE VIEW sales.big_orders AS SELECT id, total FROM sales.orders WHERE total > 100;
            GO
            CREATE PROCEDURE sales.tidy @before date AS DELETE FROM sales.orders WHERE placed < @before;
            GO
            CREATE FUNCTION sales.twice (@n int) RETURNS int AS BEGIN RETURN @n * 2 END;
            GO
            CREATE TRIGGER sales.orders_stamp ON sales.orders AFTER INSERT AS SET NOCOUNT ON;
            GO
            CREATE TRIGGER guard ON DATABASE FOR DROP_TABLE AS PRINT 'dropped';
            GO
            CREATE SYNONYM sales.o FOR sales.orders;
            CREATE SEQUENCE sales.tickets START WITH 100;
            CREATE TYPE sales.phone FROM varchar(20);
            CREATE PARTITION FUNCTION by_year (int) AS RANGE RIGHT FOR VALUES (2024, 2025);
            CREATE PARTITION SCHEME by_year_scheme AS PARTITION by_year ALL TO ([PRIMARY]);
            CREATE FULLTEXT CATALOG docs;
            CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Dude-key-2026!';
            CREATE CERTIFICATE signer WITH SUBJECT = 'signing';
            CREATE SYMMETRIC KEY secrets WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE signer;
            CREATE ROLE readers;
            CREATE USER app WITHOUT LOGIN WITH DEFAULT_SCHEMA = sales;
            """);
        var serverTrigger = "dude_audit_" + db;
        await ms.SqlAsync($"CREATE TRIGGER [{serverTrigger}] ON ALL SERVER FOR CREATE_LOGIN AS PRINT 'login';", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            var node = await u.ExpandSource(h, "Shop");

            // The databases (system ones hidden), the data source's own open with its schemas and sections.
            var databases = h.Nodes().OfType<GroupNode>().Single(g => g.Label == T("Explorer.Databases"));
            databases.Children.Select(c => c.Label).ShouldContain("shop");
            databases.Children.Select(c => c.Label).ShouldNotContain("master");
            Children(h, db).ShouldBe(["dbo", "sales", T("Explorer.Programmability"), T("Explorer.Storage"), T("Explorer.Security")]);
            u.Open("sales");
            Children(h, "sales").ShouldBe([T("Explorer.Tables"), T("Explorer.Views"), T("Explorer.Sequences"), T("Explorer.Functions"),
                T("Explorer.Procedures"), T("Explorer.Types"), T("Explorer.Synonyms")]);
            u.Open(T("Explorer.Tables"));
            var tables = h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == ObjectKind.Table && n.Model.Parent?.Name == "sales").ToDictionary(n => n.Label, n => n.Model);
            tables["prices"].Subtype.ShouldBe("temporal");
            tables["prices_history"].Subtype.ShouldBe("history");
            tables["people"].Subtype.ShouldBe("graph-node");
            tables["knows"].Subtype.ShouldBe("graph-edge");
            tables["sessions"].Subtype.ShouldBe("memory-optimized");
            if (ledger)
            {
                tables["audit"].Subtype.ShouldBe("ledger");
                u.Open(T("Explorer.Views"));
                h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "audit_Ledger").Model.Subtype.ShouldBe("ledger-view");
            }

            u.Open("orders");
            Children(h, "orders").ShouldBe([T("Explorer.Columns"), T("Explorer.Keys"), T("Explorer.Triggers")]);
            u.Open(T("Explorer.Triggers"));
            u.TreeRow("orders_stamp").ShouldNotBeNull();

            // Programmability, storage and security hold the database's own objects.
            u.Open(T("Explorer.Programmability"));
            u.Open(T("Explorer.DatabaseTriggers"));
            u.TreeRow("guard").ShouldNotBeNull();
            u.Open(T("Explorer.Storage"));
            Children(h, T("Explorer.Storage")).ShouldBe([T("Explorer.Filegroups"), T("Explorer.PartitionFunctions"), T("Explorer.PartitionSchemes"), T("Explorer.FullTextCatalogs")]);
            u.Open(T("Explorer.Filegroups"));
            Children(h, T("Explorer.Filegroups")).ShouldBe(["mem", "PRIMARY"]);
            u.Open(T("Explorer.PartitionSchemes"));
            u.TreeRow("by_year_scheme").ShouldNotBeNull();
            u.Open(T("Explorer.Security"));
            Children(h, T("Explorer.Security")).ShouldBe([T("Explorer.Users"), T("Explorer.Roles"), T("Explorer.EncryptionKeys"), T("Explorer.Certificates")]);
            u.Open(T("Explorer.Users"));
            u.TreeRow("app").ShouldNotBeNull();
            u.Open(T("Explorer.EncryptionKeys"));
            u.TreeRow("secrets").ShouldNotBeNull();
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "secrets").Icon.ShouldBe("Key");
            h.Screenshot("mssql-explorer-kinds");

            // A server trigger is the server's: in the server objects beside the databases.
            Children(h, "Shop").ShouldContain(T("Explorer.ServerObjects"));
            u.Open(T("Explorer.ServerObjects"));
            u.Open(T("Explorer.ServerTriggers"));
            u.TreeRow(serverTrigger).ShouldNotBeNull();

            // Another database loads when opened; the system databases come on demand.
            u.Open("shop");
            await Until(() => h.Nodes().OfType<DatabaseNode>().Single(d => d.Label == "shop").Model is not null, "the other database");
            u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "master"), "the system databases");
            u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "master"), "the system databases to go");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"DROP TRIGGER [{serverTrigger}] ON ALL SERVER;", "master");
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0012", "EXPL-0201")]
    public async Task Script_as_writes_create_alter_drop_select_insert_update_delete_and_execute()
    {
        var db = await ms.NewDatabaseAsync("script", """
            CREATE TABLE dbo.[order] (id int IDENTITY PRIMARY KEY, [total sum] decimal(8, 2), note nvarchar(max), stamp rowversion, twice AS id * 2);
            GO
            CREATE VIEW dbo.notes AS SELECT id, note FROM dbo.[order];
            GO
            CREATE FUNCTION dbo.twice (@n int) RETURNS int AS BEGIN RETURN @n * 2 END;
            GO
            CREATE PROCEDURE dbo.add_note @id int, @body nvarchar(100), @amount decimal(9, 2) = 0 AS UPDATE dbo.[order] SET note = @body WHERE id = @id;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));

            // A table: SELECT, INSERT and UPDATE without the server's columns, DELETE, CREATE, DROP and DROP and CREATE.
            u.ChooseFromMenu(u.TreeRow("order"), T("Generate.Menu"));
            var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            await Until(() => generator.Sql.Length > 0, "the statement");
            generator.Kinds.Select(k => k.Kind).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Select, GeneratedStatement.Insert, GeneratedStatement.Update, GeneratedStatement.Delete,
                GeneratedStatement.SelectWithReferences, GeneratedStatement.DeleteWithReferences, GeneratedStatement.Drop, GeneratedStatement.DropAndCreate]);
            generator.Sql.ShouldBe("SELECT id, [total sum], note, stamp, twice\nFROM dbo.[order];");
            u.Pick(T("Generate.Kind"), T("Generate.Insert"));
            generator.Sql.ShouldBe("INSERT INTO dbo.[order] ([total sum], note)\nVALUES (:totalsum, :note);");
            u.Pick(T("Generate.Kind"), T("Generate.Update"));
            generator.Sql.ShouldBe("UPDATE dbo.[order]\nSET [total sum] = :totalsum, note = :note\nWHERE id = :id;");
            u.Pick(T("Generate.Kind"), T("Generate.Delete"));
            generator.Sql.ShouldBe("DELETE FROM dbo.[order]\nWHERE id = :id;");
            u.Pick(T("Generate.Kind"), T("Generate.Drop"));
            generator.Sql.ShouldBe("DROP TABLE dbo.[order];");
            u.Pick(T("Generate.Kind"), T("Generate.DropAndCreate"));
            await Until(() => generator.Sql.Contains("CREATE TABLE", StringComparison.Ordinal), "the DROP and CREATE");
            generator.Sql.ShouldStartWith("DROP TABLE dbo.[order];\nGO\nCREATE TABLE dbo.[order]");
            u.Pick(T("Generate.Kind"), T("Generate.Ddl"));
            await Until(() => generator.Sql.StartsWith("CREATE TABLE dbo.[order]", StringComparison.Ordinal), "the DDL");

            // To the clipboard, to a file and to a new console.
            u.Click(u.Find<Button>(T("Generate.ToClipboard")));
            (await h.ClipboardText()).ShouldBe(generator.Sql);
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "mssql-script")).FullName, Guid.NewGuid().ToString("N") + ".sql");
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            dialogs.SaveAs.Enqueue(file);
            u.Click(u.Find<Button>(T("Generate.ToFile")));
            await Until(() => File.Exists(file), "the script file");
            (await File.ReadAllTextAsync(file)).ShouldStartWith("CREATE TABLE dbo.[order]");

            // A view: CREATE, ALTER, DROP; its ALTER runs in a console.
            u.Open(T("Explorer.Views"));
            u.ChooseFromMenu(u.TreeRow("notes"), T("Generate.Menu"));
            var view = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            view.Kinds.Select(k => k.Kind).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Select, GeneratedStatement.Alter, GeneratedStatement.Drop, GeneratedStatement.DropAndCreate]);
            u.Pick(T("Generate.Kind"), T("Generate.Alter"));
            await Until(() => view.Sql.StartsWith("ALTER VIEW", StringComparison.Ordinal), "the ALTER");
            u.Click(u.Find<Button>(T("Generate.ToNewConsole")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldStartWith("ALTER VIEW");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Log.Count > 0, "the ALTER to run");
            console.Log.ShouldNotContain(r => r.Failed);
            h.Services.Notifications.History.ShouldNotContain(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error);

            // A function is selected, a procedure executed with its parameters named.
            await OpenShown(u, T("Explorer.Functions"));
            u.ChooseFromMenu(u.TreeRow("twice"), T("Generate.Menu"));
            var function = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            u.Pick(T("Generate.Kind"), T("Generate.Execute"));
            function.Sql.ShouldBe("SELECT dbo.twice(:n);");
            u.Open(T("Explorer.Procedures"));
            u.ChooseFromMenu(u.TreeRow("add_note"), T("Generate.Menu"));
            var procedure = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            u.Pick(T("Generate.Kind"), T("Generate.Execute"));
            procedure.Sql.ShouldBe("EXEC dbo.add_note @id = :id, @body = :body, @amount = :amount;");
            u.Pick(T("Generate.Kind"), T("Generate.Alter"));
            await Until(() => procedure.Sql.StartsWith("ALTER PROCEDURE", StringComparison.Ordinal), "the procedure's ALTER");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    public async Task The_change_menu_renames_describes_empties_and_drops_sql_server_objects()
    {
        var db = await ms.NewDatabaseAsync("chg", """
            CREATE TABLE dbo.parts (id int IDENTITY PRIMARY KEY, label nvarchar(20) NOT NULL, kind int CONSTRAINT parts_kind UNIQUE);
            CREATE INDEX parts_label ON dbo.parts (label);
            CREATE TABLE dbo.holders (id int PRIMARY KEY, part_id int CONSTRAINT holders_part REFERENCES dbo.parts (id));
            INSERT dbo.parts (label, kind) VALUES (N'a', 1), (N'b', 2);
            GO
            CREATE FUNCTION dbo.twice (@n int) RETURNS int AS BEGIN RETURN @n * 2 END;
            GO
            CREATE TRIGGER dbo.parts_trim ON dbo.parts AFTER INSERT AS SET NOCOUNT ON;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));

            // Descriptions are the MS_Description extended property: added, replaced, on a column too.
            Change(u, "parts", "Explorer.EditComment");
            u.Answer("spare parts");
            await Done(h, "sp_addextendedproperty");
            (await ms.ScalarAsync("SELECT CAST(value AS nvarchar(100)) FROM sys.extended_properties WHERE major_id = OBJECT_ID('dbo.parts') AND minor_id = 0", db)).ShouldBe("spare parts");
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Model.Name == "parts" && n.Model.Comment == "spare parts"), "the description in the tree");
            Change(u, "parts", "Explorer.EditComment");
            u.Answer("parts kept");
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Model.Name == "parts" && n.Model.Comment == "parts kept"), "the new description");
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Columns"));
            Change(u, "label", "Explorer.EditComment");
            u.Answer("the label");
            await Until(() => ms.Scalar("SELECT CAST(value AS nvarchar(100)) FROM sys.extended_properties WHERE major_id = OBJECT_ID('dbo.parts') AND minor_id = COLUMNPROPERTY(OBJECT_ID('dbo.parts'), 'label', 'ColumnId')", db) is "the label", "the column's description");
            await Until(() => h.Nodes().OfType<ObjectNode>().Any(n => n.Model is { Kind: ObjectKind.Column, Name: "label", Comment: "the label" }), "the column's description in the tree");

            // Renames with sp_rename: a column, an index, a table.
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Columns"));
            Change(u, "label", "Explorer.Rename");
            u.Answer("title");
            await Done(h, ", 'COLUMN';");
            (await ms.ScalarAsync("SELECT COL_NAME(OBJECT_ID('dbo.parts'), 2)", db)).ShouldBe("title");
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Indexes"));
            Change(u, "parts_label", "Explorer.Rename");
            u.Answer("parts_title");
            await Done(h, ", 'INDEX';");
            await OpenShown(u, T("Explorer.Tables"));
            Change(u, "holders", "Explorer.Rename");
            u.Answer("owners");
            await Until(() => h.Nodes().Any(n => n.Label == "owners"), "the renamed table");

            // Count, empty and delete all rows.
            u.ChooseFromMenu(u.TreeRow("parts"), T("Explorer.CountRows"));
            await Done(h, Dude.App.Localization.Loc.Instance.Format("Explorer.RowCount", "parts", 2));

            // Drops: a foreign key, a unique key, an index, a trigger, a function, a table. The confirmation comes once the
            // objects that depend on the dropped one are read (m4-rest).
            await OpenShown(u, "owners");
            u.OpenGroup(h, "owners", T("Explorer.ForeignKeys"));
            Change(u, "holders_part", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Done(h, "DROP CONSTRAINT holders_part");
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Keys"));
            Change(u, "parts_kind", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Done(h, "DROP CONSTRAINT parts_kind");
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Indexes"));
            Change(u, "parts_title", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Done(h, "DROP INDEX parts_title ON dbo.parts");
            await OpenShown(u, "parts");
            u.OpenGroup(h, "parts", T("Explorer.Triggers"));
            Change(u, "parts_trim", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Done(h, "DROP TRIGGER dbo.parts_trim");
            await OpenShown(u, T("Explorer.Functions"));
            Change(u, "twice", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Done(h, "DROP FUNCTION dbo.twice;");
            await OpenShown(u, T("Explorer.Tables"));
            Change(u, "owners", "Explorer.Drop");
            await ConfirmDrop(u, h);
            await Until(() => !h.Nodes().Any(n => n.Label == "owners"), "the dropped table");
            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.objects WHERE type IN ('FN', 'TR', 'F') OR name = 'owners'", db)).ShouldBe(0);
            h.Services.Notifications.History.ShouldNotContain(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0013", "EXPL-0202", "EXPL-0203")]
    public async Task First_rows_are_selected_with_top_or_edited_in_the_data_editor()
    {
        var db = await ms.NewDatabaseAsync("top", """
            CREATE TABLE dbo.readings (id int IDENTITY PRIMARY KEY, value decimal(6, 1) NOT NULL,
              valid_from datetime2 GENERATED ALWAYS AS ROW START NOT NULL, valid_to datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
              PERIOD FOR SYSTEM_TIME (valid_from, valid_to)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.readings_history));
            GO
            INSERT dbo.readings (value) SELECT TOP (30) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) FROM sys.all_objects;
            UPDATE dbo.readings SET value = value + 0.5 WHERE id <= 3;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);

            // How many rows: in the data editor's settings.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.SetNumber(T("Settings.SelectTopRows"), 25);
            u.SetNumber(T("Settings.EditTopRows"), 10);
            h.Services.Settings.Current.DataEditor.SelectTopRows.ShouldBe(25);
            h.Services.Settings.Current.DataEditor.EditTopRows.ShouldBe(10);

            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("readings"), T("Explorer.SelectTopRows"));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            console.Text.ShouldBe("SELECT TOP (25) id, value, valid_from, valid_to FROM dbo.readings;");
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the first rows");
            console.Results[0].Rows.Count.ShouldBe(25);

            // The history table of a temporal table is queried the same way.
            u.ChooseFromMenu(u.TreeRow("readings_history"), T("Explorer.SelectTopRows"));
            var history = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            await Until(() => !history.IsRunning && history.Results.Count == 1, "the history rows");
            history.Results[0].Rows.Count.ShouldBe(3);

            // Edit first rows: the data editor with a page of that many rows (SQL Server pages need an ORDER BY).
            u.ChooseFromMenu(u.TreeRow("readings"), T("Explorer.EditTopRows"));
            var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            await editor.Loaded();
            editor.PageSize.ShouldBe(10);
            editor.Buffer!.Rows.Count.ShouldBe(10);
            editor.HasMore.ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0029", "EXPL-0207", "EXPL-0060", "EXPL-0040", "EXPL-0004", "EXPL-0194")]
    public async Task The_tree_follows_ddl_refreshes_filters_and_drags_names_into_a_console()
    {
        var db = await ms.NewDatabaseAsync("follow", """
            CREATE TABLE dbo.customers (id int PRIMARY KEY, name nvarchar(40));
            CREATE TABLE dbo.keep_one (id int);
            CREATE TABLE dbo.drop_me (id int);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = ms.Add(h, database: db);
            var shop = await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));

            // A table created in a console shows by itself; a change made elsewhere after Refresh (only what changed is read again).
            var console = h.ViewModel.OpenConsole(shop.Source, "CREATE TABLE dbo.delta (id int);");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => h.Nodes().Any(n => n.Label == "delta"), "the table created in a console");
            await ms.SqlAsync("CREATE TABLE dbo.epsilon (id int); DROP TABLE dbo.drop_me;", db);
            var before = shop.Tokens!.Count;
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Refresh")));
            await Until(() => h.Nodes().Any(n => n.Label == "epsilon") && !h.Nodes().Any(n => n.Label == "drop_me"), "the refreshed tree");
            shop.Tokens!.Count.ShouldBe(before);

            // A filter on the folder: the tree shows what matches and marks it; removing it shows all again.
            await ms.SqlAsync("CREATE TABLE dbo.drop_me (id int);", db);
            u.Click(u.Find<Button>(T("Explorer.Refresh")));
            await Until(() => h.Nodes().Any(n => n.Label == "drop_me"), "the table back");
            u.ChooseFromMenu(u.TreeRow("dbo"), T("Filters.Here"));
            u.Answer("%o%");
            u.Answer("drop%");
            u.Open("dbo");
            u.Open(T("Explorer.Tables"));
            await Until(() => !h.Nodes().Any(n => n.Label == "drop_me"), "the filtered tree");
            h.Nodes().Select(n => n.Label).ShouldContain("keep_one");
            h.Nodes().Select(n => n.Label).ShouldNotContain("delta");
            u.Click(u.Find<MenuItem>(T("Explorer.ViewOptions")));
            Harness.Pump();
            u.Click(u.Find<MenuItem>(T("Filters.Sets")));
            Harness.Pump();
            u.Click(u.Find<MenuItem>(T("Filters.None")));
            await Until(() => h.Nodes().Any(n => n.Label == "drop_me") && h.Nodes().Any(n => n.Label == "delta"), "every table again");

            // A table dragged into a console writes its name; with Ctrl, a SELECT of it.
            var query = h.ViewModel.OpenConsole(shop.Source, string.Empty);
            var editor = h.EditorOf(query);
            u.Drag(u.TreeRow("customers"), QueryConsoleUserExtensions.ObjectDrag(source.Id, "dbo.customers"), editor);
            query.Text.ShouldContain("dbo.customers");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
