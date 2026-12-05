namespace Dude.Sdk.Monitoring;

/// <summary>A client session on the server, as session managers and process lists show it.</summary>
public sealed record ServerSession(string Id)
{
    public string? User { get; init; }

    public string? Database { get; init; }

    public string? ClientAddress { get; init; }

    public string? Application { get; init; }

    /// <summary>Engine state, e.g. "active", "idle in transaction".</summary>
    public string? State { get; init; }

    public string? Query { get; init; }

    public DateTimeOffset? QueryStart { get; init; }

    public DateTimeOffset? TransactionStart { get; init; }

    public DateTimeOffset? BackendStart { get; init; }

    /// <summary>What the session waits for, e.g. "Lock: transactionid".</summary>
    public string? WaitEvent { get; init; }

    /// <summary>Ids of sessions blocking this one.</summary>
    public IReadOnlyList<string> BlockedBy { get; init; } = [];

    /// <summary>The session making this request (DUDE's own connection).</summary>
    public bool IsCurrent { get; init; }
}

/// <summary>A lock held or awaited.</summary>
public sealed record ServerLock(string SessionId, string LockType, string Mode, bool Granted)
{
    public string? Relation { get; init; }

    public string? Database { get; init; }

    public string? Query { get; init; }
}

/// <summary>A named counter or gauge (connections, commits, cache hit ratio, …), with its unit.</summary>
public sealed record ServerMetric(string Name, double Value, string Unit = "")
{
    public string Group { get; init; } = "General";
}

/// <summary>Which list of named server values to read.</summary>
public enum VariableKind
{
    /// <summary>Configuration settings (MySQL system variables, PostgreSQL settings).</summary>
    Settings,

    /// <summary>Status counters (MySQL status variables).</summary>
    Status,
}

/// <summary>A named server value at one scope ("global" or "session").</summary>
public sealed record ServerVariable(string Name, string Value, string Scope = "global")
{
    public string? Description { get; init; }

    public string? Category { get; init; }
}

/// <summary>Live server information: sessions, locks and counters.</summary>
public interface IServerMonitor
{
    Task<IReadOnlyList<ServerSession>> ListSessionsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ServerLock>> ListLocksAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ServerMetric>> ReadMetricsAsync(CancellationToken cancellationToken = default);

    /// <summary>Cancels the running query of another session.</summary>
    Task<bool> CancelQueryAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>Ends another session.</summary>
    Task<bool> TerminateAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>The server's settings or status counters, global and session values; empty when the engine has none.</summary>
    Task<IReadOnlyList<ServerVariable>> ListVariablesAsync(VariableKind kind, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ServerVariable>>([]);
}
