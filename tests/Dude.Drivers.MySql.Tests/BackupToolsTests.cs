using Dude.Sdk.Backup;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Command lines of mysqldump, mysql, MySQL Shell and MariaDB's programs (no server needed).</summary>
public sealed class BackupToolsTests
{
    private static readonly MySqlBackupTools My = MySqlBackupTools.Instance;

    private static readonly ConnectionSettings Settings = new()
    {
        DriverId = "mysql",
        Host = "db.local",
        Port = 3307,
        Database = "shop",
        User = "app",
        Password = "secret",
        Tls = new TlsSettings { Mode = TlsMode.VerifyCa, RootCertificate = "/certs/ca.pem", ClientCertificate = "/certs/me.crt", ClientKey = "/certs/me.key" },
    };

    private static string Args(NativeCommand command) => string.Join(' ', command.Arguments);

    private static NativeCommand Dump(DumpOptions options, ConnectionSettings? settings = null) => My.Dump(settings ?? Settings, options);

    private static DumpOptions Plain(string file = "/d/shop.sql") => new() { File = file, Format = DumpFormat.Plain };

    [Fact]
    [Feature("BKUP-0009", "BKUP-0019")]
    public void Mysqldump_takes_the_connection_from_options_and_the_password_from_the_environment()
    {
        var dump = Dump(Plain());
        dump.Tool.ShouldBe("mysqldump");
        Args(dump).ShouldBe("--protocol=TCP --host=db.local --port=3307 --user=app --ssl-mode=VERIFY_CA --ssl-ca=/certs/ca.pem --ssl-cert=/certs/me.crt --ssl-key=/certs/me.key " +
            "--verbose --result-file=/d/shop.sql --single-transaction --skip-lock-tables --routines --events --skip-add-drop-table shop");
        dump.Secrets.ShouldBe(new Dictionary<string, string> { ["MYSQL_PWD"] = "secret" });
        dump.Input.ShouldBeNull();
        dump.PathArguments.ShouldBe([9]);
        dump.FailurePrefix.ShouldBeNull();

        var socket = Dump(Plain(), Settings with { Transport = Transport.Socket, SocketPath = null, User = null, Password = null, Tls = new TlsSettings { Mode = TlsMode.Disable, RootCertificate = "/ignored" } });
        Args(socket).ShouldStartWith($"--protocol=SOCKET --socket={MySqlUrl.DefaultSocket} --ssl-mode=DISABLED --verbose");
        socket.Secrets.ShouldBeEmpty();
        Args(Dump(Plain(), Settings with { Transport = Transport.Socket, SocketPath = "/tmp/my.sock" })).ShouldContain("--socket=/tmp/my.sock");
        foreach (var (mode, flag) in new[] { (TlsMode.Allow, "PREFERRED"), (TlsMode.Prefer, "PREFERRED"), (TlsMode.Require, "REQUIRED"), (TlsMode.VerifyFull, "VERIFY_IDENTITY") })
        {
            Args(Dump(Plain(), Settings with { Tls = new TlsSettings { Mode = mode } })).ShouldContain("--ssl-mode=" + flag + " --verbose");
        }
    }

    [Fact]
    [Feature("BKUP-0019")]
    public void Every_mysqldump_option_has_its_flag()
    {
        Args(Dump(Plain() with
        {
            Encoding = " utf8mb4 ",
            Content = DumpContent.SchemaOnly,
            Consistency = DumpConsistency.LockTables,
            Triggers = false,
            ExtendedInserts = false,
            ColumnInserts = true,
            Comments = false,
            HexBlob = true,
            Clean = true,
            ExcludeTables = ["audit", "crm.notes"],
        })).ShouldEndWith("--result-file=/d/shop.sql --default-character-set=utf8mb4 --no-data --lock-tables --routines --events --skip-triggers --skip-extended-insert " +
            "--complete-insert --skip-comments --hex-blob --add-drop-table --ignore-table=shop.audit --ignore-table=crm.notes shop");

        // Data only leaves out routines, events and triggers; nothing locked at all.
        Args(Dump(Plain() with { Content = DumpContent.DataOnly, Consistency = DumpConsistency.None, Routines = false, Events = false }))
            .ShouldEndWith("--no-create-info --skip-lock-tables --skip-triggers --skip-add-drop-table shop");
        Args(Dump(Plain() with { Consistency = DumpConsistency.LockAll })).ShouldContain("--lock-all-tables --routines");
        Args(Dump(Plain() with { Consistency = (DumpConsistency)99 })).ShouldContain("--skip-lock-tables --routines"); // an unknown value locks nothing
        Args(Dump(Plain() with { Routines = false, Events = false })).ShouldContain("--skip-lock-tables --skip-add-drop-table");
        Args(Dump(Plain() with { InsertMode = DumpInsertMode.Replace, Quoting = DumpQuoting.All, AddLocks = false }))
            .ShouldContain("--events --replace --quote-names --skip-add-locks --skip-add-drop-table shop");
        Args(Dump(Plain() with { InsertMode = DumpInsertMode.Ignore, Quoting = DumpQuoting.Minimal }))
            .ShouldContain("--events --insert-ignore --skip-quote-names --skip-add-drop-table shop");
        My.FlagOf(nameof(DumpOptions.InsertMode)).ShouldBe("--replace / --insert-ignore");
        My.FlagOf(nameof(RestoreOptions.Tables)).ShouldBe("--includeTables");
        MySqlBackupTools.MariaDbInstance.FlagOf(nameof(RestoreOptions.Tables)).ShouldBeNull();
        MySqlBackupTools.MariaDbInstance.FlagOf(nameof(DumpOptions.HexBlob)).ShouldBe("--hex-blob");
        My.FlagOf(nameof(DumpOptions.HexBlob)).ShouldBe("--hex-blob");
        My.FlagOf(nameof(DumpOptions.Inserts)).ShouldBeNull();
    }

    [Fact]
    [Feature("BKUP-0009")]
    public void Chosen_databases_and_tables_pick_the_mysqldump_form()
    {
        Args(Dump(Plain() with { Objects = [new("crm")] })).ShouldEndWith("--skip-add-drop-table crm");
        Args(Dump(Plain() with { Objects = [new("crm"), new("shop")] })).ShouldEndWith("--skip-add-drop-table --databases crm shop --no-create-db");
        Args(Dump(Plain() with { Objects = [new("crm"), new("crm", "notes")], CreateDatabase = true, Clean = true })).ShouldEndWith("--add-drop-table --databases crm --add-drop-database");
        Args(Dump(Plain() with { Objects = [new("crm"), new("shop")], CreateDatabase = true })).ShouldEndWith("--databases crm shop");
        Args(Dump(Plain() with { Objects = [new("shop", "orders"), new("shop", "customers")] })).ShouldEndWith("--skip-add-drop-table shop orders customers");
        Args(Dump(Plain() with { CreateDatabase = true })).ShouldEndWith("--skip-add-drop-table --databases shop");
        Args(Dump(Plain() with { CreateDatabase = true, Clean = true })).ShouldEndWith("--add-drop-table --databases shop --add-drop-database");
        var server = Settings with { Database = null };
        Args(Dump(Plain() with { ExcludeTables = ["audit"] }, server)).ShouldEndWith("--ignore-table=audit --all-databases --no-create-db");
        Args(Dump(Plain() with { CreateDatabase = true }, server)).ShouldEndWith("--all-databases");
        Should.Throw<ArgumentException>(() => Dump(Plain() with { Objects = [new("shop", "orders"), new("crm", "notes")] }));
        Should.Throw<ArgumentException>(() => Dump(Plain() with { Objects = [new("shop"), new("crm", "notes")] }));
        Should.Throw<ArgumentNullException>(() => My.Dump(null!, Plain()));
        Should.Throw<ArgumentNullException>(() => My.Dump(Settings, null!));
    }

    [Fact]
    [Feature("BKUP-0009", "BKUP-0011")]
    public void Mysql_shell_dumps_to_a_folder_in_parallel_and_loads_it_back()
    {
        var folder = new DumpOptions { File = "/d/shop", Format = DumpFormat.Directory, Jobs = 4 };
        var dump = Dump(folder);
        dump.Tool.ShouldBe("mysqlsh");
        Args(dump).ShouldBe("--passwords-from-stdin --host=db.local --port=3307 --user=app --ssl-mode=VERIFY_CA --ssl-ca=/certs/ca.pem --ssl-cert=/certs/me.crt --ssl-key=/certs/me.key " +
            "-- util dump-schemas shop --outputUrl=/d/shop --threads=4 --routines=true --events=true --triggers=true");
        dump.Input.ShouldBe("secret");
        dump.Secrets.ShouldBeEmpty();
        dump.Arguments[dump.PathArguments[0]].ShouldBe("--outputUrl=/d/shop");

        Args(Dump(folder with
        {
            Objects = [new("crm"), new("shop")],
            Compression = 0,
            Content = DumpContent.SchemaOnly,
            Consistency = DumpConsistency.None,
            Routines = false,
            Events = false,
            Triggers = false,
            StripDefiners = true,
            ExcludeTables = ["audit", "crm.notes"],
            Jobs = 0,
        })).ShouldEndWith("-- util dump-schemas crm,shop --outputUrl=/d/shop --threads=1 --compression=none --ddlOnly=true --consistent=false --routines=false --events=false " +
            "--triggers=false --compatibility=strip_definers --excludeTables=crm.audit,crm.notes");
        Args(Dump(folder with { Objects = [new("shop", "orders"), new("shop", "customers")], Compression = 5, Content = DumpContent.DataOnly, ExcludeTables = ["x"] }))
            .ShouldEndWith("-- util dump-tables shop orders,customers --outputUrl=/d/shop --threads=4 --compression=zstd;level=5 --dataOnly=true --triggers=true");
        var server = Settings with { Database = null, User = null, Password = null, Transport = Transport.Socket, Tls = new TlsSettings { Mode = TlsMode.Disable } };
        var instance = Dump(folder with { ExcludeTables = ["a.b", "c"] }, server);
        Args(instance).ShouldBe($"--passwords-from-stdin --socket={MySqlUrl.DefaultSocket} --ssl-mode=DISABLED -- util dump-instance --outputUrl=/d/shop --threads=4 " +
            "--routines=true --events=true --triggers=true --excludeTables=a.b,c");
        instance.Input.ShouldBe(string.Empty);
        Args(Dump(folder, server with { SocketPath = "/s.sock" })).ShouldContain("--socket=/s.sock");
        Should.Throw<ArgumentException>(() => Dump(folder with { Objects = [new("shop", "a"), new("crm", "b")] }));
        Should.Throw<ArgumentException>(() => Dump(folder with { Objects = [new("shop"), new("crm", "b")] }));

        var load = My.Restore(Settings, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Jobs = 2 });
        Args(load).ShouldEndWith("-- util load-dump /d/shop --threads=2 --resetProgress=true");
        load.Arguments[load.PathArguments[0]].ShouldBe("/d/shop");
        load.Input.ShouldBe("secret");
        Args(My.Restore(Settings, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Content = DumpContent.SchemaOnly, Schemas = ["copy"] }))
            .ShouldEndWith("load-dump /d/shop --threads=1 --loadData=false --schema=copy --resetProgress=true");
        Args(My.Restore(Settings, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Content = DumpContent.DataOnly, CreateDatabase = true }))
            .ShouldEndWith("load-dump /d/shop --threads=1 --loadDdl=false --schema=shop --resetProgress=true");
        Args(My.Restore(Settings with { Database = null }, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, CreateDatabase = true }))
            .ShouldEndWith("load-dump /d/shop --threads=1 --resetProgress=true");

        // Tables chosen from the folder: names without a database get the restored one (or the connection's).
        Args(My.Restore(Settings, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Tables = ["orders", "crm.notes"] }))
            .ShouldEndWith("--includeTables=shop.orders,crm.notes --resetProgress=true");
        Args(My.Restore(Settings, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Tables = ["orders"], Schemas = ["copy"] }))
            .ShouldContain("--includeTables=copy.orders");
        Args(My.Restore(Settings with { Database = null }, new RestoreOptions { File = "/d/shop", Format = DumpFormat.Directory, Tables = ["orders"] }))
            .ShouldContain("--includeTables=orders");
    }

    [Fact]
    [Feature("BKUP-0011")]
    public void The_mysql_client_sources_a_plain_dump_and_reports_errors_by_their_lines()
    {
        var restore = My.Restore(Settings, new RestoreOptions { File = "/d/shop.sql", Format = DumpFormat.Plain });
        restore.Tool.ShouldBe("mysql");
        Args(restore).ShouldEndWith("--ssl-key=/certs/me.key --database=shop --execute=source /d/shop.sql");
        restore.FailurePrefix.ShouldBe("ERROR ");
        restore.Arguments[restore.PathArguments[0]].ShouldBe("--execute=source /d/shop.sql");
        var forced = My.Restore(Settings with { Database = null }, new RestoreOptions { File = "/d/a.sql", Format = DumpFormat.Plain, ExitOnError = false, CreateDatabase = true });
        Args(forced).ShouldEndWith("--ssl-key=/certs/me.key --force --execute=source /d/a.sql");
        forced.FailurePrefix.ShouldBeNull();
        My.Restore(Settings, new RestoreOptions { File = "/d/a.sql", Format = DumpFormat.Plain, CreateDatabase = true }).Arguments[^1]
            .ShouldBe("--execute=CREATE DATABASE IF NOT EXISTS `shop`;\nUSE `shop`;\nsource /d/a.sql");
        My.Restore(Settings, new RestoreOptions { File = "/d/a.sql", Format = DumpFormat.Plain, Clean = true }).Arguments[^1]
            .ShouldBe("--execute=DROP DATABASE IF EXISTS `shop`;\nCREATE DATABASE IF NOT EXISTS `shop`;\nUSE `shop`;\nsource /d/a.sql");
        Should.Throw<ArgumentNullException>(() => My.Restore(null!, new RestoreOptions { File = "x" }));
        Should.Throw<ArgumentNullException>(() => My.Restore(Settings, null!));
        Should.Throw<NotSupportedException>(() => My.DumpGlobals(Settings, new GlobalsOptions { File = "x" }));
    }

    [Fact]
    [Feature("BKUP-0009")]
    public void MariaDB_servers_get_MariaDB_programs_and_TLS_options()
    {
        var maria = My.ForProduct("MariaDB").ShouldBeOfType<MySqlBackupTools>();
        maria.ShouldBeSameAs(MySqlBackupTools.MariaDbInstance);
        maria.MariaDb.ShouldBeTrue();
        My.ForProduct("MySQL").ShouldBeSameAs(My);
        My.ForProduct(null).ShouldBeSameAs(My);
        maria.ForProduct("mariadb").ShouldBeSameAs(maria);
        maria.ToolNames.ShouldBe(["mariadb-dump", "mariadb"]);
        My.ToolNames.ShouldBe(["mysqldump", "mysql", "mysqlsh"]);
        maria.Formats.ShouldBe([DumpFormat.Plain]);
        My.Formats.ShouldBe([DumpFormat.Plain, DumpFormat.Directory]);
        ((INativeBackupTools)My).DumpsGlobals.ShouldBeFalse("accounts are in the mysql database, which a database dump takes");
        maria.Dump(Settings, Plain()).Tool.ShouldBe("mariadb-dump");
        maria.Restore(Settings, new RestoreOptions { File = "a", Format = DumpFormat.Plain }).Tool.ShouldBe("mariadb");
        maria.Tls(new TlsSettings { Mode = TlsMode.Disable }).ShouldBe(["--skip-ssl"]);
        maria.Tls(new TlsSettings { Mode = TlsMode.Allow }).ShouldBe(["--skip-ssl-verify-server-cert"]);
        maria.Tls(new TlsSettings { Mode = TlsMode.Prefer }).ShouldBe(["--skip-ssl-verify-server-cert"]);
        maria.Tls(new TlsSettings { Mode = TlsMode.Require }).ShouldBe(["--ssl"]);
        maria.Tls(new TlsSettings { Mode = TlsMode.VerifyFull, RootCertificate = "/ca.pem" }).ShouldBe(["--ssl-verify-server-cert", "--ssl-ca=/ca.pem"]);
    }

    [Fact]
    [Feature("BKUP-0011")]
    public void The_format_of_a_dump_is_read_from_the_file_or_folder()
    {
        var folder = Directory.CreateTempSubdirectory("dude-mysqlsh-");
        try
        {
            My.DetectFormat(folder.FullName).ShouldBeNull();
            File.WriteAllText(Path.Combine(folder.FullName, "@.json"), "{}");
            My.DetectFormat(folder.FullName).ShouldBe(DumpFormat.Directory);
            var file = Path.Combine(folder.FullName, "a.sql");
            File.WriteAllText(file, "-- MySQL dump");
            My.DetectFormat(file).ShouldBe(DumpFormat.Plain);
            My.DetectFormat(Path.Combine(folder.FullName, "missing.sql")).ShouldBeNull();
            Should.Throw<ArgumentNullException>(() => My.DetectFormat(null!));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    [Feature("BKUP-0009")]
    public void The_driver_offers_its_tools()
    {
        MySqlDriver.Instance.BackupTools.ShouldBeSameAs(My);
        My.FlagOf(nameof(RestoreOptions.ExitOnError)).ShouldBe("--force");
    }
}
