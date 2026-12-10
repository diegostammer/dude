using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Scripting;

namespace Dude.App.ViewModels;

/// <summary>A problem PowerShell Editor Services found in a script; <see cref="Line"/> and <see cref="Column"/> are 1-based.</summary>
public sealed record ScriptProblem(int Line, int Column, int EndLine, int EndColumn, ScriptSeverity Severity, string Message, string? Source)
{
    /// <summary>"Warning · line 3:1 · message (source)", as the problem list shows it.</summary>
    public string Label => Loc.Instance.Format("PowerShell.Problem", Loc.Instance["PowerShell.Severity." + Severity], Line, Column, Message)
        + (Source is null ? string.Empty : $" ({Source})");
}

/// <summary>A frame of the paused script's call stack.</summary>
public sealed record ScriptFrameRow(DebugFrameInfo Frame)
{
    public string Label => Frame.Path is null ? Frame.Name : $"{Frame.Name} · {Path.GetFileName(Frame.Path)}:{Frame.Line}";
}

/// <summary>A variable of the paused script.</summary>
public sealed record ScriptVariableRow(string Name, string Value, string? Type);

/// <summary>
/// A PowerShell script open in a file tab (.ps1, .psm1, .psd1): completion, hover help and problems from PowerShell
/// Editor Services, breakpoints, debugging (continue, step over, into and out, the call stack and variables), and
/// running the script or the selection in the terminal.
/// </summary>
public sealed partial class PowerShellScriptViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action<string, IReadOnlyList<string>> _runInTerminal;
    private readonly DispatcherTimer _changes;
    private LanguageClient? _server;
    private string? _openPath;
    private bool _opening;
    private DebugAdapterClient? _debugger;
    private int _thread = 1;

    /// <param name="runInTerminal">Runs lines with the given pwsh in the terminal tool window.</param>
    public PowerShellScriptViewModel(FileDocumentViewModel file, AppServices services, Action<string, IReadOnlyList<string>> runInTerminal)
    {
        ArgumentNullException.ThrowIfNull(file);
        File = file;
        _services = services;
        _runInTerminal = runInTerminal;
        _changes = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, (_, _) => _ = FlushAsync());
        file.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileDocumentViewModel.Text) && _server is not null)
            {
                _changes.Stop();
                _changes.Start();
            }
        };
        Breakpoints.CollectionChanged += (_, _) => _ = SendBreakpointsAsync();
    }

    /// <summary>A PowerShell script, by its extension.</summary>
    public static bool IsScript(string? path) => Path.GetExtension(path)?.ToUpperInvariant() is ".PS1" or ".PSM1" or ".PSD1";

    public FileDocumentViewModel File { get; }

    // ---- Language server --------------------------------------------------------------------------

    /// <summary>What the editor's help is doing: starting, or what is missing; null when it is ready.</summary>
    [ObservableProperty]
    public partial string? LanguageStatus { get; private set; }

    /// <summary>The problems PowerShell Editor Services found, by line.</summary>
    public ObservableCollection<ScriptProblem> Problems { get; } = [];

    /// <summary>Raised when the problems change (the editor underlines them again).</summary>
    public event EventHandler? ProblemsChanged;

    /// <summary>Choosing a problem moves the caret to it.</summary>
    [ObservableProperty]
    public partial ScriptProblem? SelectedProblem { get; set; }

    partial void OnSelectedProblemChanged(ScriptProblem? value)
    {
        if (value is not null)
        {
            File.GoTo($"{value.Line}:{value.Column}");
        }
    }

    /// <summary>Opens the script in the language server (when the editor shows it); it starts the server when needed.</summary>
    public async Task OpenAsync()
    {
        if (_server is not null || _opening || File.Path is not { } path)
        {
            return;
        }

        _opening = true;
        LanguageStatus = Loc.Instance["PowerShell.Starting"];
        _services.PowerShell.Diagnostics += OnDiagnostics;
        _services.PowerShell.Restarted += OnRestarted;
        var server = await _services.PowerShell.ServerAsync().ConfigureAwait(true);
        _opening = false;
        if (server is null)
        {
            LanguageStatus = PowerShellLanguage.Problem(_services.PowerShell.Setup) ?? Loc.Instance["PowerShell.ServerFailed"];
            return;
        }

        _server = server;
        _openPath = path;
        LanguageStatus = await Try(() => server.OpenAsync(path, File.Text)).ConfigureAwait(true) ? null : Loc.Instance["PowerShell.ServerFailed"];
    }

    /// <summary>The script leaves the editor: debugging stops and the language server forgets it.</summary>
    public void Close()
    {
        _services.PowerShell.Diagnostics -= OnDiagnostics;
        _services.PowerShell.Restarted -= OnRestarted;
        _changes.Stop();
        _ = StopDebuggingAsync();
        if (_server is { } server)
        {
            _server = null;
            _ = Try(() => server.CloseAsync(_openPath!));
        }
    }

    private void OnRestarted(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        _server = null;
        Problems.Clear();
        ProblemsChanged?.Invoke(this, EventArgs.Empty);
        _ = OpenAsync();
    });

    private void OnDiagnostics(object? sender, PublishedDiagnostics published) => Dispatcher.UIThread.Post(() =>
    {
        if (!string.Equals(published.Path, _openPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Problems.Clear();
        foreach (var d in published.Diagnostics.OrderBy(d => d.Line).ThenBy(d => d.Column))
        {
            Problems.Add(new ScriptProblem(d.Line + 1, d.Column + 1, d.EndLine + 1, d.EndColumn + 1, d.Severity, d.Message, d.Source));
        }

        ProblemsChanged?.Invoke(this, EventArgs.Empty);
    });

    /// <summary>Sends the text typed since the last time to the language server.</summary>
    public async Task FlushAsync()
    {
        _changes.Stop();
        if (_server is { } server)
        {
            await Try(() => server.ChangeAsync(_openPath!, File.Text)).ConfigureAwait(true);
        }
    }

    /// <summary>What can be typed at <paramref name="offset"/>.</summary>
    public async Task<IReadOnlyList<CompletionEntry>> CompleteAsync(int offset)
    {
        if (_server is not { } server)
        {
            return [];
        }

        await FlushAsync().ConfigureAwait(true);
        var (line, column) = Position(File.Text, offset);
        IReadOnlyList<CompletionEntry> items = [];
        await Try(async () => items = await server.CompleteAsync(_openPath!, line, column).ConfigureAwait(true)).ConfigureAwait(true);
        return items;
    }

    /// <summary>Help about what is at <paramref name="offset"/> (a command's syntax, a variable's type), or null.</summary>
    public async Task<string?> HoverAsync(int offset)
    {
        if (_server is not { } server)
        {
            return null;
        }

        await FlushAsync().ConfigureAwait(true);
        var (line, column) = Position(File.Text, offset);
        string? help = null;
        await Try(async () => help = await server.HoverAsync(_openPath!, line, column).ConfigureAwait(true)).ConfigureAwait(true);
        return help;
    }

    /// <summary>The 0-based line and column of <paramref name="offset"/>.</summary>
    public static (int Line, int Column) Position(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        offset = Math.Clamp(offset, 0, text.Length);
        var lineStart = offset == 0 ? 0 : text.LastIndexOf('\n', offset - 1) + 1;

        return (text.AsSpan(0, lineStart).Count('\n'), offset - lineStart);
    }

    /// <summary>The offset of a 0-based line and column (kept inside the text).</summary>
    public static int Offset(string text, int line, int column)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = 0;
        for (var i = 0; i < line && start <= text.Length; i++)
        {
            var next = text.IndexOf('\n', start);
            start = next < 0 ? text.Length + 1 : next + 1;
        }

        start = Math.Min(start, text.Length);
        var end = text.IndexOf('\n', start);
        return start + Math.Min(Math.Max(0, column), (end < 0 ? text.Length : end) - start);
    }

    /// <summary>Runs a request to a language server or debug adapter; false (and nothing else) when it failed.</summary>
    private static async Task<bool> Try(Func<Task> request)
    {
        try
        {
            await request().ConfigureAwait(true);
            return true;
        }
        catch (Exception e) when (e is ScriptServiceException or OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    // ---- Running in the terminal --------------------------------------------------------------------

    /// <summary>Runs the script (saved first) in PowerShell 7 in the terminal.</summary>
    [RelayCommand]
    public void Run()
    {
        if (Pwsh() is { } pwsh && SaveFirst())
        {
            _runInTerminal(pwsh, ["& " + PowerShellTools.Quote(File.Path!)]);
        }
    }

    /// <summary>Runs the selection (or the caret's line) in PowerShell 7 in the terminal.</summary>
    [RelayCommand]
    public void RunSelection()
    {
        if (Pwsh() is not { } pwsh)
        {
            return;
        }

        var text = File.Text;
        var (start, end) = (Math.Min(File.SelectionStart, File.SelectionEnd), Math.Max(File.SelectionStart, File.SelectionEnd));
        if (start == end)
        {
            var (line, _) = Position(text, File.CaretIndex);
            start = Offset(text, line, 0);
            end = Offset(text, line, int.MaxValue);
        }

        // A blank line ends what a block (if, foreach, function…) started.
        _runInTerminal(pwsh, [.. text[Math.Clamp(start, 0, text.Length)..Math.Clamp(end, 0, text.Length)].Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'), string.Empty]);
    }

    private string? Pwsh()
    {
        if (_services.PowerShell.Setup.Executable is { } pwsh)
        {
            return pwsh;
        }

        Status(Loc.Instance.Format("PowerShell.NoPwsh", PowerShellTools.InstallUrl), error: true);
        return null;
    }

    private bool SaveFirst()
    {
        if (!File.IsModified || File.Save())
        {
            return true;
        }

        Status(File.Error, error: true);
        return false;
    }

    // ---- Debugging --------------------------------------------------------------------------------

    /// <summary>Lines (1-based) where the script pauses when debugged.</summary>
    public ObservableCollection<int> Breakpoints { get; } = [];

    /// <summary>Sets or clears the breakpoint on a line (1-based).</summary>
    public void ToggleBreakpoint(int line)
    {
        if (!Breakpoints.Remove(line))
        {
            var at = Breakpoints.Count(b => b < line);
            Breakpoints.Insert(at, line);
        }
    }

    /// <summary>A debugging session runs (paused or not).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanStep))]
    public partial bool IsDebugging { get; private set; }

    /// <summary>The script waits at a breakpoint or after a step.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(CanStep))]
    public partial bool IsPaused { get; private set; }

    /// <summary>Starting is possible, or continuing a paused script.</summary>
    public bool CanStart => !IsDebugging || IsPaused;

    public bool CanStep => IsDebugging && IsPaused;

    /// <summary>The line (1-based) where the script is paused, when it is in this file.</summary>
    [ObservableProperty]
    public partial int? CurrentLine { get; private set; }

    [ObservableProperty]
    public partial string? DebugStatus { get; private set; }

    [ObservableProperty]
    public partial bool DebugStatusIsError { get; private set; }

    public ObservableCollection<ScriptFrameRow> Stack { get; } = [];

    /// <summary>The frame whose scopes and variables are shown (the top one when the script pauses).</summary>
    [ObservableProperty]
    public partial ScriptFrameRow? SelectedFrame { get; set; }

    partial void OnSelectedFrameChanged(ScriptFrameRow? value)
    {
        if (value is not null)
        {
            _ = LoadFrameAsync(value);
        }
    }

    public ObservableCollection<DebugScopeInfo> Scopes { get; } = [];

    /// <summary>The scope whose variables are shown (Local when the frame has one).</summary>
    [ObservableProperty]
    public partial DebugScopeInfo? SelectedScope { get; set; }

    partial void OnSelectedScopeChanged(DebugScopeInfo? value)
    {
        if (value is not null)
        {
            _ = LoadVariablesAsync(value);
        }
    }

    public ObservableCollection<ScriptVariableRow> Variables { get; } = [];

    private void Status(string? text, bool error = false)
    {
        DebugStatus = text;
        DebugStatusIsError = error;
    }

    /// <summary>Starts debugging the script (saved first), or continues it when it is paused.</summary>
    [RelayCommand]
    public async Task StartDebuggingAsync()
    {
        if (IsPaused)
        {
            await ContinueAsync().ConfigureAwait(true);
            return;
        }

        var setup = _services.PowerShell.Setup;
        if (IsDebugging || File.Path is not { } path)
        {
            return;
        }

        if (PowerShellLanguage.Problem(setup) is { } problem)
        {
            Status(problem, error: true);
            return;
        }

        if (!SaveFirst())
        {
            return;
        }

        var folder = Path.GetDirectoryName(path)!;
        DebugAdapterClient client;
        try
        {
            client = _services.PowerShell.StartDebugging(setup, folder);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Status(e.Message, error: true);
            return;
        }

        _debugger = client;
        IsDebugging = true;
        Status(Loc.Instance["PowerShell.DebugStarting"]);
        client.Stopped += (_, stopped) => Dispatcher.UIThread.Post(() => _ = OnStoppedAsync(client, stopped));
        client.Terminated += (_, _) => Dispatcher.UIThread.Post(() => Ended(client, Loc.Instance["PowerShell.DebugFinished"]));
        client.Closed += (_, _) => Dispatcher.UIThread.Post(() => Ended(client, Loc.Instance["PowerShell.DebugFinished"]));
        var started = await Try(async () =>
        {
            await client.InitializeAsync().ConfigureAwait(true);
            await client.LaunchAsync(path, folder).ConfigureAwait(true);
            await client.Initialized.WaitAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(true);
            await client.SetBreakpointsAsync(path, Breakpoints).ConfigureAwait(true);
            await client.ConfigurationDoneAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
        if (!started)
        {
            Ended(client, Loc.Instance["PowerShell.DebugFailed"], error: true);
        }
        else if (client == _debugger && !IsPaused)
        {
            Status(Loc.Instance["PowerShell.DebugRunning"]);
        }
    }

    private async Task SendBreakpointsAsync()
    {
        if (_debugger is { } client)
        {
            await Try(() => client.SetBreakpointsAsync(File.Path!, Breakpoints)).ConfigureAwait(true);
        }
    }

    private async Task OnStoppedAsync(DebugAdapterClient client, DebugStopped stopped)
    {
        // The pause shows once its call stack is known: a step taken before that would be overtaken by the stack's late
        // answer, which would put the old line back on screen.
        IReadOnlyList<DebugFrameInfo> frames = [];
        await Try(async () => frames = await client.StackTraceAsync(stopped.ThreadId).ConfigureAwait(true)).ConfigureAwait(true);
        if (client != _debugger)
        {
            return;
        }

        _thread = stopped.ThreadId;
        IsPaused = true;
        Status(Loc.Instance.Format("PowerShell.Paused", stopped.Reason));
        Stack.Clear();
        foreach (var frame in frames)
        {
            Stack.Add(new ScriptFrameRow(frame));
        }

        SelectedFrame = Stack.FirstOrDefault();
    }

    private async Task LoadFrameAsync(ScriptFrameRow row)
    {
        CurrentLine = string.Equals(row.Frame.Path, File.Path, StringComparison.OrdinalIgnoreCase) ? row.Frame.Line : null;
        if (_debugger is not { } client)
        {
            return;
        }

        IReadOnlyList<DebugScopeInfo> scopes = [];
        await Try(async () => scopes = await client.ScopesAsync(row.Frame.Id).ConfigureAwait(true)).ConfigureAwait(true);
        Scopes.Clear();
        Variables.Clear();
        foreach (var scope in scopes)
        {
            Scopes.Add(scope);
        }

        SelectedScope = Scopes.FirstOrDefault(s => s.Name == "Local") ?? Scopes.FirstOrDefault();
    }

    private async Task LoadVariablesAsync(DebugScopeInfo scope)
    {
        if (_debugger is not { } client)
        {
            return;
        }

        IReadOnlyList<DebugVariableInfo> variables = [];
        await Try(async () => variables = await client.VariablesAsync(scope.Reference).ConfigureAwait(true)).ConfigureAwait(true);
        Variables.Clear();
        foreach (var variable in variables)
        {
            Variables.Add(new ScriptVariableRow(variable.Name, variable.Value, variable.Type));
        }
    }

    [RelayCommand]
    public Task ContinueAsync() => ResumeAsync((client, thread) => client.ContinueAsync(thread));

    [RelayCommand]
    public Task StepOverAsync() => ResumeAsync((client, thread) => client.StepOverAsync(thread));

    [RelayCommand]
    public Task StepIntoAsync() => ResumeAsync((client, thread) => client.StepIntoAsync(thread));

    [RelayCommand]
    public Task StepOutAsync() => ResumeAsync((client, thread) => client.StepOutAsync(thread));

    private async Task ResumeAsync(Func<DebugAdapterClient, int, Task> resume)
    {
        if (_debugger is not { } client || !IsPaused)
        {
            return;
        }

        ClearPause();
        Status(Loc.Instance["PowerShell.DebugRunning"]);
        if (!await Try(() => resume(client, _thread)).ConfigureAwait(true))
        {
            Ended(client, Loc.Instance["PowerShell.DebugFailed"], error: true);
        }
    }

    /// <summary>Ends the debugging session (and the script).</summary>
    [RelayCommand]
    public async Task StopDebuggingAsync()
    {
        if (_debugger is not { } client)
        {
            return;
        }

        // The session is over from here on: what the adapter still reports about it is ignored.
        Finish(Loc.Instance["PowerShell.DebugStopped"]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Try(() => client.DisconnectAsync(timeout.Token)).ConfigureAwait(true);
        await client.DisposeAsync().ConfigureAwait(true);
    }

    private void ClearPause()
    {
        IsPaused = false;
        CurrentLine = null;
        SelectedFrame = null;
        SelectedScope = null;
        Stack.Clear();
        Scopes.Clear();
        Variables.Clear();
    }

    private void Ended(DebugAdapterClient client, string status, bool error = false)
    {
        if (client != _debugger)
        {
            return;
        }

        Finish(status, error);
        _ = client.DisposeAsync().AsTask();
    }

    private void Finish(string status, bool error = false)
    {
        _debugger = null;
        ClearPause();
        IsDebugging = false;
        Status(status, error);
    }
}
