using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Tools.Backup;

namespace Dude.Tools.Tests;

/// <summary>MySQL Enterprise Backup's command lines: every option, where the password goes, and what mysqlbackup refuses.</summary>
public class MySqlEnterpriseBackupTests
{
    private static readonly ConnectionSettings Tcp = new() { DriverId = "mysql", Host = "db", Port = 3307, User = "backup", Password = "pw" };

    private static string Line(NativeCommand command) => string.Join(' ', command.Arguments);

    [Fact]
    [Feature("BKUP-0030", "BKUP-0032")]
    public void Full_incremental_and_redo_only_backups_with_compression()
    {
        var full = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions
        {
            BackupDir = "/b/full",
            Compression = EnterpriseCompression.Lzma,
            CompressionLevel = 9,
            ApplyLog = true,
            WithTimestamp = true,
        });
        full.Tool.ShouldBe("mysqlbackup");
        Line(full).ShouldBe("--protocol=TCP --host=db --port=3307 --user=backup --backup-dir=/b/full --compress-method=lzma --compress-level=9 --with-timestamp backup-and-apply-log");
        full.Secrets["MYSQL_PWD"].ShouldBe("pw");
        full.Input.ShouldBeNull();
        full.PathArguments.ShouldBe([4]);

        var lz4 = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions { BackupDir = "/b", Compression = EnterpriseCompression.Lz4, CompressionLevel = 3 });
        Line(lz4).ShouldEndWith("--backup-dir=/b --compress-method=lz4 backup");
        var defaultLevel = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions { BackupDir = "/b", Compression = EnterpriseCompression.Zlib });
        Line(defaultLevel).ShouldEndWith("--compress-method=zlib backup");

        var incremental = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions { BackupDir = "/b/inc", Kind = EnterpriseBackupKind.Incremental, IncrementalBase = "/b/full", ApplyLog = true });
        Line(incremental).ShouldEndWith("--incremental-backup-dir=/b/inc --incremental --incremental-base=dir:/b/full backup");
        incremental.PathArguments.ShouldBe([4]);

        var redo = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions { BackupDir = "/b/redo", Kind = EnterpriseBackupKind.RedoOnly, Compression = EnterpriseCompression.Zlib });
        Line(redo).ShouldEndWith("--incremental-backup-dir=/b/redo --incremental-with-redo-log-only --incremental-base=history:last_backup backup");

        // Over the server's socket, without a user or a password.
        var socket = EnterpriseBackup.Backup(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket }, new EnterpriseBackupOptions { BackupDir = "/b" });
        Line(socket).ShouldBe("--protocol=SOCKET --socket=/var/run/mysqld/mysqld.sock --backup-dir=/b backup");
        socket.Secrets.ShouldBeEmpty();
        Line(EnterpriseBackup.Backup(new ConnectionSettings { DriverId = "mysql", Transport = Transport.Socket, SocketPath = "/s.sock" }, new EnterpriseBackupOptions { BackupDir = "/b" }))
            .ShouldStartWith("--protocol=SOCKET --socket=/s.sock ");
        Line(EnterpriseBackup.Backup(new ConnectionSettings { DriverId = "mysql", Host = "h" }, new EnterpriseBackupOptions { BackupDir = "/b" })).ShouldStartWith("--protocol=TCP --host=h --port=3306 --backup-dir");

        Should.Throw<ArgumentNullException>(() => EnterpriseBackup.Backup(null!, new EnterpriseBackupOptions { BackupDir = "/b" }));
        Should.Throw<ArgumentNullException>(() => EnterpriseBackup.Backup(Tcp, null!));
    }

    [Fact]
    [Feature("BKUP-0031", "BKUP-0033", "BKUP-0036")]
    public void Partial_encrypted_image_backups_and_the_image_tools()
    {
        var image = EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions
        {
            BackupDir = "/w",
            Image = "/b/one.mbi",
            Kind = EnterpriseBackupKind.Incremental,
            IncludeTables = "^shop\\.",
            ExcludeTables = "^shop\\.log$",
            Tts = EnterpriseTts.FullLocking,
            SkipUnusedPages = true,
            EncryptPassword = "secret",
        });
        Line(image).ShouldEndWith("--backup-dir=/w --backup-image=/b/one.mbi --incremental --incremental-base=history:last_backup --skip-unused-pages "
            + "--include-tables=^shop\\. --exclude-tables=^shop\\.log$ --use-tts=with-full-locking --encrypt-password backup-to-image");
        image.Input.ShouldBe("secret");
        Line(image).ShouldNotContain("secret");
        image.PathArguments.ShouldBe([5]);
        Line(EnterpriseBackup.Backup(Tcp, new EnterpriseBackupOptions { BackupDir = "/w", Tts = EnterpriseTts.MinimumLocking })).ShouldContain("--use-tts=with-minimum-locking");

        Line(EnterpriseBackup.ListImage("/b/one.mbi")).ShouldBe("--backup-image=/b/one.mbi list-image");
        var validate = EnterpriseBackup.Validate("/b/one.mbi", "secret");
        Line(validate).ShouldBe("--backup-image=/b/one.mbi --encrypt-password validate");
        validate.Input.ShouldBe("secret");
        validate.Secrets.ShouldBeEmpty();
        Line(EnterpriseBackup.Extract("/b/one.mbi", "/x")).ShouldBe("--backup-image=/b/one.mbi --backup-dir=/x extract");
        Should.Throw<ArgumentException>(() => EnterpriseBackup.ListImage(" "));
    }

    [Fact]
    [Feature("BKUP-0034")]
    public void Restores_and_the_binary_log_replay_to_a_point_in_time()
    {
        var folder = EnterpriseBackup.Restore(new EnterpriseRestoreOptions { DataDir = "/data", BackupDir = "/b/full", Force = true });
        Line(folder).ShouldBe("--datadir=/data --backup-dir=/b/full --force copy-back-and-apply-log");
        folder.PathArguments.ShouldBe([1]);
        var image = EnterpriseBackup.Restore(new EnterpriseRestoreOptions { DataDir = "/data", BackupDir = "/w", Image = "/b/one.mbi", EncryptPassword = "secret" });
        Line(image).ShouldBe("--datadir=/data --backup-dir=/w --backup-image=/b/one.mbi --encrypt-password copy-back-and-apply-log");
        image.Input.ShouldBe("secret");
        Should.Throw<ArgumentNullException>(() => EnterpriseBackup.Restore(null!));

        var replay = EnterpriseBackup.ReplayBinlog(Tcp, ["/l/binlog.000002", "/l/binlog.000003"], 674, "2026-12-07 10:00:00", 9000);
        replay.Tool.ShouldBe("sh");
        replay.Arguments[1].ShouldBe("mysqlbinlog --start-position=674 '--stop-datetime=2026-12-07 10:00:00' --stop-position=9000 /l/binlog.000002 /l/binlog.000003 "
            + "| mysql --protocol=TCP --host=db --port=3307 --user=backup");
        replay.Secrets["MYSQL_PWD"].ShouldBe("pw");
        var open = EnterpriseBackup.ReplayBinlog(new ConnectionSettings { DriverId = "mysql", Host = "h" }, ["/l/b.1"], 4, null, null);
        open.Arguments[1].ShouldBe("mysqlbinlog --start-position=4 /l/b.1 | mysql --protocol=TCP --host=h --port=3306");
        open.Secrets.ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => EnterpriseBackup.ReplayBinlog(null!, [], 4, null, null));
        Should.Throw<ArgumentNullException>(() => EnterpriseBackup.ReplayBinlog(Tcp, null!, 4, null, null));
    }
}
