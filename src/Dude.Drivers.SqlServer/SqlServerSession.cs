using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Dude.Sdk.Connections;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using IsolationLevel = Dude.Sdk.Sessions.IsolationLevel;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// One SQL Server session (one SPID). A request is one T-SQL batch: its result sets, messages (PRINT, RAISERROR, row
/// counts) and errors stream in the order the server sends them, and an error does not stop the rest of the batch,
/// as in SQL Server's own tools. Transactions are T-SQL's (BEGIN TRANSACTION, @@TRANCOUNT, XACT_STATE()).
/// </summary>
public sealed partial class SqlServerSession : IDbSession
{
    private readonly SqlConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly object _pendingLock = new();
    private readonly List<ExecutionEvent> _pending = [];
    private ChannelWriter<ExecutionEvent>? _output;
    private SqlCommand? _running;
    private bool _collecting;
    /// <summary>A result set's own row count is still to come (as a statement count, which is not a DML row count).</summary>
    private bool _resultCountPending;

    /// <summary>Rows of the current result set read so far (kept or discarded).</summary>
    private long _resultRows;
    private ServerMessage? _requestError;
    private bool _implicitTransactions;
    private bool _cancelRequested;
    private string? _schemaDatabase;
    private string _sql = string.Empty;
    private bool _disposed;

    private SqlServerSession(SqlConnection connection, ConnectionSettings settings)
    {
        _connection = connection;
        Settings = settings;
        _connection.InfoMessage += (_, e) =>
        {
            foreach (SqlError error in e.Errors)
            {
                var message = ToMessage(error);
                Publish(_collecting && message.Severity == MessageSeverity.Error ? message with { Position = SqlServerText.LineStart(_sql, error.LineNumber) } : message);
            }
        };
    }

    public ConnectionSettings Settings { get; }

    public ServerProfile Server { get; internal set; } = null!;

    public string SessionId { get; private set; } = string.Empty;

    public bool IsOpen => !_disposed && _connection.State == ConnectionState.Open;

    /// <summary>The database the session is in (USE changes it; the server reports the change).</summary>
    public string? CurrentDatabase => _connection.State == ConnectionState.Open ? _connection.Database : null;

    /// <summary>
    /// The schema DUDE resolves unqualified names in: the user's default schema in the current database, or the one
    /// chosen with <see cref="SetCurrentSchemaAsync"/>. SQL Server itself always resolves them in the default schema.
    /// </summary>
    public string? CurrentSchema { get; private set; }

    public TransactionMode TransactionMode { get; private set; } = TransactionMode.Auto;

    public TransactionStatus TransactionStatus { get; private set; } = TransactionStatus.Idle;

    public event EventHandler<ServerMessage>? MessageReceived;

    internal static async Task<SqlServerSession> CreateAsync(SqlConnection connection, ConnectionSettings settings, CancellationToken cancellationToken)
    {
        var session = new SqlServerSession(connection, settings);
        (session.Server, session.SessionId) = await SqlServerProbe.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        foreach (var statement in SqlServerDriver.SessionSetup(settings))
        {
            await session.RunSilentAsync(statement, cancellationToken).ConfigureAwait(false);
        }

        await session.RefreshSchemaAsync(cancellationToken).ConfigureAwait(false);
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
        var producer = Task.Run(() => RunAsync(sql, options, channel.Writer, stop.Token), CancellationToken.None);
        await using var end = new RequestEnd(_gate, producer, stop, channel.Reader);
        await foreach (var item in channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    /// <summary>The end of a request, however the reader leaves: the batch is stopped if it still runs, and the session freed.</summary>
    private sealed class RequestEnd(SemaphoreSlim gate, Task producer, CancellationTokenSource stop, ChannelReader<ExecutionEvent> events) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // The consumer stopped early (break or cancellation): stop the batch and wait for the producer.
            if (!producer.IsCompleted)
            {
                await stop.CancelAsync().ConfigureAwait(false);
                while (await events.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    events.TryRead(out _);
                }
            }

            await producer.ConfigureAwait(false);
            gate.Release();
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
        _cancelRequested = false;
        _requestError = null;
        _sql = sql;
        try
        {
            await OpenTransactionIfNeededAsync(sql, cancellationToken).ConfigureAwait(false);

            // A timeout cancels the batch like the user would (an attention to the server), so the session stays usable.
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
            catch (Exception e) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"The batch ran longer than {seconds} s and was cancelled.", e);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (TimeoutException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message) { Code = "timeout" };
        }
        catch (SqlException e)
        {
            error = ToMessage(e, sql);
        }
        catch (InvalidOperationException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message);
        }

        // CancelAsync's attention ends the batch with "Operation cancelled by user".
        cancelled |= _cancelRequested;
        if (cancelled)
        {
            error = new ServerMessage(MessageSeverity.Error, "Cancelled.") { Code = "cancelled" };
        }
        else if (_requestError is { } first)
        {
            // Errors the batch survived (severity 11-16) were reported as they came; the first one is the request's.
            if (error is not null)
            {
                await output.WriteAsync(new MessageEvent(error), CancellationToken.None).ConfigureAwait(false);
            }

            error = first;
        }

        try
        {
            if (IsOpen && (TransactionMode != TransactionMode.Auto || before != TransactionStatus.Idle || error is not null || _implicitTransactions
                || SqlServerText.TouchesTransactions(sql)))
            {
                await ProbeTransactionAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (IsOpen && _connection.Database != _schemaDatabase)
            {
                await RefreshSchemaAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is SqlException or InvalidOperationException)
        {
            // The connection broke; IsOpen reports it (a session killed inside a transaction says it is open until its next command fails).
        }

        if (TransactionStatus != before)
        {
            await output.WriteAsync(new TransactionChanged(TransactionStatus), CancellationToken.None).ConfigureAwait(false);
        }

        await output.WriteAsync(new RequestCompleted(clock.Elapsed, error, cancelled), CancellationToken.None).ConfigureAwait(false);
    }

    private async Task StreamAsync(string sql, ExecutionOptions options, ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
        for (var i = 0; i < options.Parameters.Count; i++)
        {
            var parameter = options.Parameters[i];
            var name = parameter.Name is { Length: > 0 } given ? (given.StartsWith('@') ? given : "@" + given) : "@p" + (i + 1).ToString(CultureInfo.InvariantCulture);
            command.Parameters.Add(new SqlParameter(name, parameter.Value ?? DBNull.Value));
        }

        command.StatementCompleted += (_, e) =>
        {
            // A query's own count arrives at the end of its rows (the client library may read on to the next statements' counts
            // at the same time); every other count is the row count of a DML statement.
            if (_resultCountPending && e.RecordCount == _resultRows)
            {
                _resultCountPending = false;
            }
            else
            {
                Buffer(new RowsAffected(e.RecordCount, string.Create(CultureInfo.InvariantCulture, $"({e.RecordCount} {(e.RecordCount == 1 ? "row" : "rows")} affected)")));
            }
        };

        // Errors of severity 11-16 arrive as messages so the rest of the batch runs and reports, as SQL Server's tools show it.
        _connection.FireInfoMessageEventOnUserErrors = true;
        _output = output;
        _collecting = true;
        _running = command;
        try
        {
            var behavior = SqlServerText.IsQuery(sql) ? CommandBehavior.KeyInfo : CommandBehavior.Default;
            await using var reader = await command.ExecuteReaderAsync(behavior, cancellationToken).ConfigureAwait(false);

            try
            {
                var resultIndex = 0;
                do
                {
                    await FlushAsync(output, cancellationToken).ConfigureAwait(false);
                    if (reader.FieldCount == 0)
                    {
                        continue;
                    }

                    var shape = SqlServerValues.Shape(await reader.GetSchemaTableAsync(cancellationToken).ConfigureAwait(false));
                    await output.WriteAsync(new ResultSetStarted(resultIndex, shape.Columns), cancellationToken).ConfigureAwait(false);
                    long count = 0;
                    var truncated = false;
                    var chunk = new List<object?[]>(options.ChunkSize);
                    _resultCountPending = true;
                    _resultRows = 0;
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        _resultRows++;
                        if (options.MaxRows > 0 && count >= options.MaxRows)
                        {
                            // Keep reading (and discarding) so the batch goes on normally.
                            truncated = true;
                            continue;
                        }

                        chunk.Add(SqlServerValues.ReadRow(reader, shape, options.MaxValueLength));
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
        }
        finally
        {
            _running = null;
            _resultCountPending = false;
            _connection.FireInfoMessageEventOnUserErrors = false;
            _collecting = false;
            _output = null;
        }

        await FlushAsync(output, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Passes on an event raised inside the client library (a message, a row count) as it happens, so a message the
    /// server flushes early (RAISERROR … WITH NOWAIT) shows while the batch runs; when the reader is behind, it waits
    /// in order for the next flush.
    /// </summary>
    private void Buffer(ExecutionEvent item)
    {
        lock (_pendingLock)
        {
            _pending.Add(item);
            while (_pending.Count > 0 && _output is { } output && output.TryWrite(_pending[0]))
            {
                _pending.RemoveAt(0);
            }
        }
    }

    private async Task FlushAsync(ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        ExecutionEvent[] items;
        lock (_pendingLock)
        {
            items = [.. _pending];
            _pending.Clear();
        }

        foreach (var item in items)
        {
            await output.WriteAsync(item, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task OpenTransactionIfNeededAsync(string sql, CancellationToken cancellationToken)
    {
        if (TransactionStatus != TransactionStatus.Idle || SqlServerText.IsTransactionControl(sql) || SqlServerText.StartsNoTransaction(sql))
        {
            return;
        }

        var open = TransactionMode switch
        {
            TransactionMode.Manual => true,
            TransactionMode.Smart => SqlServerText.IsModifying(sql),
            _ => false,
        };
        if (open)
        {
            await RunSilentAsync("BEGIN TRANSACTION", cancellationToken).ConfigureAwait(false);
            TransactionStatus = TransactionStatus.Active;
        }
    }

    /// <summary>Reads @@TRANCOUNT and XACT_STATE() (-1: the transaction can only be rolled back) and the IMPLICIT_TRANSACTIONS option.</summary>
    private async Task ProbeTransactionAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT @@TRANCOUNT, XACT_STATE(), @@OPTIONS & 2", _connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (reader.FieldCount != 3 || !await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // A SET SHOWPLAN option is on (the query's plan comes back instead), or PARSEONLY or NOEXEC: nothing runs, this query neither, and nothing changed.
            return;
        }

        TransactionStatus = Status(reader.GetInt32(0), reader.GetInt16(1));
        _implicitTransactions = reader.GetInt32(2) != 0;
    }

    internal static TransactionStatus Status(int count, short state) => count == 0 ? TransactionStatus.Idle : state == -1 ? TransactionStatus.Failed : TransactionStatus.Active;

    /// <summary>The default schema of the user in the current database.</summary>
    private async Task RefreshSchemaAsync(CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("SELECT SCHEMA_NAME()", _connection);
        CurrentSchema = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        _schemaDatabase = _connection.Database;
    }

    public Task CancelAsync()
    {
        if (_running is { } running)
        {
            _cancelRequested = true;
            running.Cancel();
        }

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
            await RunSilentAsync("SELECT 1", cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
        finally
        {
            _gate.Release();
        }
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

    public Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default) =>
        LockedAsync(() => RunSilentAsync("SET TRANSACTION ISOLATION LEVEL " + IsolationName(level), cancellationToken));

    /// <summary>Commits every open level (COMMIT only ends the outermost one).</summary>
    public Task CommitAsync(CancellationToken cancellationToken = default) => EndTransactionAsync("WHILE @@TRANCOUNT > 0 COMMIT TRANSACTION", cancellationToken);

    /// <summary>Rolls the whole transaction back (ROLLBACK ends every level).</summary>
    public Task RollbackAsync(CancellationToken cancellationToken = default) => EndTransactionAsync("IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION", cancellationToken);

    private Task EndTransactionAsync(string command, CancellationToken cancellationToken) => LockedAsync(async () =>
    {
        if (TransactionStatus == TransactionStatus.Idle && !_implicitTransactions)
        {
            return;
        }

        await RunSilentAsync(command, cancellationToken).ConfigureAwait(false);
        await ProbeTransactionAsync(cancellationToken).ConfigureAwait(false);
    });

    /// <summary>
    /// Makes <paramref name="schema"/> the one DUDE resolves unqualified names in (completion, generated SQL). SQL Server has
    /// no session setting for it: the server keeps resolving them in the user's default schema.
    /// </summary>
    public async Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        await LockedAsync(async () =>
        {
            await using var command = new SqlCommand("SELECT SCHEMA_ID(@name)", _connection);
            command.Parameters.AddWithValue("@name", schema);
            if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is DBNull or null)
            {
                throw new ArgumentException($"There is no schema '{schema}' in database {_connection.Database}.", nameof(schema));
            }

            CurrentSchema = schema;
            _schemaDatabase = _connection.Database;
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

    internal async Task RunSilentAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, _connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string IsolationName(IsolationLevel level) => level switch
    {
        IsolationLevel.ReadUncommitted => "READ UNCOMMITTED",
        IsolationLevel.RepeatableRead => "REPEATABLE READ",
        IsolationLevel.Serializable => "SERIALIZABLE",
        IsolationLevel.Snapshot => "SNAPSHOT",
        _ => "READ COMMITTED", // the server's default (row versions when the database has READ_COMMITTED_SNAPSHOT on)
    };

    private void Publish(ServerMessage message)
    {
        if (!_collecting)
        {
            MessageReceived?.Invoke(this, message);
            return;
        }

        if (message.Severity == MessageSeverity.Error && _requestError is null)
        {
            _requestError = message;
        }
        else
        {
            Buffer(new MessageEvent(message));
        }
    }

    /// <summary>
    /// A server message: PRINT and RAISERROR up to severity 10 are information (severity 1-10 notices), 11 and above
    /// errors; the number is the code, severity, state, line and procedure the detail.
    /// </summary>
    internal static ServerMessage ToMessage(SqlError error) => new(Severity(error.Class), error.Message)
    {
        Code = error.Number.ToString(CultureInfo.InvariantCulture),
        Detail = Detail(error.Class, error.State, error.LineNumber, error.Procedure),
    };

    /// <summary>A failure of the whole request: its first error, positioned at the line the server named.</summary>
    internal static ServerMessage ToMessage(SqlException e, string sql)
    {
        // SqlClient raises a SqlException with at least one error (its Number is the first error's).
        var first = e.Errors[0];
        return new ServerMessage(MessageSeverity.Error, e.Message)
        {
            Code = e.Number.ToString(CultureInfo.InvariantCulture),
            Detail = Detail(first.Class, first.State, first.LineNumber, first.Procedure),
            Position = SqlServerText.LineStart(sql, first.LineNumber),
        };
    }

    internal static MessageSeverity Severity(byte severity) => severity switch
    {
        0 => MessageSeverity.Info,
        <= 10 => MessageSeverity.Notice,
        _ => MessageSeverity.Error,
    };

    internal static string Detail(byte severity, byte state, int line, string? procedure) =>
        string.Create(CultureInfo.InvariantCulture, $"Severity {severity}, state {state}, line {line}{(string.IsNullOrEmpty(procedure) ? string.Empty : ", procedure " + procedure)}");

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
        // running reader leaves the reader and the close racing over one connection. A request whose caller stopped listening
        // never gives the connection back, so the wait is bounded.
        await _closing.CancelAsync().ConfigureAwait(false);
        await CancelAsync().ConfigureAwait(false);
        var idle = await _gate.WaitAsync(CloseTimeout).ConfigureAwait(false);
        await _connection.DisposeAsync().ConfigureAwait(false);
        // A request that still holds the gate releases it when its caller finishes: the gate stays usable for that.
        if (idle)
        {
            _gate.Release();
            _gate.Dispose();
        }

        _closing.Dispose();
    }
}
