using Dude.Drivers.PostgreSql;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Tools.Backup;

namespace Dude.Tools.Tests;

public class CommandLineTests
{
    [Fact]
    [Feature("BKUP-0008")]
    public void Quotes_only_what_needs_it_for_each_shell()
    {
        CommandLine.Quote("--file=/tmp/a.sql").ShouldBe("--file=/tmp/a.sql");
        CommandLine.Quote("it's here").ShouldBe("'it'\\''s here'");
        CommandLine.Quote(string.Empty).ShouldBe("''");
        CommandLine.Quote(@"C:\dumps\a.sql", windows: true).ShouldBe(@"C:\dumps\a.sql");
        CommandLine.Quote(@"C:\my dumps\""x""", windows: true).ShouldBe(@"""C:\my dumps\\""x\""""");
        CommandLine.Quote(@"C:\dumps").ShouldBe(@"'C:\dumps'");
        CommandLine.Join(["pg_dump", "--schema=Sales Data"]).ShouldBe("pg_dump '--schema=Sales Data'");
        Should.Throw<ArgumentNullException>(() => CommandLine.Quote(null!));
    }

    [Fact]
    [Feature("BKUP-0010")]
    public void Splits_an_edited_command_line_like_a_shell()
    {
        CommandLine.Split("  --verbose\t'--file=/tmp/my dump.sql' \"--schema=\\\"Big\\\" \\\\x\" a\\ b\n").ShouldBe(["--verbose", "--file=/tmp/my dump.sql", "--schema=\"Big\" \\x", "a b"]);
        CommandLine.Split("\"a\\b\" c\\").ShouldBe(["a\\b", "c\\"]);
        CommandLine.Split(@"--file=C:\dumps\a.sql", windows: true).ShouldBe([@"--file=C:\dumps\a.sql"]);
        CommandLine.Split("''").ShouldBe([string.Empty]);
        CommandLine.Split("a\r\nb").ShouldBe(["a", "b"]);
        CommandLine.Split(string.Empty).ShouldBeEmpty();
        Should.Throw<FormatException>(() => CommandLine.Split("'open"));
        Should.Throw<FormatException>(() => CommandLine.Split("\"open"));
        Should.Throw<FormatException>(() => CommandLine.Split("\"open\\"));
        Should.Throw<ArgumentNullException>(() => CommandLine.Split(null!));
    }
}

public class NativeToolsTests
{
    private static readonly ConnectionSettings Settings = new()
    {
        DriverId = "postgresql",
        Host = "db.local",
        Port = 5433,
        Database = "shop",
        User = "dude",
        Password = "secret",
        Tls = new TlsSettings { Mode = TlsMode.Require, RootCertificate = @"C:\certs\root.crt" },
    };

    private static NativeCommand Dump => PostgresBackupTools.Instance.Dump(Settings, new DumpOptions { File = @"C:\dumps\shop.dump", Format = DumpFormat.Custom });

    [Fact]
    [Feature("BKUP-0008", "BKUP-0023")]
    public void Local_runs_keep_the_password_in_the_environment_and_render_a_copyable_command()
    {
        var plan = NativeTools.Plan(Dump, new ToolLocation { Folder = "/usr/lib/postgresql/18/bin/" }, windows: false);
        plan.FileName.ShouldBe("/usr/lib/postgresql/18/bin/pg_dump");
        plan.Arguments.ShouldNotContain(a => a.Contains("secret", StringComparison.Ordinal));
        plan.Environment["PGPASSWORD"].ShouldBe("secret");
        plan.Environment["PGHOST"].ShouldBe("db.local");

        var posix = NativeTools.Render(Dump, new ToolLocation(), windows: false);
        posix.ShouldStartWith("PGHOST=db.local PGPORT=5433 PGUSER=dude PGDATABASE=shop PGAPPNAME=DUDE PGSSLMODE=require PGSSLROOTCERT='C:\\certs\\root.crt' pg_dump --verbose");
        posix.ShouldNotContain("secret");
        var windows = NativeTools.Render(Dump, new ToolLocation { Folder = @"C:\Program Files\PostgreSQL\18\bin\" }, windows: true);
        windows.ShouldStartWith("$env:PGHOST='db.local'; ");
        windows.ShouldContain(@"& ""C:\Program Files\PostgreSQL\18\bin\pg_dump.exe"" --verbose");
        windows.ShouldNotContain("secret");
        NativeTools.Plan(Dump, new ToolLocation(), windows: false, ["--help"]).Arguments.ShouldBe(["--help"]);
    }

    [Fact]
    [Feature("BKUP-0015")]
    public void Docker_runs_exec_in_the_container_and_pass_the_password_by_name()
    {
        var plan = NativeTools.Plan(Dump, new ToolLocation { Host = ToolHost.Docker, Container = " pg18 ", Folder = "/usr/local/bin" }, windows: false);
        plan.FileName.ShouldBe("docker");
        plan.Arguments.Take(4).ShouldBe(["exec", "-i", "-e", "PGHOST=db.local"]);
        plan.Arguments.ShouldContain("PGPASSWORD");
        plan.Arguments.ShouldNotContain(a => a.Contains("secret", StringComparison.Ordinal));
        plan.Arguments.ShouldContain("pg18");
        plan.Arguments.ShouldContain("/usr/local/bin/pg_dump");
        plan.Environment["PGPASSWORD"].ShouldBe("secret");
        NativeTools.Render(Dump, new ToolLocation { Host = ToolHost.Docker, Container = "pg18" }, windows: false).ShouldStartWith("docker exec -i -e PGHOST=db.local");
        Should.Throw<InvalidOperationException>(() => NativeTools.Plan(Dump, new ToolLocation { Host = ToolHost.Docker }, windows: false));
        NativeTools.DockerCopy("pg18:/tmp/a", "/home/a").Arguments.ShouldBe(["cp", "pg18:/tmp/a", "/home/a"]);
    }

    [Fact]
    [Feature("BKUP-0016")]
    public void Wsl_paths_run_the_tools_in_the_distribution_with_translated_paths()
    {
        NativeTools.TryParseWslPath(@"\\wsl$\Ubuntu-24.04\usr\lib\postgresql\18\bin\", out var distribution, out var folder).ShouldBeTrue();
        (distribution, folder).ShouldBe(("Ubuntu-24.04", "/usr/lib/postgresql/18/bin"));
        NativeTools.TryParseWslPath("//wsl.localhost/Debian", out distribution, out folder).ShouldBeTrue();
        (distribution, folder).ShouldBe(("Debian", "/"));
        NativeTools.TryParseWslPath(@"C:\pg", out _, out _).ShouldBeFalse();
        NativeTools.TryParseWslPath(null, out _, out _).ShouldBeFalse();
        NativeTools.ToWslPath(@"D:\dumps\a.sql").ShouldBe("/mnt/d/dumps/a.sql");
        NativeTools.ToWslPath(@"\\wsl$\Ubuntu\home\me\a.sql").ShouldBe("/home/me/a.sql");
        NativeTools.ToWslPath("/home/me/a.sql").ShouldBe("/home/me/a.sql");

        var location = new ToolLocation { Folder = @"\\wsl$\Ubuntu\usr\bin" };
        location.Normalized().ShouldBe(new ToolLocation { Host = ToolHost.Wsl, Distribution = "Ubuntu", Folder = "/usr/bin" });
        var plan = NativeTools.Plan(Dump, location, windows: true);
        plan.FileName.ShouldBe("wsl.exe");
        plan.Arguments.Take(4).ShouldBe(["-d", "Ubuntu", "--exec", "env"]);
        plan.Arguments.ShouldContain("PGSSLROOTCERT=/mnt/c/certs/root.crt");
        plan.Arguments.ShouldContain("PGSSLMODE=require");
        plan.Arguments.ShouldContain("/usr/bin/pg_dump");
        plan.Arguments.ShouldContain("--file=/mnt/c/dumps/shop.dump");
        plan.Environment["WSLENV"].ShouldBe("PGPASSWORD/u");
        NativeTools.Render(Dump, location, windows: true).ShouldStartWith("wsl.exe -d Ubuntu --exec env PGHOST=db.local");

        // Without a distribution, the default one; without secrets, no WSLENV; edited arguments are taken as typed.
        var plain = NativeTools.Plan(Dump with { Secrets = new Dictionary<string, string>() }, new ToolLocation { Host = ToolHost.Wsl }, windows: true, [@"--file=C:\x"]);
        plain.Arguments[0].ShouldBe("--exec");
        plain.Arguments[^1].ShouldBe(@"--file=C:\x");
        plain.Environment.ShouldBeEmpty();
    }

    [Fact]
    [Feature("BKUP-0018")]
    public void Tools_are_found_in_a_folder_or_on_the_path()
    {
        var dir = Directory.CreateTempSubdirectory("dude-tools-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "pg_dump"), string.Empty);
            File.WriteAllText(Path.Combine(dir.FullName, "pg_dump.exe"), string.Empty);
            NativeTools.Locate("pg_dump", dir.FullName, null, windows: false).ShouldBe(dir.FullName + "/pg_dump");
            NativeTools.Locate("pg_dump", null, "/nowhere" + Path.PathSeparator + dir.FullName, windows: false).ShouldBe(dir.FullName + "/pg_dump");
            NativeTools.Locate("psql", " ", "/nowhere", windows: false).ShouldBeNull();
            NativeTools.Locate("psql", null, null, windows: false).ShouldBeNull();
            NativeTools.ToolPath("pg_dump.exe", @"C:\pg\", windows: true).ShouldBe(@"C:\pg\pg_dump.exe");
            NativeTools.ToolPath("pg_dump", null, windows: true).ShouldBe("pg_dump");
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Arguments_are_checked()
    {
        Should.Throw<ArgumentNullException>(() => NativeTools.Plan(null!, new ToolLocation(), false));
        Should.Throw<ArgumentNullException>(() => NativeTools.Plan(Dump, null!, false));
        Should.Throw<ArgumentNullException>(() => NativeTools.Render(null!, new ToolLocation(), false));
        Should.Throw<ArgumentNullException>(() => NativeTools.ToWslPath(null!));
        Should.Throw<ArgumentNullException>(() => NativeTools.ToolPath(null!, null, false));
        Should.Throw<ArgumentNullException>(() => NativeTools.Locate(null!, null, null, false));
        Should.Throw<ArgumentNullException>(() => new NativeProgress(1).Observe(null!));
    }

    [Fact]
    [Feature("BKUP-0007")]
    public void Progress_follows_the_tables_in_the_verbose_output()
    {
        var progress = new NativeProgress(2);
        progress.Observe("pg_dump: reading schemas").ShouldBeNull();
        progress.Observe("pg_dump: dumping contents of table \"sales.customers\"").ShouldBe(0.5);
        progress.Observe("pg_restore: processing data for table \"sales.orders\"").ShouldBe(1);
        progress.Observe("pg_restore: processing data for table \"sales.more\"").ShouldBe(1);
        new NativeProgress(0).Observe("pg_dump: dumping contents of table \"x\"").ShouldBeNull();
    }
}

public class ProcessRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("BKUP-0007")]
    public async Task Streams_output_and_returns_the_exit_code()
    {
        var lines = new List<string>();
        var code = await ProcessRunner.RunAsync(new ProcessPlan("/bin/sh", ["-c", "echo out; echo \"$DUDE_X\" >&2; exit 3"]) { Environment = new Dictionary<string, string> { ["DUDE_X"] = "err" } }, lines.Add, Ct);
        code.ShouldBe(3);
        lines.ShouldBe(["out", "err"], ignoreOrder: true);
        (await Should.ThrowAsync<InvalidOperationException>(() => ProcessRunner.RunAllAsync([new ProcessPlan("/bin/sh", ["-c", "exit 0"]), new ProcessPlan("/bin/sh", ["-c", "exit 2"])], _ => { }, Ct)))
            .Message.ShouldBe("sh exited with code 2.");
        await ProcessRunner.RunAllAsync([new ProcessPlan("/bin/true", [])], _ => { }, Ct);
        (await Should.ThrowAsync<FileNotFoundException>(() => ProcessRunner.RunAsync(new ProcessPlan("/nowhere/pg_dump", []), _ => { }, Ct))).Message.ShouldContain("/nowhere/pg_dump");
        await Should.ThrowAsync<ArgumentNullException>(() => ProcessRunner.RunAsync(null!, _ => { }, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ProcessRunner.RunAsync(new ProcessPlan("x", []), null!, Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => ProcessRunner.RunAllAsync(null!, _ => { }, Ct));
    }

    [Fact]
    [Feature("BKUP-0007")]
    public async Task Cancelling_kills_the_process()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var started = new TaskCompletionSource();
        var run = ProcessRunner.RunAsync(new ProcessPlan("/bin/sh", ["-c", "echo started; sleep 30"]), _ => started.TrySetResult(), cts.Token);
        await started.Task;
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => run);
    }
}

public class SqlScriptRestoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RestoreOptions Options(bool single = false, bool stop = true) => new() { File = "x.sql", Format = DumpFormat.Plain, SingleTransaction = single, ExitOnError = stop };

    [Fact]
    [Feature("BKUP-0024", "BKUP-0013")]
    public async Task Runs_each_statement_and_reports_progress()
    {
        var session = new RecordingSession { Fail = (sql, _) => sql.StartsWith("bad", StringComparison.Ordinal) ? "syntax error" : null };
        var progress = new List<double>();
        var log = new List<string>();
        var result = await SqlScriptRestore.RunAsync(session, "CREATE TABLE a (id int);\n\\connect shop\nbad one;\nINSERT INTO a VALUES (1);", PostgresDialect.Instance, Options(stop: false), new SyncProgress(progress), log.Add, Ct);
        result.ShouldBe(new RestoreResult(3, 1));
        session.Executed.Select(e => e.Sql).ShouldBe(["CREATE TABLE a (id int)", "bad one", "INSERT INTO a VALUES (1)"]);
        progress.Count.ShouldBe(3);
        log.ShouldContain("ERROR (line 3): syntax error");
        (await SqlScriptRestore.RunAsync(new RecordingSession { ReportsRows = true }, "SELECT 1;", PostgresDialect.Instance, Options(), cancellationToken: Ct)).Errors.ShouldBe(0);
    }

    [Fact]
    [Feature("BKUP-0024")]
    public async Task Stops_at_the_first_error_and_rolls_back_a_single_transaction()
    {
        var session = new RecordingSession { Fail = (sql, _) => sql == "bad" ? "boom" : null };
        (await Should.ThrowAsync<InvalidOperationException>(() => SqlScriptRestore.RunAsync(session, "SELECT 1;\nbad;\nSELECT 2;", PostgresDialect.Instance, Options(single: true), cancellationToken: Ct)))
            .Message.ShouldBe("Line 2: boom");
        session.Executed.Select(e => e.Sql).ShouldBe(["BEGIN", "SELECT 1", "bad", "ROLLBACK"]);

        var ok = new RecordingSession();
        await SqlScriptRestore.RunAsync(ok, "SELECT 1;", PostgresDialect.Instance, Options(single: true), cancellationToken: Ct);
        ok.Executed.Select(e => e.Sql).ShouldBe(["BEGIN", "SELECT 1", "COMMIT"]);

        // T-SQL scripts run in GO batches inside BEGIN TRANSACTION.
        var tsql = new RecordingSession();
        await SqlScriptRestore.RunAsync(tsql, "SELECT 1;\nSELECT 2\nGO\nSELECT 3\nGO\n", Dude.Sdk.Dialects.TSqlDialect.Instance, Options(single: true), cancellationToken: Ct);
        tsql.Executed.Select(e => e.Sql).ShouldBe(["BEGIN TRANSACTION", "SELECT 1;\nSELECT 2", "SELECT 3", "COMMIT"]);

        var stop = new RecordingSession { Fail = (_, _) => "no" };
        await Should.ThrowAsync<InvalidOperationException>(() => SqlScriptRestore.RunAsync(stop, "x;y;", PostgresDialect.Instance, Options(), cancellationToken: Ct));
        stop.Executed.Count.ShouldBe(1);
    }

    [Fact]
    [Feature("IOEX-0030")]
    public async Task A_cancelled_statement_ends_the_run_even_when_errors_do_not()
    {
        using var cancel = new CancellationTokenSource();
        var session = new RecordingSession
        {
            Fail = (_, _) =>
            {
                cancel.Cancel(); // the server reports the cancelled statement as its error
                return "canceling statement due to user request";
            },
        };
        await Should.ThrowAsync<OperationCanceledException>(() => SqlScriptRestore.RunAsync(session, "SELECT pg_sleep(60);\nSELECT 2;", PostgresDialect.Instance, Options(stop: false), cancellationToken: cancel.Token));
        session.Executed.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Refuses_copy_from_stdin_and_checks_arguments()
    {
        (await Should.ThrowAsync<NotSupportedException>(() => SqlScriptRestore.RunAsync(new RecordingSession(), "COPY a (id) FROM stdin;\n1\n\\.\n", PostgresDialect.Instance, Options(), cancellationToken: Ct)))
            .Message.ShouldContain("psql");
        await Should.ThrowAsync<ArgumentNullException>(() => SqlScriptRestore.RunAsync(null!, "x", PostgresDialect.Instance, Options(), cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => SqlScriptRestore.RunAsync(new RecordingSession(), null!, PostgresDialect.Instance, Options(), cancellationToken: Ct));
        await Should.ThrowAsync<ArgumentNullException>(() => SqlScriptRestore.RunAsync(new RecordingSession(), "x", PostgresDialect.Instance, null!, cancellationToken: Ct));
    }

    private sealed class SyncProgress(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }
}
