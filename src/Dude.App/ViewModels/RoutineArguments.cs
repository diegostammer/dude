using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Tasks;
using Dude.Sdk.Metadata;
using Dude.Sdk.Routines;

namespace Dude.App.ViewModels;

/// <summary>One argument of a routine call: its parameter (name, type, default) and the value given, NULL or the default.</summary>
public sealed partial class RoutineArgumentRow : ObservableObject
{
    public RoutineArgumentRow(RoutineParameter parameter, RoutineArgument? given)
    {
        Parameter = parameter;
        UseDefault = HasDefault && (given is null || given.UseDefault);
        IsNull = given is { Value: null, UseDefault: false };
        Value = given?.Value ?? string.Empty;
    }

    public RoutineParameter Parameter { get; }

    public string Name => Parameter.Name;

    public string Type => Parameter.Type;

    public bool HasDefault => Parameter.Default is not null;

    private string Shown => Parameter.Name.Length > 0 ? Parameter.Name : Parameter.Type;

    public string Label => Parameter.Name.Length > 0 ? $"{Parameter.Name} ({Parameter.Type})" : Parameter.Type;

    public string DefaultText => Loc.Instance.Format("Routine.Default", Parameter.Default ?? string.Empty);

    public string ValueLabel => Loc.Instance.Format("Debugger.ValueOf", Shown);

    public string NullLabel => Loc.Instance.Format("Debugger.NullOf", Shown);

    public string DefaultLabel => Loc.Instance.Format("Routine.UsesDefault", Shown);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanType))]
    public partial string Value { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanType))]
    public partial bool IsNull { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanType))]
    public partial bool UseDefault { get; set; }

    /// <summary>The value box takes text (not NULL, not the default).</summary>
    public bool CanType => !IsNull && !UseDefault;

    public RoutineArgument Argument => new(IsNull ? null : Value, UseDefault);

    partial void OnIsNullChanged(bool value)
    {
        if (value)
        {
            UseDefault = false;
        }
    }

    partial void OnUseDefaultChanged(bool value)
    {
        if (value)
        {
            IsNull = false;
        }
    }
}

/// <summary>
/// The argument form of a routine call (shared by the run dialog and the debugger): a row per input parameter and the
/// statement the values make. The last values given are kept per data source and routine.
/// </summary>
public sealed partial class RoutineArgumentsViewModel : ObservableObject
{
    public const string TaskKind = "routine-arguments";

    private readonly IRoutineCaller _caller;

    public RoutineArgumentsViewModel(IRoutineCaller caller, DbObject routine, IReadOnlyList<RoutineArgument>? given = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(routine);
        _caller = caller;
        Routine = routine;
        var index = 0;
        foreach (var parameter in caller.Parameters(routine).Where(p => p.IsInput))
        {
            var row = new RoutineArgumentRow(parameter, given is not null && index < given.Count ? given[index] : null);
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CallSql));
            Rows.Add(row);
            index++;
        }
    }

    public DbObject Routine { get; }

    public ObservableCollection<RoutineArgumentRow> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public IReadOnlyList<RoutineArgument> Arguments => [.. Rows.Select(r => r.Argument)];

    public string CallSql => _caller.CallSql(Routine, Arguments);

    /// <summary>Replaces the values (fewer values leave the other rows as they are).</summary>
    public void Fill(IReadOnlyList<RoutineArgument> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var (row, value) in Rows.Zip(values))
        {
            row.UseDefault = row.HasDefault && value.UseDefault;
            row.IsNull = value is { Value: null, UseDefault: false };
            row.Value = value.Value ?? string.Empty;
        }
    }

    /// <summary>Saved-task name of a routine's last values: the data source and the routine's signature.</summary>
    public static string KeyOf(DataSource source, DbObject routine)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(routine);
        return $"{source.Id:N}/{routine.Ancestor(ObjectKind.Schema)?.Name}.{routine.Name}({routine.Routine?.Arguments})";
    }

    /// <summary>The values last used for the routine, or null.</summary>
    public static IReadOnlyList<RoutineArgument>? Remembered(SavedTaskStore store, DataSource source, DbObject routine)
    {
        ArgumentNullException.ThrowIfNull(store);
        var key = KeyOf(source, routine);
        return store.For(TaskKind).FirstOrDefault(t => t.Name == key) is { } task
            ? [.. Enumerable.Range(0, task.State.Count).Select(i => task.State.GetValueOrDefault(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) switch
            {
                "default" => new RoutineArgument(null, UseDefault: true),
                ['=', .. var text] => new RoutineArgument(text),
                _ => new RoutineArgument(null),
            })]
            : null;
    }

    /// <summary>Keeps the current values for the next run of the routine.</summary>
    public void Remember(SavedTaskStore store, DataSource source)
    {
        ArgumentNullException.ThrowIfNull(store);
        var state = Rows.Select((r, i) => (Key: i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Value: r.UseDefault ? "default" : r.IsNull ? "null" : "=" + r.Value))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        store.Save(new SavedTask { Kind = TaskKind, Name = KeyOf(source, Routine), DataSourceId = source.Id, State = state });
    }
}

/// <summary>The dialog that asks for a routine's arguments, shows the statement and runs it.</summary>
public sealed partial class RoutineCallDialogViewModel : ObservableObject
{
    private TaskCompletionSource<string?>? _answer;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial RoutineArgumentsViewModel? Arguments { get; set; }

    /// <summary>Shows the form; the answer is the statement to run, or null when cancelled.</summary>
    public Task<string?> AskAsync(RoutineArgumentsViewModel arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        _answer?.TrySetResult(null);
        _answer = new TaskCompletionSource<string?>();
        Arguments = arguments;
        Title = Loc.Instance.Format("RoutineCall.Title", arguments.Routine.Name);
        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand]
    public void Run() => Close(Arguments?.CallSql);

    [RelayCommand]
    public void Cancel() => Close(null);

    private void Close(string? sql)
    {
        IsOpen = false;
        _answer?.TrySetResult(sql);
        _answer = null;
    }
}
