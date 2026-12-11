using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Debugging;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;

namespace Dude.App.ViewModels;

/// <summary>One line of the shown source, with its breakpoint and whether execution is paused there.</summary>
public sealed partial class DebugLine(int number, string text) : ObservableObject
{
    public int Number => number;

    public string Text => text;

    public string BreakpointLabel => Loc.Instance.Format("Debugger.BreakpointAt", number);

    [ObservableProperty]
    public partial bool IsBreakpoint { get; set; }

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}

/// <summary>A variable of the selected frame, whose value can be changed while paused.</summary>
public sealed partial class DebugVariableRow(DebugVariable variable) : ObservableObject
{
    public DebugVariable Variable => variable;

    public string Name => variable.Name;

    public string Type => variable.Type;

    public string Kind => Loc.Instance[variable.IsArgument ? "Debugger.Argument" : "Debugger.Local"];

    public string ValueLabel => Loc.Instance.Format("Debugger.ValueOf", variable.Name);

    public string SetLabel => Loc.Instance.Format("Debugger.SetValueOf", variable.Name);

    [ObservableProperty]
    public partial string Value { get; set; } = variable.Value ?? "NULL";
}

/// <summary>A frame of the call stack as shown in the stack panel.</summary>
public sealed record DebugFrameRow(DebugFrame Frame)
{
    public string Label => $"{Frame.Routine}  {Loc.Instance.Format("Debugger.Line", Frame.Line)}" + (Frame.Arguments.Length > 0 ? $"  ({Frame.Arguments})" : string.Empty);

    public override string ToString() => Label;
}

/// <summary>
/// The PL/pgSQL debugger tab: argument values, the routine's source with breakpoints and the current line, step into,
/// over and out, continue and stop, the call stack and the variables of the selected frame.
/// </summary>
public sealed partial class DebuggerDocumentViewModel : SourceDocument
{
    public const string KindName = "debugger";

    private readonly IRoutineDebugger _debugger;
    private readonly HashSet<(string Routine, int Line)> _breakpoints = [];

    /// <summary>The endpoint the session's connections reach the server through (none, or the last session's).</summary>
    private readonly List<ClientEndpoint> _endpoints = [];
    private IDebugSession? _session;
    private bool _selecting;

    public DebuggerDocumentViewModel(AppServices services, DataSource source, IRoutineDebugger debugger, DbObject routine,
        IReadOnlyList<RoutineArgument>? values = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}:{routine.Id}", Loc.Instance.Format("Debugger.Title", routine.Name))
    {
        _debugger = debugger;
        Routine = routine;
        Arguments = new RoutineArgumentsViewModel(debugger.Caller, routine, values ?? RoutineArgumentsViewModel.Remembered(services.SavedTasks, source, routine));
        Arguments.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CallSql));
        ShowSource(routine.Id ?? string.Empty, BodyOf(routine.Source), 0);
    }

    public DbObject Routine { get; }

    /// <summary>The argument form (the values the routine is called with).</summary>
    public RoutineArgumentsViewModel Arguments { get; }

    public ObservableCollection<DebugLine> Lines { get; } = [];

    public ObservableCollection<DebugFrameRow> Stack { get; } = [];

    public ObservableCollection<DebugVariableRow> Variables { get; } = [];

    /// <summary>The routine whose source is shown (breakpoints are set in it).</summary>
    public string ShownRoutineId { get; private set; } = string.Empty;

    /// <summary>The statement that calls the routine.</summary>
    public string CallSql => Arguments.CallSql;

    /// <summary>Raised to run the call in a query console, without debugging.</summary>
    public event EventHandler<string>? RunRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanStep))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanStep))]
    public partial bool IsPaused { get; set; }

    public bool CanStart => !IsRunning && !IsPaused;

    public bool CanStep => IsPaused && !IsRunning;

    [ObservableProperty]
    public partial DebugFrameRow? SelectedFrame { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [GeneratedRegex(@"\bAS\s+\$(\w*)\$(.*?)\$\1\$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex DollarBody();

    /// <summary>The routine's body as the debugger numbers it, from its CREATE statement.</summary>
    internal static string BodyOf(string? definition) =>
        definition is not null && DollarBody().Match(definition) is { Success: true } match ? match.Groups[2].Value : definition ?? string.Empty;

    private void ShowSource(string routineId, string source, int current)
    {
        ShownRoutineId = routineId;
        Lines.Clear();
        var number = 0;
        foreach (var text in source.Split('\n'))
        {
            number++;
            Lines.Add(new DebugLine(number, text.TrimEnd('\r'))
            {
                IsBreakpoint = _breakpoints.Contains((routineId, number)),
                IsCurrent = number == current,
            });
        }
    }

    /// <summary>Sets or clears the breakpoint on a line of the shown routine (at once when a session runs).</summary>
    [RelayCommand]
    public async Task ToggleBreakpoint(DebugLine? line)
    {
        if (line is null)
        {
            return;
        }

        var key = (ShownRoutineId, line.Number);
        var set = _breakpoints.Add(key);
        if (!set)
        {
            _breakpoints.Remove(key);
        }

        line.IsBreakpoint = set;
        if (_session is { State.Finished: false } session)
        {
            await (set ? session.SetBreakpointAsync(key.ShownRoutineId, key.Number) : session.ClearBreakpointAsync(key.ShownRoutineId, key.Number)).ConfigureAwait(true);
        }
    }

    /// <summary>Calls the routine on its own connections and pauses at its first line.</summary>
    [RelayCommand]
    public async Task Start()
    {
        if (!CanStart || !await Services.ConfirmCodeObjectAsync(Loc.Instance["Permissions.Run"], Routine.Name).ConfigureAwait(true))
        {
            return;
        }

        await Run(async () =>
        {
            // The session's connections go through the endpoint's tunnels, so it stays open as long as the session.
            var endpoint = await Services.Connections.OpenEndpointAsync(Source, Services.DataSources).ConfigureAwait(true);
            Arguments.Remember(Services.SavedTasks, Source);
            var starting = _debugger.StartAsync(endpoint.Settings, Routine, Arguments.Arguments);
            await Task.WhenAny(starting).ConfigureAwait(true);
            if (!starting.IsCompletedSuccessfully)
            {
                await endpoint.DisposeAsync().ConfigureAwait(true);
            }

            var session = await starting.ConfigureAwait(true);

            await CloseEndpointsAsync().ConfigureAwait(true);
            _endpoints.Add(endpoint);
            _session = session;
            foreach (var (routine, line) in _breakpoints)
            {
                await _session.SetBreakpointAsync(routine, line).ConfigureAwait(true);
            }

            return _session.State;
        }).ConfigureAwait(true);
    }

    /// <summary>Runs the call in a query console, without debugging.</summary>
    [RelayCommand]
    public void RunWithoutDebugging()
    {
        Arguments.Remember(Services.SavedTasks, Source);
        RunRequested?.Invoke(this, CallSql + ";");
    }

    [RelayCommand]
    public Task StepInto() => Step(s => s.StepIntoAsync());

    [RelayCommand]
    public Task StepOver() => Step(s => s.StepOverAsync());

    [RelayCommand]
    public Task StepOut() => Step(s => s.StepOutAsync());

    [RelayCommand]
    public Task Continue() => Step(s => s.ContinueAsync());

    /// <summary>Aborts the routine.</summary>
    [RelayCommand]
    public Task Stop() => Step(s => s.StopAsync());

    /// <summary>Gives a variable of the selected frame the value typed in its row.</summary>
    [RelayCommand]
    public Task SetVariable(DebugVariableRow? row) => row is null ? Task.CompletedTask : Step(s => s.SetVariableAsync(row.Name, row.Value));

    partial void OnSelectedFrameChanged(DebugFrameRow? value)
    {
        if (!_selecting && value is not null && CanStep)
        {
            _ = Step(s => s.SelectFrameAsync(value.Frame.Level));
        }
    }

    private Task Step(Func<IDebugSession, Task<DebugState>> action) =>
        CanStep && _session is { } session ? Run(() => action(session)) : Task.CompletedTask;

    private async Task Run(Func<Task<DebugState>> action)
    {
        IsRunning = true;
        IsBusy = true;
        Status = Loc.Instance["Debugger.Running"];
        StatusIsError = false;
        try
        {
            Show(await action().ConfigureAwait(true));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (Status, StatusIsError) = (Loc.Instance.Format("Backup.Failed", e.Message), true);
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
        }
    }

    private void Show(DebugState state)
    {
        IsPaused = !state.Finished;
        _selecting = true;
        Stack.Clear();
        foreach (var row in state.Stack)
        {
            Stack.Add(new DebugFrameRow(row));
        }

        SelectedFrame = Stack.ElementAtOrDefault(state.SelectedFrame);
        _selecting = false;
        Variables.Clear();
        foreach (var variable in state.Variables)
        {
            Variables.Add(new DebugVariableRow(variable));
        }

        if (state.Frame is { } frame)
        {
            ShowSource(frame.RoutineId, state.Source, frame.Line);
            Status = Loc.Instance.Format("Debugger.Paused", frame.Routine, frame.Line);
            return;
        }

        foreach (var line in Lines)
        {
            line.IsCurrent = false;
        }

        (Status, StatusIsError) = state.Error is { } error
            ? (Loc.Instance.Format("Debugger.Failed", error), true)
            : (Loc.Instance.Format("Debugger.Finished", state.Result), false);
    }

    /// <summary>Ends the session when the tab closes.</summary>
    public async ValueTask CloseSessionAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync().ConfigureAwait(true);
        }

        await CloseEndpointsAsync().ConfigureAwait(true);
    }

    /// <summary>Closes the endpoint (and its tunnels) of the last session.</summary>
    private async Task CloseEndpointsAsync()
    {
        foreach (var endpoint in _endpoints)
        {
            await endpoint.DisposeAsync().ConfigureAwait(true);
        }

        _endpoints.Clear();
    }

    public override Dictionary<string, string> CaptureState() => new()
    {
        ["values"] = string.Join('\u001f', Arguments.Rows.Select(a => a.UseDefault ? "\u001d" : a.IsNull ? "\u001e" : a.Value)),
    };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Arguments.Fill([.. state.GetValueOrDefault("values", string.Empty).Split('\u001f').Select(v => v switch
        {
            "\u001d" => new RoutineArgument(null, UseDefault: true),
            "\u001e" => new RoutineArgument(null),
            _ => new RoutineArgument(v),
        })]);
    }

    /// <summary>The routine a saved tab debugs: "debugger:{source}:{unique}:{oid}".</summary>
    public static string? RoutineIdOf(string id) => id.Split(':') is [_, _, _, var oid] ? oid : null;
}
