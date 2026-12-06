using System.Runtime.CompilerServices;
using Dude.Core.Connections;
using Dude.Core.Execution;
using Dude.Core.History;
using Dude.Sdk.Dialects;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Scripts;

namespace Dude.Core.Tests;

/// <summary>A session that answers each statement from a script and records what it was asked.</summary>
internal sealed class FakeSession : IDbSession
{
    public List<(string Sql, ExecutionOptions Options)> Executed { get; } = [];

    public Func<string, IEnumerable<ExecutionEvent>> Respond { get; set; } = sql => Ok(1);

    public int Commits { get; private set; }

    public int Rollbacks { get; private set; }

    public ServerProfile Server { get; } = new() { Product = "Fake", Version = new Version(1, 0) };

    public string SessionId => "1";

    public bool IsOpen => true;

    public string? CurrentDatabase => "shop";

    public string? CurrentSchema => "public";

    public TransactionMode TransactionMode { get; set; }

    public TransactionStatus TransactionStatus { get; set; }

    public event EventHandler<ServerMessage>? MessageReceived;

    public static IEnumerable<ExecutionEvent> Ok(int rows) =>
    [
        new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "x", TypeName = "int" }]),
        new RowsChunk(0, [.. Enumerable.Range(0, rows).Select(i => new object?[] { i })]),
        new ResultSetCompleted(0, rows, false),
        new RequestCompleted(TimeSpan.FromMilliseconds(1), null, false),
    ];

    public static IEnumerable<ExecutionEvent> Changed(long count) => [new RowsAffected(count, $"UPDATE {count}"), new RequestCompleted(TimeSpan.Zero, null, false)];

    public static IEnumerable<ExecutionEvent> Fails(string text) => [new RequestCompleted(TimeSpan.Zero, new ServerMessage(MessageSeverity.Error, text) { Code = "42P01" }, false)];

    public static IEnumerable<ExecutionEvent> Cancelled() => [new RequestCompleted(TimeSpan.Zero, new ServerMessage(MessageSeverity.Error, "Cancelled.") { Code = "57014" }, true)];

    public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Executed.Add((sql, options ?? new ExecutionOptions()));
        foreach (var e in Respond(sql))
        {
            await Task.Yield();
            yield return e;
        }
    }

    public Task CancelAsync() => Task.CompletedTask;

    public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken cancellationToken = default)
    {
        Commits++;
        TransactionStatus = TransactionStatus.Idle;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken = default)
    {
        Rollbacks++;
        TransactionStatus = TransactionStatus.Idle;
        return Task.CompletedTask;
    }

    public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        MessageReceived?.Invoke(this, new ServerMessage(MessageSeverity.Info, "bye"));
        return ValueTask.CompletedTask;
    }
}

/// <summary>Answers script questions from fields, recording what was asked.</summary>
internal sealed class ScriptedHost : IScriptHost
{
    public List<ConfirmationRequest> Confirmations { get; } = [];

    public bool Confirm { get; set; } = true;

    public IReadOnlyDictionary<string, object?>? ParameterValues { get; set; } = new Dictionary<string, object?>();

    public Queue<ErrorDecision> Decisions { get; } = new();

    public bool ContinueAfterPause { get; set; } = true;

    public string? Accepted { get; set; } = "typed";

    public List<string> Asked { get; } = [];

    public Task<bool> ConfirmAsync(ConfirmationRequest request, CancellationToken cancellationToken)
    {
        Confirmations.Add(request);
        return Task.FromResult(Confirm);
    }

    public Task<IReadOnlyDictionary<string, object?>?> AskParametersAsync(ScriptStatement statement, IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        Asked.AddRange(names);
        return Task.FromResult(ParameterValues);
    }

    public Task<ErrorDecision> DecideOnErrorAsync(ScriptStatement statement, ServerMessage error, CancellationToken cancellationToken) => Task.FromResult(Decisions.Dequeue());

    public Task<bool> PauseAsync(string message, CancellationToken cancellationToken) => Task.FromResult(ContinueAfterPause);

    public Task<string?> AcceptAsync(string name, string prompt, CancellationToken cancellationToken)
    {
        Asked.Add($"{name}:{prompt}");
        return Task.FromResult(Accepted);
    }
}

public class QueryHistoryTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    [Feature("EXEC-0093", "EXEC-0094", "EDIT-0069", "EXEC-0047")]
    public void Records_and_searches_every_statement()
    {
        using var history = new QueryHistory(_dir.Combine("history.db"));
        var added = new List<HistoryEntry>();
        history.Added += (_, e) => added.Add(e);
        var shop = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        history.Add(new HistoryEntry { At = t0, DataSourceId = shop, DataSourceName = "shop", Database = "shop", Schema = "public", Sql = "SELECT * FROM orders", Duration = TimeSpan.FromMilliseconds(12), Rows = 5, Origin = "console" });
        history.Add(new HistoryEntry { At = t0.AddHours(1), DataSourceId = shop, Database = "shop", Schema = "sales", Sql = "DELETE FROM carts", Status = RunStatus.Failed, Error = "permission denied" });
        history.Add(new HistoryEntry { At = t0.AddHours(2), Sql = "SELECT 1" });
        added.Count.ShouldBe(3);
        added[0].Id.ShouldBeGreaterThan(0);

        history.Search().Select(e => e.Sql).ShouldBe(["SELECT 1", "DELETE FROM carts", "SELECT * FROM orders"]);
        history.Search(new HistoryQuery { Text = "ORDERS" }).Single().Rows.ShouldBe(5);
        history.Search(new HistoryQuery { DataSourceId = shop }).Count.ShouldBe(2);
        history.Search(new HistoryQuery { Schema = "sales" }).Single().Error.ShouldBe("permission denied");
        history.Search(new HistoryQuery { Database = "shop", Status = RunStatus.Succeeded }).Single().Sql.ShouldBe("SELECT * FROM orders");
        history.Search(new HistoryQuery { From = t0.AddMinutes(30), To = t0.AddMinutes(90) }).Single().Sql.ShouldBe("DELETE FROM carts");
        history.Search(new HistoryQuery { Limit = 1 }).Count.ShouldBe(1);
        var first = history.Search(new HistoryQuery { Text = "orders" }).Single();
        first.Duration.ShouldBe(TimeSpan.FromMilliseconds(12));
        first.At.ShouldBe(t0);
        first.Origin.ShouldBe("console");
        first.DataSourceName.ShouldBe("shop");
        history.Search(new HistoryQuery { Text = "SELECT 1" }).Single().DataSourceId.ShouldBeNull();

        history.Clear(t0.AddMinutes(30)).ShouldBe(1);
        history.Search().Count.ShouldBe(2);
        history.Clear().ShouldBe(2);
        history.Search().ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => history.Add(null!));
        Should.Throw<ArgumentException>(() => new QueryHistory(""));
    }

    [Fact]
    [Feature("EXEC-0132")]
    public void Statements_longer_than_the_limit_are_not_kept()
    {
        using var history = new QueryHistory(_dir.Combine("limited.db")) { MaxStatementLength = () => 8 };
        var added = new List<HistoryEntry>();
        history.Added += (_, e) => added.Add(e);
        history.Add(new HistoryEntry { Sql = "SELECT 1" }).Id.ShouldBeGreaterThan(0);
        history.Add(new HistoryEntry { Sql = "SELECT 10" }).Id.ShouldBe(0);
        history.Search().Select(e => e.Sql).ShouldBe(["SELECT 1"]);
        added.Count.ShouldBe(1);
    }

    [Fact]
    [Feature("EXEC-0004", "EXEC-0006")]
    public void The_history_keeps_the_newest_entries_up_to_its_size_and_lists_one_consoles_own()
    {
        var keep = 3;
        using var history = new QueryHistory(_dir.Combine("capped.db")) { MaxEntries = () => keep };
        var first = history.Add(new HistoryEntry { Sql = "SELECT 1", Origin = "console:a" });
        foreach (var n in new[] { 2, 3, 4 })
        {
            history.Add(new HistoryEntry { Sql = $"SELECT {n}", Origin = n % 2 == 0 ? "console:b" : "console:a" });
        }

        history.Search().Select(e => e.Sql).ShouldBe(["SELECT 4", "SELECT 3", "SELECT 2"]);
        history.Search(new HistoryQuery { Origin = "console:b" }).Select(e => e.Sql).ShouldBe(["SELECT 4", "SELECT 2"]);
        history.Delete(first.Id).ShouldBeFalse("the cap took it already");
        history.Delete(history.Search()[0].Id).ShouldBeTrue();
        keep = 0;
        history.Add(new HistoryEntry { Sql = "SELECT 5" });
        history.Search().Count.ShouldBe(3);
    }

    [Fact]
    [Feature("ADMN-0034", "ADMN-0035", "ADMN-0147")]
    public void Keeps_a_tamper_evident_audit_log()
    {
        using var history = new QueryHistory(_dir.Combine("audit.db"));
        var a = history.Audit("ann", "connect", "orders", "from 10.0.0.1", new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));
        a.At.Hour.ShouldBe(8);
        var b = history.Audit("ann", "execute", "orders", "DELETE FROM carts WHERE id = 1");
        history.Audit("bob", "export");
        a.PreviousHash.ShouldBe(new string('0', 64));
        b.PreviousHash.ShouldBe(a.Hash);
        history.AuditLog().Select(e => e.Action).ShouldBe(["connect", "execute", "export"]);
        history.VerifyAuditLog().ShouldBeNull();
        history.Clear();
        history.VerifyAuditLog().ShouldBeNull("clearing the history leaves the audit log alone");

        history.Execute($"UPDATE audit SET details = 'DELETE FROM carts' WHERE id = {b.Id}");
        history.VerifyAuditLog().ShouldBe(b.Id);

        using var second = new QueryHistory(_dir.Combine("audit2.db"));
        var x = second.Audit("ann", "one");
        var y = second.Audit("ann", "two");
        second.Audit("ann", "three");
        second.Execute($"DELETE FROM audit WHERE id = {y.Id}");
        second.VerifyAuditLog().ShouldBe(y.Id + 1, "removing an entry breaks the next one's link");
        _ = x;
        Should.Throw<ArgumentException>(() => second.Audit("", "x"));
        Should.Throw<ArgumentException>(() => second.Audit("x", ""));
        Should.Throw<ArgumentNullException>(() => AuditEntry.ComputeHash(null!));
    }
}

public class ScriptRunnerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private static readonly SqlDialect Dialect = new() { Name = "test", IdentifierCase = IdentifierCase.Lower, Keywords = SqlDialect.Words("select from where delete update insert into set drop table truncate alter create with values") };

    public void Dispose() => _dir.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<ScriptEvent>> Run(ScriptRunner runner, string script, ScriptedHost host, RunOptions? options = null)
    {
        var events = new List<ScriptEvent>();
        await foreach (var e in runner.RunAsync(script, options ?? new RunOptions(), host, Ct))
        {
            events.Add(e);
        }

        return events;
    }

    [Fact]
    [Feature("EXEC-0118", "EXEC-0114", "EXEC-0116")]
    public async Task Runs_each_statement_and_records_history()
    {
        var session = new FakeSession();
        using var history = new QueryHistory(_dir.Combine("h.db"));
        var source = new DataSource { Name = "shop" };
        var runner = new ScriptRunner(session, Dialect, history: history, source: source);
        var events = await Run(runner, "SELECT 1; SELECT 2;", new ScriptedHost());
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT 1", "SELECT 2"]);
        events.OfType<StatementStarted>().Select(e => e.Index).ShouldBe([0, 1]);
        events.OfType<StatementOutput>().Count().ShouldBe(8);
        events.OfType<StatementFinished>().ShouldAllBe(f => f.Status == RunStatus.Succeeded && f.Rows == 1);
        var finished = events.OfType<ScriptFinished>().Single();
        (finished.Executed, finished.Failed, finished.Blocked, finished.Stopped).ShouldBe((2, 0, 0, false));
        var recorded = history.Search();
        recorded.Count.ShouldBe(2);
        recorded[0].DataSourceName.ShouldBe("shop");
        recorded[0].Schema.ShouldBe("public");
        recorded[0].Origin.ShouldBe("console");
        new ScriptRunner(session, Dialect).Variables.All.ShouldBeEmpty();
        using var anonymous = new QueryHistory(_dir.Combine("anonymous.db"));
        await Run(new ScriptRunner(session, Dialect, history: anonymous), "SELECT 3;", new ScriptedHost());
        anonymous.Search().Single().DataSourceId.ShouldBeNull();
        await Should.ThrowAsync<ArgumentNullException>(async () => await Run(runner, null!, new ScriptedHost()));
        await Should.ThrowAsync<ArgumentNullException>(async () => await Run(runner, "x", null!));
        await Should.ThrowAsync<ArgumentNullException>(async () =>
        {
            await foreach (var _ in runner.RunAsync("x", null!, new ScriptedHost(), Ct))
            {
            }
        });
    }

    [Fact]
    [Feature("EXEC-0081", "EXEC-0082", "EXEC-0089")]
    public async Task Handles_client_commands_and_variables()
    {
        var session = new FakeSession();
        var runner = new ScriptRunner(session, Dialect);
        File.WriteAllText(_dir.Combine("part.sql"), "SELECT 'included';");
        var host = new ScriptedHost();
        var events = await Run(runner, """
            @set limit = 3
            \set who ann
            @echo limit is ${limit}
            SELECT * FROM t LIMIT ${limit};
            @include part.sql
            @pause check the plan
            @accept region 'Which region?'
            SELECT '${region}', '${who}';
            @nonsense
            @include missing.sql
            SELECT 'after';
            """, host, new RunOptions { BaseDirectory = _dir.Path, OnError = ErrorPolicy.Continue });
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT * FROM t LIMIT 3", "SELECT 'included'", "SELECT 'typed', 'ann'", "SELECT 'after'"]);
        events.OfType<ScriptMessage>().Select(m => m.Text).ShouldBe(
        [
            "limit is 3",
            $"Including {Path.Combine(_dir.Path, "part.sql")} (1 statements).",
            "Unknown client command @nonsense; skipped.",
            $"@include: {Path.Combine(_dir.Path, "missing.sql")} not found.",
        ]);
        host.Asked.ShouldBe(["region:Which region?"]);
        runner.Variables["who"].ShouldBe("ann");

        var stopping = await Run(new ScriptRunner(new FakeSession(), Dialect), "@include nope.sql\nSELECT 1;", new ScriptedHost(), new RunOptions { BaseDirectory = _dir.Path });
        stopping.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        (await Run(new ScriptRunner(new FakeSession(), Dialect), "@pause\nSELECT 1;", new ScriptedHost { ContinueAfterPause = false })).OfType<ScriptFinished>().Single().Executed.ShouldBe(0);
        var declined = await Run(new ScriptRunner(new FakeSession(), Dialect), "@accept x\nSELECT 1;", new ScriptedHost { Accepted = null });
        declined.OfType<ScriptMessage>().Single().Text.ShouldBe("Cancelled at @accept.");
        var noPromptText = new ScriptedHost();
        await Run(new ScriptRunner(new FakeSession(), Dialect), "@accept y", noPromptText);
        noPromptText.Asked.ShouldBe(["y:y"]);
        await Run(new ScriptRunner(new FakeSession(), Dialect), "@include part.sql", new ScriptedHost(), new RunOptions());
    }

    [Fact]
    [Feature("EXEC-0081", "EXEC-0089")]
    public async Task Odd_statements_and_a_reader_that_stops_early()
    {
        // A variable without a value ("\set name" or "@set = 1") says how to write it, and stops the script unless errors continue.
        var runner = new ScriptRunner(new FakeSession(), Dialect);
        var alone = await Run(runner, "\\set alone\nSELECT 1;", new ScriptedHost());
        alone.OfType<ScriptMessage>().Single().Text.ShouldBe("set: a variable needs a name and a value, as \"@set name = value\" or \"\\set name value\"; got \"alone\".");
        alone.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        runner.Variables["alone"].ShouldBeNull();
        var unnamed = await Run(new ScriptRunner(new FakeSession(), Dialect), "@set = 1\nSELECT 1;", new ScriptedHost(), new RunOptions { OnError = ErrorPolicy.Continue });
        unnamed.OfType<ScriptMessage>().Single().Text.ShouldEndWith("got \"= 1\".");
        unnamed.OfType<ScriptFinished>().Single().Executed.ShouldBe(1);

        // Production protection lets a statement of nothing through: it has no verb to protect.
        var session = new FakeSession();
        var protect = await Run(new ScriptRunner(session, Dialect), "(;", new ScriptedHost(), new RunOptions { SafeMode = SafeModeLevel.ProtectData });
        session.Executed.Select(e => e.Sql).ShouldBe(["("]);
        protect.OfType<ScriptFinished>().Single().Blocked.ShouldBe(0);

        // A reader that stops after the first event ends the run there.
        var stopped = new FakeSession();
        await foreach (var e in new ScriptRunner(stopped, Dialect).RunAsync("SELECT 1; SELECT 2;", new RunOptions(), new ScriptedHost(), Ct))
        {
            e.ShouldNotBeNull();
            break;
        }

        stopped.Executed.Count.ShouldBeLessThan(2);

        // A token given to the run and another to its enumeration: either one can cancel it.
        using var other = new CancellationTokenSource();
        var both = new List<ScriptEvent>();
        await foreach (var e in new ScriptRunner(new FakeSession(), Dialect).RunAsync("SELECT 1;", new RunOptions(), new ScriptedHost(), Ct).WithCancellation(other.Token))
        {
            both.Add(e);
        }

        both.OfType<ScriptFinished>().Single().Executed.ShouldBe(1);
    }

    /// <summary>Client commands of the tools: run with expanded arguments, and an active export takes the next results.</summary>
    private sealed class FakeCommands : IClientCommands
    {
        public List<string> Ran { get; } = [];

        public List<object?[]> Captured { get; } = [];

        public bool Exporting { get; set; }

        public bool Fail { get; set; }

        public bool Handles(string command) => command is "export" or "copy";

        public Task<ClientCommandResult> RunAsync(string command, string arguments, ClientCommandContext context, CancellationToken cancellationToken)
        {
            Ran.Add($"{command} {arguments} {context.Dialect.Name} {context.Source?.Name}");
            Exporting = command == "export";
            return Task.FromResult(new ClientCommandResult(Fail ? "failed" : null, Fail));
        }

        public IResultCapture? Capture(string sql) => Exporting ? new Sink(this) : null;

        private sealed class Sink(FakeCommands owner) : IResultCapture
        {
            public void Start(IReadOnlyList<ColumnInfo> columns) => owner.Ran.Add("start " + columns.Count);

            public void Add(IReadOnlyList<object?[]> rows) => owner.Captured.AddRange(rows);

            public Task<string> FinishAsync(CancellationToken cancellationToken) => Task.FromResult($"exported {owner.Captured.Count}");
        }
    }

    [Fact]
    [Feature("IOEX-0058")]
    public async Task Client_commands_of_the_tools_run_and_an_export_takes_the_results()
    {
        var commands = new FakeCommands();
        var session = new FakeSession { Respond = sql => sql.Contains("broken", StringComparison.Ordinal) ? [new ResultSetStarted(0, [new ColumnInfo { Ordinal = 0, Name = "x", TypeName = "int" }]), new RowsChunk(0, [[1]]), new RequestCompleted(TimeSpan.Zero, null, false)] : FakeSession.Ok(2) };
        var runner = new ScriptRunner(session, Dialect, source: new DataSource { Name = "Shop", DriverId = "postgresql" });
        runner.Variables["who"] = "ann";
        var events = await Run(runner, "@export to ${who}\nSELECT 1;\n@copy x\nSELECT 2;\n@unknown", new ScriptedHost(), new RunOptions { Commands = commands, Execution = new ExecutionOptions { MaxRows = 1 } });
        commands.Ran.ShouldBe(["export to ann test Shop", "start 1", "copy x test Shop"]);
        commands.Captured.Count.ShouldBe(2);
        session.Executed[0].Options.MaxRows.ShouldBe(0, "an export reads every row");
        session.Executed[1].Options.MaxRows.ShouldBe(1);
        events.OfType<ScriptMessage>().Select(m => m.Text).ShouldBe(["exported 2", "Unknown client command @unknown; skipped."]);
        events.OfType<StatementOutput>().Count(o => o.Event is ResultSetStarted).ShouldBe(1, "only the second query's rows show");

        // A result set that never completes is still finished; a failing command stops the script unless errors continue.
        commands.Exporting = true;
        var unfinished = await Run(new ScriptRunner(session, Dialect), "SELECT broken;", new ScriptedHost(), new RunOptions { Commands = commands });
        unfinished.OfType<ScriptMessage>().Single().Text.ShouldBe("exported 3");
        commands.Fail = true;
        (await Run(new ScriptRunner(session, Dialect), "@copy y\nSELECT 3;", new ScriptedHost(), new RunOptions { Commands = commands })).OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
        (await Run(new ScriptRunner(session, Dialect), "@copy y\nSELECT 3;", new ScriptedHost(), new RunOptions { Commands = commands, OnError = ErrorPolicy.Continue })).OfType<ScriptFinished>().Single().Stopped.ShouldBeFalse();
    }

    [Fact]
    [Feature("IOEX-0058")]
    public void Client_command_arguments_are_words_and_named_values()
    {
        var args = ClientCommandArguments.Parse("set Filename=\"/tmp/a b.csv\" Format=csv on 'two words' BatchSize=50 Bad=x Flag=yes =x a-b=1;");
        args.Words.ShouldBe(["set", "on", "two words", "=x", "a-b=1"]);
        args["filename"].ShouldBe("/tmp/a b.csv");
        args["missing"].ShouldBeNull();
        args.Number("BatchSize", 1).ShouldBe(50);
        args.Number("Bad", 7).ShouldBe(7);
        args.Number("missing", 3).ShouldBe(3);
        args.Flag("Flag").ShouldBeTrue();
        args.Flag("Format").ShouldBeFalse();
        args.Flag("missing", true).ShouldBeTrue();
        Should.Throw<ArgumentNullException>(() => ClientCommandArguments.Parse(null!));
    }

    [Fact]
    [Feature("EXEC-0007", "EXEC-0022", "EXEC-0121")]
    public async Task Prompts_for_parameters_and_binds_them()
    {
        var session = new FakeSession();
        var runner = new ScriptRunner(session, Dialect);
        var host = new ScriptedHost { ParameterValues = new Dictionary<string, object?> { ["id"] = 7, ["tags"] = new[] { "a", "b" } } };
        await Run(runner, "SELECT * FROM t WHERE id = :id AND tag IN :tags;", host);
        host.Asked.ShouldBe(["id", "tags"]);
        var (sql, options) = session.Executed.Single();
        sql.ShouldBe("SELECT * FROM t WHERE id = $1 AND tag IN ($2, $3)");
        options.Parameters.Select(p => p.Value).ShouldBe([7, "a", "b"]);
        runner.RememberedParameters["id"].ShouldBe(7);

        var cancelled = await Run(new ScriptRunner(new FakeSession(), Dialect), "SELECT :x; SELECT 2;", new ScriptedHost { ParameterValues = null });
        cancelled.OfType<ScriptMessage>().Single().Text.ShouldBe("Cancelled at the parameter prompt.");
        cancelled.OfType<ScriptFinished>().Single().Stopped.ShouldBeTrue();
    }

    [Fact]
    [Feature("ADMN-0145", "ADMN-0019", "ADMN-0151", "ADMN-0041", "EXEC-0021", "UIUX-0100")]
    public async Task Applies_safe_mode_levels()
    {
        async Task<(FakeSession Session, ScriptedHost Host, List<ScriptEvent> Events)> With(SafeModeLevel level, string script, bool confirm = true, bool warn = true, ErrorPolicy onError = ErrorPolicy.Continue)
        {
            var session = new FakeSession();
            var host = new ScriptedHost { Confirm = confirm };
            var events = await Run(new ScriptRunner(session, Dialect), script, host, new RunOptions { SafeMode = level, WarnUnsafeChanges = warn, OnError = onError });
            return (session, host, events);
        }

        var readOnly = await With(SafeModeLevel.ReadOnly, "SELECT 1; UPDATE t SET a = 1 WHERE id = 1; SET work_mem = '1MB'; VACUUM;");
        readOnly.Session.Executed.Select(e => e.Sql).ShouldBe(["SELECT 1", "SET work_mem = '1MB'"]);
        readOnly.Events.OfType<StatementFinished>().Count(f => f.Status == RunStatus.Blocked).ShouldBe(2);
        readOnly.Events.OfType<ScriptFinished>().Single().Blocked.ShouldBe(2);
        (await With(SafeModeLevel.ReadOnly, "DELETE FROM t WHERE id = 1; SELECT 1;", onError: ErrorPolicy.Stop)).Session.Executed.ShouldBeEmpty();

        var changes = await With(SafeModeLevel.ConfirmChanges, "SELECT 1; INSERT INTO t VALUES (1); DELETE FROM t;");
        changes.Host.Confirmations.Select(c => c.Reason).ShouldBe(["This statement changes data or structure.", "DELETE without WHERE changes every row of t."]);

        var protect = await With(SafeModeLevel.ProtectData, "SELECT 1; INSERT INTO t VALUES (1); UPDATE t SET a = 2 WHERE id = 1; DELETE FROM t WHERE id = 1; TRUNCATE t; MERGE INTO t USING s ON true WHEN MATCHED THEN DELETE; VACUUM;");
        protect.Session.Executed.Select(e => e.Sql).ShouldBe(["SELECT 1", "INSERT INTO t VALUES (1)", "VACUUM"]);
        protect.Host.Confirmations.Select(c => c.Reason).ShouldBe(["This statement changes data or structure.", "This statement changes data or structure."]);
        protect.Events.OfType<StatementFinished>().Where(f => f.Status == RunStatus.Blocked).Select(f => f.Error!.Text).ShouldBe(
        [
            "Production protection: UPDATE is not run on this connection.",
            "Production protection: DELETE is not run on this connection.",
            "Production protection: TRUNCATE is not run on this connection.",
            "Production protection: MERGE is not run on this connection.",
        ]);

        var destructive = await With(SafeModeLevel.ConfirmDestructive, "INSERT INTO t VALUES (1); DROP TABLE t; TRUNCATE t; ALTER TABLE t DROP COLUMN c; UPDATE t SET a = 1 WHERE true;", confirm: false);
        destructive.Session.Executed.Select(e => e.Sql).ShouldBe(["INSERT INTO t VALUES (1)"]);
        destructive.Host.Confirmations.Select(c => c.Reason).ShouldBe(
        [
            "DROP removes the object and its data.",
            "TRUNCATE removes every row of t.",
            "ALTER … DROP removes part of the object and its data.",
            "The WHERE clause is always true: UPDATE changes every row of t.",
        ]);
        destructive.Events.OfType<StatementFinished>().First(f => f.Status == RunStatus.Blocked).Error!.Text.ShouldContain("declined");

        var off = await With(SafeModeLevel.Off, "DELETE FROM t; DROP TABLE t;");
        off.Host.Confirmations.Single().Info.Dangers.ShouldBe([Danger.NoWhere]);
        (await With(SafeModeLevel.Off, "DELETE FROM t;", warn: false)).Host.Confirmations.ShouldBeEmpty();
    }

    [Fact]
    [Feature("EXEC-0084", "EXEC-0100")]
    public async Task Follows_the_error_policy()
    {
        var session = new FakeSession { Respond = sql => sql.Contains("bad", StringComparison.Ordinal) ? FakeSession.Fails("no table bad") : FakeSession.Ok(1) };
        var stop = await Run(new ScriptRunner(session, Dialect), "SELECT 1; SELECT * FROM bad; SELECT 3;", new ScriptedHost());
        session.Executed.Count.ShouldBe(2);
        stop.OfType<ScriptFinished>().Single().Failed.ShouldBe(1);
        stop.OfType<StatementFinished>().Last().Error!.Code.ShouldBe("42P01");

        session.Executed.Clear();
        await Run(new ScriptRunner(session, Dialect), "SELECT * FROM bad; SELECT 3;", new ScriptedHost(), new RunOptions { OnError = ErrorPolicy.Continue });
        session.Executed.Count.ShouldBe(2);

        session.Executed.Clear();
        var asking = new ScriptedHost();
        asking.Decisions.Enqueue(ErrorDecision.Retry);
        asking.Decisions.Enqueue(ErrorDecision.Continue);
        asking.Decisions.Enqueue(ErrorDecision.Stop);
        var asked = await Run(new ScriptRunner(session, Dialect), "SELECT * FROM bad; SELECT 2; SELECT * FROM bad; SELECT 4;", asking, new RunOptions { OnError = ErrorPolicy.Ask });
        session.Executed.Select(e => e.Sql).ShouldBe(["SELECT * FROM bad", "SELECT * FROM bad", "SELECT 2", "SELECT * FROM bad"]);
        var summary = asked.OfType<ScriptFinished>().Single();
        (summary.Executed, summary.Failed, summary.Stopped).ShouldBe((3, 2, true));

        var cancelled = new FakeSession { Respond = _ => FakeSession.Cancelled() };
        var events = await Run(new ScriptRunner(cancelled, Dialect), "SELECT 1; SELECT 2;", new ScriptedHost(), new RunOptions { OnError = ErrorPolicy.Continue });
        events.OfType<StatementFinished>().Single().Status.ShouldBe(RunStatus.Cancelled);
        cancelled.Executed.Count.ShouldBe(1);
    }

    [Fact]
    [Feature("EXEC-0083", "EXEC-0159")]
    public async Task Commits_per_statement_or_at_the_end()
    {
        var each = new FakeSession { TransactionStatus = TransactionStatus.Active, Respond = _ => FakeSession.Changed(1) };
        each.Respond = sql =>
        {
            each.TransactionStatus = TransactionStatus.Active;
            return FakeSession.Changed(1);
        };
        await Run(new ScriptRunner(each, Dialect), "UPDATE t SET a = 1 WHERE id = 1; UPDATE t SET a = 2 WHERE id = 2;", new ScriptedHost(), new RunOptions { CommitMode = ScriptCommitMode.CommitEachStatement });
        each.Commits.ShouldBe(2);

        var atEnd = new FakeSession();
        atEnd.Respond = _ =>
        {
            atEnd.TransactionStatus = TransactionStatus.Active;
            return FakeSession.Changed(2);
        };
        var committed = await Run(new ScriptRunner(atEnd, Dialect), "UPDATE t SET a = 1 WHERE id > 0;", new ScriptedHost(), new RunOptions { CommitMode = ScriptCommitMode.CommitAtEnd });
        atEnd.Commits.ShouldBe(1);
        committed.OfType<ScriptMessage>().Single().Text.ShouldBe("Committed.");

        var failing = new FakeSession();
        failing.Respond = sql =>
        {
            failing.TransactionStatus = TransactionStatus.Active;
            return sql.Contains("bad", StringComparison.Ordinal) ? FakeSession.Fails("x") : FakeSession.Changed(1);
        };
        var rolledBack = await Run(new ScriptRunner(failing, Dialect), "UPDATE t SET a = 1 WHERE id = 1; UPDATE bad SET a = 1 WHERE id = 1;", new ScriptedHost(), new RunOptions { CommitMode = ScriptCommitMode.CommitAtEnd });
        failing.Rollbacks.ShouldBe(1);
        rolledBack.OfType<ScriptMessage>().Single().Text.ShouldStartWith("Rolled back");

        var idle = new FakeSession();
        await Run(new ScriptRunner(idle, Dialect), "SELECT 1;", new ScriptedHost(), new RunOptions { CommitMode = ScriptCommitMode.CommitAtEnd });
        (idle.Commits, idle.Rollbacks).ShouldBe((0, 0));
        await Run(new ScriptRunner(idle, Dialect), "SELECT 1;", new ScriptedHost(), new RunOptions { CommitMode = ScriptCommitMode.CommitEachStatement });
        idle.Commits.ShouldBe(0);
        await idle.DisposeAsync();
    }

    [Fact]
    public async Task Stops_when_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in new ScriptRunner(new FakeSession(), Dialect).RunAsync("SELECT 1;", new RunOptions(), new ScriptedHost(), cancel.Token))
            {
            }
        });
    }
}
