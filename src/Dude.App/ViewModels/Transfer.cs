using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Tasks;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;
using Dude.Tools.Transfer;

namespace Dude.App.ViewModels;

/// <summary>One column of a transfer: whether it is copied, what is read (a column or an expression converting it) and where it goes.</summary>
public sealed partial class TransferColumn : ObservableObject
{
    public TransferColumn(string column)
    {
        Column = column;
        Source = column;
        Target = column;
    }

    public string Column { get; }

    public string FromLabel => Loc.Instance.Format("Transfer.FromOf", Column);

    public string IntoLabel => Loc.Instance.Format("Transfer.IntoOf", Column);

    [ObservableProperty]
    public partial bool Include { get; set; } = true;

    [ObservableProperty]
    public partial string Source { get; set; }

    [ObservableProperty]
    public partial string Target { get; set; }
}

/// <summary>
/// Copies the rows of a table into a table of the same or another data source: column mapping with conversions, what
/// to do with rows that already exist, batches with optional commits after each, and a filter.
/// </summary>
public sealed partial class TransferDocumentViewModel : SourceDocument
{
    public const string KindName = "transfer";

    /// <summary>Each copy has a tab of its own (copying from another table opens another).</summary>
    public override string ObjectKey => Id!;

    public TransferDocumentViewModel(AppServices services, DataSource source, TableRef table, IEnumerable<string> columns, IEnumerable<string> keys, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}:{table.Schema}.{table.Name}", Loc.Instance.Format("Transfer.Title", table.Name))
    {
        Table = table;
        Modes =
        [
            new(ImportMode.Append, Loc.Instance["Transfer.Mode.Append"]), new(ImportMode.SkipDuplicates, Loc.Instance["Transfer.Mode.Skip"]),
            new(ImportMode.Upsert, Loc.Instance["Transfer.Mode.Upsert"]), new(ImportMode.TruncateFirst, Loc.Instance["Transfer.Mode.Truncate"]),
        ];
        Mode = Modes[0];
        Targets = [.. services.DataSources.All];
        TargetSource = Targets.FirstOrDefault(t => t.Id == source.Id);
        TargetTable = $"{table.Schema}.{table.Name}";
        KeyColumns = string.Join(", ", keys);
        foreach (var column in columns)
        {
            Columns.Add(new TransferColumn(column));
        }
    }

    /// <summary>The table read from.</summary>
    public TableRef Table { get; }

    /// <summary>The table a saved tab copies from (its id ends with schema.table).</summary>
    public static TableRef? TableOf(string id) =>
        id.Split(':') is [_, _, _, var qualified] && qualified.Split('.', 2) is [var schema, var name] ? new TableRef(schema, name) : null;

    public ObservableCollection<TransferColumn> Columns { get; } = [];

    public IReadOnlyList<DataSource> Targets { get; }

    [ObservableProperty]
    public partial DataSource? TargetSource { get; set; }

    /// <summary>schema.table to copy into.</summary>
    [ObservableProperty]
    public partial string TargetTable { get; set; }

    public IReadOnlyList<Choice<ImportMode>> Modes { get; }

    [ObservableProperty]
    public partial Choice<ImportMode> Mode { get; set; }

    [ObservableProperty]
    public partial string KeyColumns { get; set; }

    [ObservableProperty]
    public partial decimal BatchSize { get; set; } = 500;

    [ObservableProperty]
    public partial bool CommitEachBatch { get; set; }

    /// <summary>Create the target table first (unless it exists), with the source's column types in the target's SQL.</summary>
    [ObservableProperty]
    public partial bool CreateTable { get; set; }

    /// <summary>A condition the copied rows meet (SQL of the source).</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    public partial bool IsRunning { get; set; }

    public bool CanRun => !IsRunning;

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>Raised after rows were copied (the explorer refreshes the target).</summary>
    public event EventHandler<DataSource>? Finished;

    /// <summary>Copies the rows as a background task.</summary>
    [RelayCommand]
    public async Task Run()
    {
        var columns = Columns.Where(c => c.Include).ToList();
        if (IsRunning || TargetSource is not { } target || columns.Count == 0 || TargetTable.Trim().Length == 0)
        {
            (Status, StatusIsError) = (Loc.Instance["Transfer.Missing"], true);
            return;
        }

        var parts = TargetTable.Trim().Split('.', 2);
        var into = parts.Length == 2 ? new TableRef(parts[0], parts[1]) : new TableRef(null, parts[0]);
        var plan = new ImportPlan
        {
            Target = into,
            Columns = [.. columns.Select(c => new ColumnMapping(c.Source.Trim(), c.Target.Trim()))],
            Mode = Mode.Value,
            KeyColumns = [.. KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            BatchSize = Math.Max(1, (int)BatchSize),
            SingleTransaction = !CommitEachBatch,
        };
        IsRunning = true;
        IsBusy = true;
        (Status, StatusIsError) = (Loc.Instance["Backup.Running"], false);
        ImportResult? result = null;
        var task = Services.Tasks.Run(Title!, async (progress, token) =>
        {
            await using var from = await Services.Connections.OpenAsync(Source, Services.DataSources, cancellationToken: token).ConfigureAwait(false);
            IReadOnlyList<ColumnInfo> types = [];
            var data = await RowTransfer.ReadAsync(from.Session, Dialect, Table, [.. plan.Columns.Select(c => c.Source)], Filter, token, read => types = read).ConfigureAwait(false);
            await using var to = await Services.Connections.OpenAsync(target, Services.DataSources, cancellationToken: token).ConfigureAwait(false);
            var targetDialect = Services.Drivers.Get(target.DriverId).Dialect;
            if (CreateTable)
            {
                plan = plan with { CreateTableSql = RowTransfer.CreateTable(into, [.. plan.Columns.Select(c => c.Target)], types, Dialect, targetDialect) };
            }

            var rows = new Progress<long>(n =>
            {
                var share = (double)n / data.Rows.Count; // reported after each batch of rows, so there are rows
                progress.Report(share);
                Progress = share * 100;
            });
            result = await ImportRunner.RunAsync(to.Session, targetDialect, data, plan, rows, token).ConfigureAwait(false);
        });
        await task.Completion.ConfigureAwait(true);
        IsRunning = false;
        IsBusy = false;
        if (task.State == BackgroundTaskState.Completed)
        {
            var done = result!; // a completed copy always has its result
            Status = Loc.Instance.Format("Transfer.Done", done.Imported, done.Failed)
                + (done.Errors.Count > 0 ? " " + done.Errors[0].Message : string.Empty);
            StatusIsError = !done.Completed || done.Failed > 0;
            Finished?.Invoke(this, target);
        }
        else
        {
            (Status, StatusIsError) = (Loc.Instance.Format("Backup.Failed", task.Error), true);
        }
    }

    public override Dictionary<string, string> CaptureState() => new()
    {
        ["target"] = TargetSource?.Id.ToString("N") ?? string.Empty,
        ["table"] = TargetTable,
        ["mode"] = Mode.Value.ToString(),
        ["keys"] = KeyColumns,
        ["batch"] = BatchSize.ToString(CultureInfo.InvariantCulture),
        ["commitEach"] = CommitEachBatch ? "true" : "false",
        ["filter"] = Filter,
        ["columns"] = string.Join('\u001e', Columns.Select(c => string.Join('\u001f', c.Column, c.Include ? "1" : "0", c.Source, c.Target))),
    };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        TargetSource = Targets.FirstOrDefault(t => t.Id.ToString("N") == state.GetValueOrDefault("target")) ?? TargetSource;
        TargetTable = state.GetValueOrDefault("table", TargetTable);
        Mode = Modes.FirstOrDefault(m => m.Value.ToString() == state.GetValueOrDefault("mode")) ?? Mode;
        KeyColumns = state.GetValueOrDefault("keys", KeyColumns);
        BatchSize = decimal.TryParse(state.GetValueOrDefault("batch"), NumberStyles.Number, CultureInfo.InvariantCulture, out var batch) ? batch : BatchSize;
        CommitEachBatch = state.GetValueOrDefault("commitEach") == "true";
        Filter = state.GetValueOrDefault("filter", Filter);
        if (state.TryGetValue("columns", out var columns) && columns.Length > 0 && Columns.Count == 0)
        {
            foreach (var parts in columns.Split('\u001e').Select(c => c.Split('\u001f')).Where(p => p.Length == 4))
            {
                Columns.Add(new TransferColumn(parts[0]) { Include = parts[1] == "1", Source = parts[2], Target = parts[3] });
            }
        }
    }

    /// <summary>The columns and primary key of a table node, for a new transfer.</summary>
    public static (IReadOnlyList<string> Columns, IReadOnlyList<string> Keys) Shape(DbObject table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return ([.. table.ChildrenOf(ObjectKind.Column).Where(c => c.Column?.IsGenerated != true).Select(c => c.Name)],
            table.ChildrenOf(ObjectKind.PrimaryKey).FirstOrDefault()?.Key?.Columns ?? []);
    }
}
