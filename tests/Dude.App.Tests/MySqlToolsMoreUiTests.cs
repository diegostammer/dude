using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Sdk.Backup;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlToolsMoreUiTests(MySqlServerUi my) : MySqlToolsMoreUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbToolsMoreUiTests(MySqlServerUi my) : MySqlToolsMoreUiTestsBase(my, mariaDb: true);

/// <summary>
/// MySQL's own programs from DUDE, as a user drives them: dump options (REPLACE or INSERT IGNORE, quoted names, table
/// locks) for mysqldump and the built-in dump, the tools' folder and the backup folder in the settings, the tables
/// chosen from a MySQL Shell dump folder, and the mysql client and MySQL Shell in a tab or the system's terminal.
/// </summary>
public abstract class MySqlToolsMoreUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const string Shop = """
        CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40));
        CREATE TABLE orders (id INT PRIMARY KEY, customer_id INT);
        INSERT INTO customers VALUES (1, 'ada'), (2, 'grace');
        INSERT INTO orders VALUES (10, 1);
        """;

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
        u.Fill(T("Backup.Container"), My.Name);
        u.Fill(T("Backup.ToolHost"), "127.0.0.1");
        u.Fill(T("DataSource.Port"), "3306");
    }

    [AvaloniaFact]
    [Feature("IOEX-0068", "IOEX-0070")]
    public async Task Mysql_dumps_write_replace_or_insert_ignore_with_chosen_quoting_and_locks_from_the_configured_folders()
    {
        var db = await My.NewDatabaseAsync("dumpopt", Shop);
        var dumps = BackupUserExtensions.DumpFolder();
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h, database: db);
            await u.ExpandSource(h, "Shop");

            // The settings say where the tools are and where backups go.
            u.OpenSettingsPage(T("Settings.Page.Terminal"));
            u.Fill(T("Settings.MySqlToolsFolder"), "/usr/bin");
            u.Fill(T("Settings.BackupFolder"), dumps);
            h.Services.Settings.Current.DatabaseTools.MySqlFolder.ShouldBe("/usr/bin");
            h.Services.Settings.Current.DatabaseTools.BackupFolder.ShouldBe(dumps);

            // mysqldump: REPLACE, no quotes, no LOCK TABLES around the rows.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            backup.FilePath.ShouldStartWith(dumps);
            backup.ToolsFolder.ShouldBe("/usr/bin");
            u.Pick(T("Backup.Format"), T("Backup.Format.Plain"));
            InContainer(u);
            u.Fill(T("Backup.File"), "/tmp/options.sql");
            var native = Path.Combine(dumps, "options.sql");
            u.Fill(T("Backup.CopyOut"), native);
            u.Pick(T("Backup.InsertMode"), "REPLACE");
            u.Pick(T("Backup.Quoting"), T("Backup.Quoting.Minimal"));
            u.Check(T("Backup.AddLocks"), false);
            (await u.Hover(h, u.Find<CheckBox>(T("Backup.AddLocks")))).ShouldBe("--skip-add-locks");
            backup.Arguments.ShouldContain("--replace --skip-quote-names --skip-add-locks");
            backup.CommandText.ShouldContain($"/usr/bin/{(MariaDb ? "mariadb-dump" : "mysqldump")} ");
            h.Screenshot(MariaDb ? "mariadb-dump-options" : "mysql-dump-options");
            await Run(u, backup);
            var text = await File.ReadAllTextAsync(native, TestContext.Current.CancellationToken);
            text.ShouldContain("REPLACE INTO customers VALUES"); // MariaDB's tool puts each row on a line of its own
            text.ShouldContain("(2,'grace')");
            text.ShouldNotContain("LOCK TABLES");
            u.Pick(T("Backup.InsertMode"), "INSERT IGNORE");
            u.Pick(T("Backup.Quoting"), T("Backup.Quoting.All"));
            u.Check(T("Backup.AddLocks"));
            backup.Arguments.ShouldContain("--insert-ignore --quote-names");
            backup.Arguments.ShouldNotContain("--skip-add-locks");

            // The built-in dump honours the same options.
            u.Pick(T("Backup.Method"), T("Backup.BuiltIn"));
            var builtIn = Path.Combine(dumps, "built-in.sql");
            u.Fill(T("Backup.File"), builtIn);
            await Run(u, backup);
            text = await File.ReadAllTextAsync(builtIn, TestContext.Current.CancellationToken);
            text.ShouldContain("LOCK TABLES `customers` WRITE;\nINSERT IGNORE INTO `customers` (`id`, `name`) VALUES\n(1, 'ada'),\n(2, 'grace');\nUNLOCK TABLES;");
            u.Pick(T("Backup.InsertMode"), "REPLACE");
            u.Pick(T("Backup.Quoting"), T("Backup.Quoting.Default"));
            u.Check(T("Backup.AddLocks"), false);
            u.Pick(T("Backup.Content"), T("Backup.Content.Data"));
            await Run(u, backup);
            text = await File.ReadAllTextAsync(builtIn, TestContext.Current.CancellationToken);
            text.ShouldContain("REPLACE INTO customers (id, name) VALUES");
            text.ShouldNotContain("LOCK TABLES");

            // The dump restores over the rows there: REPLACE puts back what changed.
            await My.SqlAsync("UPDATE customers SET name = 'changed' WHERE id = 1", db);
            await My.SqlAsync(text, db);
            (await My.ScalarAsync("SELECT name FROM customers WHERE id = 1", db)).ShouldBe("ada");
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0069")]
    public async Task Mysql_tables_are_chosen_from_a_mysql_shell_dump_folder_to_restore()
    {
        Assert.SkipWhen(MariaDb, "MySQL Shell's dump folders are MySQL's");
        var db = await My.NewDatabaseAsync("dumpdir", Shop);
        var copy = db + "_c";
        var dumps = BackupUserExtensions.DumpFolder();
        var inside = $"/tmp/{db}";
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h, database: db);
            await u.ExpandSource(h, "Shop");

            // A MySQL Shell dump of the database, copied out of the container.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.BackUp"));
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<BackupDocumentViewModel>();
            u.Check(db);
            u.Pick(T("Backup.Format"), T("Backup.Format.Directory"));
            InContainer(u);
            u.Fill(T("Backup.File"), inside);
            var local = Path.Combine(dumps, db);
            u.Fill(T("Backup.CopyOut"), local);
            await Run(u, backup);
            File.Exists(Path.Combine(local, "@.json")).ShouldBeTrue();

            // Restoring: the folder's tables are listed; the checked one alone is loaded into another database.
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Explorer.Restore"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<RestoreDocumentViewModel>();
            InContainer(u);
            u.Fill(T("Restore.CopyIn"), local);
            u.Fill(T("Restore.File"), inside);
            restore.Format.Value.ShouldBe(DumpFormat.Directory);
            restore.FolderTables.Select(t => t.Label).ShouldBe([$"{db}.customers", $"{db}.orders"]);
            u.Check($"{db}.customers");
            restore.Arguments.ShouldContain($"--includeTables={db}.customers");
            u.Fill(T("DataSource.Database"), copy);
            u.Check(T("Backup.CreateDatabase"));
            h.Screenshot("mysql-restore-folder-tables");
            await Run(u, restore);
            (await My.ScalarAsync($"SELECT COUNT(*) FROM `{copy}`.customers", null)).ShouldBe(2L);
            (await My.ScalarAsync($"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{copy}' AND TABLE_NAME = 'orders'", null)).ShouldBe(0L);

            // Another file empties the list.
            u.Fill(T("Restore.CopyIn"), string.Empty);
            u.Fill(T("Restore.File"), Path.Combine(dumps, "none.sql"));
            restore.FolderTables.ShouldBeEmpty();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
            await My.DropDatabaseAsync(copy);
        }
    }

    [AvaloniaFact]
    [Feature("AUTO-0014")]
    public async Task Mysql_maintenance_runs_as_saved_tasks_and_triggers_are_turned_off_and_on()
    {
        var db = await My.NewDatabaseAsync("maint", Shop + """

            CREATE TABLE audit (note VARCHAR(40));
            CREATE TRIGGER customers_audit AFTER INSERT ON customers FOR EACH ROW BEGIN
              INSERT INTO audit VALUES (CONCAT('new ', NEW.name));
              INSERT INTO audit VALUES ('again');
            END;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.TableMaintenance"));
            var maintenance = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MySqlMaintenanceViewModel>();
            await Until(() => maintenance.Databases.Contains(db) && !maintenance.IsBusy, "the databases");
            u.Pick(T("DataSource.Database"), db);
            await Until(() => maintenance.Tables.Any(t => t.Name == "orders") && maintenance.Triggers.Count == 1, "the tables and triggers");

            // A task: ANALYZE of two tables, saved under a name and run again later.
            u.Click(u.Find<Button>(T("Maintenance.RunTask")));
            maintenance.Status.ShouldBe(T("Maintenance.ChooseTask"));
            u.Check("customers");
            u.Check("orders");
            u.Click(u.Find<Button>("ANALYZE"));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => maintenance.Status?.StartsWith("ANALYZE", StringComparison.Ordinal) == true, "the analysis");
            u.Click(u.Find<Button>(T("Maintenance.SaveTask")));
            u.Answer("nightly statistics");
            maintenance.SelectedTask!.Name.ShouldBe("nightly statistics");
            h.Services.SavedTasks.For(MySqlMaintenanceViewModel.TaskKind).Single().State["tables"].ShouldBe("customers\norders");
            u.Click(u.Find<Button>(T("Maintenance.None")));
            var before = maintenance.Results;
            u.Pick(T("Maintenance.Tasks"), "nightly statistics");
            u.Click(u.Find<Button>(T("Maintenance.RunTask")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => maintenance.Results != before, "the task's run");
            maintenance.Results.Rows.Select(r => r[0]).ShouldBe([$"{db}.customers", $"{db}.orders"]);
            maintenance.Tables.Where(t => t.IsChecked).Select(t => t.Name).ShouldBe(["customers", "orders"]);

            // Triggers: turned off (dropped, the statement kept), then on again from what DUDE kept.
            u.Click(u.Find<Button>(T("Maintenance.DisableTriggers")));
            maintenance.Status.ShouldBe(T("Maintenance.NoTriggers"));
            u.Check("customers_audit");
            u.Click(u.Find<Button>(T("Maintenance.DisableTriggers")));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            u.Click(u.Find<Button>("ConfirmYes"));
            var off = string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Maintenance.TriggerOff"), "customers_audit");
            await Until(() => maintenance.Triggers.Any(t => t.Label == off), "the trigger turned off");
            h.Screenshot(MariaDb ? "mariadb-maintenance-tasks" : "mysql-maintenance-tasks");
            await My.SqlAsync("INSERT INTO customers VALUES (3, 'linus')", db);
            (await My.ScalarAsync("SELECT COUNT(*) FROM audit", db)).ShouldBe(0L);
            u.Check(off);
            u.Click(u.Find<Button>(T("Maintenance.EnableTriggers")));
            u.Click(u.Find<Button>("ConfirmYes"));
            await Until(() => maintenance.Triggers.SingleOrDefault()?.Label == "customers_audit", "the trigger turned on");
            await My.SqlAsync("INSERT INTO customers VALUES (4, 'ken')", db);
            (await My.ScalarAsync("SELECT GROUP_CONCAT(note ORDER BY note) FROM audit", db)).ShouldBe("again,new ken");

            // Deleting the task.
            u.Click(u.Find<Button>(T("Maintenance.DeleteTask")));
            maintenance.SavedTasks.ShouldBeEmpty();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    /// <summary>A stand-in for a client: it notes its arguments and password, and runs <paramref name="command"/> in the server's container.</summary>
    private async Task<string> StandIn(string name, string command)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "mysql-cli", Guid.NewGuid().ToString("N"))).FullName;
        var script = Path.Combine(dir, name);
        await File.WriteAllTextAsync(script, $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{dir}/args.txt"
            printf '%s' "$MYSQL_PWD" > "{dir}/password.txt"
            exec docker exec -i -e MYSQL_PWD {My.Name} {command}
            """.Replace("\r", string.Empty, StringComparison.Ordinal), TestContext.Current.CancellationToken);
#pragma warning disable CA1416 // the tests skip Windows
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#pragma warning restore CA1416
        return script;
    }

    [AvaloniaFact]
    [Feature("UIUX-0079", "EXTN-0057")]
    public async Task Mysql_the_mysql_client_and_mysql_shell_open_in_a_tab_or_the_system_terminal()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "the stand-ins for the clients are shell scripts");
        var client = await StandIn("mysql", $"{(MariaDb ? "mariadb" : "mysql")} --table --unbuffered --user=root --database=shop");
        var folder = Path.GetDirectoryName(client)!;
        using var h = new Harness();
        var u = new User(h);
        My.Add(h);
        await u.ExpandSource(h, "Shop");
        u.OpenSettingsPage(T("Settings.Page.Terminal"));
        u.Fill(T("Settings.MySqlClientPath"), client);

        // The mysql client in a tab: the password in its environment, never among its arguments.
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Cli.OpenMySql"));
        var cli = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CliConsoleViewModel>();
        cli.Title.ShouldBe("mysql: Shop");
        await Until(() => cli.IsRunning, "the client to start");
        u.TypeInto(u.Find<TextBox>(T("Cli.Input")), "SELECT 40 + 2 AS answer;");
        u.Press(PhysicalKey.Enter);
        await Until(() => cli.Output.Contains("| answer |", StringComparison.Ordinal) && cli.Output.Contains("|     42 |", StringComparison.Ordinal), "the answer");
        h.Screenshot(MariaDb ? "mariadb-cli" : "mysql-cli");
        var args = await File.ReadAllLinesAsync(Path.Combine(folder, "args.txt"), TestContext.Current.CancellationToken);
        args.ShouldBe(["--table", "--unbuffered", $"--host={My.Host}", $"--port={My.Port}", "--user=root", "--database=shop"]);
        (await File.ReadAllTextAsync(Path.Combine(folder, "password.txt"), TestContext.Current.CancellationToken)).ShouldBe(MySqlServerUi.Password);
        u.Click(u.Find<Button>(T("Cli.Stop")));
        await Until(() => !cli.IsRunning, "the client to end");

        // The same client in the system's terminal, the password again in the environment only.
        var started = new List<ProcessStartInfo>();
        cli.StartExternal = info =>
        {
            started.Add(info);
            return started.Count == 1;
        };
        u.Click(u.Find<Button>(T("Cli.SystemTerminal")));
        started.Single().FileName.ShouldBe("x-terminal-emulator");
        started[0].ArgumentList.ShouldBe(["-e", client, "--table", "--unbuffered", $"--host={My.Host}", $"--port={My.Port}", "--user=root", "--database=shop"]);
        started[0].Environment["MYSQL_PWD"].ShouldBe(MySqlServerUi.Password);
        cli.Output.ShouldContain(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Cli.TerminalOpened"), "x-terminal-emulator"));
        u.Click(u.Find<Button>(T("Cli.SystemTerminal")));
        cli.Output.ShouldContain(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Cli.TerminalFailed"), "x-terminal-emulator"));

        // The program can be changed from the tab; it is the setting.
        var label = string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Cli.ClientProgram"), "mysql");
        u.Click(u.Find<Button>(label));
        u.Answer(client + " ");
        h.Services.Settings.Current.DatabaseTools.MySqlClient.ShouldBe(client);
        h.ViewModel.Factory.CloseDockable(cli);

        if (MariaDb)
        {
            return; // MySQL Shell is MySQL's
        }

        // MySQL Shell in SQL mode: the password is its first line of input.
        var shell = await StandIn("mysqlsh", "mysqlsh --sql --passwords-from-stdin --interactive --host=127.0.0.1 --port=3306 --user=root --schema=shop");
        u.Fill(T("Settings.MySqlShellPath"), shell);
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Cli.OpenShell"));
        var mysqlsh = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CliConsoleViewModel>();
        mysqlsh.Title.ShouldBe("mysqlsh: Shop");
        await Until(() => mysqlsh.IsRunning, "MySQL Shell to start");
        u.TypeInto(u.Find<TextBox>(T("Cli.Input")), "SELECT 6 * 7 AS answer;");
        u.Press(PhysicalKey.Enter);
        await Until(() => mysqlsh.Output.Contains("42", StringComparison.Ordinal), "MySQL Shell's answer", 60);
        (await File.ReadAllLinesAsync(Path.Combine(Path.GetDirectoryName(shell)!, "args.txt"), TestContext.Current.CancellationToken))
            .ShouldBe(["--sql", "--passwords-from-stdin", "--interactive", $"--host={My.Host}", $"--port={My.Port}", "--user=root", "--schema=shop"]);
        (await File.ReadAllTextAsync(Path.Combine(Path.GetDirectoryName(shell)!, "password.txt"), TestContext.Current.CancellationToken)).ShouldBeEmpty();
        u.Click(u.Find<Button>(T("Cli.Stop")));
        await Until(() => !mysqlsh.IsRunning, "MySQL Shell to end");
    }
}
