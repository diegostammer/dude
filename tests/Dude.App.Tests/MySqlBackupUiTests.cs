using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Backup;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// MySQL and MariaDB dumps end to end: mysqldump (mariadb-dump) with its options and the mysql (mariadb) client for the
/// restore, run inside the server's container like a user does it from the explorer; MySQL Shell's parallel dump and load.
/// </summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlBackupUiTests(MySqlUi my)
{
    private static async Task Run(User u, BackupToolDocument document)
    {
        u.Click(u.Find<Button>(document.RunLabel));
        await Until(() => !document.IsRunning && document.Status.Length > 0 && document.Status != T("Backup.Running"), "the run to finish", 180);
        document.StatusIsError.ShouldBeFalse(document.Status + "\n" + document.Log);
    }

    /// <summary>The tools run in the server's own container and reach it on its own port.</summary>
    private void InContainer(User u)
    {
        u.Pick(T("Backup.RunIn"), T("Backup.Host.Docker"));
        u.Fill(T("Backup.Container"), my.Name);
        u.Fill(T("Backup.ToolHost"), "127.0.0.1");
        u.Fill(T("DataSource.Port"), "3306");
    }

    [AvaloniaFact]
    [Feature("BKUP-0009", "BKUP-0011", "BKUP-0019")]
    public async Task A_database_is_dumped_with_mysqldump_options_and_restored_with_the_mysql_client()
    {
        var copy = $"shop_copy_{Guid.NewGuid():N}"[..18];
        var dumps = DumpFolder();
        var dumpTool = my.IsMariaDb ? "mariadb-dump" : "mysqldump";
        try
        {
            using var h = new Harness();
            var u = new User(h);
            my.Add(h);
            await u.ExpandSource(h, "My shop");
            u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            backup.ServerProduct.ShouldBe(my.IsMariaDb ? "MariaDB" : "MySQL");
            backup.Formats.Select(f => f.Value).ShouldBe(my.IsMariaDb ? [DumpFormat.Plain] : [DumpFormat.Plain, DumpFormat.Directory]);
            u.Find<ComboBox>(T("Backup.What")).Items.OfType<Choice<BackupScope>>().Select(c => c.Value)
                .ShouldBe([BackupScope.Database], "accounts are in the mysql database: there is no server-wide dump to offer");
            u.Check("shop");
            u.Pick(T("Backup.Format"), T("Backup.Format.Plain"));
            InContainer(u);
            u.Fill(T("Backup.File"), "/tmp/shop.sql");
            var local = Path.Combine(dumps, "shop.sql");
            u.Fill(T("Backup.CopyOut"), local);

            // The options a user picks for a MySQL dump, each with its flag.
            u.Pick(T("Backup.Consistency"), T("Backup.Consistency.LockAll"));
            u.Check(T("Backup.Clean"));
            u.Check(T("Backup.ExtendedInserts"), false);
            u.Check(T("Backup.ColumnInserts"));
            u.Check(T("Backup.Comments"), false);
            u.Check(T("Backup.HexBlob"));
            u.Check(T("Backup.StripDefiners"));
            u.Check(T("Backup.Events"), false);
            u.Check(T("Backup.Events"));
            u.Check(T("Backup.Routines"), false);
            u.Check(T("Backup.Routines"));
            u.Check(T("Backup.Triggers"), false);
            u.Check(T("Backup.Triggers"));
            (await u.Hover(h, u.Find<CheckBox>(T("Backup.HexBlob")))).ShouldBe("--hex-blob");
            u.TryFind<CheckBox>(T("Backup.Inserts")).ShouldBeNull("mysqldump always writes INSERT statements");
            u.TryFind<CheckBox>(T("Backup.NoOwner")).ShouldBeNull();
            backup.Arguments.ShouldBe(
                "--protocol=TCP --host=127.0.0.1 --port=3306 --user=root " + (my.IsMariaDb ? "--skip-ssl" : "--ssl-mode=DISABLED") +
                " --verbose --result-file=/tmp/shop.sql --lock-all-tables --routines --events --skip-extended-insert --complete-insert --skip-comments --hex-blob --add-drop-table shop");
            backup.CommandText.ShouldBe($"docker exec -i -e MYSQL_PWD {my.Name} {dumpTool} {backup.Arguments}");
            h.Screenshot("mysql-backup");
            await Run(u, backup);
            var dump = await File.ReadAllTextAsync(local, TestContext.Current.CancellationToken);
            dump.ShouldContain("CREATE TABLE `customers`");
            dump.ShouldContain("INSERT INTO `customers` (`id`, `name`, `photo`) VALUES (1,'Ada',0x00FF);");
            dump.ShouldContain("PROCEDURE `order_count`");
            dump.ShouldMatch("TRIGGER `?orders_audit`?"); // MariaDB keeps the body as it was written
            dump.ShouldContain("EVENT `nightly`");
            dump.ShouldNotContain("DEFINER=");
            dump.ShouldNotContain("CREATE DATABASE");
            backup.Log.ShouldContain(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Backup.DefinersStripped"), 4));

            // The structure of two tables only.
            u.Check("shop", false);
            u.Check("shop.customers");
            u.Check("shop.orders");
            u.Pick(T("Backup.Content"), T("Backup.Content.Schema"));
            u.Pick(T("Backup.Consistency"), T("Backup.Consistency.Snapshot"));
            u.Fill(T("Backup.File"), "/tmp/tables.sql");
            var tables = Path.Combine(dumps, "tables.sql");
            u.Fill(T("Backup.CopyOut"), tables);
            backup.Arguments.ShouldContain("--no-data --single-transaction --skip-lock-tables");
            backup.Arguments.ShouldEndWith("shop customers orders");
            await Run(u, backup);
            var structure = await File.ReadAllTextAsync(tables, TestContext.Current.CancellationToken);
            structure.ShouldContain("CREATE TABLE `orders`");
            structure.ShouldNotContain("INSERT INTO `orders`");
            structure.ShouldNotContain("CREATE TABLE `audit`");

            // The first dump goes into a new database with the client.
            u.ChooseFromMenu(u.TreeRow("My shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            InContainer(u);
            u.Fill(T("Restore.CopyIn"), local);
            u.Fill(T("Restore.File"), "/tmp/in-shop.sql");
            restore.Format.Value.ShouldBe(DumpFormat.Plain);
            u.Fill(T("DataSource.Database"), copy);
            u.Check(T("Backup.CreateDatabase"));
            u.TryFind<CheckBox>(T("Restore.SingleTransaction")).ShouldBeNull();
            u.Check(T("Restore.ExitOnError"), false);
            restore.Arguments.ShouldContain("--force");
            u.Check(T("Restore.ExitOnError"));
            restore.Arguments.ShouldEndWith($"'--execute=CREATE DATABASE IF NOT EXISTS `{copy}`;\nUSE `{copy}`;\nsource /tmp/in-shop.sql'");
            restore.CommandText.ShouldStartWith($"docker exec -i -e MYSQL_PWD {my.Name} {(my.IsMariaDb ? "mariadb" : "mysql")} ");
            await Run(u, restore);
            (await my.ScalarAsync($"SELECT COUNT(*) FROM `{copy}`.customers")).ShouldBe(3L);
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = '{copy}'")).ShouldBe(1L);

            // Again, dropping what is there first.
            await my.ExecuteAsync($"INSERT INTO `{copy}`.audit (note) VALUES ('stale')");
            u.Check(T("Backup.Clean"));
            restore.Arguments.ShouldContain($"DROP DATABASE IF EXISTS `{copy}`;");
            await Run(u, restore);
            (await my.ScalarAsync($"SELECT COUNT(*) FROM `{copy}`.audit WHERE note = 'stale'")).ShouldBe(0L);

            // A dump the client cannot run stops at its first error: the run fails with the client's message.
            var broken = Path.Combine(dumps, "broken.sql");
            await File.WriteAllTextAsync(broken, "CREATE TABLE ok_first (id INT);\nTHIS IS NOT SQL;\nCREATE TABLE never (id INT);\n", TestContext.Current.CancellationToken);
            u.Check(T("Backup.Clean"), false);
            u.Fill(T("Restore.CopyIn"), broken);
            u.Fill(T("Restore.File"), "/tmp/in-broken.sql");
            u.Click(u.Find<Button>(restore.RunLabel));
            await Until(() => !restore.IsRunning && restore.Status.Length > 0 && restore.Status != T("Backup.Running"), "the broken restore", 180);
            restore.StatusIsError.ShouldBeTrue(restore.Log);
            restore.Status.ShouldContain("ERROR 1064", customMessage: restore.Log); // the client's message, not only its exit code
            (await my.ScalarAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{copy}' AND TABLE_NAME = 'never'")).ShouldBe(0L);
        }
        finally
        {
            await my.ExecuteAsync($"DROP DATABASE IF EXISTS `{copy}`");
        }
    }
}
