using Dude.Sdk.Connections;
using Dude.Sdk.Metadata;

namespace Dude.Sdk.Debugging;

/// <summary>One frame of a paused routine's call stack (0 is the innermost).</summary>
public sealed record DebugFrame(int Level, string Routine, string RoutineId, int Line, string Arguments);

/// <summary>A variable of the selected frame: an argument or a local, with its type and value (null for SQL NULL).</summary>
public sealed record DebugVariable(string Name, bool IsArgument, string Type, string? Value, int Line);

/// <summary>Where a debug session stands: paused at a line (with stack, variables and source), or finished.</summary>
public sealed record DebugState
{
    public bool Finished { get; init; }

    /// <summary>The frames, innermost first; empty when finished.</summary>
    public IReadOnlyList<DebugFrame> Stack { get; init; } = [];

    /// <summary>The frame whose line, variables and source are shown.</summary>
    public int SelectedFrame { get; init; }

    public IReadOnlyList<DebugVariable> Variables { get; init; } = [];

    /// <summary>Source of the selected frame's routine, as the debugger numbers its lines (line 1 is the first line).</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>The routine's result once finished.</summary>
    public string? Result { get; init; }

    /// <summary>The error the routine ended with, if any.</summary>
    public string? Error { get; init; }

    public DebugFrame? Frame => SelectedFrame < Stack.Count ? Stack[SelectedFrame] : null;
}

/// <summary>A routine being debugged: stepping, breakpoints, frames and variables. Calls run one at a time.</summary>
public interface IDebugSession : IAsyncDisposable
{
    DebugState State { get; }

    Task<DebugState> StepIntoAsync(CancellationToken cancellationToken = default);

    Task<DebugState> StepOverAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs until the current routine returns to its caller (or the session ends).</summary>
    Task<DebugState> StepOutAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs to the next breakpoint, or to the end.</summary>
    Task<DebugState> ContinueAsync(CancellationToken cancellationToken = default);

    /// <summary>Shows another frame of the stack (its line, variables and source).</summary>
    Task<DebugState> SelectFrameAsync(int level, CancellationToken cancellationToken = default);

    Task<bool> SetBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default);

    Task<bool> ClearBreakpointAsync(string routineId, int line, CancellationToken cancellationToken = default);

    /// <summary>Gives a variable of the selected frame a new value.</summary>
    Task<DebugState> SetVariableAsync(string name, string value, CancellationToken cancellationToken = default);

    /// <summary>Aborts the routine; the session ends.</summary>
    Task<DebugState> StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>A driver that debugs routines on its server (PostgreSQL: PL/pgSQL through the pldebugger extension).</summary>
public interface IRoutineDebugger
{
    /// <summary>Whether the routine can be debugged (its language is supported).</summary>
    bool CanDebug(DbObject routine);

    /// <summary>The arguments the routine takes: names (may be empty) and types.</summary>
    IReadOnlyList<(string Name, string Type)> Parameters(DbObject routine);

    /// <summary>The statement that calls the routine with these argument values (null is SQL NULL).</summary>
    string CallSql(DbObject routine, IReadOnlyList<string?> arguments);

    /// <summary>Calls the routine on its own connections and pauses at its first line.</summary>
    Task<IDebugSession> StartAsync(ConnectionSettings settings, DbObject routine, IReadOnlyList<string?> arguments, CancellationToken cancellationToken = default);
}
