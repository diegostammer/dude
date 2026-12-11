using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dude.Sdk;
using Dude.Sdk.Connections;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using MySqlConnector;

namespace Dude.Drivers.MySql;

/// <summary>
/// One MySQL or MariaDB server session (one connection thread). MySQL databases are this session's schemas: the
/// catalog is always <see cref="Catalog"/>, and <see cref="CurrentSchema"/> is the database chosen with USE.
/// </summary>
public sealed partial class MySqlSession : IDbSession
{
    /// <summary>The catalog name MySQL reports for every object (information_schema's TABLE_CATALOG).</summary>
    public const string Catalog = "def";

    internal const int MustChangePassword = 1820;
    internal const int MustChangePasswordLogin = 1862;
    internal const int QueryInterrupted = 1317;
    internal const int TransactionInProgress = 1568;
    internal const int UnknownThread = 1094;
    internal const int Deadlock = 1213;

    private readonly MySqlConnection _connection;
    private readonly IReadOnlyList<IAsyncDisposable> _owned;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private MySqlCommand? _running;
    private ChannelWriter<ExecutionEvent>? _events;
    private string _isolation = "REPEATABLE READ";
    private bool _warned;
    private bool _autocommitOff;
    private bool _cancelRequested;
    private Task _killing = Task.CompletedTask;
    private bool _diagnosticsDirty;
    private bool _disposed;

    private MySqlSession(MySqlConnection connection, ConnectionSettings settings, IReadOnlyList<IAsyncDisposable> owned)
    {
        _connection = connection;
        _owned = owned;
        Settings = settings;
        _connection.InfoMessage += (_, e) =>
        {
            foreach (var error in e.Errors)
            {
                Publish(ToMessage(error));
            }
        };
    }

    public ConnectionSettings Settings { get; }

    public ServerProfile Server { get; internal set; } = null!;

    public string SessionId { get; private set; } = string.Empty;

    public bool IsOpen => !_disposed && _connection.State == System.Data.ConnectionState.Open;

    /// <summary>Always <see cref="Catalog"/>: MySQL has one catalog, whose schemas are the databases.</summary>
    public string? CurrentDatabase => Catalog;

    /// <summary>The database chosen with USE (the connection's default database), or null when none is.</summary>
    public string? CurrentSchema { get; private set; }

    public TransactionMode TransactionMode { get; private set; } = TransactionMode.Auto;

    public TransactionStatus TransactionStatus { get; private set; } = TransactionStatus.Idle;

    public event EventHandler<ServerMessage>? MessageReceived;

    internal MySqlConnection Connection => _connection;

    /// <param name="owned">What the session closes after its connection (the connection's data source, a relay).</param>
    internal static async Task<MySqlSession> CreateAsync(MySqlConnection connection, ConnectionSettings settings, IReadOnlyList<IAsyncDisposable> owned, CancellationToken cancellationToken)
    {
        var session = new MySqlSession(connection, settings, owned);
        try
        {
            session.Server = await MySqlServerProbe.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (MySqlException e) when (e.Number is MustChangePassword or MustChangePasswordLogin)
        {
            if (settings.NewPassword is not { } replacement)
            {
                throw new PasswordExpiredException($"The password of {settings.User} has expired: the server demands a new one before anything else.", e);
            }

            await ChangeExpiredPasswordAsync(connection, replacement, cancellationToken).ConfigureAwait(false);
            session.Server = await MySqlServerProbe.ReadAsync(connection, cancellationToken).ConfigureAwait(false);
        }

        session.SessionId = connection.ServerThread.ToString(CultureInfo.InvariantCulture);
        foreach (var statement in MySqlDriver.SessionSetup(settings))
        {
            await session.RunSilentAsync(statement, cancellationToken).ConfigureAwait(false);
        }

        await session.ReadIsolationAsync(cancellationToken).ConfigureAwait(false);
        await session.RefreshLocationAsync(cancellationToken).ConfigureAwait(false);
        return session;
    }

    /// <summary>Sets a new password for the logged-in account: ALTER USER (MySQL 5.7.6+, MariaDB 10.2+), else SET PASSWORD.</summary>
    internal static async Task ChangeExpiredPasswordAsync(MySqlConnection connection, string password, CancellationToken cancellationToken)
    {
        var literal = MySqlDialect.Instance.StringLiteral(password);
        try
        {
            await RunOnAsync(connection, $"ALTER USER USER() IDENTIFIED BY {literal}", cancellationToken).ConfigureAwait(false);
        }
        catch (MySqlException e) when (e.Number != MustChangePassword)
        {
            // Before ALTER USER … IDENTIFIED BY existed (MySQL 5.6), the expired password is replaced with SET PASSWORD.
            await RunOnAsync(connection, $"SET PASSWORD = PASSWORD({literal})", cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task RunOnAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<ExecutionEvent> ExecuteAsync(string sql, ExecutionOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ObjectDisposedException.ThrowIf(_disposed, this);
        options ??= new ExecutionOptions();
        var channel = Channel.CreateBounded<ExecutionEvent>(new BoundedChannelOptions(8) { SingleReader = true, SingleWriter = false });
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
    private sealed class RequestEnd(MySqlSession session, Task producer, CancellationTokenSource stop, ChannelReader<ExecutionEvent> events) : IAsyncDisposable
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
        var userTransactionControl = MySqlText.IsTransactionControl(sql);
        _cancelRequested = false;
        try
        {
            await OpenTransactionIfNeededAsync(sql, cancellationToken).ConfigureAwait(false);

            // A timeout cancels the statement like the user would (KILL QUERY on a second connection), so the session
            // stays usable.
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
        }
        catch (Exception e) when (IsCancellation(e, cancellationToken))
        {
            cancelled = true;
            error = new ServerMessage(MessageSeverity.Error, "Cancelled.") { Code = QueryInterrupted.ToString(CultureInfo.InvariantCulture) };
        }
        catch (TimeoutException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message) { Code = QueryInterrupted.ToString(CultureInfo.InvariantCulture) };
        }
        catch (MySqlException e)
        {
            error = ToMessage(e, sql);
        }
        catch (InvalidOperationException e)
        {
            error = new ServerMessage(MessageSeverity.Error, e.Message);
        }

        if (error is null && _cancelRequested)
        {
            cancelled = true;
            error = new ServerMessage(MessageSeverity.Error, "Cancelled.") { Code = QueryInterrupted.ToString(CultureInfo.InvariantCulture) };
        }

        _diagnosticsDirty |= error is not null || _warned;

        try
        {
            if (IsOpen && sql.Contains("autocommit", StringComparison.OrdinalIgnoreCase))
            {
                // With autocommit off every statement joins a transaction, so every request is probed.
                await using var read = new MySqlCommand("SELECT @@SESSION.autocommit", _connection);
                _autocommitOff = Convert.ToInt64(await read.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0;
            }

            if (IsOpen && (userTransactionControl || TransactionMode != TransactionMode.Auto || before != TransactionStatus.Idle || error is not null || _autocommitOff))
            {
                if (sql.Contains("isolation", StringComparison.OrdinalIgnoreCase))
                {
                    await ReadIsolationAsync(CancellationToken.None).ConfigureAwait(false);
                }

                await ProbeTransactionAsync().ConfigureAwait(false);
            }

            if (IsOpen && MySqlText.ChangesDatabase(sql))
            {
                await RefreshLocationAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (MySqlException)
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
        await using var command = new MySqlCommand(sql, _connection) { CommandTimeout = 0 };
        int results;
        _warned = false;
        foreach (var parameter in options.Parameters)
        {
            command.Parameters.Add(parameter.Name is null
                ? new MySqlParameter { Value = parameter.Value ?? DBNull.Value }
                : new MySqlParameter(parameter.Name, parameter.Value ?? DBNull.Value));
        }

        // Before MySQL 5.7 (and on MariaDB) a statement that reads no table keeps the previous statement's diagnostics,
        // which SHOW WARNINGS below would report again: a statement that reads a table clears them first.
        if (_diagnosticsDirty && !MySqlText.IsDiagnostics(sql))
        {
            await RunSilentAsync("SELECT 1 FROM information_schema.CHARACTER_SETS LIMIT 0", cancellationToken).ConfigureAwait(false);
            _diagnosticsDirty = false;
        }

        _running = command;

        // Stopping (the user, a timeout or closing) kills the statement on the server through the session's own data source.
        using var stopping = cancellationToken.Register(() => Kill());
        try
        {
            results = await ReadResultsAsync(command, sql, options, output, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            await EndRunningAsync().ConfigureAwait(false);
            throw e.Rethrow();
        }

        await EndRunningAsync().ConfigureAwait(false);

        // MySqlConnector reports the warnings of statements without rows; those of a query are read here.
        if (results > 0 && !_warned && !MySqlText.IsDiagnostics(sql))
        {
            await using var warnings = new MySqlCommand("SHOW WARNINGS", _connection);
            await using var reader = await warnings.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Publish(new ServerMessage(Severity(reader.GetString(0)), reader.GetString(2)) { Code = Text(reader.GetValue(1)) });
            }
        }
    }

    private async Task OpenTransactionIfNeededAsync(string sql, CancellationToken cancellationToken)
    {
        if (TransactionStatus != TransactionStatus.Idle || MySqlText.IsTransactionControl(sql) || MySqlText.StartsNoTransaction(sql))
        {
            return;
        }

        var open = TransactionMode switch
        {
            TransactionMode.Manual => true,
            TransactionMode.Smart => MySqlText.IsModifying(sql),
            _ => false,
        };
        if (open)
        {
            await RunSilentAsync("START TRANSACTION", cancellationToken).ConfigureAwait(false);
            TransactionStatus = TransactionStatus.Active;
        }
    }

    /// <summary>
    /// Reads whether a transaction is open. MySQL refuses to change the next transaction's characteristics inside one
    /// (error 1568), so setting the session's own isolation level for the next transaction tells, without changing anything.
    /// </summary>
    private async Task ProbeTransactionAsync()
    {
        try
        {
            await RunSilentAsync($"SET TRANSACTION ISOLATION LEVEL {_isolation}", CancellationToken.None).ConfigureAwait(false);
            TransactionStatus = TransactionStatus.Idle;
        }
        catch (MySqlException e) when (e.Number == TransactionInProgress)
        {
            TransactionStatus = TransactionStatus.Active;
            _diagnosticsDirty = true;
        }
    }

    /// <summary>Streams every result of the running command; the number of results that had columns.</summary>
    private static async Task<int> ReadResultsAsync(MySqlCommand command, string sql, ExecutionOptions options, ChannelWriter<ExecutionEvent> output, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var resultIndex = 0;
        do
        {
            if (reader.FieldCount == 0)
            {
                continue;
            }

            var columns = await MySqlValues.ColumnsAsync(reader, cancellationToken).ConfigureAwait(false);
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

                chunk.Add(MySqlValues.ReadRow(reader, columns, options.MaxValueLength));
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

        // MySqlConnector sums the rows changed by every statement of the text; -1 means none changed rows.
        if (reader.RecordsAffected >= 0)
        {
            await output.WriteAsync(new RowsAffected(reader.RecordsAffected, MySqlText.CommandTag(sql, reader.RecordsAffected)), cancellationToken).ConfigureAwait(false);
        }

        return resultIndex;
    }

    /// <summary>The statement ended: a kill under way finishes before the next statement can start.</summary>
    private async Task EndRunningAsync()
    {
        _running = null;
        await _killing.ConfigureAwait(false);
    }

    /// <summary>The isolation variable: transaction_isolation from MySQL 5.7.20 and MariaDB 11.1, tx_isolation before (MySQL 8.0 removed it).</summary>
    internal static string IsolationVariable(ServerProfile server) => server.Supports("transaction-isolation-variable") ? "transaction_isolation" : "tx_isolation";

    /// <summary>Reads the session's isolation level ("REPEATABLE-READ" becomes "REPEATABLE READ"), which the transaction probe repeats.</summary>
    private async Task ReadIsolationAsync(CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand($"SELECT @@SESSION.{IsolationVariable(Server)}", _connection);
        _isolation = ((string)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!).Replace('-', ' ');
    }

    public async Task CancelAsync()
    {
        if (_running is not null)
        {
            // MySQL ends some killed statements without an error (SLEEP returns 1), so the request remembers it was stopped.
            _cancelRequested = true;
            await Kill().ConfigureAwait(false);
        }
    }

    /// <summary>Starts a kill the running request waits for, so a late kill cannot reach the next statement.</summary>
    private Task Kill() => _killing = KillAsync();

    /// <summary>
    /// Stops the running statement with KILL QUERY on a second connection of the session's own data source, so with its
    /// TLS settings and certificate checks. MySqlConnector's own cancel connection leaves them out and fails where the
    /// server needs them (MySQL 5.7), which left the statement running. False when no second connection could be made.
    /// </summary>
    internal async Task<bool> KillAsync()
    {
        try
        {
            await KillQueryAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is MySqlException or ObjectDisposedException or InvalidOperationException or IOException or System.Security.Authentication.AuthenticationException)
        {
            return false;
        }
    }

    private async Task KillQueryAsync()
    {
        await using var killer = _owned.OfType<MySqlDataSource>().First().CreateConnection();
        await killer.OpenAsync().ConfigureAwait(false);
        await using var kill = new MySqlCommand($"KILL QUERY {_connection.ServerThread}", killer);
        await kill.ExecuteNonQueryAsync().ConfigureAwait(false);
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
            return await _connection.PingAsync(cancellationToken).ConfigureAwait(false);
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

    public async Task SetIsolationLevelAsync(IsolationLevel level, CancellationToken cancellationToken = default)
    {
        await LockedAsync(async () =>
        {
            if (level == IsolationLevel.Default)
            {
                var variable = IsolationVariable(Server);
                await RunSilentAsync($"SET SESSION {variable} = @@GLOBAL.{variable}", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await RunSilentAsync("SET SESSION TRANSACTION ISOLATION LEVEL " + IsolationName(level), cancellationToken).ConfigureAwait(false);
            }

            await ReadIsolationAsync(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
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

    /// <summary>Makes <paramref name="schema"/> (a MySQL database) the default for unqualified names: USE.</summary>
    public async Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        await LockedAsync(async () =>
        {
            await RunSilentAsync("USE " + MySqlDialect.Instance.Quote(schema), cancellationToken).ConfigureAwait(false);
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

    internal async Task RunSilentAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, _connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RefreshLocationAsync(CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand("SELECT DATABASE()", _connection);
        CurrentSchema = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    internal static string IsolationName(IsolationLevel level) => level switch
    {
        IsolationLevel.ReadUncommitted => "READ UNCOMMITTED",
        IsolationLevel.ReadCommitted => "READ COMMITTED",
        IsolationLevel.Serializable => "SERIALIZABLE",
        _ => "REPEATABLE READ", // InnoDB's repeatable read reads from a snapshot
    };

    private void Publish(ServerMessage message)
    {
        _warned = true;
        if (_events is { } events && events.TryWrite(new MessageEvent(message)))
        {
            return;
        }

        MessageReceived?.Invoke(this, message);
    }

    private static bool IsCancellation(Exception e, CancellationToken token) =>
        e is OperationCanceledException || token.IsCancellationRequested || e is MySqlException { Number: QueryInterrupted };

    /// <summary>A warning or note from SHOW WARNINGS.</summary>
    internal static ServerMessage ToMessage(MySqlError error) => new(Severity(error.Level), error.Message)
    {
        Code = ((int)error.ErrorCode).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>An error with its number as the code, its SQLSTATE as detail, and the position MySQL names with "near '…' at line n".</summary>
    internal static ServerMessage ToMessage(MySqlException e, string sql) => new(MessageSeverity.Error, e.Message)
    {
        Code = e.Number.ToString(CultureInfo.InvariantCulture),
        Detail = e.SqlState is { Length: > 0 } state ? "SQLSTATE " + state : null,
        Position = ErrorPosition(sql, e.Message),
    };

    internal static MessageSeverity Severity(string level) => level.ToUpperInvariant() switch
    {
        "NOTE" => MessageSeverity.Notice,
        "WARNING" => MessageSeverity.Warning,
        _ => MessageSeverity.Error,
    };

    /// <summary>The 1-based position of "near '…' at line n" in <paramref name="sql"/>, or null when the message has none or the text is not found.</summary>
    internal static int? ErrorPosition(string sql, string message)
    {
        var match = NearPattern().Match(message);
        if (!match.Success)
        {
            return null;
        }

        var line = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var start = 0;
        for (var i = 1; i < line && start >= 0; i++)
        {
            start = sql.IndexOf('\n', start);
            start = start < 0 ? -1 : start + 1;
        }

        if (start < 0)
        {
            return null;
        }

        var near = match.Groups[1].Value;
        if (near.Length == 0)
        {
            return sql.TrimEnd().Length + 1; // "near ''": the statement ended too early
        }

        // The near text is the rest of the statement from the error on (cut at 80 characters), so its last occurrence is the one.
        var found = sql.LastIndexOf(near, StringComparison.Ordinal);
        return found < start ? null : found + 1;
    }

    [GeneratedRegex(@"near '(.*)' at line (\d+)\s*$", RegexOptions.Singleline)]
    private static partial Regex NearPattern();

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
        foreach (var owned in _owned)
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }

        // A request that still holds the gate releases it when its caller finishes: the gate stays usable for that.
        if (idle)
        {
            _gate.Release();
            _gate.Dispose();
        }

        _closing.Dispose();
    }
}
