using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Testing;
using static Dude.App.Tests.BackupUserExtensions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// MySQL Enterprise Backup as a user runs it from the explorer: profiles, compression, incremental and redo-only
/// backups, encrypted tables, partial backups with transportable tablespaces, single-file images and their tools, the
/// server's backup history and the recovery wizard up to a point in time. mysqlbackup runs in the server's container.
/// </summary>
[Collection(MySqlEnterpriseUiCollection.Name)]
public class MySqlEnterpriseBackupUiTests(EnterpriseServers servers)
{
    private void RequireImage() => Assert.SkipWhen(servers.Missing is not null, servers.Missing ?? string.Empty);

    private DataSource Add(Harness h)
    {
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Enterprise",
            DriverId = "mysql",
            Host = servers.Host,
            Port = servers.Port,
            Database = "shop",
            User = "root",
            Tls = new TlsSettings { Mode = TlsMode.Disable },
        });
        h.Services.Secrets.Set(source.SecretKey, EnterpriseServers.RootPassword);
        return source;
    }

    /// <summary>mysqlbackup runs where the server's files are: in its container, reaching it on its own port.</summary>
    private void InContainer(User u)
    {
        u.Pick(T("Backup.RunIn"), T("Backup.Host.Docker"));
        u.Fill(T("Backup.Container"), servers.Container);
        u.Fill(T("Backup.ToolHost"), "127.0.0.1");
        u.Fill(T("DataSource.Port"), "3306");
    }

    private static async Task Run(User u, BackupToolDocument document)
    {
        u.Click(u.Find<Button>(document.RunLabel));
        await Until(() => !document.IsRunning && document.Status.Length > 0 && document.Status != T("Backup.Running"), "the run to finish", 300);
        document.StatusIsError.ShouldBeFalse(document.Status + "\n" + document.Log);
    }

    private static async Task<TDocument> Open<TDocument>(Harness h, User u, string item)
        where TDocument : DudeDocument
    {
        await u.ExpandSource(h, "Enterprise");
        u.ChooseFromSubmenu(u.TreeRow("Enterprise"), T("Explorer.AdminMenu"), T("Explorer.Enterprise"), T(item));
        return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TDocument>();
    }

    private async Task<string> Files(string folder) => await servers.ExecAsync("sh", "-c", $"find {folder} -type f | sort");

    [AvaloniaFact]
    [Feature("BKUP-0030", "BKUP-0032", "BKUP-0036")]
    public async Task Full_incremental_and_redo_only_backups_compressed_encrypted_scheduled_and_kept_as_a_profile()
    {
        RequireImage();
        var run = Guid.NewGuid().ToString("N")[..6];
        using var h = new Harness();
        var u = new User(h);
        Add(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var backup = await Open<EnterpriseBackupViewModel>(h, u, "Explorer.EnterpriseBackup");
        InContainer(u);

        // A full backup to a folder (picked with the folder dialog), compressed with ZLIB level 5, without unused pages,
        // its encrypted table's key protected by a password that goes to mysqlbackup on its standard input.
        dialogs.Folders.Enqueue($"/backups/full-{run}");
        u.Click(T("Backup.Browse"));
        backup.FilePath.ShouldBe($"/backups/full-{run}");
        u.Check(T("Meb.Timestamp"), false);
        u.Pick(T("Backup.Compression"), "ZLIB");
        u.Number(T("Meb.Level"), 5);
        u.Check(T("Meb.SkipUnused"));
        u.Check(T("Meb.ApplyLog"));
        u.Fill(T("Meb.EncryptPassword"), "backup-secret");
        (await u.Hover(h, u.Find<CheckBox>(T("Meb.SkipUnused")))).ShouldBe("--skip-unused-pages");
        backup.Arguments.ShouldBe($"--protocol=TCP --host=127.0.0.1 --port=3306 --user=root --backup-dir=/backups/full-{run} --compress-method=zlib --compress-level=5 " +
            "--skip-unused-pages --encrypt-password backup-and-apply-log");
        backup.CommandText.ShouldNotContain("backup-secret");
        h.Screenshot("mysql-enterprise-backup");

        // Kept as a profile, without the encryption password.
        u.Click(T("Backup.SaveTask"));
        u.Answer($"nightly {run}");
        h.Services.SavedTasks.For(EnterpriseBackupViewModel.KindName).Single(t => t.Name == $"nightly {run}").State.Values.ShouldNotContain("backup-secret");
        await Run(u, backup);
        backup.Log.ShouldContain("mysqlbackup completed OK!");
        var full = await Files($"/backups/full-{run}");
        full.ShouldContain("datadir/shop/customers.ibz", customMessage: "compressed tablespaces");
        full.ShouldContain("datadir/shop/secrets.ibz");

        // Incremental from the last backup in the history, then only the redo log since.
        u.Pick(T("Properties.Kind"), T("Meb.Kind.Incremental"));
        u.TryFind<CheckBox>(T("Meb.ApplyLog")).ShouldBeNull("an incremental backup is applied at restore time");
        u.Fill(T("Meb.Folder"), $"/backups/inc-{run}");
        u.Fill(T("Meb.EncryptPassword"), "backup-secret");
        backup.Arguments.ShouldContain($"--incremental-backup-dir=/backups/inc-{run} --incremental --incremental-base=history:last_backup");
        await servers.SqlAsync($"INSERT INTO shop.notes VALUES ({run.GetHashCode(StringComparison.Ordinal) & 0xFFFF}, 'after the full backup')");
        await Run(u, backup);
        (await Files($"/backups/inc-{run}")).ShouldContain("datadir/ibbackup_logfile");
        (await servers.ScalarAsync($"SELECT backup_type FROM mysql.backup_history WHERE backup_destination LIKE '/backups/inc-{run}%'")).ShouldBe("INCREMENTAL");

        u.Pick(T("Properties.Kind"), T("Meb.Kind.RedoOnly"));
        u.Fill(T("Meb.Folder"), $"/backups/redo-{run}");
        u.Fill(T("Meb.Base"), $"/backups/inc-{run}");
        backup.Arguments.ShouldContain($"--incremental-with-redo-log-only --incremental-base=dir:/backups/inc-{run}");
        u.Find<ComboBox>(T("Backup.Compression")).IsEnabled.ShouldBeFalse("a redo-only backup is not compressed");
        backup.Arguments.ShouldNotContain("--compress");
        await Run(u, backup);
        (await Files($"/backups/redo-{run}")).ShouldContain("ibbackup_logfile");

        // A schedule: the crontab line runs the same command.
        u.Pick(T("Meb.Section.Schedule"), T("Meb.Schedule.Weekly"));
        u.Pick(T("Meb.Day"), CultureInfo.CurrentUICulture.DateTimeFormat.GetDayName(DayOfWeek.Sunday));
        u.Fill(T("QueryLog.Time"), "3:15");
        backup.CronLine.ShouldStartWith($"15 3 * * 0 docker exec -i -e MYSQL_PWD {servers.Container} mysqlbackup ");
        u.Click(T("Meb.CopyCron"));
        u.Pick(T("Meb.Section.Schedule"), T("Meb.Schedule.Daily"));
        backup.CronLine.ShouldStartWith("15 3 * * * ");

        // The profile brings its options back (and asks for the password again).
        u.Pick(T("Properties.Kind"), T("Meb.Kind.Full"));
        u.Pick(T("Backup.Compression"), T("Meb.Compression.None"));
        u.Pick(T("Backup.SavedTasks"), $"nightly {run}");
        backup.Compression.Value.ShouldBe(Dude.Tools.Backup.EnterpriseCompression.Zlib);
        backup.Level.ShouldBe(5);
        backup.SkipUnusedPages.ShouldBeTrue();
        backup.FilePath.ShouldBe($"/backups/full-{run}");
        u.Click(T("Backup.DeleteTask"));
        h.Services.SavedTasks.For(EnterpriseBackupViewModel.KindName).ShouldNotContain(t => t.Name == $"nightly {run}");
    }

    [AvaloniaFact]
    [Feature("BKUP-0031", "BKUP-0033")]
    public async Task A_partial_backup_with_transportable_tablespaces_to_an_image_which_is_listed_validated_and_extracted()
    {
        RequireImage();
        var run = Guid.NewGuid().ToString("N")[..6];
        using var h = new Harness();
        var u = new User(h);
        Add(h);
        var backup = await Open<EnterpriseBackupViewModel>(h, u, "Explorer.EnterpriseBackup");
        InContainer(u);
        u.Pick(T("Meb.Target"), T("Meb.Target.Image"));
        u.TryFind<Button>(T("Backup.Browse")).ShouldBeNull("an image is a file name in the container");

        // Without an image file there is nothing to run.
        u.Fill(T("Meb.ImageFile"), string.Empty);
        u.Click(u.Find<Button>(backup.RunLabel));
        backup.Status.ShouldBe(T("Meb.NoImage"), backup.Image);
        u.Fill(T("Meb.ImageFile"), $"/backups/shop-{run}.mbi");
        u.Fill(T("Meb.WorkDir"), $"/backups/work-{run}");
        u.Check(T("Meb.Timestamp"), false);
        u.Fill(T("Meb.Include"), @"^shop\.(customers|orders)$");
        u.Fill(T("Meb.Exclude"), @"^shop\.orders$");
        u.Pick(T("Meb.Tts"), T("Meb.Tts.Minimum"));
        u.Pick(T("Backup.Compression"), "LZ4");
        u.Fill(T("Meb.EncryptPassword"), "backup-secret"); // the server has encrypted tables: mysqlbackup always asks for it
        u.TryFind<NumericUpDown>(T("Meb.Level")).ShouldBeNull("LZ4 has no levels");
        backup.Arguments.ShouldBe($"--protocol=TCP --host=127.0.0.1 --port=3306 --user=root --backup-dir=/backups/work-{run} --backup-image=/backups/shop-{run}.mbi " +
            @"--compress-method=lz4 '--include-tables=^shop\.(customers|orders)$' '--exclude-tables=^shop\.orders$' --use-tts=with-minimum-locking --encrypt-password backup-to-image");
        await Run(u, backup);

        // The image's tools: its files, a check of its checksums, its files extracted.
        u.Fill(T("Meb.ImageTool"), $"/backups/shop-{run}.mbi");
        u.Fill(T("Meb.ExtractDir"), $"/backups/extracted-{run}");
        u.Click(T("Meb.ListImage"));
        await Until(() => !backup.IsBusy && backup.ImageEntries.Count > 0, "the image's files");
        backup.ImageEntries.ShouldContain(e => e.EndsWith("shop/customers.ibz", StringComparison.Ordinal), string.Join('\n', backup.ImageEntries));
        backup.ImageEntries.ShouldNotContain(e => e.Contains("shop/orders.", StringComparison.Ordinal));
        backup.ImageEntries.ShouldNotContain(e => e.Contains("shop/notes.", StringComparison.Ordinal));
        u.Find<ListBox>(T("Meb.ImageEntries")).ItemCount.ShouldBe(backup.ImageEntries.Count);
        u.Click(u.Find<ListBox>(T("Meb.ImageEntries")));
        u.Find<ListBox>(T("Meb.ImageEntries")).SelectedItem.ShouldNotBeNull();
        u.Click(T("Meb.ValidateImage"));
        await Until(() => !backup.IsBusy, "the image's validation", 180);
        backup.Status.ShouldBe(T("Meb.ImageDone"), backup.Log);
        backup.Log.ShouldContain("validate");
        u.Click(T("Meb.ExtractImage"));
        await Until(() => !backup.IsBusy, "the extraction", 180);
        backup.Status.ShouldBe(T("Meb.ImageDone"), backup.Log);
        (await Files($"/backups/extracted-{run}")).ShouldContain("shop/customers.ibz");

        // An image tool that fails says so.
        u.Fill(T("Meb.ImageTool"), "/backups/none.mbi");
        u.Click(T("Meb.ListImage"));
        await Until(() => !backup.IsBusy && backup.StatusIsError, "the failure");
        backup.Status.ShouldContain("mysqlbackup");

    }

    [AvaloniaFact]
    [Feature("BKUP-0034", "BKUP-0035")]
    public async Task The_backup_history_leads_to_a_checked_restore_and_a_point_in_time_replay()
    {
        RequireImage();
        var run = Guid.NewGuid().ToString("N")[..6];
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        Add(h);

        // A backup to an image, then a row written after it.
        var backup = await Open<EnterpriseBackupViewModel>(h, u, "Explorer.EnterpriseBackup");
        InContainer(u);
        u.Pick(T("Meb.Target"), T("Meb.Target.Image"));
        u.Fill(T("Meb.ImageFile"), $"/backups/pitr-{run}.mbi");
        u.Fill(T("Meb.WorkDir"), $"/backups/pitr-work-{run}");
        u.Check(T("Meb.Timestamp"), false);
        u.Fill(T("Meb.EncryptPassword"), "backup-secret");
        await Run(u, backup);
        await servers.SqlAsync($"INSERT INTO shop.customers (name) VALUES ('Late {run}')");

        // The history: filtered, with the details and the progress log of a backup.
        var history = await Open<EnterpriseBackupHistoryViewModel>(h, u, "Explorer.BackupHistory");
        await Until(() => history.Backups.Count > 0, "the backup history");
        u.Pick(T("MebHistory.State"), "SUCCESS");
        u.Pick(T("Properties.Kind"), "FULL");
        u.Fill(T("MebHistory.Search"), $"pitr-{run}");
        history.Backups.Count.ShouldBe(1);
        u.Fill(T("MebHistory.From"), "2999-01-01");
        history.Backups.ShouldBeEmpty();
        u.Fill(T("MebHistory.From"), DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        u.Fill(T("MebHistory.To"), "2000-01-01");
        history.Backups.ShouldBeEmpty();
        u.Fill(T("MebHistory.To"), DateTime.Now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        history.Backups.Count.ShouldBe(1);

        // The search also finds the error text; no backup failed.
        u.Fill(T("MebHistory.Search"), "no_error");
        history.Backups.ShouldNotBeEmpty();
        u.Pick(T("MebHistory.State"), "FAILURE");
        history.Backups.ShouldBeEmpty();
        u.Pick(T("MebHistory.State"), "SUCCESS");
        u.Fill(T("MebHistory.Search"), $"pitr-{run}");
        history.Backups.Count.ShouldBe(1);
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => !history.IsBusy, "the history to reload");
        history.Type.ShouldBe("FULL");
        history.Backups.Count.ShouldBe(1);
        u.ClickCell(u.Find<DataGrid>(T("MebHistory.List")), 0, T("MebHistory.Destination"));
        await Until(() => history.Details.Count > 0 && history.Progress.Count > 0, "the backup's details");
        history.Details.ShouldContain(d => d.StartsWith("exit_state = SUCCESS", StringComparison.Ordinal));
        history.Progress.ShouldContain(p => p.Contains("mysqlbackup", StringComparison.Ordinal));
        u.ClickRow(u.Find<ListBox>(T("Monitor.DetailsTab")), history.Details.First(d => d.StartsWith("exit_state = ", StringComparison.Ordinal)));
        u.ClickRow(u.Find<ListBox>(T("MebHistory.Progress")), history.Progress[0]);
        h.Screenshot("mysql-enterprise-backup-history");

        // Restore from it: the wizard starts with the backup and its binary log position.
        u.Click(T("MebHistory.Restore"));
        var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<EnterpriseRestoreViewModel>();
        restore.FilePath.ShouldBe($"/backups/pitr-{run}.mbi");
        restore.IsImage.ShouldBeTrue();
        restore.BinlogFiles.ShouldStartWith("/var/lib/mysql/binlog.");
        var start = long.Parse(restore.StartPosition, CultureInfo.InvariantCulture);
        start.ShouldBeGreaterThan(4);
        InContainer(u);
        u.Fill(T("Meb.WorkDir"), $"/backups/restore-work-{run}");

        // A folder backup is picked with the folder dialog; an image's path can be typed.
        u.Pick(T("Meb.Target"), T("Meb.Target.Folder"));
        dialogs.Folders.Enqueue("/backups/some-folder");
        u.Click(T("Backup.Browse"));
        restore.FilePath.ShouldBe("/backups/some-folder");
        restore.IsImage.ShouldBeFalse();
        u.Pick(T("Meb.Target"), T("Meb.Target.Image"));
        u.Fill(T("MebRestore.Backup"), $"/backups/pitr-{run}.mbi");

        // The server's successful backups can be picked here too.
        u.Click(T("MebRestore.LoadBackups"));
        await Until(() => !restore.IsBusy && restore.Backups.Count > 0, "the server's backups");
        restore.Status.ShouldBe(T("MebRestore.BackupsFound").Replace("{0}", restore.Backups.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal));
        u.Pick(T("MebRestore.FromHistory"), restore.Backups.First(b => b.Location == $"/backups/pitr-{run}.mbi").ToString());
        restore.FilePath.ShouldBe($"/backups/pitr-{run}.mbi");

        // 1. Its contents.
        u.Click(T("MebRestore.Preview"));
        await Until(() => !restore.IsBusy && restore.Contents.Count > 0, "the backup's contents");
        restore.Contents.ShouldContain(c => c.Contains("shop/customers.ibd", StringComparison.Ordinal));
        u.ClickRow(u.Find<ListBox>(T("MebRestore.Contents")), restore.Contents.First(c => c.Contains("shop/customers.ibd", StringComparison.Ordinal)));

        // 2. The data folder: the running server's is refused, a new one passes.
        u.Click(T("MebRestore.Next"));
        restore.IsTargetStep.ShouldBeTrue();
        u.Fill(T("Meb.EncryptPassword"), "backup-secret");
        u.Fill(T("MebRestore.DataDir"), "/var/lib/mysql");
        u.Click(T("MebRestore.RunChecks"));
        await Until(() => !restore.IsBusy && restore.Checks.Count == 3, "the checks");
        restore.ChecksPassed.ShouldBeFalse();
        restore.Checks.Where(c => !c.Passed).Select(c => c.Name).ShouldBe([T("MebRestore.Check.Empty"), T("MebRestore.Check.Server")]);
        u.Check(T("MebRestore.Force"));
        restore.ChecksPassed.ShouldBeTrue("overwriting is the DBA's call");
        u.Check(T("MebRestore.Force"), false);
        restore.ChecksPassed.ShouldBeFalse();
        u.Click(u.Find<Button>(restore.RunLabel));
        restore.Status.ShouldBe(T("MebRestore.ChecksFirst"));
        var folder = $"/var/lib/mysql-restored-{run}";
        u.Fill(T("MebRestore.DataDir"), folder);
        u.Click(T("MebRestore.RunChecks"));
        await Until(() => !restore.IsBusy && restore.Checks.Count == 3, "the checks");
        restore.ChecksPassed.ShouldBeTrue(string.Join(", ", restore.Checks));
        h.Screenshot("mysql-enterprise-restore-checks");

        // 3. The restore.
        u.Click(T("MebRestore.Next"));
        restore.Arguments.ShouldBe($"--datadir={folder} --backup-dir=/backups/restore-work-{run} --backup-image=/backups/pitr-{run}.mbi --encrypt-password copy-back-and-apply-log");
        await Run(u, restore);
        restore.Log.ShouldContain("mysqlbackup completed OK!");

        // The DBA starts a server on the restored folder; it has the data of the backup only.
        await servers.ExecAsync("sh", "-c", $"chown -R mysql:mysql {folder} && (mysqld --user=mysql --datadir={folder} --port=3307 --socket=/tmp/r-{run}.sock " +
            $"--mysqlx=OFF --log-error=/tmp/r-{run}.err --pid-file=/tmp/r-{run}.pid --server-id=2 > /dev/null 2>&1 &)");
        var restored = $"mysql -uroot -p{EnterpriseServers.RootPassword} -h127.0.0.1 -P3307 -N -e";
        await UntilAsync(async () => (await servers.TryExecAsync($"{restored} 'SELECT 1'")).Contains('1'), "the restored server", 120);
        (await servers.TryExecAsync($"{restored} \"SELECT COUNT(*) FROM shop.customers WHERE name = 'Late {run}'\"")).Trim().ShouldBe("0");

        // 4. The point in time: the binary log from the backup's position, into the restored server.
        u.Click(T("MebRestore.Next"));
        restore.IsPointInTimeStep.ShouldBeTrue();
        restore.CanGoNext.ShouldBeFalse();
        u.Fill(T("MebRestore.Binlogs"), restore.BinlogFiles);
        u.Fill(T("MebRestore.ReplayHost"), "127.0.0.1");
        u.Number(T("MebRestore.ReplayPort"), 3308);

        // A replay without a start position says what is missing.
        u.Fill(T("MebRestore.StartPosition"), "start");
        u.Click(T("MebRestore.Replay"));
        await Until(() => !restore.IsBusy, "the replay's check");
        restore.Status.ShouldBe(T("MebRestore.NoBinlog"));
        u.Fill(T("MebRestore.StartPosition"), start.ToString(CultureInfo.InvariantCulture));

        // Nothing listens on the port typed: the client's failure is shown.
        u.Click(T("MebRestore.Replay"));
        await Until(() => !restore.IsBusy && restore.Status.Length > 0 && restore.Status != T("MebRestore.NoBinlog"), "the failed replay", 120);
        restore.StatusIsError.ShouldBeTrue();
        u.Number(T("MebRestore.ReplayPort"), 3307);
        u.Fill(T("MebRestore.StopPosition"), "999999999");
        u.Fill(T("MebRestore.StopTime"), DateTime.Now.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        u.Click(T("MebRestore.Replay"));
        await Until(() => !restore.IsBusy && restore.Status.Length > 0, "the replay", 120);
        restore.StatusIsError.ShouldBeFalse(restore.Status);
        restore.Status.ShouldBe(T("MebRestore.Replayed"));
        (await servers.TryExecAsync($"{restored} \"SELECT COUNT(*) FROM shop.customers WHERE name = 'Late {run}'\"")).Trim().ShouldBe("1");
        await servers.ExecAsync("sh", "-c", $"{restored} 'SHUTDOWN' || true");

        // Back to the start.
        u.Click(T("MebRestore.Back"));
        u.Click(T("MebRestore.Back"));
        u.Click(T("MebRestore.Back"));
        restore.IsSourceStep.ShouldBeTrue();
        restore.CanGoBack.ShouldBeFalse();
    }
}
