using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Dude.Sdk.Connections;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>One PostgreSQL server session (one backend process).</summary>
public sealed partial class PostgresSession : IDbSession
{
    private const string Savepoint = "dude_statement";

    private readonly NpgsqlDataSource _source;
    private readonly NpgsqlConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private NpgsqlCommand? _running;
    private ChannelWriter<ExecutionEvent>? _events;
    private IsolationLevel _isolation = IsolationLevel.Default;
    private bool _disposed;

    /// <summary>A result used a type Npgsql did not know (created after connecting); its type list is reloaded after the request.</summary>
    internal bool TypesStale { get; set; }

    private PostgresSession(NpgsqlDataSource source, NpgsqlConnection connection, ConnectionSettings settings)
    {
        _source = source;
        _connection = connection;
        Settings = settings;
        _connection.Notice += (_, e) => Publish(ToMessage(e.Notice));
        // Notifications are asynchronous: they belong to the session, not to the request that happened to receive them.
        _connection.Notification += (_, e) => MessageReceived?.Invoke(this, new ServerMessage(MessageSeverity.Info, e.Payload) { Channel = e.Channel, Detail = $"from backend {e.PID}" });
    }

    public ConnectionSettings Settings { get; }

    public ServerProfile Server { get; internal set; } = null!;

    public string SessionId { get; private set; } = string.Empty;

    public bool IsOpen => !_disposed && _connection.FullState.HasFlag(System.Data.ConnectionState.Open);

    public string? CurrentDatabase { get; private set; }

    public string? CurrentSchema { get; private set; }

    public TransactionMode TransactionMode { get; private set; } = TransactionMode.Auto;

    public TransactionStatus TransactionStatus { get; private set; } = TransactionStatus.Idle;

    public event EventHandler<ServerMessage>? MessageReceived;

    internal NpgsqlConnection Connection => _connection;

    internal static async Task<PostgresSession> CreateAsync(NpgsqlDataSource source, NpgsqlConnection connection, ConnectionSettings settings, CancellationToken cancellationToken)
    {
        var session = new PostgresSession(source, connection, settings);
        session.Server = await ServerProbe.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        session.SessionId = connection.ProcessID.ToString(CultureInfo.InvariantCulture);
        await session.RefreshLocationAsync(cancellationToken).ConfigureAwait(false);
        return session;
    }

    public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= new ExecutionOptions();
        var channel = Channel.CreateBounded<ExecutionEvent>(new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _events = channel.Writer;
        var producer = Task.Run(() => RunAsync(sql, options, channel.Writer, stop.Token), CancellationToken.None);
        await using var end = new RequestEnd(this, producer, stop, channel.Reader);
        await foreach (var item in channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <summary>The end of a request, however the reader leaves: the statement is stopped if it still runs, and the session freed.</summary>
    private sealed class RequestEnd(PostgresSession session, Task producer, CancellationTokenSource stop, ChannelReader<ExecutionEvent> events) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // The consumer stopped early (break or cancellation): stop the statement and wait for the producer.
            if (!producer.IsCompleted)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                while (await events.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    events.TryRead(out _);
                }
            }

            await producer.ConfigureAwait(false);
            session._events = null;
            session._gate.Release();
        }
    }

    /// <summary>Runs a request on a worker; the channel is always completed, with the failure when one escapes, so the reader never waits forever.</summary>
    private async Task RunAsync(string sql, ExecutionOptions options, ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        try
        {
            await RunRequestAsync(sql, options, output, cancellationToken).ConfigureAwait(false);
            output.TryComplete();
        }
#pragma warning disable CA1031 // any failure must reach the reader instead of leaving it waiting
        catch (Exception e)
#pragma warning restore CA1031
        {
            output.TryComplete(e);
        }
    }

    private async Task RunRequestAsync(string sql, ExecutionOptions options, ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        ServerMessage? error = null;
        var cancelled = false;
        var before = TransactionStatus;
        var userTransactionControl = SqlText.IsTransactionControl(sql);
        var usedSavepoint = false;
        try
        {
            await OpenTransactionIfNeededAsync(sql, cancellationToken).ConfigureAwait(false);
            if (TransactionStatus == TransactionStatus.Active && options.SavepointOnError && !userTransactionControl)
            {
                await RunSilentAsync($"SAVEPOINT {Savepoint}", cancellationToken).ConfigureAwait(false);
                usedSavepoint = true;
            }

            // A timeout cancels the statement like the user would (the server is asked to stop and the connection
            // stays usable); Npgsql's own command timeout would break the connection instead.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var seconds = options.TimeoutSeconds > 0 ? options.TimeoutSeconds : Settings.CommandTimeoutSeconds;
            if (seconds > 0)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            }

            try
            {
                await StreamAsync(sql, options, output, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested && IsCancellation(e, timeout.Token))
            {
                throw new TimeoutException($"The statement ran longer than {seconds} s and was cancelled.", e);
            }

            if (usedSavepoint)
            {
                await ReleaseSavepointAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (IsCancellation(e, cancellationToken))
        {
            cancelled = true;
            error = new ServerMessage(MessageSeverity.Error, "Cancelled.") { Code = "57014" };
            await RecoverAsync(usedSavepoint).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message) { Code = "57014" };
            await RecoverAsync(usedSavepoint).ConfigureAwait(false);
        }
        catch (PostgresException e)
        {
            error = ToMessage(e);
            await RecoverAsync(usedSavepoint).ConfigureAwait(false);
        }
        catch (NpgsqlException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message) { Code = e.SqlState };
            await RecoverAsync(usedSavepoint).ConfigureAwait(false);
        }
        catch (InvalidOperationException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message);
            await RecoverAsync(usedSavepoint).ConfigureAwait(false);
        }

        try
        {
            if (IsOpen && (userTransactionControl || TransactionMode != TransactionMode.Auto || before != TransactionStatus.Idle || error is not null))
            {
                await ProbeTransactionAsync().ConfigureAwait(false);
            }

            if (IsOpen && SqlText.ChangesSchema(sql))
            {
                await RefreshLocationAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (error is null && SqlText.DefinesTypes(sql))
            {
                TypesStale = true; // new enums, domains and extension types must be known to read their values
            }

            if (IsOpen && TypesStale)
            {
                TypesStale = false;
                await _connection.ReloadTypesAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (NpgsqlException)
        {
            // The connection broke; IsOpen reports it.
        }

        if (TransactionStatus != before)
        {
            await output.WriteAsync(new TransactionChanged(TransactionStatus), CancellationToken.None).ConfigureAwait(false);
        }

        await output.WriteAsync(new RequestCompleted(clock.Elapsed, error, cancelled), CancellationToken.None).ConfigureAwait(false);
    }

    private async Task StreamAsync(string sql, ExecutionOptions options, ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        // No Npgsql timeout: a timed-out read breaks the connection. Timeouts cancel through the token instead.
        await using var command = new NpgsqlCommand(sql, _connection) { CommandTimeout = 0 };

        foreach (var parameter in options.Parameters)
        {
            var bound = parameter.Name is null
                ? new NpgsqlParameter { Value = parameter.Value ?? DBNull.Value }
                : new NpgsqlParameter(parameter.Name, parameter.Value ?? DBNull.Value);

            // "unknown" sends text the server converts like a literal (imports of CSV text into typed columns).
            if (parameter.TypeName == "unknown")
            {
                bound.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Unknown;
            }
            else if (parameter.TypeName is not null)
            {
                bound.DataTypeName = parameter.TypeName;
            }

            command.Parameters.Add(bound);
        }

        _running = command;
        try
        {
            // KeyInfo makes Npgsql look up each column's source table and key flags, which editable results need.
            // Its lookup uses pg_column_is_updatable (9.3+); older servers get results without column sources.
            var behavior = Server.AtLeast(9, 3) ? System.Data.CommandBehavior.KeyInfo : System.Data.CommandBehavior.Default;
            await using var reader = await command.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);
            try
            {
                var resultIndex = 0;
                do
                {
                    if (reader.FieldCount == 0)
                    {
                        continue;
                    }

                    var columns = await ResultColumns.ReadAsync(reader, this, cancellationToken).ConfigureAwait(false);
                    await output.WriteAsync(new ResultSetStarted(resultIndex, columns), cancellationToken).ConfigureAwait(false);
                    long count = 0;
                    var truncated = false;
                    var chunk = new List<object?[]>(options.ChunkSize);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (options.MaxRows > 0 && count >= options.MaxRows)
                        {
                            // Keep reading (and discarding) so the statement finishes normally.
                            truncated = true;
                            continue;
                        }

                        chunk.Add(ValueReader.ReadRow(reader, columns, options.MaxValueLength));
                        count++;
                        if (chunk.Count >= options.ChunkSize)
                        {
                            await output.WriteAsync(new RowsChunk(resultIndex, chunk), cancellationToken).ConfigureAwait(false);
                            chunk = new List<object?[]>(options.ChunkSize);
                        }
                    }

                    if (chunk.Count > 0)
                    {
                        await output.WriteAsync(new RowsChunk(resultIndex, chunk), cancellationToken).ConfigureAwait(false);
                    }

                    await output.WriteAsync(new ResultSetCompleted(resultIndex, count, truncated), cancellationToken).ConfigureAwait(false);
                    resultIndex++;
                }
                while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                // A stop while the batch waits for the reader of its events (not for the server) must still end it: closing
                // the data reader would otherwise read every remaining result first, however long the batch still runs.
                command.Cancel();
                throw;
            }

            // NpgsqlDataReader.Statements is marked obsolete in favour of NpgsqlBatch, but a batch needs one statement
            // per command, and DUDE also sends multi-statement text in one round trip (only NpgsqlCommand splits it).
#pragma warning disable CS0618
            var statements = reader.Statements;
#pragma warning restore CS0618
            foreach (var statement in statements)
            {
                if (statement.StatementType != StatementType.Select)
                {
                    await output.WriteAsync(new RowsAffected((long)statement.Rows, CommandTag(statement)), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _running = null;
        }
    }

    private static string? CommandTag(NpgsqlBatchCommand statement) => statement.StatementType switch
    {
        StatementType.Insert => $"INSERT 0 {statement.Rows}",
        StatementType.Update => $"UPDATE {statement.Rows}",
        StatementType.Delete => $"DELETE {statement.Rows}",
        StatementType.Merge => $"MERGE {statement.Rows}",
        StatementType.Copy => $"COPY {statement.Rows}",
        StatementType.Move => $"MOVE {statement.Rows}",
        StatementType.Fetch => $"FETCH {statement.Rows}",
        StatementType.Call => "CALL",
        _ => null,
    };

    private async Task OpenTransactionIfNeededAsync(string sql, CancellationToken cancellationToken)
    {
        if (TransactionStatus != TransactionStatus.Idle || SqlText.IsTransactionControl(sql) || SqlText.CannotRunInTransaction(sql))
        {
            return;
        }

        var open = TransactionMode switch
        {
            TransactionMode.Manual => true,
            TransactionMode.Smart => SqlText.IsModifying(sql),
            _ => false,
        };
        if (open)
        {
            await RunSilentAsync("BEGIN" + IsolationClause(_isolation), cancellationToken).ConfigureAwait(false);
            TransactionStatus = TransactionStatus.Active;
        }
    }

    private async Task ReleaseSavepointAsync(CancellationToken cancellationToken)
    {
        // The statement itself may have ended the transaction (e.g. a procedure that commits).
        if (await InTransactionBlockAsync().ConfigureAwait(false) == true)
        {
            await RunSilentAsync($"RELEASE SAVEPOINT {Savepoint}", cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RecoverAsync(bool usedSavepoint)
    {
        if (!IsOpen)
        {
            return;
        }

        if (usedSavepoint)
        {
            try
            {
                await RunSilentAsync($"ROLLBACK TO SAVEPOINT {Savepoint}", CancellationToken.None).ConfigureAwait(false);
                await RunSilentAsync($"RELEASE SAVEPOINT {Savepoint}", CancellationToken.None).ConfigureAwait(false);
            }
            catch (PostgresException)
            {
                // The savepoint is gone (the transaction ended); the probe below finds the real state.
            }
        }
    }

    /// <summary>
    /// Reads whether a transaction block is open, in two round trips: a transaction-local setting written by the
    /// first survives into the second only inside a block. A failed block rejects the first with 25P02 (null).
    /// (Timestamps cannot tell: under the extended protocol statement_timestamp() moves with every message.)
    /// </summary>
    private async Task<bool?> InTransactionBlockAsync()
    {
        try
        {
            if (!Server.AtLeast(9, 2))
            {
                return await LegacyInTransactionBlockAsync().ConfigureAwait(false);
            }

            return await ReadTransactionProbeAsync().ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == "25P02")
        {
            return null;
        }
    }

    private async Task<bool> ReadTransactionProbeAsync()
    {
        await using (var mark = new NpgsqlCommand("SELECT set_config('dude.transaction_probe', 'open', true)", _connection))
        {
            await mark.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await using var read = new NpgsqlCommand("SELECT current_setting('dude.transaction_probe')", _connection);
        return await read.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false) is "open";
    }

    /// <summary>
    /// Before 9.2 custom settings need server configuration, so the probe uses a built-in one: extra_float_digits,
    /// set transaction-locally to a sentinel and read back. Inside a block the original value is restored.
    /// </summary>
    private async Task<bool> LegacyInTransactionBlockAsync()
    {
        string original;
        await using (var show = new NpgsqlCommand("SELECT current_setting('extra_float_digits')", _connection))
        {
            original = (string)(await show.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false))!;
        }

        var sentinel = original == "-13" ? "-14" : "-13";
        await using (var mark = new NpgsqlCommand($"SELECT set_config('extra_float_digits', '{sentinel}', true)", _connection))
        {
            await mark.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await using var read = new NpgsqlCommand("SELECT current_setting('extra_float_digits')", _connection);
        if (await read.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false) is not string current || current != sentinel)
        {
            return false;
        }

        await using var restore = new NpgsqlCommand($"SELECT set_config('extra_float_digits', '{original}', true)", _connection);
        await restore.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private async Task ProbeTransactionAsync()
    {
        TransactionStatus = await InTransactionBlockAsync().ConfigureAwait(false) switch
        {
            true => TransactionStatus.Active,
            false => TransactionStatus.Idle,
            null => TransactionStatus.Failed,
        };
    }

    public Task CancelAsync()
    {
        _running?.Cancel();
        return Task.CompletedTask;
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOpen)
        {
            return false;
        }

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return true; // busy running a request, so alive
        }

        try
        {
            await SelectOneAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SelectOneAsync(CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT 1", _connection) { CommandTimeout = 10 };
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetTransactionModeAsync(TransactionMode mode, CancellationToken cancellationToken = default)
    {
        // Back to auto-commit commits the open transaction, as JDBC's setAutoCommit(true) does.
        if (mode == TransactionMode.Auto && TransactionStatus == TransactionStatus.Active)
        {
            await CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        TransactionMode = mode;
    }

    public async Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default)
    {
        _isolation = level;
        var clause = IsolationClause(level);
        await LockedAsync(() => RunSilentAsync(
            clause.Length == 0 ? "SET SESSION CHARACTERISTICS AS TRANSACTION ISOLATION LEVEL READ COMMITTED" : "SET SESSION CHARACTERISTICS AS TRANSACTION" + clause,
            cancellationToken)).ConfigureAwait(false);
    }

    public Task CommitAsync(CancellationToken cancellationToken = default) => EndTransactionAsync("COMMIT", cancellationToken);

    public Task RollbackAsync(CancellationToken cancellationToken = default) => EndTransactionAsync("ROLLBACK", cancellationToken);

    private async Task EndTransactionAsync(string command, CancellationToken cancellationToken)
    {
        await LockedAsync(async () =>
        {
            if (TransactionStatus == TransactionStatus.Idle)
            {
                return;
            }

            await RunSilentAsync(command, cancellationToken).ConfigureAwait(false);
            TransactionStatus = TransactionStatus.Idle;
        }).ConfigureAwait(false);
    }

    public async Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        var path = schema == "public" ? "public" : $"{PostgresDialect.Instance.Quote(schema)}, public";
        await LockedAsync(async () =>
        {
            await using var command = new NpgsqlCommand("SELECT set_config('search_path', $1, false)", _connection);
            command.Parameters.Add(new NpgsqlParameter { Value = path });
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            await RefreshLocationAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Runs a query on the session's connection outside of a request (inspector, monitor, plans).</summary>
    internal async Task<T> LockedAsync<T>(Func<Task<T>> action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal Task LockedAsync(Func<Task> action) => LockedAsync(async () =>
    {
        await action().ConfigureAwait(false);
        return true;
    });

    private async Task RunSilentAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, _connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RefreshLocationAsync(CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT current_database(), current_schema()", _connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        CurrentDatabase = reader.GetString(0);
        CurrentSchema = reader.IsDBNull(1) ? null : reader.GetString(1);
    }

    internal static string IsolationClause(IsolationLevel level) => level switch
    {
        IsolationLevel.ReadUncommitted => " ISOLATION LEVEL READ UNCOMMITTED",
        IsolationLevel.ReadCommitted => " ISOLATION LEVEL READ COMMITTED",
        IsolationLevel.RepeatableRead => " ISOLATION LEVEL REPEATABLE READ",
        IsolationLevel.Serializable or IsolationLevel.Snapshot => " ISOLATION LEVEL SERIALIZABLE",
        _ => string.Empty,
    };

    private void Publish(ServerMessage message)
    {
        if (_events is { } events && events.TryWrite(new MessageEvent(message)))
        {
            return;
        }

        MessageReceived?.Invoke(this, message);
    }

    private static bool IsCancellation(Exception e, CancellationToken token) =>
        e is OperationCanceledException || token.IsCancellationRequested || (e is PostgresException { SqlState: "57014" });

    internal static ServerMessage ToMessage(PostgresNotice notice) => new(Severity(notice.InvariantSeverity), notice.MessageText)
    {
        Code = notice.SqlState,
        Detail = notice.Detail,
        Hint = notice.Hint,
        Position = notice.Position > 0 ? notice.Position : null,
    };

    internal static ServerMessage ToMessage(PostgresException e) => new(MessageSeverity.Error, e.MessageText)
    {
        Code = e.SqlState,
        Detail = e.Detail,
        Hint = e.Hint,
        Position = e.Position > 0 ? e.Position : e.InternalPosition > 0 ? e.InternalPosition : null,
    };

    internal static MessageSeverity Severity(string severity) => severity.ToUpperInvariant() switch
    {
        "DEBUG" => MessageSeverity.Debug,
        "LOG" or "INFO" => MessageSeverity.Info,
        "NOTICE" => MessageSeverity.Notice,
        "WARNING" => MessageSeverity.Warning,
        _ => MessageSeverity.Error,
    };

    /// <summary>How long closing waits for a running request to stop before it closes the connection anyway.</summary>
    internal TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        // A request may still be reading from the connection: stop it and let it finish first. Closing the connection under a
        // running reader makes two readers share one socket, and each then waits for bytes the other took. A request whose
        // caller stopped listening never gives the connection back, so the wait is bounded.
        await _closing.CancelAsync().ConfigureAwait(false);
        await CancelAsync().ConfigureAwait(false);
        var idle = await _gate.WaitAsync(CloseTimeout).ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
        await _source.DisposeAsync().ConfigureAwait(false);
        // A request that still holds the gate releases it when its caller finishes: the gate stays usable for that.
        if (idle)
        {
            _gate.Release();
            _gate.Dispose();
        }

        _closing.Dispose();
    }
}
