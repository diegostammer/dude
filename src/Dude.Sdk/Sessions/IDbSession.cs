using Dude.Sdk.Servers;

namespace Dude.Sdk.Sessions;

/// <summary>Who ends transactions.</summary>
public enum TransactionMode
{
    /// <summary>Every statement commits on its own.</summary>
    Auto,

    /// <summary>A transaction starts with the first statement and lasts until Commit or Rollback.</summary>
    Manual,

    /// <summary>Auto-commit, switching to Manual as soon as a statement changes data or structure.</summary>
    Smart,
}

/// <summary>Standard isolation levels; drivers map them to what the server supports.</summary>
public enum IsolationLevel
{
    Default,
    ReadUncommitted,
    ReadCommitted,
    RepeatableRead,
    Serializable,
    Snapshot,
}

/// <summary>Transaction state as the session tracks it.</summary>
public enum TransactionStatus
{
    /// <summary>No transaction open.</summary>
    Idle,

    /// <summary>A transaction is open and healthy.</summary>
    Active,

    /// <summary>A statement failed inside the transaction; only Rollback (or a savepoint rollback) is possible.</summary>
    Failed,
}

/// <summary>How to run one request.</summary>
public sealed record ExecutionOptions
{
    /// <summary>Rows per <see cref="RowsChunk"/>.</summary>
    public int ChunkSize { get; init; } = 500;

    /// <summary>Stop reading a result set after this many rows (0 = no limit); the result is marked truncated.</summary>
    public long MaxRows { get; init; }

    /// <summary>Seconds before the driver cancels the statement (0 = session default).</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>Bind values for parameter markers, by position (0-based) or name.</summary>
    public IReadOnlyList<QueryParameter> Parameters { get; init; } = [];

    /// <summary>
    /// In a manual transaction, protect it from a failing statement: the driver sets a savepoint first and
    /// rolls back to it on error, so the transaction stays usable.
    /// </summary>
    public bool SavepointOnError { get; init; } = true;

    /// <summary>Keep values larger than this many bytes or characters out of the row and load them on demand (0 = keep all).</summary>
    public int MaxValueLength { get; init; }
}

/// <summary>A bind value. <see cref="Name"/> is null for positional parameters.</summary>
public sealed record QueryParameter(string? Name, object? Value, string? TypeName = null);

/// <summary>
/// One open connection. Sessions are not thread-safe: run one request at a time (cancel and ping are the exceptions).
/// </summary>
public interface IDbSession : IAsyncDisposable
{
    /// <summary>Version, edition and feature probes of the server, filled when the session opens.</summary>
    ServerProfile Server { get; }

    /// <summary>Server-side id of this session (e.g. a PostgreSQL backend PID), shown in session lists.</summary>
    string SessionId { get; }

    bool IsOpen { get; }

    string? CurrentDatabase { get; }

    string? CurrentSchema { get; }

    TransactionMode TransactionMode { get; }

    TransactionStatus TransactionStatus { get; }

    /// <summary>Runs SQL (one statement or a batch the server accepts) and streams what happens.</summary>
    IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>Asks the server to cancel the running statement. Safe to call from another thread.</summary>
    Task CancelAsync();

    /// <summary>Checks that the connection still works (keep-alive and stale-session detection).</summary>
    Task<bool> PingAsync(CancellationToken cancellationToken = default);

    Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default);

    Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default);

    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);

    /// <summary>Changes the default schema (search path) for unqualified names.</summary>
    Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default);

    /// <summary>Raised for server messages outside a request (notices, notifications) and transaction changes.</summary>
    event EventHandler<ServerMessage>? MessageReceived;
}
