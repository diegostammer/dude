using System.Runtime.CompilerServices;
using Dude.Core.Connections;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server without a server, for what a real one cannot show (an older version, a platform, rows the catalog
/// never holds): each batch is answered by the first rule whose text it contains, as one result set; a batch no rule
/// knows gets no rows, and a rule may refuse it with a server error.
/// </summary>
internal sealed class ScriptedSqlServerDriver : IDriver
{
    private readonly List<(string Contains, string[] Columns, object?[][] Rows, string? Error)> _rules = [];

    /// <summary>The session refuses to change its isolation level or schema.</summary>
    public bool RefuseSettings { get; set; }

    /// <summary>Every batch sent, in order.</summary>
    public List<string> Executed { get; } = [];

    public DriverInfo Info { get; } = new() { Id = "sqlserver", Name = "SQL Server (scripted)", DefaultPort = 1433, UrlSchemes = ["sqlserver"] };

    public SqlDialect Dialect { get; } = new() { Name = "plain" };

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

    /// <summary>A data source on this driver, saved in the harness.</summary>
    public DataSource Source(Harness h, string database = "master") =>
        h.Services.DataSources.Save(new DataSource { Name = "Scripted", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1433, Database = database, User = "sa", PasswordSource = PasswordSource.None });

    public ConnectionSettings ParseUrl(string url) => new() { DriverId = "sqlserver" };

    public string BuildUrl(ConnectionSettings settings) => "sqlserver://";

    public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => Task.FromResult<IDbSession>(new Session(this));

    private sealed class Session(ScriptedSqlServerDriver driver) : IDbSession
    {
        public ServerProfile Server { get; } = new() { Product = "Microsoft SQL Server", Version = new Version(16, 0, 1000) };

        public string SessionId => "51";

        public bool IsOpen => true;

        public string? CurrentDatabase => "master";

        public string? CurrentSchema => "dbo";

        public TransactionMode TransactionMode => TransactionMode.Auto;

        public TransactionStatus TransactionStatus => TransactionStatus.Idle;

        public event EventHandler<ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            lock (driver.Executed)
            {
                driver.Executed.Add(sql);
            }

            await Task.Yield();
            var rule = driver._rules.FirstOrDefault(r => sql.Contains(r.Contains, StringComparison.Ordinal));
            if (rule.Error is { } error)
            {
                yield return new RequestCompleted(TimeSpan.FromMilliseconds(1), new ServerMessage(MessageSeverity.Error, error), false);
                yield break;
            }

            if (rule.Columns is { Length: > 0 } columns)
            {
                yield return new ResultSetStarted(0, [.. columns.Select((c, i) => new ColumnInfo { Ordinal = i, Name = c, TypeName = "nvarchar" })]);
                yield return new RowsChunk(0, rule.Rows);
                yield return new ResultSetCompleted(0, rule.Rows.Length, false);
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

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
