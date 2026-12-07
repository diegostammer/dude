using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlTransferUiTests(MySqlServerUi my) : MySqlTransferUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbTransferUiTests(MySqlServerUi my) : MySqlTransferUiTestsBase(my, mariaDb: true);

/// <summary>
/// Rows copied between MySQL (or MariaDB) and PostgreSQL in both directions, into tables DUDE creates with the types
/// translated, and with duplicates updated or skipped in MySQL's way; the @copy script command across engines.
/// A PostgreSQL server of the test's own runs beside the MySQL one.
/// </summary>
public abstract class MySqlTransferUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static async Task Copy(User u, Harness h, TransferDocumentViewModel transfer, string what)
    {
        u.Click(u.Find<Button>(T("Transfer.Run")));
        await Until(() => !transfer.IsRunning && transfer.Status != T("Backup.Running"), what);
        transfer.StatusIsError.ShouldBeFalse(transfer.Status);

        // A finished copy reloads the target's tree when it is open; its rows come back while the user goes on, moving the
        // rows below them: the next right-click waits until the tree has settled, or it lands on a row of the target.
        await Until(() => !h.Nodes().Any(n => n.IsLoading), "the target's tree reloaded after " + what);
    }

    [AvaloniaFact]
    [Feature("XFER-0053", "XFER-0029", "XFER-0035")]
    public async Task Rows_copy_between_mysql_and_postgresql_into_tables_created_on_the_way()
    {
        await using var pg = new PostgresUi();
        await pg.InitializeAsync();
        var db = await My.NewDatabaseAsync("xfer", """
            CREATE TABLE people (id INT UNSIGNED PRIMARY KEY, name VARCHAR(20) NOT NULL, born DATETIME, score DECIMAL(6,2), small TINYINT UNSIGNED, ok TINYINT(1), doc JSON, photo BLOB);
            INSERT INTO people VALUES (1, 'ada', '1815-12-10 08:00:00', 9.5, 200, 1, '{"a": 1}', x'0102'), (2, 'grace', NULL, NULL, NULL, 0, NULL, NULL);
            CREATE TABLE back_home (id INT PRIMARY KEY, label VARCHAR(30), amount DECIMAL(8,2));
            INSERT INTO back_home VALUES (1, 'stays', 1.00);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var shop = My.Add(h);
            pg.Add(h, "Warehouse");

            // MySQL to PostgreSQL: the table is created with PostgreSQL's types and the rows copied.
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("people"), T("Explorer.CopyRows"));
            var transfer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TransferDocumentViewModel>();
            u.Pick(T("Transfer.Target"), "Warehouse");
            u.Fill(T("Transfer.Table"), "public.people_copy");
            u.Check(T("Transfer.CreateTable"));
            h.Screenshot(MariaDb ? "mariadb-transfer-to-postgresql" : "mysql-transfer-to-postgresql");
            await Copy(u, h, transfer, "the copy into PostgreSQL");
            (await Scalar(pg, """
                SELECT string_agg(concat_ws('|', id, name, born, score, small, ok, doc::jsonb->>'a', encode(photo, 'hex')), ';' ORDER BY id) FROM people_copy
                """)).ShouldBe("1|ada|1815-12-10 08:00:00|9.50|200|1|1|0102;2|grace|0", "TINYINT(1) is a number in MySQL");
            (await Scalar(pg, "SELECT string_agg(column_name || ' ' || data_type, ', ' ORDER BY ordinal_position) FROM information_schema.columns WHERE table_name = 'people_copy'"))
                .ShouldBe($"id bigint, name character varying, born timestamp without time zone, score numeric, small smallint, ok smallint, doc {(MariaDb ? "text" : "jsonb")}, photo bytea",
                    "MariaDB's JSON is LONGTEXT");

            // PostgreSQL to MySQL: rows that exist are updated (ON DUPLICATE KEY UPDATE), then skipped.
            await u.ExpandSource(h, "Warehouse");
            u.Open("sales");
            u.OpenGroup(h, "sales", T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("items"), T("Explorer.CopyRows"));
            transfer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TransferDocumentViewModel>();
            u.Pick(T("Transfer.Target"), "Shop");
            u.Fill(T("Transfer.Table"), $"{db}.items_copy");
            u.Check(T("Transfer.CreateTable"));
            u.Fill(T("Transfer.Filter"), "id <= 3");
            await Copy(u, h, transfer, "the copy into MySQL");
            (await My.ScalarAsync("SELECT CONCAT(COUNT(*), ' ', SUM(price), ' ', MAX(state)) FROM items_copy", db)).ShouldBe("3 9.00 paid");
            (await My.ScalarAsync($"SELECT DATA_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = '{db}' AND TABLE_NAME = 'items_copy' AND COLUMN_NAME = 'price'"))
                .ShouldBe("decimal");

            u.ChooseFromMenu(u.TreeRow("customers"), T("Explorer.CopyRows"));
            transfer = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TransferDocumentViewModel>();
            u.Pick(T("Transfer.Target"), "Shop");
            u.Fill(T("Transfer.Table"), $"{db}.back_home");
            u.Fill(T("Transfer.IntoOf").Replace("{0}", "name", StringComparison.Ordinal), "label");
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Upsert"));
            u.Fill(T("Transfer.Keys"), "id");
            await Copy(u, h, transfer, "the upsert into MySQL");
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(id, ':', label, ':', COALESCE(amount, '-')) ORDER BY id) FROM back_home", db)).ShouldBe("1:Ada:1.00,2:Grace:-,3:Linus:-");
            await My.SqlAsync("UPDATE back_home SET label = 'kept' WHERE id = 1", db);
            u.Pick(T("Transfer.Mode"), T("Transfer.Mode.Skip"));
            await Copy(u, h, transfer, "the copy that skips duplicates");
            (await My.ScalarAsync("SELECT label FROM back_home WHERE id = 1", db)).ShouldBe("kept");

            // The @copy script command, from a MySQL console into PostgreSQL.
            var console = h.ViewModel.OpenConsole(shop, $"@copy table SourceSchema={db} SourceTable=back_home TargetConnection=Warehouse TargetSchema=public TargetTable=back_home_copy");
            await console.RunScriptAsync();
            console.Output.ShouldContain(o => o.StartsWith(string.Format(T("Script.Copied"), 3, $"{db}.back_home", "Warehouse: public.back_home_copy"), StringComparison.Ordinal), string.Join("\n", console.Output));
            (await Scalar(pg, "SELECT count(*) FROM back_home_copy")).ShouldBe(3L);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
