using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlImportExportUiTests(MySqlServerUi my) : MySqlImportExportUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbImportExportUiTests(MySqlServerUi my) : MySqlImportExportUiTestsBase(my, mariaDb: true);

/// <summary>
/// MySQL and MariaDB rows to files and back: every export format, imports into new and existing tables with MySQL's
/// duplicate handling, and the built-in dump and restore (no mysqldump needed).
/// </summary>
public abstract class MySqlImportExportUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static string Folder(string name) =>
        Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", name + "-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static TextBox Box(User u, string key) => u.Find<TextBox>(T(key));

    [AvaloniaFact]
    [Feature("GRID-0261", "GRID-0262", "IOEX-0032", "IOEX-0050")]
    public async Task Mysql_rows_export_to_every_format()
    {
        var db = await My.NewDatabaseAsync("exp", """
            CREATE TABLE parts (id INT UNSIGNED PRIMARY KEY, name VARCHAR(20), price DECIMAL(8,2), made DATE, data VARBINARY(4), flags BIT(4), doc JSON);
            INSERT INTO parts VALUES (1, 'bolt', 2.50, '2026-01-02', x'0A0B', b'0101', '{"k": 1}'), (2, 'nut; washer', NULL, NULL, NULL, NULL, NULL);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var folder = Folder("my-export");
            My.Add(h);
            await u.OpenTable(h, db, "parts");
            u.Button(T("Table.Export"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
            u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "parts.csv"));
            u.Pick(T("Export.Format"), "CSV");
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the CSV export");
            export.StatusIsError.ShouldBeFalse(export.Status);
            var csv = await File.ReadAllTextAsync(export.FilePath, TestContext.Current.CancellationToken);
            csv.ShouldStartWith("id,name,price,made,data,flags,doc\n1,bolt,2.50,2026-01-02,");
            csv.ShouldContain("\n2,nut; washer,,,,,\n");
            foreach (var (format, start) in new[]
            {
                ("JSON", "[\n  {\n    \"id\": 1"), ("SQL INSERT", "INSERT INTO"), ("Excel (XLSX)", "PK"), ("HTML", "<!DOCTYPE html>"), ("XML", "<?xml"),
                ("Markdown", "| id"), ("JSON Lines", "{\"id\":1"), ("TSV", "id\tname"),
            })
            {
                u.Pick(T("Export.Format"), format);
                u.Button(T("Export.Start"));
                await Until(() => !export.IsRunning, format);
                export.StatusIsError.ShouldBeFalse(export.Status);
                (await File.ReadAllTextAsync(export.FilePath, TestContext.Current.CancellationToken)).ShouldStartWith(start, customMessage: format);
            }

            // The INSERTs name the MySQL table and run again on the server.
            u.Pick(T("Export.Format"), "SQL INSERT");
            u.TypeInto(Box(u, "Export.TableName"), $"{db}.parts_again");
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the INSERT export");
            await My.SqlAsync("CREATE TABLE parts_again LIKE parts", db);
            await My.SqlAsync(await File.ReadAllTextAsync(export.FilePath, TestContext.Current.CancellationToken), db);
            (await My.ScalarAsync("SELECT CONCAT(COUNT(*), ' ', SUM(price), ' ', MAX(name)) FROM parts_again", db)).ShouldBe("2 2.50 nut; washer");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0071", "IOEX-0026", "IOEX-0029", "IOEX-0047")]
    public async Task Files_import_into_new_and_existing_mysql_tables()
    {
        var db = await My.NewDatabaseAsync("imp", "CREATE TABLE stock (sku VARCHAR(8) PRIMARY KEY, name VARCHAR(20), price DECIMAL(8,2)); INSERT INTO stock VALUES ('A', 'Old apple', 0);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var folder = Folder("my-import");
            var fruit = Path.Combine(folder, "fruit.csv");
            await File.WriteAllTextAsync(fruit, "sku,name,price,picked,meta\nA,Apple,1.5,2026-03-04 10:00:00,\"{\"\"a\"\": 1}\"\nB,Banana,2,2026-03-05 11:30:00,\"{\"\"a\"\": 2}\"\n", TestContext.Current.CancellationToken);
            My.Add(h);
            await u.ExpandSource(h, "Shop");

            // A new table: MySQL's types for what the file holds (exact decimals, DATETIME, JSON).
            u.ChooseFromMenu(u.TreeRow(db), T("Explorer.ImportData"));
            var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
            import.CanDisableTriggers.ShouldBeFalse("MySQL cannot switch triggers off");
            u.TypeInto(Box(u, "Import.File"), fruit);
            u.Button(T("Import.Read"));
            import.Mapping.Select(m => (m.Source, m.TypeName)).ShouldBe([("sku", "text"), ("name", "text"), ("price", "decimal(38,10)"), ("picked", "datetime(6)"), ("meta", "json")]);
            u.TypeInto(Box(u, "Import.Table"), $"{db}.fruit");
            u.TypeInto(u.Find<TextBox>(string.Format(T("Import.TypeColumn"), "sku")), "varchar(8)");
            u.Button(T("Import.Start"));
            await Until(() => !import.IsRunning, "the import");
            import.StatusIsError.ShouldBeFalse(import.Status);
            (await My.ScalarAsync("SELECT CAST(CONCAT(CAST(SUM(price) AS DECIMAL(8,2)), ' ', CAST(MAX(picked) AS DATETIME), ' ', SUM(JSON_EXTRACT(meta, '$.a'))) AS CHAR) FROM fruit", db))
                .ShouldBe("3.50 2026-03-05 11:30:00 3");

            // Into an existing table: rows with the same key are updated (ON DUPLICATE KEY UPDATE), then skipped.
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("stock"), T("Explorer.ImportData"));
            import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
            u.TypeInto(Box(u, "Import.File"), fruit);
            u.Button(T("Import.Read"));
            u.Check(string.Format(T("Import.IncludeColumn"), "picked"), false);
            u.Check(string.Format(T("Import.IncludeColumn"), "meta"), false);
            u.Pick(T("Import.Mode"), T("Enum.ImportMode.Upsert"));
            u.TypeInto(Box(u, "Import.Keys"), "sku");
            u.Button(T("Import.Start"));
            await Until(() => !import.IsRunning, "the upsert");
            import.StatusIsError.ShouldBeFalse(import.Status);
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(sku, ':', name, ':', price) ORDER BY sku) FROM stock", db)).ShouldBe("A:Apple:1.50,B:Banana:2.00");
            await My.SqlAsync("UPDATE stock SET name = 'kept' WHERE sku = 'A'", db);
            u.Pick(T("Import.Mode"), T("Enum.ImportMode.SkipDuplicates"));
            u.Button(T("Import.Start"));
            await Until(() => !import.IsRunning, "the import that skips duplicates");
            import.StatusIsError.ShouldBeFalse(import.Status);
            (await My.ScalarAsync("SELECT name FROM stock WHERE sku = 'A'", db)).ShouldBe("kept");
            u.Pick(T("Import.Mode"), T("Enum.ImportMode.TruncateFirst"));
            u.Button(T("Import.Start"));
            await Until(() => !import.IsRunning, "the truncating import");
            (await My.ScalarAsync("SELECT COUNT(*) FROM stock", db)).ShouldBe(2L);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0024", "BKUP-0037", "BKUP-0013", "IOEX-0066")]
    public async Task The_built_in_dump_writes_mysql_databases_that_restore_elsewhere()
    {
        var db = await My.NewDatabaseAsync("bk", """
            CREATE TABLE parts (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20) NOT NULL, note TEXT, data BLOB, flags BIT(4), born DATE, doc JSON, total INT AS (CHAR_LENGTH(name)));
            CREATE TABLE stock (part_id INT, qty INT, FOREIGN KEY (part_id) REFERENCES parts (id));
            INSERT INTO parts (name, note, data, flags, born, doc) VALUES ('bolt', 'it''s a \\ back\nslash', x'00FF', b'1010', '2026-01-02', '{"a": 1}'), ('nut', NULL, NULL, NULL, NULL, NULL);
            INSERT INTO stock VALUES (1, 10), (2, 20);
            CREATE VIEW big AS SELECT * FROM stock WHERE qty > 10;
            CREATE VIEW bigger AS SELECT * FROM big WHERE qty > 15;
            CREATE FUNCTION twice(n INT) RETURNS INT DETERMINISTIC BEGIN RETURN n * 2; END;
            CREATE TRIGGER parts_name BEFORE INSERT ON parts FOR EACH ROW BEGIN SET NEW.name = LOWER(NEW.name); END;
            CREATE EVENT nightly ON SCHEDULE EVERY 1 DAY DO DELETE FROM stock WHERE qty = 0;
            """);
        var target = await My.NewDatabaseAsync("bkto");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var folder = Folder("my-dump");
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Check(db);
            u.Fill(T("Backup.Comment"), "before the upgrade");
            u.Check(T("Backup.Clean"));
            u.Check(T("Backup.NoOwner"));
            var file = Path.Combine(folder, "dump.sql");
            u.Fill(T("Backup.File"), file);
            h.Screenshot(MariaDb ? "mariadb-backup-builtin" : "mysql-backup-builtin");
            u.Click(u.Find<Button>(backup.RunLabel));
            await Until(() => !backup.IsRunning && backup.Status.Length > 0 && backup.Status != T("Backup.Running"), "the dump", 120);
            backup.StatusIsError.ShouldBeFalse(backup.Status + "\n" + backup.Log);
            var script = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            script.ShouldContain("-- before the upgrade");
            script.ShouldContain("DROP TABLE IF EXISTS parts;");
            script.ShouldContain("X'00FF'");
            script.ShouldContain("DELIMITER ;;");
            script.ShouldNotContain("DEFINER=");
            script.IndexOf("VIEW `bigger`", StringComparison.Ordinal).ShouldBeGreaterThan(script.IndexOf("VIEW `big`", StringComparison.Ordinal));
            backup.Log.ShouldContain($"table data {db}.parts");

            // Restored into another database with the built-in restore.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            u.Fill(T("Restore.File"), file);
            u.Fill(T("DataSource.Database"), target);
            u.Click(u.Find<Button>(restore.RunLabel));
            await Until(() => !restore.IsRunning && restore.Status.Length > 0 && restore.Status != T("Backup.Running"), "the restore", 120);
            restore.StatusIsError.ShouldBeFalse(restore.Status + "\n" + restore.Log);
            (await My.ScalarAsync("SELECT CONCAT_WS('|', COUNT(*), MAX(note), HEX(MAX(data)), MAX(flags + 0), MAX(born), MAX(total), MAX(JSON_EXTRACT(doc, '$.a'))) FROM parts", target))
                .ShouldBe("2|it's a \\ back\nslash|00FF|10|2026-01-02|4|1");
            (await My.ScalarAsync("SELECT CAST(CONCAT(twice(2), ' ', (SELECT COUNT(*) FROM bigger), ' ', (SELECT COUNT(*) FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = DATABASE()), ' ', (SELECT COUNT(*) FROM information_schema.EVENTS WHERE EVENT_SCHEMA = DATABASE())) AS CHAR)", target))
                .ShouldBe("4 1 1 1");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
            await My.DropDatabaseAsync(target);
        }
    }
}
