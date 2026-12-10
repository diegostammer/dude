using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlObjectSqlUiTests(MySqlServerUi my) : MySqlObjectSqlUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbObjectSqlUiTests(MySqlServerUi my) : MySqlObjectSqlUiTestsBase(my, mariaDb: true);

/// <summary>
/// The explorer's statements on MySQL and MariaDB objects, as a user runs them: rename, comment, duplicate, empty and drop
/// from the Change menu; Generate SQL; the DDL generator with its options; the schema export.
/// </summary>
public abstract class MySqlObjectSqlUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static string Folder() => Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "my-ddlgen", Guid.NewGuid().ToString("N"))).FullName;

    private static void Change(User u, string row, string item) => u.ChooseFromSubmenu(u.TreeRow(row), T("Explorer.ChangeMenu"), T(item));

    private static async Task Done(Harness h, string what) =>
        await Until(() => h.Services.Notifications.History.Any(n => n.Message.Contains(what, StringComparison.Ordinal)), what);

    [AvaloniaFact]
    [Feature("EXPL-0162", "EXPL-0059", "EXPL-0063")]
    public async Task The_change_menu_renames_comments_duplicates_empties_and_drops_mysql_objects()
    {
        var db = await My.NewDatabaseAsync("chg", """
            CREATE TABLE parts (id INT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY, label VARCHAR(20) CHARACTER SET latin1 NOT NULL DEFAULT 'x' COMMENT 'old note',
              kind INT, CONSTRAINT parts_kind UNIQUE (kind), INDEX parts_label (label));
            CREATE TABLE holders (id INT PRIMARY KEY, part_id INT UNSIGNED, CONSTRAINT holders_part FOREIGN KEY (part_id) REFERENCES parts (id));
            INSERT INTO parts (label, kind) VALUES ('a', 1), ('b', 2);
            CREATE FUNCTION twice(n INT) RETURNS INT DETERMINISTIC RETURN n * 2;
            CREATE EVENT tidy ON SCHEDULE EVERY 1 DAY DO DELETE FROM parts WHERE id < 0;
            CREATE TRIGGER parts_trim BEFORE INSERT ON parts FOR EACH ROW SET NEW.label = TRIM(NEW.label);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));

            // Comments: a table's, a column's (its definition kept), a function's and an event's.
            Change(u, "parts", "Explorer.EditComment");
            u.Answer("spare parts");
            await Done(h, "COMMENT = 'spare parts'");
            (await My.ScalarAsync($"SELECT TABLE_COMMENT FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{db}' AND TABLE_NAME = 'parts'")).ShouldBe("spare parts");
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Columns"));
            Change(u, "label", "Explorer.EditComment");
            u.Answer("the label");
            await Done(h, "MODIFY COLUMN `label`");
            (await My.ScalarAsync($"SELECT CONCAT(COLUMN_TYPE, ' ', CHARACTER_SET_NAME, ' ', IS_NULLABLE, ' ', COLUMN_DEFAULT, ' ', COLUMN_COMMENT) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{db}' AND TABLE_NAME = 'parts' AND COLUMN_NAME = 'label'"))
                .ShouldBe(MariaDb && My.Version >= new Version(10, 2, 7) ? "varchar(20) latin1 NO 'x' the label" : "varchar(20) latin1 NO x the label");
            u.Open(T("Explorer.Functions"));
            Change(u, "twice", "Explorer.EditComment");
            u.Answer("doubles");
            await Done(h, "ALTER FUNCTION");
            (await My.ScalarAsync($"SELECT ROUTINE_COMMENT FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{db}'")).ShouldBe("doubles");
            u.Open(T("Explorer.Events"));
            Change(u, "tidy", "Explorer.EditComment");
            u.Answer("cleans up");
            await Done(h, "ALTER EVENT");
            (await My.ScalarAsync($"SELECT EVENT_COMMENT FROM information_schema.EVENTS WHERE EVENT_SCHEMA = '{db}'")).ShouldBe("cleans up");

            // Renames: a column (CHANGE COLUMN keeps it as it was), an index, an event, a table.
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Columns"));
            Change(u, "label", "Explorer.Rename");
            u.Answer("title");
            await Done(h, "CHANGE COLUMN `label` `title`");
            (await My.ScalarAsync($"SELECT COLUMN_COMMENT FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{db}' AND TABLE_NAME = 'parts' AND COLUMN_NAME = 'title'")).ShouldBe("the label");
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Indexes"));
            Change(u, "parts_label", "Explorer.Rename");
            u.Answer("parts_title");
            await Done(h, "RENAME INDEX");
            u.Open(T("Explorer.Events"));
            Change(u, "tidy", "Explorer.Rename");
            u.Answer("tidy_up");
            await Done(h, "RENAME TO");
            (await My.ScalarAsync($"SELECT EVENT_NAME FROM information_schema.EVENTS WHERE EVENT_SCHEMA = '{db}'")).ShouldBe("tidy_up");
            u.Open(T("Explorer.Tables"));
            Change(u, "holders", "Explorer.Rename");
            u.Answer("owners");
            await Done(h, "RENAME TABLE");
            await Until(() => h.Nodes().Any(n => n.Label == "owners"), "the renamed table");

            // Duplicate (with its rows), count, truncate and delete all rows.
            Change(u, "parts", "Explorer.DuplicateTable");
            u.Answer("parts_copy");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => h.Nodes().Any(n => n.Label == "parts_copy"), "the copy");
            (await My.ScalarAsync("SELECT COUNT(*) FROM parts_copy", db)).ShouldBe(2L);
            u.ChooseFromMenu(u.TreeRow("parts_copy"), T("Explorer.CountRows"));
            await Done(h, Dude.App.Localization.Loc.Instance.Format("Explorer.RowCount", "parts_copy", 2));
            Change(u, "parts_copy", "Explorer.Truncate");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "TRUNCATE TABLE");
            (await My.ScalarAsync("SELECT COUNT(*) FROM parts_copy", db)).ShouldBe(0L);
            await My.SqlAsync("INSERT INTO parts_copy (title) VALUES ('c')", db);
            Change(u, "parts_copy", "Explorer.DeleteAllRows");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DELETE FROM");
            (await My.ScalarAsync("SELECT COUNT(*) FROM parts_copy", db)).ShouldBe(0L);

            // Drops: a foreign key, a unique key, an index, a trigger, an event, a function, a table.
            u.Open("owners");
            u.OpenGroup(h, "owners", T("Explorer.ForeignKeys"));
            Change(u, "holders_part", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DROP FOREIGN KEY");
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Keys"));
            Change(u, "parts_kind", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DROP INDEX parts_kind;");
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Indexes"));
            Change(u, "parts_title", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DROP INDEX parts_title ON");
            u.Open("parts");
            u.OpenGroup(h, "parts", T("Explorer.Triggers"));
            Change(u, "parts_trim", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DROP TRIGGER");
            u.Open(T("Explorer.Events"));
            Change(u, "tidy_up", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, "DROP EVENT");
            u.Open(T("Explorer.Functions"));
            Change(u, "twice", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Done(h, $"DROP FUNCTION {db}.twice;");
            u.Open(T("Explorer.Tables"));
            Change(u, "parts_copy", "Explorer.Drop");
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !h.Nodes().Any(n => n.Label == "parts_copy"), "the dropped table");
            (await My.ScalarAsync($"SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{db}'")).ShouldBe(0L);
            (await My.ScalarAsync($"SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = '{db}'")).ShouldBe(0L);
            h.Services.Notifications.History.ShouldNotContain(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error);

            // A database cannot be renamed or commented on, only dropped.
            u.ChooseFromMenu(u.TreeRow(db), T("Explorer.ChangeMenu"));
            u.TryFind<MenuItem>(T("Explorer.Rename")).ShouldBeNull();
            u.TryFind<MenuItem>(T("Explorer.EditComment")).ShouldBeNull();
            u.Click(u.Find<MenuItem>(T("Explorer.Drop")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => !h.Nodes().Any(n => n.Label == db), "the dropped database");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0114", "EXPL-0157", "EXPL-0158")]
    public async Task Generate_sql_writes_mysql_statements_for_tables_and_routines()
    {
        var db = await My.NewDatabaseAsync("gen", """
            CREATE TABLE `order` (id INT PRIMARY KEY, `total sum` DECIMAL(8,2), note TEXT);
            CREATE FUNCTION twice(n INT) RETURNS INT DETERMINISTIC RETURN n * 2;
            CREATE PROCEDURE add_note(IN id INT, IN body TEXT) UPDATE `order` SET note = body WHERE `order`.id = id;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("order"), T("Generate.Menu"));
            var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            await Until(() => generator.Sql.Length > 0, "the statement");
            generator.Sql.ShouldBe($"SELECT id, `total sum`, note\nFROM {db}.`order`;");
            u.Pick(T("Generate.Kind"), T("Generate.Insert"));
            generator.Sql.ShouldBe($"INSERT INTO {db}.`order` (id, `total sum`, note)\nVALUES (:id, :totalsum, :note);");
            u.Pick(T("Generate.Kind"), T("Generate.Update"));
            generator.Sql.ShouldBe($"UPDATE {db}.`order`\nSET `total sum` = :totalsum, note = :note\nWHERE id = :id;");
            u.Pick(T("Generate.Kind"), T("Generate.Delete"));
            generator.Sql.ShouldBe($"DELETE FROM {db}.`order`\nWHERE id = :id;");
            u.Pick(T("Generate.Kind"), T("Generate.Ddl"));
            await Until(() => generator.Sql.StartsWith("CREATE TABLE `order`", StringComparison.Ordinal), "the DDL");
            u.Click(u.Find<Button>(T("Generate.ToClipboard")));
            (await h.ClipboardText()).ShouldBe(generator.Sql);

            // A function is called in a SELECT, a procedure with CALL; both run in the console.
            u.Open(T("Explorer.Functions"));
            u.ChooseFromMenu(u.TreeRow("twice"), T("Generate.Menu"));
            var call = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            await Until(() => call.Sql.Length > 0, "the call");
            call.Kinds.Select(k => k.Kind).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Call]);
            u.Pick(T("Generate.Kind"), T("Generate.Call"));
            call.Sql.ShouldBe($"SELECT {db}.twice(:n);");
            u.Open(T("Explorer.Procedures"));
            u.ChooseFromMenu(u.TreeRow("add_note"), T("Generate.Menu"));
            var procedure = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GenerateSqlViewModel>();
            u.Pick(T("Generate.Kind"), T("Generate.Call"));
            procedure.Sql.ShouldBe($"CALL {db}.add_note(:id, :body);");
            u.TypeInto(u.Find<TextBox>(T("Generate.Sql")), $"SELECT {db}.twice(21) AS answer;");
            u.Click(u.Find<Button>(T("Generate.ToNewConsole")));
            var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the call's result");
            Convert.ToInt64(console.Results[0].Rows[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(42);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0017", "IOEX-0019", "IOEX-0053", "IOEX-0067")]
    public async Task The_ddl_generator_and_schema_export_write_mysql_scripts_that_run_again()
    {
        var db = await My.NewDatabaseAsync("ddlg", """
            CREATE TABLE b_parent (id INT PRIMARY KEY, name VARCHAR(20) COMMENT 'the name') COMMENT='parents';
            CREATE TABLE a_child (id INT PRIMARY KEY, parent_id INT, CONSTRAINT child_parent FOREIGN KEY (parent_id) REFERENCES b_parent (id));
            INSERT INTO b_parent VALUES (1, 'one'), (2, 'two');
            CREATE VIEW v AS SELECT id FROM b_parent;
            CREATE TRIGGER parent_name BEFORE INSERT ON b_parent FOR EACH ROW BEGIN
              SET NEW.name = UPPER(NEW.name);
              SET NEW.name = TRIM(NEW.name);
            END;
            CREATE PROCEDURE grow() BEGIN
              INSERT INTO b_parent VALUES (3, 'three');
              INSERT INTO b_parent VALUES (4, 'four');
            END;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.Click(u.TreeRow("a_child"));
            u.Click(u.TreeRow("b_parent"), MouseButton.Left, RawInputModifiers.Control);
            u.ChooseFromMenu(u.TreeRow("b_parent"), T("DdlGen.Menu"));
            var generator = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
            await Until(() => generator.Sql.Contains("`a_child`", StringComparison.Ordinal) && generator.Sql.Contains("`b_parent`", StringComparison.Ordinal), "the DDL");
            generator.Sql.IndexOf("CREATE TABLE `b_parent`", StringComparison.Ordinal).ShouldBeLessThan(generator.Sql.IndexOf("CREATE TABLE `a_child`", StringComparison.Ordinal));
            generator.Sql.ShouldContain("COMMENT='parents'");
            generator.Sql.ShouldMatch("TRIGGER `?parent_name`? BEFORE INSERT");
            generator.Sql.ShouldContain("DEFINER=");

            // The options: drop first, IF NOT EXISTS, no comments, no DEFINER, no triggers.
            u.Check(T("DdlGen.Drop"));
            await Until(() => generator.Sql.StartsWith($"DROP TABLE IF EXISTS {db}.b_parent;", StringComparison.Ordinal), "the drop statements");
            u.Check(T("DdlGen.IfNotExists"));
            await Until(() => generator.Sql.Contains("CREATE TABLE IF NOT EXISTS `a_child`", StringComparison.Ordinal), "IF NOT EXISTS");
            u.Check(T("DdlGen.Comments"), false);
            await Until(() => !generator.Sql.Contains("COMMENT", StringComparison.Ordinal), "no comments");
            u.Check(T("DdlGen.Owners"), false);
            await Until(() => !generator.Sql.Contains("DEFINER=", StringComparison.Ordinal), "no definers");
            u.Check(T("DdlGen.Dependents"), false);
            await Until(() => !generator.Sql.Contains("TRIGGER", StringComparison.Ordinal), "no triggers");
            h.Screenshot(MariaDb ? "mariadb-ddl-generator" : "mysql-ddl-generator");

            // The schema export: DDL of every object (routines and triggers too, with or without DEFINER) and the rows.
            u.ChooseFromMenu(u.TreeRow(db), T("DdlGen.ExportMenu"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<DdlGeneratorViewModel>();
            export.Items.Select(i => i.Node.Model.Name).ShouldBe(["a_child", "b_parent", "v", "grow"], ignoreOrder: true);
            await Until(() => export.Sql.Contains("PROCEDURE `grow`", StringComparison.Ordinal), "the schema's DDL");
            export.Sql.ShouldContain("DEFINER=");
            u.Check(T("DdlGen.Owners"), false);
            await Until(() => !export.Sql.Contains("DEFINER=", StringComparison.Ordinal), "no definers");
            var folder = Folder();
            dialogs.Folders.Enqueue(folder);
            u.Click(u.Find<Button>(T("DdlGen.ToFolder")));
            await Until(() => export.Status?.Contains(folder, StringComparison.Ordinal) == true, "the export");
            var script = await File.ReadAllTextAsync(Directory.GetFiles(folder).Single(), TestContext.Current.CancellationToken);
            var rows = await File.ReadAllTextAsync(Path.Combine(folder, "data", $"{db}.b_parent.sql"), TestContext.Current.CancellationToken);
            rows.ShouldContain("'two'");

            // The exported script and rows build the objects again once they are gone.
            await My.SqlAsync("DROP VIEW v; DROP PROCEDURE grow; DROP TABLE a_child; DROP TABLE b_parent;", db);
            var target = My.Add(h, "Again", db);
            var console = h.ViewModel.OpenConsole(target, script + "\n" + rows);
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains(" failed", StringComparison.Ordinal)), "the script");
            console.Output.ShouldContain(o => o.Contains(", 0 failed", StringComparison.Ordinal));
            (await My.ScalarAsync("SELECT COUNT(*) FROM b_parent", db)).ShouldBe(2L);
            await My.SqlAsync("CALL grow()", db);
            (await My.ScalarAsync("SELECT name FROM b_parent WHERE id = 4", db)).ShouldBe("FOUR");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
