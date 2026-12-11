using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Platform;
using Dude.Core.Tasks;
using Dude.Sdk.Backup;
using Dude.Sdk.Connections;
using Dude.Sdk.Metadata;
using Dude.Tools.Backup;

namespace Dude.App.ViewModels;

/// <summary>An entry of a drop-down: a value with what the user reads.</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>How a backup or restore runs.</summary>
public enum BackupMethod
{
    /// <summary>pg_dump, pg_restore, psql or pg_dumpall.</summary>
    Native,

    /// <summary>DUDE writes or runs plain SQL itself.</summary>
    BuiltIn,
}

/// <summary>What a backup covers.</summary>
public enum BackupScope
{
    Database,
    Globals,
    Roles,
    Tablespaces,
}

/// <summary>A schema or table to back up, with its check box.</summary>
public sealed partial class DumpObjectChoice(string schema, string? table) : ObservableObject
{
    public string Schema => schema;

    public string? Table => table;

    public string Label => table is null ? schema : $"{schema}.{table}";

    public Avalonia.Thickness Indent => new(table is null ? 0 : 20, 0, 0, 0);

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>
/// The common part of the backup and restore tabs: native tools or the built-in way, where the tools run (this
/// computer, a Docker container, WSL), the generated command line (editable, copyable), saved tasks, and the run itself
/// as a background task with progress, a live log and cancel.
/// </summary>
public abstract partial class BackupToolDocument : SourceDocument
{
    /// <summary>Properties that are results, not options: changing them does not rebuild the command.</summary>
    private static readonly HashSet<string> Outputs =
    [
        nameof(Arguments), nameof(CommandText), nameof(ToolStatus), nameof(Log), nameof(Status), nameof(StatusIsError), nameof(IsRunning),
        nameof(Progress), nameof(IsIndeterminate), nameof(Title), nameof(IsBusy), nameof(SelectedTask), nameof(IsModified), nameof(CanRun),
        nameof(IsNative), nameof(IsLocal), nameof(IsDocker), nameof(IsWsl), nameof(Source), nameof(Color), nameof(TabColor), nameof(TabIcon),
        nameof(HasTabIcon), nameof(IsActive), nameof(Context), nameof(Owner), nameof(Factory), nameof(HasSelectedTask), nameof(ArgumentsEdited),
        nameof(Formats), nameof(Shows), nameof(Flags), "Consistencies", "ShowsConsistency", "CronLine", "Checks", "CanRestore", "Step",
    ];

    /// <summary>Where the last-used tool location is remembered (shared by backup and restore).</summary>
    private const string ToolsKey = "native-tools";

    private readonly StringBuilder _log = new();
    private BackgroundTask? _task;
    private bool _generating;
    private bool _ready;

    protected BackupToolDocument(AppServices services, DataSource source, string kind, string id, string title)
        : base(services, source, kind, id, title)
    {
        Methods = [new(BackupMethod.Native, Loc.Instance["Backup.Native"]), new(BackupMethod.BuiltIn, Loc.Instance["Backup.BuiltIn"])];
        Hosts = [new(ToolHost.Local, Loc.Instance["Backup.Host.Local"]), new(ToolHost.Docker, Loc.Instance["Backup.Host.Docker"]), new(ToolHost.Wsl, Loc.Instance["Backup.Host.Wsl"])];
        Method = Methods[0];
        Host = Hosts[0];
        foreach (var task in services.SavedTasks.For(kind))
        {
            SavedTasks.Add(task);
        }
    }

    /// <summary>Asks for a text (title, initial text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>The platform's file pickers.</summary>
    public IFileDialogs? FileDialogs { get; set; }

    /// <summary>Raised to put text on the clipboard.</summary>
    public event EventHandler<string>? CopyRequested;

    /// <summary>Raised when a run finished successfully (the explorer refreshes the data source).</summary>
    public event EventHandler? Finished;

    protected bool Windows => Services.Platform.Os == OsFamily.Windows;

    // ---- Method and tools -----------------------------------------------------------------------

    public IReadOnlyList<Choice<BackupMethod>> Methods { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNative), nameof(Shows))]
    public partial Choice<BackupMethod> Method { get; set; }

    public bool IsNative => Method.Value == BackupMethod.Native;

    public IReadOnlyList<Choice<ToolHost>> Hosts { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocal), nameof(IsDocker), nameof(IsWsl))]
    public partial Choice<ToolHost> Host { get; set; }

    public bool IsLocal => Host.Value == ToolHost.Local;

    public bool IsDocker => Host.Value == ToolHost.Docker;

    public bool IsWsl => Host.Value == ToolHost.Wsl;

    /// <summary>Folder of the tools (empty: PATH); locally also a \\wsl$ path.</summary>
    [ObservableProperty]
    public partial string ToolsFolder { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Container { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Distribution { get; set; } = string.Empty;

    /// <summary>The server's host as the tools see it (empty: the data source's), e.g. "localhost" inside its container.</summary>
    [ObservableProperty]
    public partial string ToolHostName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ToolPort { get; set; } = string.Empty;

    /// <summary>Docker: a file on this computer copied out of (backup) or into (restore) the container.</summary>
    [ObservableProperty]
    public partial string CopyPath { get; set; } = string.Empty;

    /// <summary>Whether the tool was found (local runs only).</summary>
    [ObservableProperty]
    public partial string ToolStatus { get; set; } = string.Empty;

    protected ToolLocation Location => new()
    {
        Host = Host.Value,
        Folder = ToolsFolder,
        Container = Container,
        Distribution = Distribution,
    };

    // ---- Command --------------------------------------------------------------------------------

    /// <summary>The tool's arguments; the user may edit them (then they are used as typed until reset).</summary>
    [ObservableProperty]
    public partial string Arguments { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ArgumentsEdited { get; set; }

    /// <summary>The whole command as it would run in a terminal (without the password).</summary>
    [ObservableProperty]
    public partial string CommandText { get; set; } = string.Empty;

    partial void OnArgumentsChanged(string value)
    {
        if (!_generating)
        {
            ArgumentsEdited = true;
            Refresh();
        }
    }

    /// <summary>The command for <paramref name="settings"/> with the current options, or null when the tool cannot run (built-in only).</summary>
    protected abstract NativeCommand? BuildCommand(ConnectionSettings settings);

    /// <summary>The database the tools connect to.</summary>
    protected virtual string? Database => Source.Database;

    /// <summary>Connection settings for the command preview: the data source, with a stand-in for its password (never shown).</summary>
    protected ConnectionSettings PreviewSettings => Override(new ConnectionSettings
    {
        Password = "\u2022",
        DriverId = Source.DriverId,
        Transport = Source.Transport,
        Host = Source.Host,
        Port = Source.Port ?? Services.Drivers.Get(Source.DriverId).Info.DefaultPort,
        SocketPath = Source.SocketPath,
        Database = Database,
        User = Source.User,
        Tls = Source.Tls,
    });

    private ConnectionSettings Override(ConnectionSettings settings) => settings with
    {
        Host = string.IsNullOrWhiteSpace(ToolHostName) ? settings.Host : ToolHostName.Trim(),
        Port = int.TryParse(ToolPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : settings.Port,
        Transport = string.IsNullOrWhiteSpace(ToolHostName) ? settings.Transport : Transport.Tcp,
        Database = Database,
    };

    /// <summary>The server's product when known (e.g. "MariaDB"): it picks the product's own client programs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Formats), nameof(Shows), nameof(Flags))]
    public partial string? ServerProduct { get; set; }

    partial void OnServerProductChanged(string? value) => ProductChanged();

    /// <summary>A new product may have other tools: a format they lack falls back to the first they have.</summary>
    protected abstract void ProductChanged();

    protected INativeBackupTools? Tools => Services.Drivers.Get(Source.DriverId).BackupTools?.ForProduct(ServerProduct);

    /// <summary>The command-line flag behind each option (by option name), shown when the pointer rests on it.</summary>
    public IReadOnlyDictionary<string, string> Flags => FlagNames.ToDictionary(n => n, n => Tools?.FlagOf(n) ?? string.Empty, StringComparer.Ordinal);

    /// <summary>
    /// Which options the engine's tools have (by option name): the others are hidden. The built-in method leaves out owners
    /// whatever the tools have (MySQL's dump drops DEFINER clauses, which mysqldump has no flag for).
    /// </summary>
    public IReadOnlyDictionary<string, bool> Shows => FlagNames.ToDictionary(
        n => n, n => Tools is not { } tools || tools.FlagOf(n) is not null || (!IsNative && n == nameof(DumpOptions.NoOwner)), StringComparer.Ordinal);

    /// <summary>The dump formats the tools write (every format when the engine has no tools).</summary>
    public IReadOnlyList<Choice<DumpFormat>> Formats => [.. BackupDocumentViewModel.FormatChoices().Where(f => Tools?.Formats.Contains(f.Value) != false)];

    private static readonly string[] FlagNames =
    [
        nameof(DumpOptions.Format), nameof(DumpOptions.Compression), nameof(DumpOptions.Jobs), nameof(DumpOptions.Encoding), nameof(DumpContent.SchemaOnly),
        nameof(DumpContent.DataOnly), nameof(DumpOptions.Objects), nameof(DumpOptions.ExcludeTables), nameof(DumpOptions.Clean), nameof(DumpOptions.IfExists),
        nameof(DumpOptions.CreateDatabase), nameof(DumpOptions.Inserts), nameof(DumpOptions.ColumnInserts), nameof(DumpOptions.NoOwner),
        nameof(DumpOptions.NoPrivileges), nameof(RestoreOptions.SingleTransaction), nameof(RestoreOptions.ExitOnError), nameof(RestoreOptions.Schemas),
        nameof(RestoreOptions.Tables), nameof(GlobalsOptions.RolesOnly), nameof(GlobalsOptions.TablespacesOnly), nameof(GlobalsOptions.NoRolePasswords),
        nameof(DumpOptions.Routines), nameof(DumpOptions.Events), nameof(DumpOptions.Triggers), nameof(DumpOptions.ExtendedInserts), nameof(DumpOptions.Comments),
        nameof(DumpOptions.StripDefiners), nameof(DumpOptions.HexBlob), nameof(DumpOptions.Consistency), nameof(DumpOptions.InsertMode),
        nameof(DumpOptions.Quoting), nameof(DumpOptions.AddLocks),
    ];

    /// <summary>Text of the run button ("Back up", "Restore").</summary>
    public abstract string RunLabel { get; }

    /// <summary>Label of the Docker copy field.</summary>
    public abstract string CopyLabel { get; }

    /// <summary>Regenerates the arguments (unless edited) and the command text after an option changed.</summary>
    protected void Refresh()
    {
        if (BuildCommand(PreviewSettings) is not { } command)
        {
            CommandText = string.Empty;
            ToolStatus = string.Empty;
            return;
        }

        if (!ArgumentsEdited)
        {
            _generating = true;
            Arguments = CommandLine.Join(command.Arguments, Windows);
            _generating = false;
        }

        var edited = ArgumentsEdited ? EditedArguments() : null;
        CommandText = (edited is null && ArgumentsEdited) || (IsDocker && Container.Trim().Length == 0)
            ? string.Empty
            : NativeTools.Render(command, Location, Windows, edited);
        ToolStatus = Location.Normalized().Host != ToolHost.Local
            ? string.Empty
            : NativeTools.Locate(command.Tool, ToolsFolder, Services.Platform.GetEnvironmentVariable("PATH"), Windows) is { } found
                ? Loc.Instance.Format("Backup.ToolFound", found)
                : Loc.Instance.Format("Backup.ToolMissing", command.Tool);
    }

    private IReadOnlyList<string>? EditedArguments()
    {
        try
        {
            return CommandLine.Split(Arguments, Windows);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_ready && e.PropertyName is { } name && !Outputs.Contains(name) && !_restoring)
        {
            Refresh();
        }
    }

    /// <summary>Generates the arguments again from the options, dropping the user's edits.</summary>
    [RelayCommand]
    public void ResetArguments()
    {
        ArgumentsEdited = false;
        Refresh();
    }

    /// <summary>Puts text on the clipboard.</summary>
    protected void RaiseCopy(string text)
    {
        if (text.Length > 0)
        {
            CopyRequested?.Invoke(this, text);
        }
    }

    /// <summary>Copies the command for a terminal.</summary>
    [RelayCommand]
    public void CopyCommand() => RaiseCopy(CommandText);

    /// <summary>Picks the file with the platform's file chooser.</summary>
    [RelayCommand]
    public async Task Browse()
    {
        if (FileDialogs is { } dialogs && await PickAsync(dialogs).ConfigureAwait(true) is { } path)
        {
            FilePath = path;
        }
    }

    protected abstract Task<string?> PickAsync(IFileDialogs dialogs);

    /// <summary>The dump file (or folder).</summary>
    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    partial void OnFilePathChanged(string value) => FilePathChanged(value);

    protected virtual void FilePathChanged(string value)
    {
    }

    // ---- Saved tasks ----------------------------------------------------------------------------

    public ObservableCollection<SavedTask> SavedTasks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTask))]
    public partial SavedTask? SelectedTask { get; set; }

    public bool HasSelectedTask => SelectedTask is not null;

    private bool _restoring;

    partial void OnSelectedTaskChanged(SavedTask? value)
    {
        if (value is not null)
        {
            Apply(value.State);
        }
    }

    /// <summary>Takes options from a saved state without rebuilding the command for each one.</summary>
    protected void Apply(IReadOnlyDictionary<string, string> state)
    {
        _restoring = true;
        try
        {
            ApplyOptions(state);
            if (state.TryGetValue("arguments", out var arguments))
            {
                _generating = true;
                Arguments = arguments;
                _generating = false;
                ArgumentsEdited = true;
            }
            else
            {
                ArgumentsEdited = false;
            }
        }
        finally
        {
            _restoring = false;
        }

        Refresh();
    }

    /// <summary>Saves the options under a name, to run again later.</summary>
    [RelayCommand]
    public async Task SaveTask()
    {
        if (AskText is null || await AskText(Loc.Instance["Backup.SaveTask"], SelectedTask?.Name ?? string.Empty).ConfigureAwait(true) is not { } name || name.Trim().Length == 0)
        {
            return;
        }

        var task = new SavedTask { Kind = Kind, Name = name.Trim(), DataSourceId = Source.Id, State = CaptureState() };
        Services.SavedTasks.Save(task);
        SavedTasks.Clear();
        foreach (var saved in Services.SavedTasks.For(Kind))
        {
            SavedTasks.Add(saved);
        }

    }

    [RelayCommand]
    public void DeleteTask()
    {
        if (SelectedTask is { } task && Services.SavedTasks.Delete(Kind, task.Name))
        {
            SelectedTask = null;
            SavedTasks.Remove(task);
        }
    }

    // ---- Running --------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    public partial bool IsRunning { get; set; }

    public bool CanRun => !IsRunning;

    /// <summary>0–100, or null while unknown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate))]
    public partial double? Progress { get; set; }

    public bool IsIndeterminate => IsRunning && Progress is null;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    [ObservableProperty]
    public partial string Log { get; set; } = string.Empty;

    /// <summary>Title of the background task.</summary>
    protected abstract string TaskTitle { get; }

    /// <summary>Checks the options before running; returns an error message or null.</summary>
    protected virtual string? Validate() =>
        FilePath.Trim().Length == 0 ? Loc.Instance["Backup.NoFile"]
        : IsNative && IsDocker && Container.Trim().Length == 0 ? Loc.Instance["Backup.NoContainer"]
        : null;

    /// <summary>Runs the backup or restore as a background task and waits for it.</summary>
    [RelayCommand]
    public async Task Run()
    {
        if (IsRunning)
        {
            return;
        }

        if (Validate() is { } problem)
        {
            Status = problem;
            StatusIsError = true;
            return;
        }

        Services.SavedTasks.SetDefaults(ToolsKey, ToolDefaults());
        _log.Clear();
        Log = string.Empty;
        IsRunning = true;
        IsBusy = true;
        Progress = null;
        Status = Loc.Instance["Backup.Running"];
        StatusIsError = false;
        var file = ExpandFile();
        _task = Services.Tasks.Run(TaskTitle, async (progress, token) =>
        {
            void Report(double value)
            {
                progress.Report(value);
                Dispatcher.UIThread.Post(() => Progress = value * 100);
            }

            if (IsNative)
            {
                await RunNativeAsync(file, Report, token).ConfigureAwait(false);
            }
            else
            {
                await RunBuiltInAsync(file, Report, AppendLog, token).ConfigureAwait(false);
            }
        });
        await _task.Completion.ConfigureAwait(true);
        Harvest();
        IsRunning = false;
        IsBusy = false;
        (Status, StatusIsError) = _task.State switch
        {
            BackgroundTaskState.Completed => (Loc.Instance.Format("Backup.Done", file), false),
            BackgroundTaskState.Cancelled => (Loc.Instance["Backup.Cancelled"], true),
            _ => (Loc.Instance.Format("Backup.Failed", _task.Error), true),
        };
        if (_task.State == BackgroundTaskState.Completed)
        {
            Finished?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Stops the running backup or restore (the tool is killed).</summary>
    [RelayCommand]
    public void Cancel() => _task?.Cancel();

    private async Task RunNativeAsync(string file, Action<double> report, CancellationToken token)
    {
        await using var endpoint = await Services.Connections.OpenEndpointAsync(Source with { Database = Database }, Services.DataSources, cancellationToken: token).ConfigureAwait(false);
        var command = BuildCommand(Override(endpoint.Settings), file)!;
        var arguments = ArgumentsEdited ? [.. CommandLine.Split(Arguments, Windows).Select(Expand)] : (IReadOnlyList<string>?)null;
        var main = NativeTools.Plan(command, Location, Windows, arguments);
        AppendLog("$ " + NativeTools.Render(command, Location, Windows, arguments));
        var steps = new List<ProcessPlan>();
        steps.AddRange(Before(file));
        steps.Add(main);
        steps.AddRange(After(file, endpoint.Settings));
        var progress = new NativeProgress(ExpectedTables);
        var failures = new List<string>();
        try
        {
            await ProcessRunner.RunAllAsync(steps, line =>
            {
                AppendLog(line);
                if (command.FailurePrefix is { } prefix && line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    failures.Add(line);
                }

                if (progress.Observe(line) is { } value)
                {
                    report(value);
                }
            }, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (failures.Count > 0)
        {
            // A client told to stop at the first error prints it and exits with 1: its own message says why the
            // run failed, where the exit code alone does not.
            throw new InvalidOperationException(failures[0]);
        }

        await FinishNativeAsync(file, token).ConfigureAwait(false);
    }

    /// <summary>Work on the result after the tools ran (on this computer).</summary>
    protected virtual Task FinishNativeAsync(string file, CancellationToken token) => Task.CompletedTask;

    /// <summary>The command with the file name expanded (placeholders replaced).</summary>
    protected abstract NativeCommand? BuildCommand(ConnectionSettings settings, string file);

    /// <summary>Steps before the tool runs (copying the file into a container).</summary>
    protected virtual IEnumerable<ProcessPlan> Before(string file) => [];

    /// <summary>Steps after the tool ran (copying the file out of a container).</summary>
    protected virtual IEnumerable<ProcessPlan> After(string file) => [];

    /// <summary>Steps after the tool ran, which may connect with the data source's resolved settings.</summary>
    protected virtual IEnumerable<ProcessPlan> After(string file, ConnectionSettings settings) => After(file);

    /// <summary>Runs another command of the tools where they run (listing an image), into the log; returns its lines.</summary>
    protected async Task<IReadOnlyList<string>> RunToolAsync(NativeCommand command, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var lines = new List<string>();
        AppendLog("$ " + NativeTools.Render(command, Location, Windows));
        var code = await ProcessRunner.RunAsync(NativeTools.Plan(command, Location, Windows), line =>
        {
            lines.Add(line);
            AppendLog(line);
        }, token).ConfigureAwait(true);
        return code == 0 ? lines : throw new InvalidOperationException(Loc.Instance.Format("Backup.ToolFailed", command.Tool, code));
    }

    /// <summary>Tables the run goes through, for progress (0: unknown).</summary>
    protected virtual int ExpectedTables => 0;

    protected abstract Task RunBuiltInAsync(string file, Action<double> report, Action<string> log, CancellationToken token);

    /// <summary>The file name with {database}, {source}, {date} and {time} replaced.</summary>
    protected string ExpandFile() => Expand(FilePath.Trim());

    /// <summary>Replaces {database}, {source}, {date} and {time} in a file name or an argument.</summary>
    protected string Expand(string text)
    {
        var now = DateTime.Now;
        return text
            .Replace("{database}", Database ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{source}", Source.Name, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", now.ToString("HHmmss", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    protected void AppendLog(string line)
    {
        lock (_log)
        {
            _log.AppendLine(line);
        }

        Dispatcher.UIThread.Post(Harvest);
    }

    private void Harvest()
    {
        lock (_log)
        {
            Log = _log.ToString();
        }
    }

    // ---- State ----------------------------------------------------------------------------------

    /// <summary>Where the tools are, remembered for the next backup or restore.</summary>
    private Dictionary<string, string> ToolDefaults() => new(StringComparer.Ordinal)
    {
        ["host"] = Host.Value.ToString(),
        ["folder"] = ToolsFolder,
        ["container"] = Container,
        ["distribution"] = Distribution,
    };

    /// <summary>Ends construction: takes the tool location used last time and builds the command.</summary>
    protected void Initialize()
    {
        _ready = true;
        Apply(Services.SavedTasks.Defaults(ToolsKey));
        if ((Source.DriverId == "mysql" ? Services.Settings.Current.DatabaseTools.MySqlFolder.Trim() : string.Empty) is var folder && folder.Length > 0)
        {
            ToolsFolder = folder; // the folder set in the settings wins over the one used last
        }
    }

    public override Dictionary<string, string> CaptureState()
    {
        var state = ToolDefaults();
        state["method"] = Method.Value.ToString();
        state["toolHost"] = ToolHostName;
        state["toolPort"] = ToolPort;
        state["copy"] = CopyPath;
        state["file"] = FilePath;
        CaptureOptions(state);
        if (ArgumentsEdited)
        {
            state["arguments"] = Arguments;
        }

        return state;
    }

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Apply(state);
    }

    protected abstract void CaptureOptions(Dictionary<string, string> state);

    private void ApplyOptions(IReadOnlyDictionary<string, string> state)
    {
        Method = Pick(Methods, state, "method", Method);
        Host = Pick(Hosts, state, "host", Host);
        ToolsFolder = state.GetValueOrDefault("folder", ToolsFolder);
        Container = state.GetValueOrDefault("container", Container);
        Distribution = state.GetValueOrDefault("distribution", Distribution);
        ToolHostName = state.GetValueOrDefault("toolHost", ToolHostName);
        ToolPort = state.GetValueOrDefault("toolPort", ToolPort);
        CopyPath = state.GetValueOrDefault("copy", CopyPath);
        FilePath = state.GetValueOrDefault("file", FilePath);
        RestoreSpecific(state);
    }

    protected abstract void RestoreSpecific(IReadOnlyDictionary<string, string> state);

    protected static Choice<T> Pick<T>(IReadOnlyList<Choice<T>> choices, IReadOnlyDictionary<string, string> state, string key, Choice<T> fallback) =>
        state.TryGetValue(key, out var value) ? choices.FirstOrDefault(c => c.Value!.ToString() == value) ?? fallback : fallback;

    protected static bool Flag(IReadOnlyDictionary<string, string> state, string key, bool fallback) =>
        state.TryGetValue(key, out var value) ? value == "true" : fallback;

    protected static string Text(bool value) => value ? "true" : "false";

    protected static List<string> Items(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

/// <summary>Backs up a database (or the server's roles and tablespaces) with pg_dump/pg_dumpall or the built-in dump.</summary>
public sealed partial class BackupDocumentViewModel : BackupToolDocument
{
    public const string KindName = "backup";

    public BackupDocumentViewModel(AppServices services, DataSource source, Func<DbObject?>? model = null, DumpObject? preselect = null, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Backup.Title", source.Name))
    {
        // Server-wide scopes only where the engine's tools can dump them on their own.
        Scopes = Tools?.DumpsGlobals == false
            ? [new(BackupScope.Database, Loc.Instance["Backup.Scope.Database"])]
            :
            [
                new(BackupScope.Database, Loc.Instance["Backup.Scope.Database"]), new(BackupScope.Globals, Loc.Instance["Backup.Scope.Globals"]),
                new(BackupScope.Roles, Loc.Instance["Backup.Scope.Roles"]), new(BackupScope.Tablespaces, Loc.Instance["Backup.Scope.Tablespaces"]),
            ];
        Contents = ContentChoices();
        Scope = Scopes[0];
        Format = Formats.FirstOrDefault(f => f.Value == DumpFormat.Custom) ?? Formats[0];
        Content = Contents[0];
        Consistency = Consistencies[0];
        InsertMode = InsertModes[0];
        Quoting = Quotings[0];
        FilePath = Path.Combine(services.Settings.Current.DatabaseTools.BackupFolder.Trim() is { Length: > 0 } folder ? folder : services.Platform.HomeDirectory, "{database}-{date}.dump");
        LoadObjects(model?.Invoke(), preselect);
        Initialize();
    }

    internal static IReadOnlyList<Choice<DumpFormat>> FormatChoices() =>
    [
        new(DumpFormat.Plain, Loc.Instance["Backup.Format.Plain"]), new(DumpFormat.Custom, Loc.Instance["Backup.Format.Custom"]),
        new(DumpFormat.Directory, Loc.Instance["Backup.Format.Directory"]), new(DumpFormat.Tar, Loc.Instance["Backup.Format.Tar"]),
    ];

    internal static IReadOnlyList<Choice<DumpContent>> ContentChoices() =>
    [
        new(DumpContent.SchemaAndData, Loc.Instance["Backup.Content.All"]), new(DumpContent.SchemaOnly, Loc.Instance["Backup.Content.Schema"]),
        new(DumpContent.DataOnly, Loc.Instance["Backup.Content.Data"]),
    ];

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Backup.Title", source.Name);

    protected override string TaskTitle => Loc.Instance.Format("Backup.Title", Source.Name);

    public IReadOnlyList<Choice<BackupScope>> Scopes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDatabase), nameof(IsGlobals), nameof(ShowsRowOptions))]
    public partial Choice<BackupScope> Scope { get; set; }

    public bool IsDatabase => Scope.Value == BackupScope.Database;

    public bool IsGlobals => !IsDatabase;

    [ObservableProperty]
    public partial Choice<DumpFormat> Format { get; set; }

    public IReadOnlyList<Choice<DumpContent>> Contents { get; }

    [ObservableProperty]
    public partial Choice<DumpContent> Content { get; set; }

    /// <summary>How tables stay consistent: the built-in dump's ways, and the native tools' when they have a choice (all tables locked too).</summary>
    public IReadOnlyList<Choice<DumpConsistency>> Consistencies =>
    [
        new(DumpConsistency.SingleTransaction, Loc.Instance["Backup.Consistency.Snapshot"]), new(DumpConsistency.LockTables, Loc.Instance["Backup.Consistency.Lock"]),
        .. IsNative && Shows[nameof(DumpOptions.Consistency)] ? [new Choice<DumpConsistency>(DumpConsistency.LockAll, Loc.Instance["Backup.Consistency.LockAll"])] : Array.Empty<Choice<DumpConsistency>>(),
        new(DumpConsistency.None, Loc.Instance["Backup.Consistency.None"]),
    ];

    /// <summary>The consistency choice shows for the built-in dump, and for native tools that have one.</summary>
    public bool ShowsConsistency => !IsNative || (Tools is { } tools && tools.FlagOf(nameof(DumpOptions.Consistency)) is not null);

    /// <summary>Include stored functions and procedures.</summary>
    [ObservableProperty]
    public partial bool Routines { get; set; } = true;

    [ObservableProperty]
    public partial bool Events { get; set; } = true;

    [ObservableProperty]
    public partial bool Triggers { get; set; } = true;

    /// <summary>Many rows per INSERT.</summary>
    [ObservableProperty]
    public partial bool ExtendedInserts { get; set; } = true;

    [ObservableProperty]
    public partial bool Comments { get; set; } = true;

    /// <summary>Leave out DEFINER clauses (removed from the file after the tool wrote it).</summary>
    [ObservableProperty]
    public partial bool StripDefiners { get; set; }

    [ObservableProperty]
    public partial bool HexBlob { get; set; }

    /// <summary>The engine's dumps (its tool's and the built-in one) choose how rows are written and names quoted (MySQL, MariaDB).</summary>
    public bool ShowsRowOptions => IsDatabase && Tools?.FlagOf(nameof(DumpOptions.InsertMode)) is not null;

    public IReadOnlyList<Choice<DumpInsertMode>> InsertModes { get; } =
    [
        new(DumpInsertMode.Insert, "INSERT"), new(DumpInsertMode.Replace, "REPLACE"), new(DumpInsertMode.Ignore, "INSERT IGNORE"),
    ];

    [ObservableProperty]
    public partial Choice<DumpInsertMode> InsertMode { get; set; }

    public IReadOnlyList<Choice<DumpQuoting>> Quotings { get; } =
    [
        new(DumpQuoting.Default, Loc.Instance["Backup.Quoting.Default"]), new(DumpQuoting.All, Loc.Instance["Backup.Quoting.All"]),
        new(DumpQuoting.Minimal, Loc.Instance["Backup.Quoting.Minimal"]),
    ];

    [ObservableProperty]
    public partial Choice<DumpQuoting> Quoting { get; set; }

    /// <summary>Each table's rows between LOCK TABLES and UNLOCK TABLES in the dump.</summary>
    [ObservableProperty]
    public partial bool AddLocks { get; set; } = true;

    protected override void ProductChanged()
    {
        if (!Formats.Contains(Format))
        {
            Format = Formats[0];
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Method) or nameof(ServerProduct))
        {
            var kept = Consistency;
            OnPropertyChanged(nameof(Consistencies));
            OnPropertyChanged(nameof(ShowsConsistency));
            Consistency = Consistencies.FirstOrDefault(c => c == kept) ?? Consistencies[0];
        }
    }

    [ObservableProperty]
    public partial Choice<DumpConsistency> Consistency { get; set; }

    /// <summary>0–9, or null for the tool's default.</summary>
    [ObservableProperty]
    public partial decimal? Compression { get; set; }

    [ObservableProperty]
    public partial decimal Jobs { get; set; } = 1;

    [ObservableProperty]
    public partial string Encoding { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool Clean { get; set; }

    [ObservableProperty]
    public partial bool IfExists { get; set; }

    [ObservableProperty]
    public partial bool CreateDatabase { get; set; }

    [ObservableProperty]
    public partial bool Inserts { get; set; }

    [ObservableProperty]
    public partial bool ColumnInserts { get; set; }

    [ObservableProperty]
    public partial bool NoOwner { get; set; }

    [ObservableProperty]
    public partial bool NoPrivileges { get; set; }

    [ObservableProperty]
    public partial bool NoRolePasswords { get; set; }

    /// <summary>Tables left out, comma-separated (schema.table).</summary>
    [ObservableProperty]
    public partial string ExcludeTables { get; set; } = string.Empty;

    /// <summary>A note at the top of a built-in dump.</summary>
    [ObservableProperty]
    public partial string Comment { get; set; } = string.Empty;

    /// <summary>Schemas and tables to choose from.</summary>
    public ObservableCollection<DumpObjectChoice> Objects { get; } = [];

    public override string RunLabel => Loc.Instance["Backup.Run"];

    public override string CopyLabel => Loc.Instance["Backup.CopyOut"];

    private void LoadObjects(DbObject? database, DumpObject? preselect)
    {
        foreach (var schema in database?.ChildrenOf(ObjectKind.Schema).Where(s => !s.IsSystem) ?? [])
        {
            Objects.Add(new DumpObjectChoice(schema.Name, null) { IsChecked = preselect is { Table: null } p && p.Schema == schema.Name });
            foreach (var table in schema.ChildrenOf(ObjectKind.Table))
            {
                Objects.Add(new DumpObjectChoice(schema.Name, table.Name) { IsChecked = preselect?.Schema == schema.Name && preselect.Table == table.Name });
            }
        }

        foreach (var item in Objects)
        {
            item.PropertyChanged += (_, _) => Refresh();
        }
    }

    /// <summary>The checked schemas, and the checked tables of unchecked schemas.</summary>
    public IReadOnlyList<DumpObject> SelectedObjects
    {
        get
        {
            var schemas = Objects.Where(o => o.Table is null && o.IsChecked).Select(o => o.Schema).ToHashSet(StringComparer.Ordinal);
            return
            [
                .. schemas.Select(s => new DumpObject(s)),
                .. Objects.Where(o => o.Table is not null && o.IsChecked && !schemas.Contains(o.Schema)).Select(o => new DumpObject(o.Schema, o.Table)),
            ];
        }
    }

    protected override int ExpectedTables
    {
        get
        {
            var selected = SelectedObjects;
            return selected.Count == 0
                ? Objects.Count(o => o.Table is not null)
                : Objects.Count(o => o.Table is not null && selected.Any(s => s.Schema == o.Schema && (s.Table is null || s.Table == o.Table)));
        }
    }

    public DumpOptions Options(string file) => new()
    {
        File = file,
        Format = IsNative ? Format.Value : DumpFormat.Plain,
        Content = Content.Value,
        Objects = SelectedObjects,
        ExcludeTables = Items(ExcludeTables),
        Compression = Compression is { } level ? (int)level : null,
        Jobs = (int)Jobs,
        Encoding = Encoding,
        Clean = Clean,
        IfExists = IfExists,
        CreateDatabase = CreateDatabase,
        Inserts = Inserts,
        ColumnInserts = ColumnInserts,
        NoOwner = NoOwner,
        NoPrivileges = NoPrivileges,
        Comment = Comment,
        Consistency = Consistency.Value,
        Routines = Routines,
        Events = Events,
        Triggers = Triggers,
        ExtendedInserts = ExtendedInserts,
        Comments = Comments,
        StripDefiners = StripDefiners,
        HexBlob = HexBlob,
        InsertMode = InsertMode.Value,
        Quoting = Quoting.Value,
        AddLocks = AddLocks,
    };

    private GlobalsOptions Globals(string file) => new()
    {
        File = file,
        RolesOnly = Scope.Value == BackupScope.Roles,
        TablespacesOnly = Scope.Value == BackupScope.Tablespaces,
        NoRolePasswords = NoRolePasswords,
        Clean = Clean,
        IfExists = IfExists,
    };

    protected override NativeCommand? BuildCommand(ConnectionSettings settings) => BuildCommand(settings, FilePath);

    protected override NativeCommand? BuildCommand(ConnectionSettings settings, string file) =>
        !IsNative || Tools is not { } tools ? null : IsDatabase ? tools.Dump(settings, Options(file)) : tools.DumpGlobals(settings, Globals(file));

    protected override string? Validate() =>
        base.Validate() ?? (!IsNative && IsGlobals ? Loc.Instance["Backup.GlobalsNeedTools"] : null);

    protected override Task<string?> PickAsync(IFileDialogs dialogs) =>
        dialogs.SaveFileAsync(Loc.Instance["Backup.File"], Path.GetFileName(ExpandFile()));

    protected override IEnumerable<ProcessPlan> After(string file) =>
        IsDocker && CopyPath.Trim().Length > 0 ? [NativeTools.DockerCopy($"{Container.Trim()}:{file}", CopyPath.Trim())] : [];

    /// <summary>Strips DEFINER clauses from a plain dump on this computer (the copy out of a container).</summary>
    protected override async Task FinishNativeAsync(string file, CancellationToken token)
    {
        var local = IsDocker ? CopyPath.Trim() : IsWsl ? string.Empty : file;
        if (StripDefiners && Shows[nameof(DumpOptions.StripDefiners)] && Format.Value == DumpFormat.Plain && local.Length > 0)
        {
            AppendLog(Loc.Instance.Format("Backup.DefinersStripped", await DefinerStripper.StripFileAsync(local, token).ConfigureAwait(false)));
        }
    }

    protected override async Task RunBuiltInAsync(string file, Action<double> report, Action<string> log, CancellationToken token)
    {
        await using var connection = await Services.Connections.OpenAsync(Source, Services.DataSources, cancellationToken: token).ConfigureAwait(false);
        var dumper = connection.Session as ISqlDumper ?? throw new NotSupportedException(Loc.Instance["Backup.NoBuiltIn"]);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await using var writer = new StreamWriter(file, false, new UTF8Encoding(false));
        await dumper.DumpAsync(Options(file), writer, new Progress<double>(report), log, token).ConfigureAwait(false);
    }

    protected override void CaptureOptions(Dictionary<string, string> state)
    {
        state["scope"] = Scope.Value.ToString();
        state["format"] = Format.Value.ToString();
        state["content"] = Content.Value.ToString();
        state["consistency"] = Consistency.Value.ToString();
        state["routines"] = Text(Routines);
        state["events"] = Text(Events);
        state["triggers"] = Text(Triggers);
        state["extendedInserts"] = Text(ExtendedInserts);
        state["comments"] = Text(Comments);
        state["stripDefiners"] = Text(StripDefiners);
        state["hexBlob"] = Text(HexBlob);
        state["insertMode"] = InsertMode.Value.ToString();
        state["quoting"] = Quoting.Value.ToString();
        state["addLocks"] = Text(AddLocks);
        state["compression"] = Compression?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        state["jobs"] = Jobs.ToString(CultureInfo.InvariantCulture);
        state["encoding"] = Encoding;
        state["clean"] = Text(Clean);
        state["ifExists"] = Text(IfExists);
        state["create"] = Text(CreateDatabase);
        state["inserts"] = Text(Inserts);
        state["columnInserts"] = Text(ColumnInserts);
        state["noOwner"] = Text(NoOwner);
        state["noPrivileges"] = Text(NoPrivileges);
        state["noRolePasswords"] = Text(NoRolePasswords);
        state["exclude"] = ExcludeTables;
        state["comment"] = Comment;
        state["objects"] = string.Join(',', Objects.Where(o => o.IsChecked).Select(o => o.Label));
    }

    protected override void RestoreSpecific(IReadOnlyDictionary<string, string> state)
    {
        Scope = Pick(Scopes, state, "scope", Scope);
        Format = Pick(Formats, state, "format", Format);
        Content = Pick(Contents, state, "content", Content);
        Consistency = Pick(Consistencies, state, "consistency", Consistency);
        Routines = Flag(state, "routines", Routines);
        Events = Flag(state, "events", Events);
        Triggers = Flag(state, "triggers", Triggers);
        ExtendedInserts = Flag(state, "extendedInserts", ExtendedInserts);
        Comments = Flag(state, "comments", Comments);
        StripDefiners = Flag(state, "stripDefiners", StripDefiners);
        HexBlob = Flag(state, "hexBlob", HexBlob);
        InsertMode = Pick(InsertModes, state, "insertMode", InsertMode);
        Quoting = Pick(Quotings, state, "quoting", Quoting);
        AddLocks = Flag(state, "addLocks", AddLocks);
        if (state.TryGetValue("compression", out var compression))
        {
            Compression = decimal.TryParse(compression, NumberStyles.Number, CultureInfo.InvariantCulture, out var level) ? level : null;
        }

        Jobs = decimal.TryParse(state.GetValueOrDefault("jobs"), NumberStyles.Number, CultureInfo.InvariantCulture, out var jobs) ? jobs : Jobs;
        Encoding = state.GetValueOrDefault("encoding", Encoding);
        Clean = Flag(state, "clean", Clean);
        IfExists = Flag(state, "ifExists", IfExists);
        CreateDatabase = Flag(state, "create", CreateDatabase);
        Inserts = Flag(state, "inserts", Inserts);
        ColumnInserts = Flag(state, "columnInserts", ColumnInserts);
        NoOwner = Flag(state, "noOwner", NoOwner);
        NoPrivileges = Flag(state, "noPrivileges", NoPrivileges);
        NoRolePasswords = Flag(state, "noRolePasswords", NoRolePasswords);
        ExcludeTables = state.GetValueOrDefault("exclude", ExcludeTables);
        Comment = state.GetValueOrDefault("comment", Comment);
        if (state.TryGetValue("objects", out var objects))
        {
            var chosen = Items(objects).ToHashSet(StringComparer.Ordinal);
            foreach (var item in Objects)
            {
                item.IsChecked = chosen.Contains(item.Label);
            }
        }
    }
}

/// <summary>Restores a dump with pg_restore (archives), psql (plain SQL) or the built-in restore (plain SQL).</summary>
public sealed partial class RestoreDocumentViewModel : BackupToolDocument
{
    public const string KindName = "restore";

    public RestoreDocumentViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Restore.Title", source.Name))
    {
        Contents = BackupDocumentViewModel.ContentChoices();
        Format = Formats.FirstOrDefault(f => f.Value == DumpFormat.Custom) ?? Formats[0];
        Content = Contents[0];
        TargetDatabase = source.Database ?? string.Empty;
        Initialize();
    }

    protected override string? TitleFor(DataSource source) => Loc.Instance.Format("Restore.Title", source.Name);

    protected override string TaskTitle => Loc.Instance.Format("Restore.Title", Source.Name);

    protected override string? Database => string.IsNullOrWhiteSpace(TargetDatabase) ? Source.Database : TargetDatabase.Trim();

    protected override void ProductChanged()
    {
        if (!Formats.Contains(Format))
        {
            Format = Formats[0];
        }
    }

    [ObservableProperty]
    public partial Choice<DumpFormat> Format { get; set; }

    public IReadOnlyList<Choice<DumpContent>> Contents { get; }

    [ObservableProperty]
    public partial Choice<DumpContent> Content { get; set; }

    [ObservableProperty]
    public partial string TargetDatabase { get; set; }

    [ObservableProperty]
    public partial bool Clean { get; set; }

    [ObservableProperty]
    public partial bool IfExists { get; set; }

    [ObservableProperty]
    public partial bool CreateDatabase { get; set; }

    [ObservableProperty]
    public partial bool NoOwner { get; set; }

    [ObservableProperty]
    public partial bool NoPrivileges { get; set; }

    [ObservableProperty]
    public partial bool SingleTransaction { get; set; }

    [ObservableProperty]
    public partial bool ExitOnError { get; set; } = true;

    [ObservableProperty]
    public partial decimal Jobs { get; set; } = 1;

    /// <summary>Only these schemas, comma-separated (archives).</summary>
    [ObservableProperty]
    public partial string Schemas { get; set; } = string.Empty;

    /// <summary>Only these tables, comma-separated (archives).</summary>
    [ObservableProperty]
    public partial string Tables { get; set; } = string.Empty;

    /// <summary>The tables of a dump folder (MySQL Shell's): the checked ones are restored, all when none is.</summary>
    public ObservableCollection<DumpObjectChoice> FolderTables { get; } = [];

    public bool HasFolderTables => FolderTables.Count > 0;

    /// <summary>The tables a MySQL Shell dump folder holds: one "schema@table.json" file each (names percent-encoded).</summary>
    public static IReadOnlyList<DumpObject> DumpFolderTables(string folder) =>
        !System.IO.Directory.Exists(folder)
            ? []
            : [.. System.IO.Directory.EnumerateFiles(folder, "*@*.json")
                .Select(f => Path.GetFileNameWithoutExtension(f).Split('@'))
                .Where(p => p is [{ Length: > 0 }, { Length: > 0 }])
                .Select(p => new DumpObject(Uri.UnescapeDataString(p[0]), Uri.UnescapeDataString(p[1])))
                .OrderBy(o => o.ToString(), StringComparer.Ordinal)];

    private void LoadFolderTables(string folder)
    {
        FolderTables.Clear();
        foreach (var table in Format.Value == DumpFormat.Directory ? DumpFolderTables(folder) : [])
        {
            var choice = new DumpObjectChoice(table.Schema, table.Table);
            choice.PropertyChanged += (_, _) => Refresh();
            FolderTables.Add(choice);
        }

        OnPropertyChanged(nameof(HasFolderTables));
    }

    public override string RunLabel => Loc.Instance["Restore.Run"];

    public override string CopyLabel => Loc.Instance["Restore.CopyIn"];

    /// <summary>A newly chosen file sets the format from its content (plain SQL for the built-in restore of an engine without native tools).</summary>
    protected override void FilePathChanged(string value)
    {
        var local = IsDocker && CopyPath.Trim().Length > 0 ? CopyPath.Trim() : value.Trim();
        if (local.Length > 0 && (Tools is null ? IsNative ? null : DumpFormat.Plain : Tools.DetectFormat(local)) is { } format)
        {
            Format = Formats.First(f => f.Value == format);
        }

        LoadFolderTables(local);
    }

    public RestoreOptions Options(string file) => new()
    {
        File = file,
        Format = Format.Value,
        Content = Content.Value,
        Schemas = Items(Schemas),
        Tables = [.. Items(Tables), .. FolderTables.Where(t => t.IsChecked).Select(t => t.Label)],
        Clean = Clean,
        IfExists = IfExists,
        CreateDatabase = CreateDatabase,
        NoOwner = NoOwner,
        NoPrivileges = NoPrivileges,
        SingleTransaction = SingleTransaction,
        ExitOnError = ExitOnError,
        Jobs = (int)Jobs,
    };

    protected override NativeCommand? BuildCommand(ConnectionSettings settings) => BuildCommand(settings, FilePath);

    protected override NativeCommand? BuildCommand(ConnectionSettings settings, string file) =>
        IsNative && Tools is { } tools ? tools.Restore(settings, Options(file)) : null;

    protected override string? Validate() =>
        base.Validate() ?? (!IsNative && Format.Value != DumpFormat.Plain ? Loc.Instance["Restore.BuiltInPlainOnly"] : null);

    protected override async Task<string?> PickAsync(IFileDialogs dialogs) =>
        (await dialogs.OpenFilesAsync(Loc.Instance["Restore.File"], multiple: false).ConfigureAwait(true)).FirstOrDefault();

    protected override IEnumerable<ProcessPlan> Before(string file) =>
        IsDocker && CopyPath.Trim().Length > 0 ? [NativeTools.DockerCopy(CopyPath.Trim(), $"{Container.Trim()}:{file}")] : [];

    protected override async Task RunBuiltInAsync(string file, Action<double> report, Action<string> log, CancellationToken token)
    {
        var script = await File.ReadAllTextAsync(file, token).ConfigureAwait(false);
        await using var connection = await Services.Connections.OpenAsync(Source with { Database = Database }, Services.DataSources, cancellationToken: token).ConfigureAwait(false);
        await SqlScriptRestore.RunAsync(connection.Session, script, Dialect, Options(file), new Progress<double>(report), log, token).ConfigureAwait(false);
    }

    protected override void CaptureOptions(Dictionary<string, string> state)
    {
        state["format"] = Format.Value.ToString();
        state["content"] = Content.Value.ToString();
        state["database"] = TargetDatabase;
        state["clean"] = Text(Clean);
        state["ifExists"] = Text(IfExists);
        state["create"] = Text(CreateDatabase);
        state["noOwner"] = Text(NoOwner);
        state["noPrivileges"] = Text(NoPrivileges);
        state["single"] = Text(SingleTransaction);
        state["exitOnError"] = Text(ExitOnError);
        state["jobs"] = Jobs.ToString(CultureInfo.InvariantCulture);
        state["schemas"] = Schemas;
        state["tables"] = Tables;
    }

    protected override void RestoreSpecific(IReadOnlyDictionary<string, string> state)
    {
        Format = Pick(Formats, state, "format", Format);
        Content = Pick(Contents, state, "content", Content);
        TargetDatabase = state.GetValueOrDefault("database", TargetDatabase);
        Clean = Flag(state, "clean", Clean);
        IfExists = Flag(state, "ifExists", IfExists);
        CreateDatabase = Flag(state, "create", CreateDatabase);
        NoOwner = Flag(state, "noOwner", NoOwner);
        NoPrivileges = Flag(state, "noPrivileges", NoPrivileges);
        SingleTransaction = Flag(state, "single", SingleTransaction);
        ExitOnError = Flag(state, "exitOnError", ExitOnError);
        Jobs = decimal.TryParse(state.GetValueOrDefault("jobs"), NumberStyles.Number, CultureInfo.InvariantCulture, out var jobs) ? jobs : Jobs;
        Schemas = state.GetValueOrDefault("schemas", Schemas);
        Tables = state.GetValueOrDefault("tables", Tables);
    }
}
