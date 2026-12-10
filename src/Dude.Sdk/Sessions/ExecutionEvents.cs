namespace Dude.Sdk.Sessions;

/// <summary>Where a result column comes from, when the server knows it; needed to edit query results.</summary>
public sealed record ColumnSource(string? Schema, string Table, string Column);

/// <summary>Describes one result column.</summary>
public sealed record ColumnInfo
{
    public required int Ordinal { get; init; }

    public required string Name { get; init; }

    /// <summary>Server type name as users write it, e.g. "character varying(20)" or "int4[]".</summary>
    public required string TypeName { get; init; }

    /// <summary>.NET type of the values the driver returns.</summary>
    public Type ClrType { get; init; } = typeof(object);

    public bool? IsNullable { get; init; }

    public ColumnSource? Source { get; init; }

    /// <summary>Part of the source table's primary key (or another unique key the driver chose to identify rows).</summary>
    public bool IsKey { get; init; }

    /// <summary>Generated or computed by the server; edits skip it.</summary>
    public bool IsGenerated { get; init; }

    /// <summary>Numbered by the server (AUTO_INCREMENT, identity): a duplicated row leaves it for the server to fill.</summary>
    public bool IsAutoIncrement { get; init; }

    public int? Length { get; init; }

    public int? Precision { get; init; }

    public int? Scale { get; init; }
}

/// <summary>Severity of a server message, mapped from the engine's levels.</summary>
public enum MessageSeverity
{
    Debug,
    Info,
    Notice,
    Warning,
    Error,
}

/// <summary>A message from the server: a notice, a warning, an error with its position, or a notification.</summary>
public sealed record ServerMessage(MessageSeverity Severity, string Text)
{
    /// <summary>Engine error code (e.g. SQLSTATE "42P01").</summary>
    public string? Code { get; init; }

    /// <summary>1-based character position of the error in the statement, when the server reports one.</summary>
    public int? Position { get; init; }

    public string? Detail { get; init; }

    public string? Hint { get; init; }

    /// <summary>Asynchronous notification channel (e.g. PostgreSQL LISTEN/NOTIFY), when this is one.</summary>
    public string? Channel { get; init; }
}

/// <summary>Something that happened while running a request, in order.</summary>
public abstract record ExecutionEvent;

/// <summary>A result set begins; its rows follow in <see cref="RowsChunk"/> events.</summary>
public sealed record ResultSetStarted(int Index, IReadOnlyList<ColumnInfo> Columns) : ExecutionEvent;

/// <summary>A batch of rows of the current result set; each row holds one value per column (DBNull is null).</summary>
public sealed record RowsChunk(int ResultIndex, IReadOnlyList<object?[]> Rows) : ExecutionEvent;

/// <summary>The current result set ended. <paramref name="Truncated"/> is set when MaxRows stopped reading early.</summary>
public sealed record ResultSetCompleted(int Index, long RowCount, bool Truncated) : ExecutionEvent;

/// <summary>A statement changed rows (or ran a command); <paramref name="CommandTag"/> is the server's summary, e.g. "UPDATE 3".</summary>
public sealed record RowsAffected(long Count, string? CommandTag) : ExecutionEvent;

/// <summary>A message arrived during the request.</summary>
public sealed record MessageEvent(ServerMessage Message) : ExecutionEvent;

/// <summary>The transaction state changed (e.g. BEGIN typed by the user, or a failure inside a transaction).</summary>
public sealed record TransactionChanged(TransactionStatus Status) : ExecutionEvent;

/// <summary>The request finished; <paramref name="Error"/> is set when it failed or was cancelled.</summary>
public sealed record RequestCompleted(TimeSpan Elapsed, ServerMessage? Error, bool Cancelled) : ExecutionEvent
{
    public bool Succeeded => Error is null && !Cancelled;
}

/// <summary>A value cut to <see cref="Preview"/> because it exceeded <see cref="ExecutionOptions.MaxValueLength"/>; the full value is loaded on demand.</summary>
public sealed record TruncatedValue(object Preview, long Length)
{
    public override string ToString() => Preview is byte[] bytes ? $"[{Length} bytes] {Convert.ToHexString(bytes)}…" : $"{Preview}…";
}

/// <summary>A value the client library could not convert; <see cref="Text"/> holds the server's text form when available.</summary>
public sealed record UnreadableValue(string TypeName, string Text, string Reason)
{
    public override string ToString() => Text;
}
