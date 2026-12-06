using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the SQL Server backup and restore tabs: servers that cannot back up to or restore from a URL, history and
/// header rows without dates, restore plans cut at a point in time, verifications that fail, and runs with nothing to
/// do, declined or refused.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerBackupEdgeTests(SqlServerUi ms)
{
    private static readonly string[] Choice = ["value", "kind"];

    /// <summary>SQL Server 2017 on Linux: no backups to a URL, no restores from one.</summary>
    private static ScriptedSqlServerDriver OldLinuxServer() => new ScriptedSqlServerDriver()
        .Answer("'major'", Choice, ["master", "db"], ["msdb", "db"], ["/var/opt/mssql/data/", "folder"], ["14", "major"], ["Linux", "platform"])
        .Answer("SERVERPROPERTY('InstanceDefaultDataPath')", ["data", "backup", "major", "platform"], ["/var/opt/mssql/data/", "/var/opt/mssql/backup", "14", "Linux"]);

    [AvaloniaFact]
    public async Task A_server_without_url_backups_backs_up_to_disk_and_a_backup_with_only_system_databases_takes_master()
    {
        var driver = OldLinuxServer();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = driver.Source(h);
        var backup = new MsBackupViewModel(h.Services, source) { Destination = "URL" };
        backup.EnsureStarted();
        await Until(() => !backup.IsBusy && backup.Databases.Count > 0, "the backup tab");
        backup.Destinations.ShouldBe(["DISK", "DEVICE"]);
        backup.Destination.ShouldBe("DISK");
        backup.UrlNote.ShouldBe(T("Ms.UrlBackupUnavailable"));
        backup.Database.ShouldBe("master", "only system databases: master");

        var device = new MsBackupViewModel(h.Services, source) { Destination = "DEVICE" };
        device.EnsureStarted();
        await Until(() => !device.IsBusy && device.Databases.Count > 0, "the second backup tab");
        device.Destination.ShouldBe("DEVICE");

        // A history read with no database chosen is master's.
        device.Database = null;
        await device.RefreshAsync();
        driver.Executed.Last().ShouldContain("b.database_name = N'master'");
    }

    [AvaloniaFact]
    public async Task A_backup_with_nothing_to_back_up_declined_or_refused_says_so()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");
        var backup = new MsBackupViewModel(h.Services, source, "shop");
        await backup.BackUp();
        backup.Status.ShouldBe(T("Ms.Incomplete"));
        backup.StatusIsError.ShouldBeTrue();

        backup.EnsureStarted();
        await Until(() => !backup.IsBusy && backup.Databases.Count > 0, "the backup tab");
        backup.Database = "shop";
        backup.Files = "/no/such/folder/shop.bak";
        backup.Confirm = (_, _) => Task.FromResult(false);
        await backup.BackUp();
        backup.StatusIsError.ShouldBeFalse("declined: nothing ran");
        h.Services.Notifications.History.ShouldBeEmpty();

        backup.Confirm = null;
        await backup.BackUp();
        backup.StatusIsError.ShouldBeTrue();
        h.Services.Notifications.History.ShouldHaveSingleItem().Severity.ShouldBe(Dude.Core.Notifications.NotificationSeverity.Error);
    }

    [AvaloniaFact]
    public async Task A_server_without_url_restores_offers_history_and_files_and_reads_sets_without_dates()
    {
        var driver = OldLinuxServer()
            .Answer("SELECT DISTINCT database_name", ["database_name"])
            .Answer("RESTORE HEADERONLY", ["Position", "BackupType", "BackupName", "DatabaseName", "BackupStartDate", "BackupFinishDate", "FirstLSN", "LastLSN", "CheckpointLSN", "DatabaseBackupLSN", "HasBackupChecksums"],
                ["1", "1", "full", "sales", "", "", "10", "20", "15", "0", "1"],
                ["2", "5", "diff", "sales", "2026-01-02 00:00:00.000", "2026-01-02 00:00:05.000", "30", "40", "35", "15", "True"],
                ["3", "2", "log", "sales", "2026-01-03 00:00:00.000", "2026-01-03 00:00:05.000", "40", "50", "35", "15", "0"])
            .Refuse("RESTORE VERIFYONLY", "Cannot open backup device '/b/sales.bak'.");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = driver.Source(h);

        // No backup history at all: no database to restore from, and none as the target.
        var restore = new MsRestoreViewModel(h.Services, source) { SourceKind = "URL" };
        restore.EnsureStarted();
        await Until(() => !restore.IsBusy && restore.UrlNote is not null, "the restore tab");
        restore.SourceKinds.ShouldBe(["HISTORY", "FILES"]);
        restore.SourceKind.ShouldBe("HISTORY");
        restore.SourceDatabase.ShouldBeNull();
        restore.TargetDatabase.ShouldBeEmpty();
        await restore.Restore();
        restore.Status.ShouldBe(T("Ms.Incomplete"));
        restore.StatusIsError.ShouldBeTrue();

        // A file's sets name their database, which becomes the source and the target; a set without dates sorts first.
        restore.SourceKind = "FILES";
        restore.BackupFiles = "/b/sales.bak";
        await Until(() => !restore.IsBusy, "the file's sets");
        await restore.RefreshAsync();
        restore.Sets.Count.ShouldBe(3);
        restore.SourceDatabase.ShouldBe("sales");
        restore.TargetDatabase.ShouldBe("sales");
        restore.Sets[0].Start.ShouldBe(DateTime.MinValue);
        restore.Sets.Select(s => s.HasChecksum).ShouldBe([true, true, false]);

        // Verifying with nothing ticked checks every set; each refusal is listed.
        foreach (var set in restore.Sets)
        {
            set.IsChecked = false;
        }

        await restore.VerifySets();
        restore.Verification.Rows.Count.ShouldBe(3);
        restore.Verification.Rows.ShouldAllBe(r => r[2].Contains("Cannot open backup device", StringComparison.Ordinal));

        // A server that keeps its own target: a second file read leaves the target alone.
        var kept = new MsRestoreViewModel(h.Services, source, "kept") { SourceKind = "FILES" };
        kept.SourceDatabase = null;
        kept.BackupFiles = "/b/sales.bak";
        await Until(() => !kept.IsBusy, "the second file's sets");
        await kept.RefreshAsync();
        kept.Sets.Count.ShouldBe(3);
        kept.SourceDatabase.ShouldBe("sales");
        kept.TargetDatabase.ShouldBe("kept");
    }

    [AvaloniaFact]
    public async Task The_history_names_media_by_device_url_or_file_and_keeps_sets_without_dates()
    {
        var driver = OldLinuxServer()
            .Answer("SELECT DISTINCT database_name", ["database_name"], ["sales"])
            .Answer("FROM msdb.dbo.backupset b JOIN msdb.dbo.backupmediafamily m", ["id", "position", "type", "name", "start", "finish", "first", "last", "checkpoint", "base", "checksum", "physical", "logical", "device"],
                ["1", "1", "D", "full", "", "", "10", "20", "15", "0", "True", "/b/a.bak", "", "2"],
                ["1", "1", "D", "full", "", "", "10", "20", "15", "0", "True", "https://x.blob.core.windows.net/c/a.bak", "", "9"],
                ["2", "1", "I", "diff", "2026-01-02 00:00:00.000", "2026-01-02 00:00:05.000", "30", "40", "35", "15", "False", "/dev/tape", "tapes", "5"]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var restore = new MsRestoreViewModel(h.Services, driver.Source(h));
        restore.EnsureStarted();
        await Until(() => !restore.IsBusy && restore.Sets.Count == 2, "the history");
        restore.SourceDatabase.ShouldBe("sales");
        restore.Sets[0].Media.ShouldBe("DISK = N'/b/a.bak', URL = N'https://x.blob.core.windows.net/c/a.bak'");
        restore.Sets[0].Finish.ShouldBe(DateTime.MinValue);
        restore.Sets[1].Media.ShouldBe("[tapes]");
    }

    [Fact]
    public void A_restore_plan_up_to_a_point_leaves_out_later_full_and_differential_backups()
    {
        static MsBackupSet Set(string type, int day, decimal checkpoint, decimal basedOn, decimal first, decimal last) => new()
        {
            Media = "DISK = N'/b/x.bak'",
            Position = day,
            Type = type,
            Start = new DateTime(2026, 1, day),
            Finish = new DateTime(2026, 1, day, 0, 0, 5),
            CheckpointLsn = checkpoint,
            DatabaseBackupLsn = basedOn,
            FirstLsn = first,
            LastLsn = last,
        };
        var full = Set("FULL", 1, 15, 0, 10, 20);
        var differential = Set("DIFFERENTIAL", 3, 35, 15, 30, 40);
        var laterFull = Set("FULL", 5, 55, 0, 50, 60);
        MsBackupSet[] sets = [full, differential, laterFull];
        MsRestoreViewModel.Plan(sets, new DateTime(2026, 1, 2)).ShouldBe([full]);
        MsRestoreViewModel.Plan(sets, new DateTime(2026, 1, 4)).ShouldBe([full, differential]);
        MsRestoreViewModel.Plan(sets, null).ShouldBe([laterFull]);
    }
}
