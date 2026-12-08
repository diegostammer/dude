using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Native SQL Server backup and restore as a user runs them: full, differential, log, copy-only, striped, device,
/// compressed, encrypted and verified backups with their media options and history; restores planned from the
/// history or from files, to a point in time on the timeline, under another name with moved files, over the database
/// after a tail-log backup, in standby, of single files and of suspect pages, and backup sets verified first.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerNativeBackupUiTests(SqlServerUi ms)
{
    private const string Folder = "/var/opt/mssql/data/";

    private const string Setup = """
        ALTER DATABASE CURRENT SET RECOVERY FULL;
        CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20));
        INSERT dbo.t VALUES (1, N'one');
        """;

    private static async Task<MsBackupViewModel> OpenBackup(User u, Harness h, SqlServerUi ms, string db)
    {
        ms.Add(h, database: db);
        await u.ExpandSource(h, "Shop");
        u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsBackup.Open"));
        var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsBackupViewModel>();
        await Until(() => backup.Databases.Count > 0 && !backup.IsBusy, "the backup tab");
        backup.StatusIsError.ShouldBeFalse(backup.Status);
        return backup;
    }

    private static async Task Run(User u, MsBackupViewModel backup, bool succeeds = true)
    {
        var before = backup.Completed;
        u.Click(u.Find<Button>(T("MsBackup.Run")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => backup.Completed > before && !backup.IsBusy, "the backup", 180);
        backup.StatusIsError.ShouldBe(!succeeds, backup.Status);
    }

    private static async Task Run(User u, MsRestoreViewModel restore, string button = "MsRestore.Run")
    {
        var before = restore.Completed;
        u.Click(u.Find<Button>(T(button)));
        if (button == "MsRestore.Run")
        {
            u.Click(u.Find<Button>("ConfirmYes"));
        }

        await Until(() => restore.Completed > before && !restore.IsBusy, button, 180);
        restore.StatusIsError.ShouldBeFalse(restore.Status + "\n" + restore.Script);
    }

    /// <summary>Presses on the slider's thumb, drags it in small steps to a fraction of the track and lets go.</summary>
    private static void DragThumb(Harness h, Slider slider, double fraction)
    {
        UiCoverage.RecordControl(slider);
        var thumb = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(slider).OfType<Avalonia.Controls.Primitives.Thumb>().First();
        var from = thumb.TranslatePoint(new Avalonia.Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), h.Window)!.Value;
        var to = slider.TranslatePoint(new Avalonia.Point(slider.Bounds.Width * fraction, slider.Bounds.Height / 2), h.Window)!.Value;
        h.Window.MouseMove(from);
        h.Window.MouseDown(from, Avalonia.Input.MouseButton.Left);
        Harness.Pump();
        for (var step = 1; step <= 10; step++)
        {
            h.Window.MouseMove(from + ((to - from) * step / 10), Avalonia.Input.RawInputModifiers.LeftMouseButton);
            Harness.Pump();
        }

        h.Window.MouseUp(to, Avalonia.Input.MouseButton.Left);
        Harness.Pump();
    }

    [AvaloniaFact]
    [Feature("BKUP-0001", "BKUP-0025", "BKUP-0044", "BKUP-0045", "BKUP-0046", "BKUP-0047", "BKUP-0048", "BKUP-0049", "BKUP-0006")]
    public async Task Full_differential_log_copy_only_striped_device_and_encrypted_backups_are_taken_and_listed()
    {
        var db = await ms.NewDatabaseAsync("bk", Setup);
        var device = $"{db}_dev";
        var certificate = $"{db}_cert";
        await ms.SqlAsync($"""
            IF NOT EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##') CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Master-Key-Pass-1';
            CREATE CERTIFICATE [{certificate}] WITH SUBJECT = 'DUDE backup tests';
            EXEC sp_addumpdevice N'disk', N'{device}', N'{Folder}{device}.bak';
            """, "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var backup = await OpenBackup(u, h, ms, db);
            backup.Database.ShouldBe(db);
            backup.Files.ShouldStartWith($"{Folder}{db}_full_");

            // A full backup striped over two files, on a new media set, named, kept 7 days, compressed and verified.
            u.Fill(T("DataSource.Files"), $"{Folder}{db}_a.bak\n{Folder}{db}_b.bak");
            u.Pick(T("MsBackup.Media"), "FORMAT");
            u.Fill("MEDIANAME", "dude_media");
            u.Fill("NAME", "nightly");
            u.Fill("DESCRIPTION", "taken by the tests");
            u.Fill("RETAINDAYS", "7");
            u.Check("CONTINUE_AFTER_ERROR");
            u.Pick(T("MsBackup.Compression"), "COMPRESSION");
            backup.Script.ShouldStartWith($"BACKUP DATABASE [{db}] TO DISK = N'{Folder}{db}_a.bak', DISK = N'{Folder}{db}_b.bak' WITH INIT, FORMAT, MEDIANAME = N'dude_media', NAME = N'nightly', "
                + "DESCRIPTION = N'taken by the tests', RETAINDAYS = 7, CHECKSUM, CONTINUE_AFTER_ERROR, COMPRESSION, STATS = 10;");
            backup.Script.ShouldContain("RESTORE VERIFYONLY FROM DISK");
            h.Screenshot("mssql-backup");
            await Run(u, backup);
            (await ms.ScalarAsync($"""
                SELECT CONCAT(b.type, '|', b.name, '|', b.description, '|', b.has_backup_checksums, '|', IIF(b.compressed_backup_size < b.backup_size, 'smaller', 'same'), '|',
                  IIF(b.expiration_date > GETDATE(), 'expires', 'kept'), '|', (SELECT COUNT(*) FROM msdb.dbo.backupmediafamily f WHERE f.media_set_id = b.media_set_id), '|', s.name)
                FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediaset s ON s.media_set_id = b.media_set_id WHERE b.database_name = '{db}'
                """, "msdb")).ShouldBe("D|nightly|taken by the tests|1|smaller|expires|2|dude_media");
            h.Services.Notifications.History.ShouldContain(n => n.Group == MsBackupViewModel.KindName && n.Message.Contains(db));
            backup.Files.ShouldStartWith($"{Folder}{db}_full_");

            // Differential, then log; then a copy-only full that leaves the chain alone.
            await ms.SqlAsync("INSERT dbo.t VALUES (2, N'two');", db);
            u.Pick("BACKUP", "DIFFERENTIAL");
            backup.Files.ShouldStartWith($"{Folder}{db}_diff_");
            await Run(u, backup);
            u.Pick("BACKUP", "LOG");
            backup.Files.ShouldEndWith(".trn");
            u.Pick(T("MsBackup.LogOption"), "NO_TRUNCATE");
            backup.Script.ShouldContain("NO_TRUNCATE, STATS = 10;");
            await Run(u, backup);
            u.Pick("BACKUP", "FULL");
            u.Check("COPY_ONLY");
            u.Pick(T("MsBackup.Media"), "INIT");
            u.Fill("NAME", string.Empty);
            u.Fill("DESCRIPTION", string.Empty);
            u.Fill("RETAINDAYS", string.Empty);
            u.Check("CONTINUE_AFTER_ERROR", false);
            u.Pick(T("MsBackup.Compression"), "NO_COMPRESSION");
            await Run(u, backup);
            u.Check("COPY_ONLY", false);

            // To a backup device, appended; encrypted with a server certificate; without checksum or verification.
            u.Pick("TO", "DEVICE");
            u.Pick(T("MsBackup.Device"), device);
            u.Pick(T("MsBackup.Media"), "NOINIT");
            await Run(u, backup);
            u.Pick("TO", "DISK");
            u.Check("ENCRYPTION");
            u.Pick("ALGORITHM", "AES_128");
            u.Pick(T("MsBackup.Encryptor"), $"SERVER CERTIFICATE = [{certificate}]");
            u.Check("CHECKSUM", false);
            u.Check(T("MsBackup.Verify"), false);
            backup.Statements.ShouldHaveSingleItem().ShouldContain($"NO_CHECKSUM, NO_COMPRESSION, ENCRYPTION (ALGORITHM = AES_128, SERVER CERTIFICATE = [{certificate}]), STATS = 10;");
            await Run(u, backup);
            (await ms.ScalarAsync($"""
                SELECT STRING_AGG(CONCAT(b.type, b.is_copy_only, ISNULL(b.key_algorithm, ''), ISNULL(f.logical_device_name, '')), ',') WITHIN GROUP (ORDER BY b.backup_set_id)
                FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily f ON f.media_set_id = b.media_set_id AND f.family_sequence_number = 1 WHERE b.database_name = '{db}'
                """, "msdb")).ShouldBe($"D0,I0,L1,D1,D0{device},D0aes_128"); // NO_TRUNCATE makes the log backup copy-only

            // The history lists them, newest first; the URL script is written for Azure Blob Storage.
            await Until(() => backup.History.Rows.Count == 7, "the history"); // the striped set shows both files
            backup.History.Rows[0][1].ShouldBe("FULL");
            backup.History.Rows[0][8].ShouldStartWith("CERTIFICATE"); // CERTIFICATE_OAEP_256 from 2025
            u.Pick("TO", "URL");
            u.Fill("URL", "https://account.blob.core.windows.net/backups/shop.bak");
            backup.Statements[0].ShouldStartWith($"BACKUP DATABASE [{db}] TO URL = N'https://account.blob.core.windows.net/backups/shop.bak' WITH");
            u.Click(u.Find<Button>(T("Model.CopyScript")));
            (await h.ClipboardText()).ShouldBe(backup.Script);
            u.Click(u.Find<Button>(T("File.OpenInConsole")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(backup.Script);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"EXEC sp_dropdevice N'{device}'; DROP CERTIFICATE [{certificate}];", "master");
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0002", "BKUP-0051", "BKUP-0052", "BKUP-0055")]
    public async Task A_database_is_restored_to_a_point_in_time_under_another_name_and_over_itself_after_a_tail_log_backup()
    {
        var db = await ms.NewDatabaseAsync("rs", Setup);
        var copy = db + "_copy";
        var standby = db + "_sb";
        await ms.SqlAsync($"""
            BACKUP DATABASE [{db}] TO DISK = N'{Folder}{db}_full.bak' WITH INIT, CHECKSUM;
            INSERT [{db}].dbo.t VALUES (2, N'two');
            BACKUP DATABASE [{db}] TO DISK = N'{Folder}{db}_diff.bak' WITH INIT, DIFFERENTIAL;
            INSERT [{db}].dbo.t VALUES (3, N'three');
            BACKUP LOG [{db}] TO DISK = N'{Folder}{db}_log1.trn' WITH INIT;
            INSERT [{db}].dbo.t VALUES (4, N'four');
            """, "master");
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var point = (DateTime)(await ms.ScalarAsync("SELECT SYSDATETIME()", "master"))!;
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        await ms.SqlAsync($"INSERT [{db}].dbo.t VALUES (5, N'five'); BACKUP LOG [{db}] TO DISK = N'{Folder}{db}_log2.trn' WITH INIT;", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsRestore.Open"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => restore.Sets.Count == 4 && !restore.IsBusy, "the backup sets");
            restore.SourceDatabase.ShouldBe(db);
            restore.Sets.Select(s => $"{s.Type}:{s.IsChecked}").ShouldBe(["FULL:True", "DIFFERENTIAL:True", "LOG:True", "LOG:True"]);

            // Every set of the plan is readable.
            await Run(u, restore, "MsRestore.Verify");
            restore.Verification.Rows.Select(r => r[2]).ShouldBe(["OK", "OK", "OK", "OK"]);

            // To a new name, files moved beside the old ones, stopped at the point, restricted to owners.
            u.Fill(T("MsRestore.Target"), copy);
            restore.RestoreFiles.Select(f => f.Target).ShouldBe([$"{Folder}{copy}_{db}.mdf", $"{Folder}{copy}_{db}_log.ldf"]);
            var log = restore.RestoreFiles[1];
            u.Fill($"MOVE {log.LogicalName}", $"{Folder}{copy}_moved_log.ldf"); // the user puts one file elsewhere
            restore.Script.ShouldContain($"MOVE N'{log.LogicalName}' TO N'{Folder}{copy}_moved_log.ldf'");
            u.Check(T("MsRestore.PointInTime"));
            var timeline = u.Find<Slider>(T("MsRestore.Timeline"));
            DragThumb(h, timeline, -0.2);
            restore.Timeline.ShouldBe(0);
            restore.StopAt.ShouldBe(restore.Earliest);
            restore.Sets[^1].IsChecked.ShouldBeFalse(); // the last log is not needed to reach the first backup's time
            DragThumb(h, timeline, 1.2);
            restore.Timeline.ShouldBe(1000);
            restore.Sets.ShouldAllBe(s => s.IsChecked);
            u.Fill("STOPAT", MsRestoreViewModel.Time(point));
            restore.Timeline.ShouldBeInRange(1, 999);
            restore.Sets.Count(s => s.IsChecked).ShouldBe(4);
            u.Check("RESTRICTED_USER");
            restore.Script.ShouldContain($"STOPAT = N'{MsRestoreViewModel.Time(point)}', RECOVERY, RESTRICTED_USER;");
            h.Screenshot("mssql-restore");
            await Run(u, restore);
            (await ms.ScalarAsync($"SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM [{copy}].dbo.t", "master")).ShouldBe("1,2,3,4");
            (await ms.ScalarAsync($"SELECT user_access_desc FROM sys.databases WHERE name = '{copy}'", "master")).ShouldBe("RESTRICTED_USER");

            // Over the database itself, after a tail-log backup that keeps the last change.
            await ms.SqlAsync($"INSERT [{db}].dbo.t VALUES (6, N'six');", "master");
            u.Fill(T("MsRestore.Target"), db);
            u.Check(T("MsRestore.PointInTime"), false);
            u.Check("RESTRICTED_USER", false);
            u.Check(T("MsRestore.TailLog"));
            restore.Script.ShouldContain($"BACKUP LOG [{db}] TO DISK = N'{restore.TailFile}' WITH INIT, NORECOVERY;");
            await Run(u, restore);
            (await ms.ScalarAsync($"SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM [{db}].dbo.t", "master")).ShouldBe("1,2,3,4,5,6");

            // From the files, in standby: read-only between log restores.
            u.Check(T("MsRestore.TailLog"), false);
            u.Pick(T("MsRestore.From"), "FILES");
            u.Fill(T("DataSource.Files"), $"{Folder}{db}_full.bak\n{Folder}{db}_log1.trn");
            u.Click(u.Find<Button>(T("MsRestore.ReadFiles")));
            await Until(() => restore.Sets.Count == 2 && !restore.IsBusy, "the sets of the files");
            restore.Sets.Select(s => $"{s.Type}:{s.IsChecked}").ShouldBe(["FULL:True", "LOG:True"]); // the log chain needs no differential
            u.Check(restore.Sets[1].Label, false);
            restore.Statements.ShouldNotContain(s => s.StartsWith("RESTORE LOG", StringComparison.Ordinal));
            u.Check(restore.Sets[1].Label);
            u.Fill(T("MsRestore.Target"), standby);
            u.Pick(T("MsRestore.Recovery"), "STANDBY");
            u.Fill("STANDBY", $"{Folder}{standby}_undo.bak");
            await Run(u, restore, "MsRestore.Verify");
            await Run(u, restore);
            (await ms.ScalarAsync($"SELECT CONCAT(is_in_standby, state_desc) FROM sys.databases WHERE name = '{standby}'", "master")).ShouldBe("1ONLINE");
            (await ms.ScalarAsync($"SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM [{standby}].dbo.t", "master")).ShouldBe("1,2,3");
            u.Click(u.Find<Button>(T("Model.CopyScript")));
            (await h.ClipboardText()).ShouldBe(restore.Script);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(copy);
            await ms.DropDatabaseAsync(standby);
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("BKUP-0053", "BKUP-0054")]
    public async Task Single_files_and_suspect_pages_are_restored_from_the_backups()
    {
        var db = await ms.NewDatabaseAsync("rf");
        await ms.SqlAsync($"""
            ALTER DATABASE [{db}] SET RECOVERY FULL;
            ALTER DATABASE [{db}] ADD FILEGROUP fg2;
            ALTER DATABASE [{db}] ADD FILE (NAME = N'{db}_f2', FILENAME = N'{Folder}{db}_f2.ndf', SIZE = 8MB) TO FILEGROUP fg2;
            """, "master");
        await ms.SqlAsync("CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); CREATE TABLE dbo.u (id int PRIMARY KEY) ON fg2; INSERT dbo.t VALUES (1, N'one'); INSERT dbo.u VALUES (1);", db);
        await ms.SqlAsync($"BACKUP DATABASE [{db}] TO DISK = N'{Folder}{db}_full.bak' WITH INIT; BACKUP LOG [{db}] TO DISK = N'{Folder}{db}_log.trn' WITH INIT;", "master");
        await ms.SqlAsync("INSERT dbo.u VALUES (2);", db);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("MsRestore.Open"));
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => restore.Sets.Count == 2 && !restore.IsBusy, "the backup sets");

            // One file: restored, the log applied, then a log backup taken now brings it level.
            u.Pick(T("MsRestore.What"), "FILE");
            await Until(() => !restore.IsBusy && restore.RestoreFiles.Count == 3, "the files");
            u.Find<TextBox>($"MOVE {db}_f2").IsEnabled.ShouldBeFalse();
            u.Check($"{db}_f2");
            restore.Statements[2].ShouldBe($"RESTORE DATABASE [{db}] FILE = N'{db}_f2' FROM DISK = N'{Folder}{db}_full.bak' WITH FILE = 1, NORECOVERY;");
            await Run(u, restore);
            (await ms.ScalarAsync("SELECT STRING_AGG(id, ',') WITHIN GROUP (ORDER BY id) FROM dbo.u", db)).ShouldBe("1,2");
            (await ms.ScalarAsync($"SELECT state_desc FROM sys.database_files WHERE name = '{db}_f2'", db)).ShouldBe("ONLINE");

            // A page the server reported as suspect, restored the same way.
            var page = (string)(await ms.ScalarAsync("SELECT TOP (1) sys.fn_PhysLocFormatter(%%physloc%%) FROM dbo.t", db))!;
            var parts = page.Trim('(', ')').Split(':');
            await ms.SqlAsync($"INSERT msdb.dbo.suspect_pages (database_id, file_id, page_id, event_type, error_count, last_update_date) VALUES (DB_ID('{db}'), {parts[0]}, {parts[1]}, 2, 1, GETDATE());", "master");
            u.Pick(T("MsRestore.What"), "PAGE");
            await Until(() => !restore.IsBusy && restore.Pages.Length > 0, "the suspect pages");
            restore.Pages.ShouldBe($"{parts[0]}:{parts[1]}");
            restore.SuspectPages.Rows.ShouldHaveSingleItem()[0].ShouldBe(restore.Pages);
            await Run(u, restore);
            (await ms.ScalarAsync("SELECT v FROM dbo.t WHERE id = 1", db)).ShouldBe("one");
            (await ms.ScalarAsync($"SELECT event_type FROM msdb.dbo.suspect_pages WHERE database_id = DB_ID('{db}')", "master")).ShouldBe(4); // restored
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"DELETE msdb.dbo.suspect_pages WHERE database_id = DB_ID('{db}');", "master");
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    public async Task The_administration_tab_opens_backup_and_restore_of_a_database_and_a_database_starts_on_its_users()
    {
        var db = await ms.NewDatabaseAsync("bkadm", Setup);
        var url = $"https://account.blob.core.windows.net/{db}";
        await ms.SqlAsync($"CREATE CREDENTIAL [{url}] WITH IDENTITY = N'SHARED ACCESS SIGNATURE', SECRET = N'sv=2026';", "master");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, database: db);
            await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow(db), T("Explorer.AdminMenu"), T("Ms.Open"));
            var admin = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsAdminViewModel>();
            await Until(() => admin.Major > 0 && !admin.IsBusy, "the database's administration");
            (admin.Category.Key, admin.Database).ShouldBe(("users", db));
            await u.Category(admin, "databases");
            u.Select(admin, db);
            await u.Act(admin, "Explorer.BackUp");
            var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsBackupViewModel>();
            await Until(() => backup.Databases.Count > 0 && !backup.IsBusy, "the backup tab");
            backup.Database.ShouldBe(db);
            await Run(u, backup);
            u.Pick("TO", "URL");
            u.Fill("URL", $"{url}/{db}.bak");
            u.Pick("CREDENTIAL", url);
            backup.Statements[0].ShouldContain($"CREDENTIAL = N'{url}'");
            u.Click(u.Find<TextBox>(T("Ms.ScriptPreview")));
            u.Pick("TO", "DISK");
            u.Pick(T("Console.Database"), "master");
            await Until(() => backup.Files.StartsWith($"{Folder}master_full_", StringComparison.Ordinal) && !backup.IsBusy, "the backup of master");
            await Run(u, backup);
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !backup.IsBusy && backup.History.Rows.Count > 0, "the history read again");
            u.Pick(T("Console.Database"), db);
            await Until(() => backup.Database == db && !backup.IsBusy, "the database again");
            u.Click(u.TabHeader(h, admin));
            await u.Act(admin, "Explorer.Restore");
            var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
            await Until(() => !restore.IsBusy, "the restore tab");
            restore.SourceDatabase.ShouldBe(db);
            await Until(() => restore.Sets.Count > 0, "the backup just taken");

            // The options a restore over the database itself can take, shown in its script (not run).
            u.Check("REPLACE");
            u.Check("KEEP_REPLICATION");
            u.Check(T("MsRestore.CloseConnections"), false);
            u.Check(T("MsRestore.TailLog"));
            u.Fill(T("MsRestore.TailFile"), $"{Folder}{db}_tail.trn");
            restore.Statements[0].ShouldBe("USE master;");
            restore.Statements[1].ShouldBe($"BACKUP LOG [{db}] TO DISK = N'{Folder}{db}_tail.trn' WITH INIT, NORECOVERY;");
            restore.Statements[2].ShouldContain(", REPLACE, NORECOVERY");
            restore.Statements[^1].ShouldBe($"RESTORE LOG [{db}] FROM DISK = N'{Folder}{db}_tail.trn' WITH RECOVERY, KEEP_REPLICATION;");
            u.Click(u.Find<TextBox>(T("Ms.ScriptPreview")));
            u.Click(u.Find<Button>(T("File.OpenInConsole")));
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe(restore.Script);
            u.Click(u.TabHeader(h, restore));
            u.Pick(T("MsRestore.What"), "PAGE");
            await Until(() => !restore.IsBusy, "the suspect pages");
            u.Fill("PAGE", "1:9");
            restore.Statements.ShouldContain(s => s.StartsWith($"RESTORE DATABASE [{db}] PAGE = N'1:9' FROM", StringComparison.Ordinal));
            u.Pick(T("MsRestore.What"), "DATABASE");
            await Until(() => !restore.IsBusy, "the whole database again");
            var at = restore.SourceDatabases.IndexOf(db);
            var other = restore.SourceDatabases[at > 0 ? at - 1 : at + 1]; // the drop-down opens on the chosen entry, its neighbours on screen
            u.Pick(T("MsRestore.SourceDatabase"), other);
            await Until(() => !restore.IsBusy && restore.TargetDatabase == other, "the backups of another database");
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => !restore.IsBusy && restore.Sets.Count > 0, "its backups read again");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
            await ms.SqlAsync($"DROP CREDENTIAL [{url}];", "master");
        }
    }
}
