using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlExplorerUiTests(MySqlServerUi my) : MySqlExplorerUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbExplorerUiTests(MySqlServerUi my) : MySqlExplorerUiTestsBase(my, mariaDb: true);

/// <summary>
/// The database explorer on MySQL and MariaDB, as a user drives it: databases shown as schemas, every object kind
/// (tables, views, routines, triggers, events, partitions, MariaDB sequences, users), properties, DDL, refresh, copying names.
/// </summary>
public abstract class MySqlExplorerUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    [AvaloniaFact]
    [Feature("EXPL-0093", "EXPL-0091", "EXPL-0038", "EXPL-0106", "CODE-0130")]
    public async Task The_explorer_shows_databases_as_schemas_with_every_object_kind()
    {
        var db = await My.NewDatabaseAsync("kinds", """
            CREATE TABLE widgets (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(30) NOT NULL UNIQUE, parent_id INT,
              CONSTRAINT widgets_parent FOREIGN KEY (parent_id) REFERENCES widgets (id), INDEX widgets_name_id (name, id));
            CREATE VIEW widget_names AS SELECT name FROM widgets;
            CREATE PROCEDURE tidy() SELECT 1;
            CREATE FUNCTION twice(n INT) RETURNS INT DETERMINISTIC RETURN n * 2;
            CREATE TRIGGER widgets_upper BEFORE INSERT ON widgets FOR EACH ROW SET NEW.name = UPPER(NEW.name);
            CREATE EVENT nightly ON SCHEDULE EVERY 1 DAY DO DELETE FROM widgets WHERE id < 0;
            CREATE TABLE readings (id INT NOT NULL, taken DATE NOT NULL, PRIMARY KEY (id, taken))
              PARTITION BY RANGE (YEAR(taken)) (PARTITION p2024 VALUES LESS THAN (2025), PARTITION pmax VALUES LESS THAN MAXVALUE);
            """);
        if (MariaDb)
        {
            await My.SqlAsync("CREATE SEQUENCE ticket_numbers START WITH 100", db);
        }

        await My.SqlAsync("CREATE USER IF NOT EXISTS 'reader'@'%' IDENTIFIED BY 'secret-1'", null);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var node = await u.ExpandSource(h, "Shop");

            // The databases sit right under the data source (no "Databases" level), the system ones hidden.
            u.TreeRow(db).ShouldNotBeNull();
            u.TreeRow("shop").ShouldNotBeNull();
            u.TryFindRow(T("Explorer.Databases")).ShouldBeFalse();
            u.TryFindRow("mysql").ShouldBeFalse("system databases are hidden");
            u.Open(db);
            var groups = h.Nodes().OfType<GroupNode>().Where(g => g.Parent is ObjectNode { Label: var s } && s == db).Select(g => g.Label).ToList();
            groups.ShouldBe(MariaDb
                ? [T("Explorer.Tables"), T("Explorer.Views"), T("Explorer.Sequences"), T("Explorer.Functions"), T("Explorer.Procedures"), T("Explorer.Events")]
                : [T("Explorer.Tables"), T("Explorer.Views"), T("Explorer.Functions"), T("Explorer.Procedures"), T("Explorer.Events")]);
            u.Open(T("Explorer.Events"));
            u.TreeRow("nightly").ShouldNotBeNull();
            if (MariaDb)
            {
                u.Open(T("Explorer.Sequences"));
                u.TreeRow("ticket_numbers").ShouldNotBeNull();
            }

            // A table's columns, keys, foreign keys, indexes, triggers and partitions.
            u.Open(T("Explorer.Tables"));
            u.Open("widgets");
            h.Nodes().OfType<GroupNode>().Where(g => g.Parent is ObjectNode { Label: "widgets" }).Select(g => g.Label)
                .ShouldBe([T("Explorer.Columns"), T("Explorer.Keys"), T("Explorer.ForeignKeys"), T("Explorer.Indexes"), T("Explorer.Triggers")]);
            u.Open(T("Explorer.Triggers"));
            u.TreeRow("widgets_upper").ShouldNotBeNull();
            u.Open("readings");
            var partitions = h.Nodes().OfType<GroupNode>().Single(g => g.Parent is ObjectNode { Label: "readings" } && g.Label == T("Explorer.Partitions"));
            u.Open(T("Explorer.Partitions"));
            partitions.Children.Select(c => c.Label).ShouldBe(["p2024", "pmax"]);

            // Users and roles are the server's, beside the databases.
            var users = h.Nodes().OfType<GroupNode>().Single(g => g.Label == T("Explorer.Users"));
            users.Parent.ShouldBe(node);
            u.Open(T("Explorer.Users"));
            u.TreeRow("reader@%").ShouldNotBeNull();
            h.Screenshot(MariaDb ? "mariadb-explorer-kinds" : "mysql-explorer-kinds");

            // System databases on demand.
            u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "information_schema"), "system databases");
            h.Nodes().Any(n => n.Label == "mysql").ShouldBeTrue();
            u.Click(u.Find<ToggleButton>(T("Explorer.ShowSystem")));
            await Until(() => node is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "information_schema") && h.Nodes().Any(n => n.Label == db), "system databases to go");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
            await My.SqlAsync("DROP USER IF EXISTS 'reader'@'%'", null);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0062", "EXPL-0063", "EXPL-0064", "EXPL-0128", "EXPL-0136", "EXPL-0059", "EXPL-0163")]
    public async Task Objects_show_and_copy_their_DDL_refresh_alone_and_copy_their_names()
    {
        var db = await My.NewDatabaseAsync("ddl", """
            CREATE TABLE gadgets (id INT PRIMARY KEY, label VARCHAR(20) NOT NULL);
            CREATE FUNCTION twice(n INT) RETURNS INT DETERMINISTIC RETURN n * 2;
            CREATE EVENT hourly ON SCHEDULE EVERY 1 HOUR DO DELETE FROM gadgets WHERE id < 0;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));

            // Show DDL: the server's SHOW CREATE TABLE in a read-only tab; it copies and opens in a console.
            u.ChooseFromMenu(u.TreeRow("gadgets"), T("Explorer.ShowDdl"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is DefinitionDocumentViewModel, "the DDL tab");
            var ddl = (DefinitionDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            ddl.Text.ShouldStartWith("CREATE TABLE `gadgets`");
            ddl.Text.ShouldContain("PRIMARY KEY (`id`)");
            var editor = h.Window.GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible && e.Name == "Editor");
            editor.IsReadOnly.ShouldBeTrue();
            u.Click(u.Find<Button>(T("Ddl.Copy")));
            (await h.ClipboardText()).ShouldBe(ddl.Text);
            u.Click(u.Find<Button>(T("Ddl.OpenInConsole")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(ddl.Text);

            // Copy DDL of a function and of an event; the reference of a table and its name; a database's DDL.
            u.Open(T("Explorer.Functions"));
            u.ChooseFromSubmenu(u.TreeRow("twice"), T("Explorer.CopyMenu"), T("Explorer.CopyDdl"));
            await Until(() => h.ClipboardText().Result?.Contains("FUNCTION `twice`", StringComparison.Ordinal) == true, "the function DDL");
            u.Open(T("Explorer.Events"));
            u.ChooseFromSubmenu(u.TreeRow("hourly"), T("Explorer.CopyMenu"), T("Explorer.CopyDdl"));
            await Until(() => h.ClipboardText().Result?.Contains("EVENT `hourly`", StringComparison.Ordinal) == true, "the event DDL");
            u.ChooseFromSubmenu(u.TreeRow("gadgets"), T("Explorer.CopyMenu"), T("Explorer.CopyReference"));
            (await h.ClipboardText()).ShouldBe($"{db}.gadgets");
            u.ChooseFromSubmenu(u.TreeRow("gadgets"), T("Explorer.CopyMenu"), T("Explorer.CopyName"));
            (await h.ClipboardText()).ShouldBe("gadgets");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.CopyMenu"), T("Explorer.CopyDdl"));
            await Until(() => h.ClipboardText().Result?.StartsWith($"CREATE DATABASE `{db}`", StringComparison.Ordinal) == true, "the database DDL");

            // Refresh one object: a column added outside shows after refreshing the table.
            u.Open("gadgets");
            u.Open(T("Explorer.Columns"));
            await My.SqlAsync("ALTER TABLE gadgets ADD COLUMN weight DECIMAL(6,2) UNSIGNED", db);
            var shop = h.SourceNode("Shop");
            var before = shop.Model;
            u.ChooseFromMenu(u.TreeRow("label"), T("Explorer.RefreshObject"));
            await Until(() => h.Nodes().Any(n => n.Label == "weight"), "the new column");
            shop.Model.ShouldBeSameAs(before, "only the table was reloaded");

            // A table made outside shows after refreshing its database; a dropped one goes; Refresh reloads everything.
            await My.SqlAsync("CREATE TABLE later (id INT)", db);
            u.ChooseFromMenu(u.TreeRow(db), T("Explorer.RefreshObject"));
            await Until(() => h.Nodes().Any(n => n.Label == "later"), "the table created outside");
            await My.SqlAsync("DROP TABLE gadgets", db);
            u.ChooseFromMenu(u.TreeRow("gadgets"), T("Explorer.RefreshObject"));
            await Until(() => !h.Nodes().Any(n => n.Label == "gadgets"), "the dropped table to go");
            await My.SqlAsync("CREATE TABLE much_later (id INT)", db);
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Refresh")));
            await Until(() => shop is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "much_later"), "the full refresh");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0179", "EXPL-0167", "EXPL-0166")]
    public async Task The_properties_panel_describes_mysql_objects_and_the_server()
    {
        var db = await My.NewDatabaseAsync("props", """
            CREATE TABLE boxes (id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY, size DECIMAL(6,2) DEFAULT 1, kind ENUM('small','big') NOT NULL DEFAULT 'small')
              ENGINE=InnoDB COMMENT='cardboard';
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var rows = h.ViewModel.Factory.Properties.Rows;
            u.Click(u.Find<ToggleButton>(T("Properties.Title")));
            await u.ExpandSource(h, "Shop");
            u.Click(u.TreeRow("Shop"));
            rows.ShouldContain(new PropertyRow(T("Properties.Product"), MariaDb ? "MariaDB" : "MySQL"));
            rows.Single(r => r.Name == T("Properties.Version")).Value.ShouldStartWith($"{My.Version.Major}.{My.Version.Minor}");

            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("boxes"));
            rows.ShouldContain(new PropertyRow(T("DataSource.Comment"), "cardboard"));
            rows.ShouldContain(new PropertyRow("engine", "InnoDB"));
            rows.ShouldContain(new PropertyRow(T("Properties.Reference"), $"{db}.boxes"));
            u.Open("boxes");
            u.Open(T("Explorer.Columns"));
            u.Click(u.TreeRow("id"));
            rows.ShouldContain(new PropertyRow(T("Properties.DataType"), MariaDb || My.Version.Major < 8 ? "int(10) unsigned" : "int unsigned"));
            rows.ShouldContain(new PropertyRow(T("Properties.Identity"), T("Common.Yes")));
            rows.ShouldContain(new PropertyRow("unsigned", "true"));
            u.Click(u.TreeRow("kind"));
            rows.ShouldContain(new PropertyRow("values", "'small','big'"));
            rows.ShouldContain(new PropertyRow(T("Properties.Default"), "'small'"));
            u.Click(u.TreeRow("size"));
            rows.ShouldContain(new PropertyRow(T("Properties.Default"), "1.00"));
            u.Open(T("Explorer.Keys"));
            u.Click(u.TreeRow("PRIMARY"));
            rows.ShouldContain(new PropertyRow(T("Properties.Columns"), "id"));
            h.Screenshot(MariaDb ? "mariadb-explorer-properties" : "mysql-explorer-properties");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0079", "EXPL-0117", "EXPL-0039", "EXPL-0160")]
    public async Task Double_click_menus_and_the_filter_open_mysql_tables_and_consoles()
    {
        var db = await My.NewDatabaseAsync("open", """
            CREATE TABLE customers (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20));
            CREATE TABLE notes (id INT AUTO_INCREMENT PRIMARY KEY, body TEXT);
            INSERT INTO customers (name) VALUES ('Ada'), ('Grace'), ('Linus');
            ANALYZE TABLE customers;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = My.Add(h);
            My.Add(h, "Spare");
            var node = await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));

            // Double-click opens a table's rows in the data editor; the menu opens a console with a SELECT.
            u.DoubleClick(u.TreeRow("customers"));
            var editor = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
            await editor.Loaded();
            editor.Table.Name.ShouldBe("customers");
            editor.Buffer!.Rows.Count.ShouldBe(3);
            u.ChooseFromMenu(u.TreeRow("notes"), T("Explorer.QueryInConsole"));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe($"SELECT * FROM {db}.notes;");

            // The toolbar opens a console on the data source and disconnects it.
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Console")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Source.Id.ShouldBe(source.Id);
            u.Click(u.TreeRow("Shop"));
            u.Click(u.Find<Button>(T("Explorer.Disconnect")));
            await Until(() => !node.IsConnected, "the disconnect");

            // Typing in the filter narrows the data sources.
            u.TypeInto(T("Explorer.Filter"), "spa");
            h.ViewModel.Factory.Explorer.Roots.Select(r => r.Label).ShouldBe(["Spare"]);
            u.TypeInto(T("Explorer.Filter"), string.Empty);
            h.ViewModel.Factory.Explorer.Roots.Count.ShouldBe(2);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
