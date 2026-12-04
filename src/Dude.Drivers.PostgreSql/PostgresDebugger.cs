using System.Globalization;
using System.Text;
using Dude.Sdk.Connections;
using Dude.Sdk.Debugging;
using Dude.Sdk.Metadata;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// Debugs PL/pgSQL routines through the pldebugger extension (pldbgapi): a target connection calls the routine after
/// asking to stop in it, and a proxy connection attaches to it to step, set breakpoints and read frames and variables.
/// The server needs the extension installed and plugin_debugger in shared_preload_libraries.
/// </summary>
public sealed class PostgresDebugger : IRoutineDebugger
{
    public static PostgresDebugger Instance { get; } = new();

    /// <summary>Type names made of several words, which a parameter list does not separate from a parameter name.</summary>
    private static readonly string[] MultiWordTypes =
        ["character varying", "double precision", "timestamp with", "timestamp without", "time with", "time without", "bit varying", "national character"];

    private static readonly string[] Modes = ["IN", "OUT", "INOUT", "VARIADIC"];

    public bool CanDebug(DbObject routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        return routine.Kind is ObjectKind.Function or ObjectKind.Procedure && routine.Id is not null
            && string.Equals(routine.Routine?.Language, "plpgsql", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<(string Name, string Type)> Parameters(DbObject routine)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var result = new List<(string, string)>();
        foreach (var part in SplitTopLevel(routine.Routine?.Arguments ?? string.Empty))
        {
            var text = part.Trim();
            var words = text.Split(' ', 2);
            if (words.Length == 2 && Modes.Contains(words[0].ToUpperInvariant()))
            {
                text = words[1];
            }

            var multiWord = MultiWordTypes.Any(t => text.StartsWith(t, StringComparison.OrdinalIgnoreCase));
            var space = text.IndexOf(' ', StringComparison.Ordinal);
            result.Add(space < 0 || multiWord ? (string.Empty, text) : (text[..space], text[(space + 1)..].Trim()));
        }

        return result;
    }

    public string CallSql(DbObject routine, IReadOnlyList<string?> arguments)
    {
        ArgumentNullException.ThrowIfNull(routine);
        ArgumentNullException.ThrowIfNull(arguments);
        var parameters = Parameters(routine);
        var values = parameters.Select((p, i) => i < arguments.Count && arguments[i] is { } value
            ? $"{PostgresDialect.Instance.StringLiteral(value)}::{p.Type}"
            : "NULL");
        var call = $"{PostgresDdl.Name(routine)}({string.Join(", ", values)})";
        return routine.Kind == ObjectKind.Procedure ? $"CALL {call}" : $"SELECT * FROM {call}";
    }

    public async Task<IDebugSession> StartAsync(ConnectionSettings settings, DbObject routine, IReadOnlyList<string?> arguments, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(routine);
        if (!CanDebug(routine))
        {
            throw new NotSupportedException($"{routine.Name} is not a PL/pgSQL routine; only PL/pgSQL can be debugged.");
        }

        var call = CallSql(routine, arguments);
        var builder = PostgresDriver.ConnectionString(settings with { ApplicationName = "DUDE debugger" });
        var target = new NpgsqlConnection(builder.ConnectionString);
        var proxy = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await target.OpenAsync(cancellationToken).ConfigureAwait(false);
            await proxy.OpenAsync(cancellationToken).ConfigureAwait(false);
            var schema = await ExtensionSchemaAsync(target, cancellationToken).ConfigureAwait(false);
            var session = new PostgresDebugSession(target, proxy, schema);
            await session.StartAsync(uint.Parse(routine.Id!, CultureInfo.InvariantCulture), call, cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await target.DisposeAsync().ConfigureAwait(false);
            await proxy.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The schema of pldbgapi, creating the extension when it is available but not created yet.</summary>
    private static async Task<string> ExtensionSchemaAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        const string Find = "SELECT n.nspname FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'pldbgapi'";
        await using (var find = new NpgsqlCommand(Find, connection))
        {
            if (await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string schema)
            {
                return schema;
            }
        }

        try
        {
            await using var create = new NpgsqlCommand("CREATE EXTENSION pldbgapi", connection);
            await create.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException e)
        {
            throw new NotSupportedException(
                $"The server has no PL/pgSQL debugger: install the pldebugger extension and add plugin_debugger to shared_preload_libraries ({e.MessageText}).", e);
        }

        await using var again = new NpgsqlCommand(Find, connection);
        return (string)(await again.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Splits an argument list at its top-level commas (types such as numeric(10,2) keep theirs).</summary>
    internal static IEnumerable<string> SplitTopLevel(string text)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] switch
            {
                '(' => 1,
                ')' => -1,
                _ => 0,
            };
            if (text[i] == ',' && depth == 0)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }

        if (text[start..].Trim().Length > 0)
        {
            yield return text[start..];
        }
    }
}

/// <summary>One debugging session of pldebugger: the target connection runs the routine, the proxy connection drives it.</summary>
internal sealed class PostgresDebugSession(NpgsqlConnection target, NpgsqlConnection proxy, string schema) : IDebugSession
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<uint, string> _sources = [];
    private readonly string _api = PostgresDialect.Instance.QuoteIfNeeded(schema) + ".";
    private Task<(string? Result, string? Error)> _run = Task.FromResult<(string?, string?)>((null, null));
    private int _session;

    public DebugState State { get; private set; } = new();

    /// <summary>Asks the target to stop in the routine, calls it, attaches the proxy and waits at the first line.</summary>
    internal async Task StartAsync(uint routine, string call, CancellationToken cancellationToken)
    {
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        target.Notice += (_, e) =>
        {
            if (e.Notice.MessageText.StartsWith("PLDBGBREAK:", StringComparison.Ordinal))
            {
                port.TrySetResult(int.Parse(e.Notice.MessageText[11..], CultureInfo.InvariantCulture));
            }
        };
        await using (var debug = new NpgsqlCommand($"SELECT {_api}plpgsql_oid_debug($1)", target))
        {
            debug.Parameters.Add(new NpgsqlParameter { Value = routine, DataTypeName = "oid" });
            await debug.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _run = RunTargetAsync(call);
        if (await Task.WhenAny(port.Task, _run).ConfigureAwait(false) != port.Task)
        {
            var (result, error) = await _run.ConfigureAwait(false);
            throw new InvalidOperationException(
                $"The routine ran without stopping in the debugger (is plugin_debugger in shared_preload_libraries?). {error ?? result}".TrimEnd());
        }

        _session = await ScalarAsync<int>($"SELECT {_api}pldbg_attach_to_port($1)", cancellationToken, await port.Task.ConfigureAwait(false)).ConfigureAwait(false);
        State = await AdvanceAsync("pldbg_wait_for_breakpoint", cancellationToken).ConfigureAwait(false);
    }

    public Task<DebugState> StepIntoAsync(CancellationToken cancellationToken = default) => LockedAsync(() => AdvanceAsync("pldbg_step_into", cancellationToken));

    public Task<DebugState> StepOverAsync(CancellationToken cancellationToken = default) => LockedAsync(() => AdvanceAsync("pldbg_step_over", cancellationToken));

    public Task<DebugState> ContinueAsync(CancellationToken cancellationToken = default) => LockedAsync(() => AdvanceAsync("pldbg_continue", cancellationToken));

    public Task<DebugState> StepOutAsync(CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        var depth = State.Stack.Count;
        var state = State;
        while (!state.Finished && state.Stack.Count >= depth)
        {
            state = await AdvanceAsync("pldbg_step_over", cancellationToken).ConfigureAwait(false);
        }

        return state;
    });

    public Task<DebugState> SelectFrameAsync(int level, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        if (State.Finished || level < 0 || level >= State.Stack.Count)
        {
            return State;
        }

        await ScalarAsync<object>($"SELECT func FROM {_api}pldbg_select_frame($1, $2)", cancellationToken, _session, level).ConfigureAwait(false);
        return State = await LoadAsync(level, cancellationToken).ConfigureAwait(false);
    });

    public Task<bool> SetBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default) =>
        BreakpointAsync("pldbg_set_breakpoint", routineId, line, cancellationToken);

    public Task<bool> ClearBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default) =>
        BreakpointAsync("pldbg_drop_breakpoint", routineId, line, cancellationToken);

    private Task<bool> BreakpointAsync(string function, string routineId, int line, CancellationToken cancellationToken) => LockedAsync(async () =>
        !State.Finished && await ScalarAsync<bool>($"SELECT {_api}{function}($1, $2, $3)", cancellationToken, _session,
            uint.Parse(routineId, CultureInfo.InvariantCulture), line).ConfigureAwait(false));

    public Task<DebugState> SetVariableAsync(string name, string value, CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        if (State.Finished)
        {
            return State;
        }

        if (!await ScalarAsync<bool>($"SELECT {_api}pldbg_deposit_value($1, $2, -1, $3)", cancellationToken, _session, name, value).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"{name} cannot be set to {value}.");
        }

        return State = await LoadAsync(State.SelectedFrame, cancellationToken).ConfigureAwait(false);
    });

    public Task<DebugState> StopAsync(CancellationToken cancellationToken = default) => LockedAsync(async () =>
    {
        if (!State.Finished)
        {
            await using var abort = new NpgsqlCommand($"SELECT * FROM {_api}pldbg_abort_target($1)", proxy);
            abort.Parameters.Add(new NpgsqlParameter { Value = _session });
            await abort.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            State = await FinishAsync().ConfigureAwait(false);
        }

        return State;
    });

    public async ValueTask DisposeAsync()
    {
        if (!State.Finished && _session != 0)
        {
            try
            {
                await StopAsync().ConfigureAwait(false);
            }
            catch (NpgsqlException)
            {
                // The connections close below anyway.
            }
        }

        await proxy.DisposeAsync().ConfigureAwait(false);
        await target.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> action)
    {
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

    /// <summary>Runs one pldebugger step; when the target ends meanwhile, the session is finished.</summary>
    private async Task<DebugState> AdvanceAsync(string function, CancellationToken cancellationToken)
    {
        if (State.Finished && _session != 0)
        {
            return State;
        }

        try
        {
            await ScalarAsync<object>($"SELECT func FROM {_api}{function}($1)", cancellationToken, _session).ConfigureAwait(false);
        }
        catch (PostgresException e) when (e.SqlState == "08006")
        {
            // pldebugger reports that the target closed its side: the routine returned (or failed).
            return State = await FinishAsync().ConfigureAwait(false);
        }

        return State = await LoadAsync(0, cancellationToken).ConfigureAwait(false);
    }

    private async Task<DebugState> FinishAsync()
    {
        var (result, error) = await _run.ConfigureAwait(false);
        return new DebugState { Finished = true, Result = result, Error = error };
    }

    /// <summary>Reads the stack, the variables of <paramref name="level"/> and its routine's source.</summary>
    private async Task<DebugState> LoadAsync(int level, CancellationToken cancellationToken)
    {
        var stack = new List<DebugFrame>();
        await using (var frames = new NpgsqlCommand($"SELECT level, targetname, func, linenumber, args FROM {_api}pldbg_get_stack($1) ORDER BY level", proxy))
        {
            frames.Parameters.Add(new NpgsqlParameter { Value = _session });
            await using var reader = await frames.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                stack.Add(new DebugFrame(reader.GetInt32(0), reader.GetString(1), ((uint)reader.GetValue(2)).ToString(CultureInfo.InvariantCulture), reader.GetInt32(3),
                    reader.IsDBNull(4) ? string.Empty : reader.GetString(4)));
            }
        }

        var variables = new List<DebugVariable>();
        await using (var vars = new NpgsqlCommand(
            $"SELECT name, varclass, linenumber, format_type(dtype, NULL), value FROM {_api}pldbg_get_variables($1)", proxy))
        {
            vars.Parameters.Add(new NpgsqlParameter { Value = _session });
            await using var reader = await vars.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var value = reader.IsDBNull(4) ? null : reader.GetString(4);
                variables.Add(new DebugVariable(reader.GetString(0), reader.GetString(1) == "A", reader.GetString(3), value == "NULL" ? null : value, reader.GetInt32(2)));
            }
        }

        var routine = uint.Parse(stack[level].RoutineId, CultureInfo.InvariantCulture);
        if (!_sources.TryGetValue(routine, out var source))
        {
            _sources[routine] = source = await ScalarAsync<string>($"SELECT {_api}pldbg_get_source($1, $2)", cancellationToken, _session, routine).ConfigureAwait(false);
        }

        return new DebugState { Stack = stack, SelectedFrame = level, Variables = variables, Source = source };
    }

    private async Task<T> ScalarAsync<T>(string sql, CancellationToken cancellationToken, params object[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, proxy);
        foreach (var value in parameters)
        {
            command.Parameters.Add(value is uint oid ? new NpgsqlParameter { Value = oid, DataTypeName = "oid" } : new NpgsqlParameter { Value = value });
        }

        return (T)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    /// <summary>Calls the routine on the target connection; returns its rows as text, or its error.</summary>
    private async Task<(string? Result, string? Error)> RunTargetAsync(string call)
    {
        try
        {
            await using var command = new NpgsqlCommand(call, target);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            var text = new StringBuilder();
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                text.AppendLine(string.Join(", ", values.Select(v => v is DBNull ? "NULL" : Convert.ToString(v, CultureInfo.InvariantCulture))));
            }

            return (text.ToString().TrimEnd(), null);
        }
        catch (PostgresException e)
        {
            return (null, e.MessageText);
        }
    }
}
