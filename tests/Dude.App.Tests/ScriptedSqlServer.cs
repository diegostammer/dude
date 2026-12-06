using System.Runtime.CompilerServices;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Drivers;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server without a server, for what a real one cannot show (an older version, a platform, rows the catalog
/// never holds): each batch is answered by the first rule whose text it contains, as one result set; a batch no rule
/// knows gets no rows, and a rule may refuse it with a server error. Given another driver id and dialect it stands in for
/// that engine's server the same way.
/// </summary>
internal sealed class ScriptedSqlServerDriver(string id = "sqlserver", SqlDialect? dialect = null, string product = "Microsoft SQL Server", Version? version = null) : IDriver
{
    private readonly List<(string Contains, string[] Columns, object?[][] Rows, string? Error)> _rules = [];

    private readonly List<Session> _sessions = [];

    private readonly List<(string Contains, long Count)> _affected = [];

    private readonly List<string> _hangs = [];
    private readonly List<(string Contains, Task Gate)> _gates = [];

    private readonly List<string> _drops = [];

    private readonly List<(string Contains, string Text)> _messages = [];

    /// <summary>Called before each result-set event is handed over (to change what the reader does between events).</summary>
    public Action<ExecutionEvent>? Before { get; set; }

    private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What the sessions say about their transaction.</summary>
    public TransactionStatus Transaction { get; set; } = TransactionStatus.Idle;

    /// <summary>Opening a session fails (the server takes no new connections).</summary>
    public bool FailOpens { get; set; }

    /// <summary>How long opening a session takes.</summary>
    public TimeSpan OpenDelay { get; set; }

    private string Product => product;

    private Version Version => version ?? new Version(16, 0, 1000);

    /// <summary>The session refuses to change its isolation level or schema.</summary>
    public bool RefuseSettings { get; set; }

    /// <summary>Every batch sent, in order.</summary>
    public List<string> Executed { get; } = [];

    public DriverInfo Info { get; } = new() { Id = id, Name = $"{product} (scripted)", DefaultPort = 1433, UrlSchemes = [id] };

    public SqlDialect Dialect { get; } = dialect ?? new() { Name = "plain" };

    /// <summary>The server sends a message outside any request (a notice, a NOTIFY) to every open session.</summary>
    public void Notify(ServerMessage message)
    {
        foreach (var session in _sessions.ToList())
        {
            session.Raise(message);
        }
    }

    /// <summary>Batches containing <paramref name="contains"/> return these rows.</summary>
    public ScriptedSqlServerDriver Answer(string contains, string[] columns, params object?[][] rows)
    {
        _rules.Add((contains, columns, rows, null));
        return this;
    }

    /// <summary>From now on batches containing <paramref name="contains"/> return these rows, whatever was said before.</summary>
    public ScriptedSqlServerDriver Instead(string contains, string[] columns, params object?[][] rows)
    {
        _rules.Insert(0, (contains, columns, rows, null));
        return this;
    }

    /// <summary>Batches containing <paramref name="contains"/> fail with this server error.</summary>
    public ScriptedSqlServerDriver Refuse(string contains, string error)
    {
        _rules.Add((contains, [], [], error));
        return this;
    }

    /// <summary>Batches containing <paramref name="contains"/> change this many rows.</summary>
    public ScriptedSqlServerDriver Affects(string contains, long count)
    {
        _affected.Insert(0, (contains, count));
        return this;
    }

    /// <summary>Batches containing <paramref name="contains"/> send this informational message (a PRINT).</summary>
    public ScriptedSqlServerDriver Says(string contains, string text)
    {
        _messages.Add((contains, text));
        return this;
    }

    /// <summary>Batches containing <paramref name="contains"/> break the session: it fails them and is closed from then on.</summary>
    public ScriptedSqlServerDriver Drop(string contains)
    {
        _drops.Add(contains);
        return this;
    }

    /// <summary>The batches hanging now end (as if the server finished them).</summary>
    public void Release()
    {
        var release = _release;
        _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        release.SetResult();
    }

    /// <summary>Batches containing <paramref name="contains"/> run until they are cancelled or <see cref="Release"/>d; the session's Cancel does not stop them.</summary>
    public ScriptedSqlServerDriver Hang(string contains)
    {
        _hangs.Add(contains);
        return this;
    }

    /// <summary>Batches containing <paramref name="contains"/> run once <paramref name="gate"/> is done.</summary>
    public ScriptedSqlServerDriver Gate(string contains, Task gate)
    {
        _gates.Add((contains, gate));
        return this;
    }

    /// <summary>A data source on this driver, saved in the harness.</summary>
    public DataSource Source(Harness h, string database = "master") =>
        h.Services.DataSources.Save(new DataSource { Name = "Scripted", DriverId = id, Host = "127.0.0.1", Port = 1433, Database = database, User = "sa", PasswordSource = PasswordSource.None });

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

    public string BuildUrl(ConnectionSettings settings) => id + "://";

    public async Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        if (FailOpens)
        {
            throw new InvalidOperationException("The server refuses new connections.");
        }

        if (OpenDelay > TimeSpan.Zero)
        {
            await Task.Delay(OpenDelay, cancellationToken);
        }

        var session = new Session(this);
        _sessions.Add(session);
        return session;
    }

    /// <summary>Whether ending another session (KILL) succeeds.</summary>
    public bool Terminates { get; set; }

    private sealed class Session(ScriptedSqlServerDriver driver) : IDbSession, IServerMonitor
    {
        public Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerSession>>([]);

        public Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerLock>>([]);

        public Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ServerMetric>>([]);

        public Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default) => Task.FromResult(driver.Terminates);

        public ServerProfile Server { get; } = new() { Product = driver.Product, Version = driver.Version };

        public string SessionId => "51";

        public bool IsOpen { get; set; } = true;

        public string? CurrentDatabase => "master";

        public string? CurrentSchema => "dbo";

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => driver.Transaction;

        public event EventHandler<ServerMessage>? MessageReceived;

        public void Raise(ServerMessage message) => MessageReceived?.Invoke(this, message);

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            lock (driver.Executed)
            {
                driver.Executed.Add(sql);
            }

            await Task.Yield();
            if (driver._hangs.Any(h => sql.Contains(h, StringComparison.Ordinal)))
            {
                await driver._release.Task.WaitAsync(cancellationToken);
            }

            foreach (var (_, gate) in driver._gates.Where(g => sql.Contains(g.Contains, StringComparison.Ordinal)))
            {
                await gate;
            }

            if (driver._drops.Any(d => sql.Contains(d, StringComparison.Ordinal)))
            {
                IsOpen = false;
                yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), new ServerMessage(MessageSeverity.Error, "The connection was reset."), false);
                yield break;
            }

            var rule = driver._rules.FirstOrDefault(r => sql.Contains(r.Contains, StringComparison.Ordinal));
            if (rule.Error is { } error)
            {
                yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), new ServerMessage(MessageSeverity.Error, error), false);
                yield break;
            }

            foreach (var (_, text) in driver._messages.Where(m => sql.Contains(m.Contains, StringComparison.Ordinal)))
            {
                yield return new MessageEvent(new ServerMessage(MessageSeverity.Info, text));
            }

            if (rule.Columns is { Length: > 0 } columns)
            {
                ExecutionEvent[] events =
                [
                    new ResultSetStarted(0, [.. columns.Select((c, i) => new ColumnInfo { Ordinal = i, Name = c, TypeName = "nvarchar" })]),
                    new RowsChunk(0, rule.Rows),
                    new ResultSetCompleted(0, rule.Rows.Length, false),
                ];
                foreach (var e in events)
                {
                    driver.Before?.Invoke(e);
                    yield return e;
                }
            }

            foreach (var (contains, count) in driver._affected.Where(a => sql.Contains(a.Contains, StringComparison.Ordinal)).Take(1))
            {
                yield return new RowsAffected(count, null);
            }

            yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), null, false);
        }

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) =>
            driver.RefuseSettings ? throw new InvalidOperationException("The isolation level cannot change.") : Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) =>
            driver.RefuseSettings ? throw new InvalidOperationException("The schema cannot change.") : Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            driver._sessions.Remove(this);
            return ValueTask.CompletedTask;
        }
    }
}
