using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Tasks;

namespace Dude.App.ViewModels;

/// <summary>A trigger of the maintenance tab's database: on the server, or turned off (dropped, its CREATE kept by DUDE).</summary>
public sealed partial class TriggerChoice(string name, bool disabled) : ObservableObject
{
    public string Name => name;

    public bool IsDisabled => disabled;

    /// <summary>The name, marked when the trigger is turned off.</summary>
    public string Label => disabled ? Loc.Instance.Format("Maintenance.TriggerOff", name) : name;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}

/// <summary>
/// The CREATE statements of the triggers DUDE turned off (MySQL has no ALTER TRIGGER … DISABLE: a trigger is turned off
/// by dropping it), by data source, database and trigger, kept in a file so they can be turned on again later.
/// </summary>
public sealed class DisabledTriggerStore(string file)
{
    /// <summary>The trigger's CREATE statement and the sql_mode it was created under.</summary>
    public sealed record Kept(string Create, string SqlMode);

    private Dictionary<string, Kept>? _kept;

    private Dictionary<string, Kept> All => _kept ??= Read();

    private Dictionary<string, Kept> Read()
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, Kept>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Key(Guid source, string database, string trigger) => $"{source:N}/{database}/{trigger}";

    /// <summary>The turned-off triggers of a database, by name.</summary>
    public IReadOnlyList<string> Names(Guid source, string database) =>
        [.. All.Keys.Where(k => k.StartsWith(Key(source, database, string.Empty), StringComparison.Ordinal)).Select(k => k[Key(source, database, string.Empty).Length..]).Order(StringComparer.Ordinal)];

    public Kept? Get(Guid source, string database, string trigger) => All.GetValueOrDefault(Key(source, database, trigger));

    public void Set(Guid source, string database, string trigger, Kept? kept)
    {
        if (kept is null)
        {
            All.Remove(Key(source, database, trigger));
        }
        else
        {
            All[Key(source, database, trigger)] = kept;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(All));
    }
}

/// <summary>
/// The maintenance tab's saved tasks (an operation on chosen tables with its options, run again by name) and trigger
/// control: triggers are turned off and on again.
/// </summary>
public sealed partial class MySqlMaintenanceViewModel
{
    /// <summary>The kind of the saved maintenance tasks.</summary>
    public const string TaskKind = "mysql-maintenance";

    private DisabledTriggerStore? _disabled;

    private DisabledTriggerStore Disabled => _disabled ??= new(Path.Combine(Services.Paths.Config, "disabled-triggers.json"));

    /// <summary>The operation run last (what a saved task repeats).</summary>
    public MaintenanceOperation LastOperation { get; private set; } = MaintenanceOperation.Analyze;

    /// <summary>The database's triggers, those on the server and those turned off.</summary>
    public ObservableCollection<TriggerChoice> Triggers { get; } = [];

    /// <summary>The saved maintenance tasks of this data source.</summary>
    public ObservableCollection<SavedTask> SavedTasks { get; } = [];

    [ObservableProperty]
    public partial SavedTask? SelectedTask { get; set; }

    /// <summary>Asks for a name (title, initial text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Reads the saved tasks again, keeping the chosen one.</summary>
    private void LoadSavedTasks()
    {
        var chosen = SelectedTask?.Name;
        SavedTasks.Clear();
        foreach (var task in Services.SavedTasks.For(TaskKind).Where(t => t.DataSourceId == Source.Id))
        {
            SavedTasks.Add(task);
        }

        SelectedTask = SavedTasks.FirstOrDefault(t => t.Name == chosen);
    }

    private async Task LoadTriggersAsync(string database)
    {
        var live = await MySqlQueries.TableAsync(await SessionAsync().ConfigureAwait(true),
            $"SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = {Dialect.StringLiteral(database)} ORDER BY 1").ConfigureAwait(true);
        Triggers.Clear();
        foreach (var name in live.Rows.Select(r => r[0]))
        {
            Triggers.Add(new TriggerChoice(name, false));
        }

        foreach (var name in Disabled.Names(Source.Id, database))
        {
            Triggers.Add(new TriggerChoice(name, true));
        }

        LoadSavedTasks();
    }

    /// <summary>Turns the ticked triggers off: each CREATE statement is kept, then the trigger dropped.</summary>
    [RelayCommand]
    public Task DisableTriggersAsync() => TriggersAsync(false);

    /// <summary>Turns the ticked triggers that were turned off on again, from their kept CREATE statements.</summary>
    [RelayCommand]
    public Task EnableTriggersAsync() => TriggersAsync(true);

    private async Task TriggersAsync(bool enable)
    {
        var database = Database!;
        var chosen = Triggers.Where(t => t.IsChecked && t.IsDisabled == enable).Select(t => t.Name).ToList();
        if (chosen.Count == 0)
        {
            Status = Loc.Instance["Maintenance.NoTriggers"];
            StatusIsError = true;
            return;
        }

        var title = Loc.Instance[enable ? "Maintenance.EnableTriggers" : "Maintenance.DisableTriggers"];
        if (Confirm is { } confirm && !await confirm(title, Loc.Instance.Format("Maintenance.TriggersConfirm", string.Join(", ", chosen))).ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var session = await SessionAsync().ConfigureAwait(true);
            foreach (var name in chosen)
            {
                var qualified = $"{Dialect.Quote(database)}.{Dialect.Quote(name)}";
                if (enable)
                {
                    var kept = Disabled.Get(Source.Id, database, name)!;
                    await ObjectSql.QueryAsync(session, $"USE {Dialect.Quote(database)}").ConfigureAwait(true);
                    await ObjectSql.QueryAsync(session, "SET @dude_sql_mode = @@SESSION.sql_mode").ConfigureAwait(true);
                    await ObjectSql.QueryAsync(session, $"SET SESSION sql_mode = {Dialect.StringLiteral(kept.SqlMode)}").ConfigureAwait(true);
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo? failed = null;
                    try
                    {
                        await ObjectSql.QueryAsync(session, kept.Create).ConfigureAwait(true);
                    }
                    catch (Exception e)
                    {
                        failed = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
                    }

                    // The session's own mode back either way (an await in a finally block leaves the compiler a branch no
                    // exception takes), then the failure, if any, with its own stack.
                    await ObjectSql.QueryAsync(session, "SET SESSION sql_mode = @dude_sql_mode").ConfigureAwait(true);
                    failed?.Throw();

                    Disabled.Set(Source.Id, database, name, null);
                }
                else
                {
                    var create = (await ObjectSql.QueryAsync(session, $"SHOW CREATE TRIGGER {qualified}").ConfigureAwait(true))[0];
                    Disabled.Set(Source.Id, database, name, new DisabledTriggerStore.Kept(Convert.ToString(create[2], CultureInfo.InvariantCulture)!,
                        Convert.ToString(create[1], CultureInfo.InvariantCulture)!));
                    await ObjectSql.QueryAsync(session, $"DROP TRIGGER {qualified}").ConfigureAwait(true);
                }
            }

            Status = Loc.Instance.Format(enable ? "Maintenance.TriggersOn" : "Maintenance.TriggersOff", chosen.Count);
            StatusIsError = false;
            await LoadTriggersAsync(database).ConfigureAwait(true);
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Saves the database, the ticked tables and triggers, the options and the last operation under a name.</summary>
    [RelayCommand]
    public async Task SaveTaskAsync()
    {
        if (AskText is null || await AskText(Loc.Instance["Maintenance.SaveTask"], SelectedTask?.Name ?? string.Empty).ConfigureAwait(true) is not { } name || name.Trim().Length == 0)
        {
            return;
        }

        var state = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["database"] = Database ?? string.Empty,
            ["operation"] = LastOperation.ToString(),
            ["tables"] = string.Join('\n', Tables.Where(t => t.IsChecked).Select(t => t.Name)),
            ["checkMode"] = CheckMode,
            ["local"] = Local ? "true" : "false",
            ["extended"] = ExtendedRepair ? "true" : "false",
        };
        Services.SavedTasks.Save(new SavedTask { Kind = TaskKind, Name = name.Trim(), DataSourceId = Source.Id, State = state });
        SelectedTask = null;
        LoadSavedTasks();
        SelectedTask = SavedTasks.First(t => t.Name == name.Trim());
    }

    /// <summary>Runs the chosen saved task: its database, tables and options, then its operation.</summary>
    [RelayCommand]
    public async Task RunTaskAsync()
    {
        if (SelectedTask is not { } task)
        {
            Status = Loc.Instance["Maintenance.ChooseTask"];
            StatusIsError = true;
            return;
        }

        var state = task.State;
        if (Database != state["database"])
        {
            Database = state["database"]; // loads its tables
            await _tablesLoad.ConfigureAwait(true);
        }
        var tables = state["tables"].Split('\n').ToHashSet(StringComparer.Ordinal);
        foreach (var table in Tables)
        {
            table.IsChecked = tables.Contains(table.Name);
        }

        CheckMode = state["checkMode"];
        Local = state["local"] == "true";
        ExtendedRepair = state["extended"] == "true";
        await Run(Enum.Parse<MaintenanceOperation>(state["operation"])).ConfigureAwait(true);
    }

    [RelayCommand]
    public void DeleteTask()
    {
        if (SelectedTask is { } task && Services.SavedTasks.Delete(TaskKind, task.Name))
        {
            SelectedTask = null;
            LoadSavedTasks();
        }
    }
}
