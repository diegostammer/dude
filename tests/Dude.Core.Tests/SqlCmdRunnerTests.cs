using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Scripts;

namespace Dude.Core.Tests;

/// <summary>Transact-SQL scripts: GO batches with repeat counts and sqlcmd commands.</summary>
public class SqlCmdRunnerTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<ScriptEvent>> Run(ScriptRunner runner, string script, ScriptedHost? host = null, RunOptions? options = null, IScriptHost? connecting = null)
    {
        var events = new List<ScriptEvent>();
        await foreach (var e in runner.RunAsync(script, options ?? new RunOptions(), connecting ?? host ?? new ScriptedHost(), Ct))
        {
            events.Add(e);
        }

        return events;
    }

    private static List<string> Messages(List<ScriptEvent> events) => [.. events.OfType<ScriptMessage>().Select(m => m.Text)];

    [Fact]
    [Feature("EXEC-0160", "EDIT-0226")]
    public async Task Runs_each_batch_as_often_as_go_says()
    {
        var session = new FakeSession();
        File.WriteAllText(_dir.Combine("part.sql"), "PRINT 'part'\nGO 2\n");
        var events = await Run(new ScriptRunner(session, TSqlDialect.Instance), "INSERT INTO t DEFAULT VALUES\nGO 3\nSELECT COUNT(*) FROM t\nGO\n:r part.sql", options: new RunOptions { BaseDirectory = _dir.Path });
        session.Executed.Select(e => e.Sql).ShouldBe(["INSERT INTO t DEFAULT VALUES", "INSERT INTO t DEFAULT VALUES", "INSERT INTO t DEFAULT VALUES", "SELECT COUNT(*) FROM t", "PRINT 'part'", "PRINT 'part'"]);
        events.OfType<ScriptFinished>().Single().Executed.ShouldBe(6);
        Messages(events).ShouldBe([$"Including {Path.Combine(_dir.Path, "part.sql")} (2 statements)."]);
    }

    [Fact]
    [Feature("EDIT-0220", "EDIT-0222")]
    public async Task Runs_sqlcmd_commands()
    {
        var session = new FakeSession();
        var runner = new ScriptRunner(session, TSqlDialect.Instance);
        File.WriteAllText(_dir.Combine("part.sql"), "SELECT '$(Who)'\nGO");
        var events = await Run(runner, """
            :setvar Table orders
            :setvar Who "Ann Lee"
            :setvar Gone x
            :setvar Gone
            :listvar
            SELECT * FROM $(Table)
            GO
            :r "part.sql"
            :r nope.sql
            SELECT 'after'
            """, options: new RunOptions { BaseDirectory = _dir.Path, OnError = ErrorPolicy.Continue });
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT * FROM orders", "SELECT 'Ann Lee'", "SELECT 'after'"]);
        Messages(events).ShouldBe(["Table = \"orders\"\nWho = \"Ann Lee\"", $"Including {Path.Combine(_dir.Path, "part.sql")} (1 statements).", $":r: {Path.Combine(_dir.Path, "nope.sql")} not found."]);
        runner.Variables["Gone"].ShouldBeNull();

        var noName = await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":setvar\nSELECT 1");
        Messages(noName).ShouldBe([":setvar: no variable name given."]);
        noName.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        var ignored = await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":setvar\nSELECT 1", options: new RunOptions { OnError = ErrorPolicy.Continue });
        ignored.OfType<ScriptFinished>().Single().Executed.ShouldBe(1);

        // With sqlcmd mode off the runner leaves the lines to the server.
        var plain = new FakeSession();
        var off = new ScriptRunner(plain, TSqlDialect.Instance) { Dialect = TSqlDialect.Instance.WithSqlCmdMode(false) };
        off.Dialect.SqlCmdCommands.ShouldBeFalse();
        await Run(off, "SELECT '$(Who)'");
        plain.Executed.Select(e => e.Sql).ShouldBe(["SELECT '$(Who)'"]);
    }

    [Fact]
    [Feature("EDIT-0225")]
    public async Task On_error_switches_between_stopping_and_going_on()
    {
        var session = new FakeSession { Respond = sql => sql.Contains("bad", StringComparison.Ordinal) ? FakeSession.Fails("Invalid object name 'bad'.") : FakeSession.Ok(1) };
        var events = await Run(new ScriptRunner(session, TSqlDialect.Instance), ":on error ignore\nSELECT * FROM bad\nGO\nSELECT 2\nGO\n:on error exit\nSELECT * FROM bad\nGO\nSELECT 3\nGO\n:on error whatever");
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT * FROM bad", "SELECT 2", "SELECT * FROM bad"]);
        Messages(events).ShouldBe(["On error: ignore.", "On error: exit."]);
        events.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        var unchanged = await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":on error sometimes", options: new RunOptions { OnError = ErrorPolicy.Continue });
        Messages(unchanged).ShouldBe(["On error: ignore."]);
    }

    [Fact]
    [Feature("EDIT-0224")]
    public async Task Out_and_error_send_results_and_errors_to_files()
    {
        var session = new FakeSession { Respond = sql => sql.Contains("bad", StringComparison.Ordinal) ? FakeSession.Fails("Invalid object name 'bad'.") : sql.Contains("NULL", StringComparison.Ordinal) ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "x", TypeName = "int" }, new ColumnInfo { Ordinal = 1, Name = "y", TypeName = "int" }]), new RowsChunk(0, [[1.5m, null], [2, DBNull.Value]]), new ResultSetCompleted(0, 2, false), new RequestCompleted(TimeSpan.Zero, null, false)] : FakeSession.Ok(1) };
        var events = await Run(new ScriptRunner(session, TSqlDialect.Instance), """
            :out results.txt
            :error errors.txt
            SELECT 1.5, NULL
            GO
            SELECT * FROM bad
            GO
            :out stdout
            :error STDERR
            SELECT 1
            GO
            SELECT * FROM bad
            GO
            :out
            """, options: new RunOptions { BaseDirectory = _dir.Path, OnError = ErrorPolicy.Continue });
        var results = _dir.Combine("results.txt");
        var errors = _dir.Combine("errors.txt");
        Messages(events).ShouldBe([$"Results: written to {results}.", $"Errors: also written to {errors}.", $"2 rows written to {results}.", "Results: shown here.", "Errors: shown here.", "Results: shown here."]);
        File.ReadAllText(results).ShouldBe($"x\ty{Environment.NewLine}1.5\tNULL{Environment.NewLine}2\tNULL{Environment.NewLine}{Environment.NewLine}");
        File.ReadAllText(errors).ShouldBe($"Invalid object name 'bad'.{Environment.NewLine}");
        events.OfType<StatementOutput>().Count(o => o.Event is RowsChunk).ShouldBe(1, "after :out stdout the rows show again");
    }

    [Fact]
    [Feature("EDIT-0223")]
    public async Task Shell_commands_run_once_confirmed()
    {
        var host = new ScriptedHost();
        var events = await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), "!! echo hello\n!! echo oops >&2; exit 3\n:!! echo also", host);
        Messages(events).ShouldBe(["hello", "oops\n(exit code 3)", "also"]);
        host.Confirmations.Select(c => c.Reason).ShouldBe(["The script runs the operating system command: echo hello", "The script runs the operating system command: echo oops >&2; exit 3", "The script runs the operating system command: echo also"]);
        Messages(await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), "!! exit 4")).ShouldBe(["(exit code 4)"]);
        Messages(await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), "!! echo no", new ScriptedHost { Confirm = false })).ShouldBe(["Not run: the confirmation was declined."]);
    }

    /// <summary>A host that opens ":connect" sessions from a table of servers.</summary>
    private sealed class ConnectingHost(Dictionary<string, FakeSession> servers) : IScriptHost
    {
        public List<string> Asked { get; } = [];

        public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyDictionary<string, object?>?> AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, object?>?>(null);

        public Task<ErrorDecision> DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken) => Task.FromResult(ErrorDecision.Stop);

        public Task<bool> PauseAsync(string message, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<string?> AcceptAsync(string name, string prompt, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<IDbSession?> ConnectAsync(string arguments, CancellationToken cancellationToken)
        {
            Asked.Add(arguments);
            return Task.FromResult<IDbSession?>(servers.GetValueOrDefault(arguments.Split(' ')[0]));
        }
    }

    [Fact]
    [Feature("EDIT-0221")]
    public async Task Connect_runs_the_batches_after_it_on_the_server_it_names()
    {
        var (home, east, west) = (new FakeSession(), new FakeSession(), new FakeSession());
        var host = new ConnectingHost(new() { ["east"] = east, ["west"] = west });
        var runner = new ScriptRunner(home, TSqlDialect.Instance);
        var events = await Run(runner, "SELECT 1\nGO\n:setvar There west\n:connect east -U sa\nSELECT 2\nGO\n:connect $(There)\nSELECT 3\nGO\n:connect nowhere\nSELECT 4", options: null, host: null, connecting: host);
        string.Join('|', home.Executed.Select(e => e.Sql)).ShouldBe("SELECT 1");
        string.Join('|', east.Executed.Select(e => e.Sql)).ShouldBe("SELECT 2");
        string.Join('|', west.Executed.Select(e => e.Sql)).ShouldBe("SELECT 3");
        host.Asked.ShouldBe(["east -U sa", "west", "nowhere"]);
        Messages(events).ShouldBe(["Connected to east: the batches after :connect run there.", "Connected to west: the batches after :connect run there.",
            ":connect nowhere: the script stops here; open a console on that server to run the rest."]);

        // The next run starts on the runner's own session again.
        await Run(runner, "SELECT 5", connecting: host);
        home.Executed.Select(e => e.Sql).ShouldBe(["SELECT 1", "SELECT 5"]);
    }

    [Fact]
    public async Task Connect_without_a_host_that_connects_exit_and_quit_stop_the_script()
    {
        var session = new FakeSession();
        var events = await Run(new ScriptRunner(session, TSqlDialect.Instance), "SELECT 1\nGO\n:connect other -U sa\nSELECT 2");
        Messages(events).ShouldBe([":connect other -U sa: the script stops here; open a console on that server to run the rest."]);
        session.Executed.Count.ShouldBe(1);
        Messages(await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":quit\nSELECT 1")).ShouldBe(["Stopped at :quit."]);
        Messages(await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":EXIT\nSELECT 1")).ShouldBe(["Stopped at :exit."]);
        var colon = new RunOptions { Split = new Dude.Sql.Scripts.SplitOptions { ClientCommandPrefix = ":" } };
        Messages(await Run(new ScriptRunner(new FakeSession(), new SqlDialect { Name = "x" }), ":quit", options: colon)).ShouldBe(["Unknown client command :quit; skipped."]);
        Messages(await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), ":reset")).ShouldBe(["Unknown client command :reset; skipped."]);
    }

    [Fact]
    public async Task Explains_server_and_database_dangers()
    {
        var host = new ScriptedHost { Confirm = false };
        await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), "ALTER DATABASE shop SET OFFLINE\nGO\nSHUTDOWN\nGO\nKILL 53\nGO\nDROP TABLE t\nGO\nALTER TABLE t DROP COLUMN a\nGO\nTRUNCATE TABLE t\nGO\nDELETE t\nGO\nDELETE t WHERE 1 = 1", host, new RunOptions { OnError = ErrorPolicy.Continue, SafeMode = SafeModeLevel.ConfirmDestructive });
        host.Confirmations.Select(c => c.Reason).ShouldBe([
            "ALTER DATABASE changes the whole database shop.", "SHUTDOWN stops the server.", "KILL ends session 53 and rolls its work back.", "DROP removes the object and its data.",
            "ALTER … DROP removes part of the object and its data.", "TRUNCATE removes every row of t.", "DELETE without WHERE changes every row of t.", "The WHERE clause is always true: DELETE changes every row of t."]);
        host.Confirmations.Select(c => c.Info.Dangers[0]).ShouldBe([Danger.AlterDatabase, Danger.Shutdown, Danger.Kill, Danger.Drop, Danger.AlterDrop, Danger.Truncate, Danger.NoWhere, Danger.AlwaysTrueWhere]);
        var asked = new ScriptedHost();
        await Run(new ScriptRunner(new FakeSession(), TSqlDialect.Instance), "SET NOCOUNT ON\nIF 1 = 1 PRINT 'x'\nGO\nUSE shop", asked, new RunOptions { SafeMode = SafeModeLevel.ConfirmChanges });
        asked.Confirmations.ShouldBeEmpty("control of flow, PRINT and USE change nothing");
    }

    [Fact]
    public void Sql_server_drivers_get_the_transact_sql_dialect()
    {
        var drivers = new Dude.Core.Connections.DriverRegistry().Register(new SqlServerDriver());
        drivers.DialectOf("sqlserver").ShouldBeSameAs(TSqlDialect.Instance);
        Should.Throw<Dude.Core.Connections.ConnectionException>(() => drivers.DialectOf("nope"));
    }

    private sealed class SqlServerDriver : Dude.Sdk.Drivers.IDriver
    {
        public Dude.Sdk.Drivers.DriverInfo Info { get; } = new() { Id = "sqlserver", Name = "SQL Server" };

        public SqlDialect Dialect { get; } = new() { Name = "plain" };

        public Dude.Sdk.Connections.ConnectionSettings ParseUrl(string url) => throw new NotSupportedException();

        public string BuildUrl(Dude.Sdk.Connections.ConnectionSettings settings) => throw new NotSupportedException();

        public Task<IDbSession> OpenAsync(Dude.Sdk.Connections.ConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
