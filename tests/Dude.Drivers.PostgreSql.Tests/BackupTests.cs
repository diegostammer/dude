using System.Text;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Npgsql;

namespace Dude.Drivers.PostgreSql.Tests;

public class BackupCommandTests
{
    private static readonly ConnectionSettings Settings = new()
    {
        DriverId = "postgresql",
        Host = "db",
        Port = 5432,
        Database = "shop",
        User = "dude",
        Password = "pw",
        Tls = new TlsSettings { Mode = TlsMode.VerifyFull, ClientCertificate = "/c.crt", ClientKey = "/c.key" },
    };

    private static PostgresBackupTools Tools => PostgresBackupTools.Instance;

    [Fact]
    [Feature("BKUP-0010", "BKUP-0020", "BKUP-0023")]
    public void Dump_commands_carry_every_option()
    {
        var command = Tools.Dump(Settings, new DumpOptions
        {
            File = "/tmp/shop",
            Format = DumpFormat.Directory,
            Content = DumpContent.SchemaOnly,
            Objects = [new("sales"), new("Big Schema", "Orders")],
            ExcludeTables = ["sales.log"],
            Compression = 6,
            Jobs = 4,
            Encoding = " UTF8 ",
            Clean = true,
            IfExists = true,
            CreateDatabase = true,
            Inserts = true,
            NoOwner = true,
            NoPrivileges = true,
        });
        command.Tool.ShouldBe("pg_dump");
        command.Arguments.ShouldBe(
        [
            "--verbose", "--no-password", "--format=directory", "--file=/tmp/shop", "--compress=6", "--jobs=4", "--encoding=UTF8", "--schema-only",
            "--schema=sales", "--table=\"Big Schema\".\"Orders\"", "--exclude-table=sales.log", "--clean", "--if-exists", "--create", "--inserts",
            "--no-owner", "--no-privileges",
        ]);
        command.PathArguments.ShouldBe([3]);
        command.Environment.ShouldBe(new Dictionary<string, string>
        {
            ["PGHOST"] = "db",
            ["PGPORT"] = "5432",
            ["PGUSER"] = "dude",
            ["PGDATABASE"] = "shop",
            ["PGAPPNAME"] = "DUDE",
            ["PGSSLMODE"] = "verify-full",
            ["PGSSLCERT"] = "/c.crt",
            ["PGSSLKEY"] = "/c.key",
        }, ignoreOrder: true);
        command.Secrets.ShouldBe(new Dictionary<string, string> { ["PGPASSWORD"] = "pw" });

        var plain = Tools.Dump(Settings with { Password = null, User = null, Tls = new TlsSettings { Mode = TlsMode.Allow } }, new DumpOptions { File = "a.sql", Content = DumpContent.DataOnly, Jobs = 4, ColumnInserts = true, Inserts = true });
        plain.Arguments.ShouldBe(["--verbose", "--no-password", "--format=plain", "--file=a.sql", "--data-only", "--column-inserts"]);
        plain.Secrets.ShouldBeEmpty();
        plain.Environment.ContainsKey("PGUSER").ShouldBeFalse();
        plain.Environment["PGSSLMODE"].ShouldBe("allow");
        Tools.Dump(Settings with { Transport = Transport.Socket, SocketPath = "/run/postgresql", Tls = new TlsSettings { Mode = TlsMode.Disable } }, new DumpOptions { File = "a", Format = DumpFormat.Tar, Clean = true })
            .Arguments.ShouldBe(["--verbose", "--no-password", "--format=tar", "--file=a", "--clean"]);
        Tools.Dump(Settings with { Transport = Transport.Socket, Tls = new TlsSettings { Mode = TlsMode.Prefer } }, new DumpOptions { File = "a" }).Environment["PGHOST"].ShouldBe("db");
        Tools.Dump(Settings with { Tls = new TlsSettings { Mode = TlsMode.Require } }, new DumpOptions { File = "a" }).Environment["PGSSLMODE"].ShouldBe("require");
        Tools.Dump(Settings with { Tls = new TlsSettings { Mode = TlsMode.VerifyCa } }, new DumpOptions { File = "a" }).Environment["PGSSLMODE"].ShouldBe("verify-ca");
        Tools.Dump(Settings with { Tls = new TlsSettings { Mode = TlsMode.Prefer } }, new DumpOptions { File = "a", Format = DumpFormat.Custom }).Environment["PGSSLMODE"].ShouldBe("prefer");
        Tools.ToolNames.ShouldBe(["pg_dump", "pg_restore", "psql", "pg_dumpall"]);
        PostgresDriver.Instance.BackupTools.ShouldBe(Tools);
    }

    [Fact]
    [Feature("BKUP-0012", "BKUP-0013", "BKUP-0022")]
    public void Restore_commands_use_pg_restore_for_archives_and_psql_for_scripts()
    {
        var archive = Tools.Restore(Settings, new RestoreOptions
        {
            File = "/tmp/shop.dump",
            Format = DumpFormat.Custom,
            Content = DumpContent.DataOnly,
            Schemas = ["sales"],
            Tables = ["orders"],
            Clean = true,
            IfExists = true,
            CreateDatabase = true,
            NoOwner = true,
            NoPrivileges = true,
            Jobs = 3,
        });
        archive.Tool.ShouldBe("pg_restore");
        archive.Arguments.ShouldBe(
        [
            "--verbose", "--no-password", "--format=custom", "--dbname=postgres", "--data-only", "--clean", "--if-exists", "--create", "--no-owner",
            "--no-privileges", "--exit-on-error", "--jobs=3", "--schema=sales", "--table=orders", "/tmp/shop.dump",
        ]);
        archive.PathArguments.ShouldBe([14]);
        archive.Environment["PGDATABASE"].ShouldBe("postgres");
        Tools.Restore(Settings, new RestoreOptions { File = "d", Format = DumpFormat.Directory, Content = DumpContent.SchemaOnly, SingleTransaction = true, Jobs = 3, ExitOnError = false })
            .Arguments.ShouldBe(["--verbose", "--no-password", "--format=directory", "--dbname=shop", "--schema-only", "--single-transaction", "d"]);
        Tools.Restore(Settings with { Database = null }, new RestoreOptions { File = "t", Format = DumpFormat.Tar }).Arguments.ShouldContain("--dbname=postgres");

        var script = Tools.Restore(Settings, new RestoreOptions { File = "/tmp/shop.sql", Format = DumpFormat.Plain, SingleTransaction = true });
        script.Tool.ShouldBe("psql");
        script.Arguments.ShouldBe(["--no-password", "--echo-errors", "--file=/tmp/shop.sql", "--single-transaction", "--set", "ON_ERROR_STOP=1"]);
        script.PathArguments.ShouldBe([2]);
        Tools.Restore(Settings, new RestoreOptions { File = "a", Format = DumpFormat.Plain, ExitOnError = false }).Arguments.ShouldBe(["--no-password", "--echo-errors", "--file=a"]);
        Should.Throw<ArgumentNullException>(() => Tools.Restore(null!, new RestoreOptions { File = "a" }));
        Should.Throw<ArgumentNullException>(() => Tools.Restore(Settings, null!));
        Should.Throw<ArgumentNullException>(() => Tools.Dump(Settings, null!));
        Should.Throw<ArgumentNullException>(() => Tools.Dump(null!, new DumpOptions { File = "a" }));
    }

    [Fact]
    [Feature("BKUP-0021")]
    public void Global_dumps_choose_roles_tablespaces_or_both()
    {
        Tools.DumpGlobals(Settings, new GlobalsOptions { File = "g.sql", NoRolePasswords = true, Clean = true, IfExists = true }).Arguments
            .ShouldBe(["--verbose", "--no-password", "--globals-only", "--file=g.sql", "--no-role-passwords", "--clean", "--if-exists", "--database=shop"]);
        Tools.DumpGlobals(Settings with { Database = null }, new GlobalsOptions { File = "g", RolesOnly = true }).Arguments.ShouldBe(["--verbose", "--no-password", "--roles-only", "--file=g"]);
        var tablespaces = Tools.DumpGlobals(Settings, new GlobalsOptions { File = "g", TablespacesOnly = true });
        tablespaces.Tool.ShouldBe("pg_dumpall");
        tablespaces.Arguments[2].ShouldBe("--tablespaces-only");
        tablespaces.Environment.ContainsKey("PGDATABASE").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => Tools.DumpGlobals(Settings, null!));
        Should.Throw<ArgumentNullException>(() => Tools.DumpGlobals(null!, new GlobalsOptions { File = "g" }));
    }

    [Fact]
    [Feature("BKUP-0017")]
    public void Options_name_their_command_line_flags()
    {
        Tools.FlagOf(nameof(DumpOptions.Inserts)).ShouldBe("--inserts");
        Tools.FlagOf(nameof(DumpContent.SchemaOnly)).ShouldBe("--schema-only");
        Tools.FlagOf(nameof(GlobalsOptions.NoRolePasswords)).ShouldBe("--no-role-passwords");
        Tools.FlagOf("Unknown").ShouldBeNull();
    }

    [Fact]
    [Feature("BKUP-0012")]
    public void Recognises_dump_formats_from_their_content()
    {
        var dir = Directory.CreateTempSubdirectory("dude-dump-");
        try
        {
            string Write(string name, byte[] bytes)
            {
                var path = Path.Combine(dir.FullName, name);
                File.WriteAllBytes(path, bytes);
                return path;
            }

            Tools.DetectFormat(Write("a.dump", Encoding.ASCII.GetBytes("PGDMP\u0001\u000e"))).ShouldBe(DumpFormat.Custom);
            var tar = new byte[1024];
            Encoding.ASCII.GetBytes("ustar").CopyTo(tar, 257);
            Tools.DetectFormat(Write("a.tar", tar)).ShouldBe(DumpFormat.Tar);
            Tools.DetectFormat(Write("a.sql", Encoding.UTF8.GetBytes("-- dump\nSELECT 1;"))).ShouldBe(DumpFormat.Plain);
            Tools.DetectFormat(Write("empty.sql", [])).ShouldBe(DumpFormat.Plain);
            var folder = Directory.CreateDirectory(Path.Combine(dir.FullName, "folder")).FullName;
            Tools.DetectFormat(folder).ShouldBeNull();
            Write("folder/toc.dat", [1]);
            Tools.DetectFormat(folder).ShouldBe(DumpFormat.Directory);
            Tools.DetectFormat(Path.Combine(dir.FullName, "missing")).ShouldBeNull();
            Should.Throw<ArgumentNullException>(() => Tools.DetectFormat(null!));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

[Collection(PostgresCollection.Name)]
public class BuiltInDumpTests(PostgresFixture pg) : IAsyncLifetime
{
    private CatalogFixture _catalog = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PostgresSession Session => _catalog.Session;

    public async ValueTask InitializeAsync()
    {
        _catalog = new CatalogFixture(pg);
        await _catalog.InitializeAsync();
    }

    public async ValueTask DisposeAsync() => await _catalog.DisposeAsync();

    private async Task<string> DumpAsync(DumpOptions options, List<double>? progress = null, List<string>? log = null)
    {
        await using var session = await pg.OpenAsync();
        using var text = new StringWriter();
        await session.DumpAsync(options, text, progress is null ? null : new SyncProgress(progress), log is null ? null : log.Add, Ct);
        return text.ToString();
    }

    private async Task<string> NewDatabaseAsync()
    {
        var name = $"restore_{Guid.NewGuid():N}"[..16];
        await PostgresFixture.OkAsync(Session, $"CREATE DATABASE {name}");
        return name;
    }

    private async Task<object?> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(PostgresDriver.ConnectionString(pg.Settings with { Database = database }).ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private async Task RunScriptAsync(string database, string script)
    {
        await using var connection = new NpgsqlConnection(PostgresDriver.ConnectionString(pg.Settings with { Database = database }).ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(script, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    [Feature("BKUP-0024", "BKUP-0037")]
    public async Task A_whole_schema_dumps_to_a_script_that_rebuilds_it_elsewhere()
    {
        if (Session.Server.Version.Major < 11)
        {
            return; // the catalogue schema's procedures and partitions need PostgreSQL 11
        }

        var progress = new List<double>();
        var log = new List<string>();
        var script = await DumpAsync(new DumpOptions { File = "cat.sql", Objects = [new("cat")], Clean = true, IfExists = true, Comment = "nightly\nfor tests" }, progress, log);
        script.ShouldContain("-- nightly\n-- for tests");
        script.ShouldContain("DROP SCHEMA IF EXISTS cat CASCADE;");
        script.ShouldContain("CREATE SCHEMA cat AUTHORIZATION dude;");
        script.ShouldContain("CREATE TYPE cat.mood AS ENUM ('sad', 'ok', 'happy');");
        script.ShouldContain("INSERT INTO cat.customers (id, email, name, mood, tags, serial_no) OVERRIDING SYSTEM VALUE VALUES ('1', 'a@x', 'Ann', 'ok', NULL, '1');");
        script.ShouldNotContain("INSERT INTO cat.events (");
        script.ShouldContain("ALTER TABLE cat.\"Orders\" ADD CONSTRAINT \"Orders_customer_id_fkey\" FOREIGN KEY");
        script.ShouldNotContain("FUNCTION cat.digest");
        progress[^1].ShouldBe(1);
        log.ShouldContain("table data cat.customers");
        log[^1].ShouldBe("done");

        var target = await NewDatabaseAsync();
        await RunScriptAsync(target, script);
        await RunScriptAsync(target, script); // cleaning first makes it repeatable
        (await ScalarAsync(target, "SELECT count(*) FROM cat.\"Orders\"")).ShouldBe(3L);
        (await ScalarAsync(target, "SELECT count(*) FROM cat.big_orders")).ShouldBe(2L);
        (await ScalarAsync(target, "SELECT count(*) FROM cat.order_counts")).ShouldBe(2L);
        (await ScalarAsync(target, "SELECT cat.order_total(1)")).ShouldBe(120m);
        (await ScalarAsync(target, "SELECT nextval('cat.ticket_seq')")).ShouldBe(100L);
        (await ScalarAsync(target, "SELECT count(*) FROM pg_trigger WHERE tgname = 'orders_audit'")).ShouldBe(1L);
        (await ScalarAsync(target, "SELECT obj_description('cat.customers'::regclass)")).ShouldBe("People who buy");
        // DROP DATABASE ... WITH (FORCE) needs PostgreSQL 13: end the pooled connections first instead.
        await PostgresFixture.OkAsync(Session, $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{target}'");
        await PostgresFixture.OkAsync(Session, $"DROP DATABASE {target}");
    }

    [Fact]
    [Feature("BKUP-0037")]
    public async Task Chosen_tables_dump_with_their_sequences_under_locks()
    {
        var log = new List<string>();
        var script = await DumpAsync(new DumpOptions { File = "t.sql", Objects = [new("cat", "customers")], Consistency = DumpConsistency.LockTables, Clean = true, NoOwner = true }, log: log);
        log[0].ShouldBe("LOCK TABLE cat.customers");
        script.ShouldContain("DROP TABLE cat.customers CASCADE;");
        script.ShouldContain("CREATE SCHEMA IF NOT EXISTS cat;");
        script.ShouldContain("CREATE SEQUENCE cat.customers_serial_no_seq");
        script.ShouldNotContain("OWNER TO");
        script.ShouldNotContain("cat.\"Orders\"");
        script.ShouldContain("SELECT pg_catalog.setval('cat.customers_serial_no_seq', 2, true);");

        var schemaOnly = await DumpAsync(new DumpOptions { File = "s.sql", Objects = [new("cat", "customers")], Content = DumpContent.SchemaOnly, Consistency = DumpConsistency.None });
        schemaOnly.ShouldNotContain("INSERT INTO");
        schemaOnly.ShouldContain("CREATE TABLE cat.customers");
        var dataOnly = await DumpAsync(new DumpOptions { File = "d.sql", Objects = [new("cat", "customers")], Content = DumpContent.DataOnly });
        dataOnly.ShouldNotContain("CREATE TABLE");
        dataOnly.ShouldContain("INSERT INTO cat.customers");
        var nothing = await DumpAsync(new DumpOptions { File = "n.sql", Objects = [new("cat", "missing")], Consistency = DumpConsistency.LockTables });
        nothing.ShouldNotContain("CREATE");

        // A script file that cannot be written ends the dump's transaction, and the failure stays.
        await using var session = await pg.OpenAsync();
        await Should.ThrowAsync<IOException>(() => session.DumpAsync(new DumpOptions { File = "f.sql", Objects = [new("cat", "customers")] }, new FailingWriter(), cancellationToken: Ct));
        session.TransactionStatus.ShouldBe(Dude.Sdk.Sessions.TransactionStatus.Idle);
        (await PostgresFixture.RunAsync(session, "SAVEPOINT still_open")).OfType<Dude.Sdk.Sessions.RequestCompleted>().Single().Error!.Code
            .ShouldBe("25P01", "no transaction block is left open");
    }

    [Fact]
    [Feature("BKUP-0024")]
    public async Task The_whole_database_dumps_with_extensions_and_excluded_tables()
    {
        var probe = $"probe_{Guid.NewGuid():N}"[..14];
        var materialized = Session.Server.AtLeast(9, 3); // materialized views arrived in PostgreSQL 9.3
        await PostgresFixture.OkAsync(Session, $"""
            CREATE TABLE public.{probe} (id int);
            CREATE VIEW public.{probe}_v AS SELECT id FROM public.{probe};
            {(materialized ? $"CREATE MATERIALIZED VIEW public.{probe}_m AS SELECT id FROM public.{probe};" : string.Empty)}
            CREATE SEQUENCE public.{probe}_s;
            CREATE DOMAIN public.{probe}_d AS int;
            CREATE TYPE public.{probe}_t AS ENUM ('a');
            CREATE TABLE public.{probe}_e ();
            INSERT INTO public.{probe}_e DEFAULT VALUES;
            """);
        var script = await DumpAsync(new DumpOptions { File = "all.sql", ExcludeTables = ["cat.scratch"], NoOwner = true, Clean = true });
        await PostgresFixture.OkAsync(Session, $"DROP TABLE public.{probe} CASCADE; DROP TABLE public.{probe}_e; DROP SEQUENCE public.{probe}_s; DROP DOMAIN public.{probe}_d; DROP TYPE public.{probe}_t;");
        script.ShouldContain("CREATE EXTENSION IF NOT EXISTS pgcrypto;");
        script.ShouldNotContain("CREATE UNLOGGED TABLE cat.scratch");
        script.ShouldContain("CREATE SCHEMA cat;");
        script.ShouldContain($"DROP TABLE public.{probe} CASCADE;");
        script.ShouldContain($"CREATE TABLE public.{probe}_e");
        script.ShouldNotContain($"INSERT INTO public.{probe}_e", Case.Sensitive, "a table without columns has no values to write");
        foreach (var (kind, suffix) in new[] { ("VIEW", "_v"), ("MATERIALIZED VIEW", "_m"), ("SEQUENCE", "_s"), ("DOMAIN", "_d"), ("TYPE", "_t") }.Where(k => materialized || k.Item2 != "_m"))
        {
            script.ShouldContain($"DROP {kind} public.{probe}{suffix} CASCADE;");
        }
        await Should.ThrowAsync<ArgumentNullException>(() => Session.DumpAsync(null!, TextWriter.Null, cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => Session.DumpAsync(new DumpOptions { File = "x" }, null!, cancellationToken: Ct));
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}

public class DockerCommandTests
{
    [Fact]
    [Feature("EXTN-0035")]
    public void A_server_starts_in_a_container_with_the_password_kept_off_the_command_line()
    {
        var run = PostgresDocker.Run(" dude-pg ", "postgres:17", 6543, "app", "s3cret", "shop");
        run.Tool.ShouldBe("docker");
        run.Arguments.ShouldBe(["run", "--detach", "--name", "dude-pg", "--publish", "6543:5432", "--env", "POSTGRES_USER=app", "--env", "POSTGRES_DB=shop", "--env", "POSTGRES_PASSWORD", "postgres:17"]);
        run.Secrets["POSTGRES_PASSWORD"].ShouldBe("s3cret");
        PostgresDocker.Remove("dude-pg").Arguments.ShouldBe(["rm", "--force", "dude-pg"]);
        PostgresDocker.DefaultImage.ShouldStartWith("postgres:");
        Should.Throw<ArgumentException>(() => PostgresDocker.Run(" ", "i", 1, "u", "p", "d"));
        Should.Throw<ArgumentException>(() => PostgresDocker.Run("c", " ", 1, "u", "p", "d"));
        Should.Throw<ArgumentNullException>(() => PostgresDocker.Run("c", "i", 1, "u", null!, "d"));
        Should.Throw<ArgumentException>(() => PostgresDocker.Remove(""));
    }
}

/// <summary>A script file that cannot be written (a full disk).</summary>
internal sealed class FailingWriter : StringWriter
{
    public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => throw new IOException("The disk is full.");

    public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default) => throw new IOException("The disk is full.");
}
