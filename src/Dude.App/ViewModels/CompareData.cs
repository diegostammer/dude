using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Grid;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>A column of the first table and the column of the second it is compared with (empty: not compared), and whether it is part of the key.</summary>
public sealed partial class CompareColumn : ObservableObject
{
    public CompareColumn(string left, IReadOnlyList<string> rightColumns, string? right, bool key)
    {
        Left = left;
        RightColumns = [string.Empty, .. rightColumns];
        Right = right ?? string.Empty;
        IsKey = key;
    }

    public string Left { get; }

    /// <summary>The second table's columns, after an empty entry for "not compared".</summary>
    public IReadOnlyList<string> RightColumns { get; }

    [ObservableProperty]
    public partial string Right { get; set; }

    [ObservableProperty]
    public partial bool IsKey { get; set; }

    public string RightName => Loc.Instance.Format("Compare.MapRightOf", Left);

    public string KeyName => Loc.Instance.Format("Compare.MapKeyOf", Left);
}

/// <summary>A difference as the compare tab lists it.</summary>
public sealed record DifferenceLine(string Kind, string Key, string Columns);

/// <summary>Compares the rows of two tables (or views) of a data source, matched by key columns.</summary>
public sealed partial class CompareDataViewModel : DudeDocument
{
    public const string KindName = "compare";

    /// <summary>Every export, import or comparison is a tab of its own.</summary>
    public override string ObjectKey => Id;

    /// <summary>Rows read from each side at most.</summary>
    public const int RowLimit = 100_000;

    private readonly AppServices _services;

    public CompareDataViewModel(AppServices services, DataSource source, TableRef left, TableRef right)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("Compare.Title", Checked(left).Name, Checked(right).Name))
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        DataSource = source;
        var dialect = services.Drivers.Get(source.DriverId).Dialect;
        Left = dialect.Qualify(left.Schema, left.Name);
        Right = dialect.Qualify(right.Schema, right.Name);
    }

    private static TableRef Checked(TableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table;
    }

    public DataSource DataSource { get; }

    [ObservableProperty]
    public partial string Left { get; set; }

    [ObservableProperty]
    public partial string Right { get; set; }

    /// <summary>Columns that match rows, comma-separated (empty: the first table's primary key).</summary>
    [ObservableProperty]
    public partial string KeyColumns { get; set; } = string.Empty;

    public ObservableCollection<DifferenceLine> Differences { get; } = [];

    /// <summary>A SQL condition limiting the first table's rows (empty: all).</summary>
    [ObservableProperty]
    public partial string LeftWhere { get; set; } = string.Empty;

    /// <summary>A SQL condition limiting the second table's rows (empty: all).</summary>
    [ObservableProperty]
    public partial string RightWhere { get; set; } = string.Empty;

    /// <summary>Which columns are compared with which, and the key; empty compares the columns of the same name.</summary>
    public ObservableCollection<CompareColumn> Mappings { get; } = [];

    public bool HasMappings => Mappings.Count > 0;

    /// <summary>The synchronization script deletes rows only the second table has.</summary>
    [ObservableProperty]
    public partial bool DeleteExtra { get; set; }

    partial void OnDeleteExtraChanged(bool value) => WriteSyncScript();

    /// <summary>The statements that make the second table's rows like the first's (after a comparison).</summary>
    [ObservableProperty]
    public partial string SyncScript { get; private set; } = string.Empty;

    /// <summary>Puts text on the clipboard.</summary>
    public Action<string>? Copy { get; set; }

    /// <summary>Opens a console on the data source holding a script.</summary>
    public Action<DataSource, string>? OpenConsole { get; set; }

    private Func<bool, IReadOnlyList<string>>? _sync;

    private void WriteSyncScript() => SyncScript = _sync is null ? string.Empty : string.Join("\n", _sync(DeleteExtra));

    [RelayCommand]
    public void CopySyncScript() => Copy?.Invoke(SyncScript);

    [RelayCommand]
    public void OpenSyncScript() => OpenConsole?.Invoke(DataSource, SyncScript);

    /// <summary>Reads both tables' columns and pairs them automatically (by name, case and underscores aside); the key starts as the first table's primary key.</summary>
    [RelayCommand]
    public async Task MapColumnsAsync()
    {
        IsBusy = true;
        SummaryIsError = false;
        try
        {
            await using var connection = await _services.Connections.OpenAsync(DataSource, _services.DataSources).ConfigureAwait(true);
            var (left, _) = await ReadAsync(connection.Session, Left, "1 = 0").ConfigureAwait(true);
            var (right, _) = await ReadAsync(connection.Session, Right, "1 = 0").ConfigureAwait(true);
            var key = KeyList() is { Count: > 0 } typed ? typed : await PrimaryKeyAsync(connection.Session, _services.Drivers.Get(DataSource.DriverId).Dialect, Left).ConfigureAwait(true);
            Mappings.Clear();
            foreach (var (l, r) in DataCompare.MapColumns(left, right))
            {
                Mappings.Add(new CompareColumn(l, right, r, key.Contains(l, StringComparer.Ordinal)));
            }

            Summary = Loc.Instance.Format("Compare.Mapped", Mappings.Count(m => m.Right.Length > 0), Mappings.Count);
        }
        catch (Exception e) when (TableEditorViewModel.Recoverable(e))
        {
            Summary = e.Message;
            SummaryIsError = true;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(HasMappings));
        }
    }

    /// <summary>Forgets the mapping: columns of the same name are compared again.</summary>
    [RelayCommand]
    public void ClearMapping()
    {
        Mappings.Clear();
        OnPropertyChanged(nameof(HasMappings));
    }

    private List<string> KeyList() => [.. KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    public partial bool SummaryIsError { get; private set; }

    /// <summary>Reads both tables and lists rows only on one side and rows whose values differ.</summary>
    [RelayCommand]
    public async Task CompareAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Differences.Clear();
        _sync = null;
        SyncScript = string.Empty;
        SummaryIsError = false;
        Summary = Loc.Instance["Compare.Running"];
        try
        {
            await using var connection = await _services.Connections.OpenAsync(DataSource, _services.DataSources).ConfigureAwait(true);
            var (columns, left) = await ReadAsync(connection.Session, Left, LeftWhere).ConfigureAwait(true);
            var (rightColumns, right) = await ReadAsync(connection.Session, Right, RightWhere).ConfigureAwait(true);
            var pairs = Mappings.Count > 0
                ? Mappings.Where(m => m.Right.Length > 0).Select(m => (Left: m.Left, Right: m.Right)).ToList()
                : columns.Intersect(rightColumns, StringComparer.Ordinal).Select(c => (Left: c, Right: c)).ToList();
            var shared = pairs.Select(p => p.Left).ToList();
            var key = Mappings.Count > 0 ? Mappings.Where(m => m.IsKey && m.Right.Length > 0).Select(m => m.Left).ToList() : KeyList();
            if (key.Count == 0 && Mappings.Count == 0)
            {
                key = [.. await PrimaryKeyAsync(connection.Session, _services.Drivers.Get(DataSource.DriverId).Dialect, Left).ConfigureAwait(true)];
                KeyColumns = string.Join(", ", key);
            }

            if (key.Count == 0 || key.Any(k => !shared.Contains(k)))
            {
                throw new InvalidOperationException(Loc.Instance["Compare.NoKey"]);
            }

            IReadOnlyList<object?> Pick(IReadOnlyList<string> names, IEnumerable<string> wanted, object?[] row) => [.. wanted.Select(c => row[names.ToList().IndexOf(c)])];
            var leftRows = left.Select(r => Pick(columns, shared, r)).ToList();
            var (differences, same) = DataCompare.Compare(shared, leftRows, right.Select(r => Pick(rightColumns, pairs.Select(p => p.Right), r)), key);
            foreach (var difference in differences)
            {
                Differences.Add(new DifferenceLine(
                    Loc.Instance["Compare." + difference.Kind],
                    string.Join(", ", difference.Key.Select(v => v is null ? "NULL" : CellValues.FullText(v))),
                    string.Join(", ", difference.Columns)));
            }

            var dialect = _services.Drivers.Get(DataSource.DriverId).Dialect;
            var targets = pairs.Select(p => p.Right).ToList();
            _sync = deleteExtra => DataCompare.SyncStatements(dialect, Right, shared, targets, key, differences, leftRows, deleteExtra);
            WriteSyncScript();
            Summary = Loc.Instance.Format("Compare.Summary", same, differences.Count(d => d.Kind == DifferenceKind.Changed), differences.Count(d => d.Kind == DifferenceKind.Removed), differences.Count(d => d.Kind == DifferenceKind.Added));
        }
        catch (Exception e) when (TableEditorViewModel.Recoverable(e))
        {
            Summary = e.Message;
            SummaryIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static async Task<(IReadOnlyList<string> Columns, List<object?[]> Rows)> ReadAsync(IDbSession session, string table, string where)
    {
        IReadOnlyList<string> columns = [];
        var rows = new List<object?[]>();
        var filter = string.IsNullOrWhiteSpace(where) ? string.Empty : $" WHERE {where.Trim()}";
        await foreach (var e in session.ExecuteAsync($"SELECT * FROM {table}{filter}", new ExecutionOptions { MaxRows = RowLimit }).ConfigureAwait(true))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = [.. started.Columns.Select(c => c.Name)];
                    break;
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } failed }:
                    throw new InvalidOperationException(failed.Text);
            }
        }

        return (columns, rows);
    }

    private static async Task<IReadOnlyList<string>> PrimaryKeyAsync(IDbSession session, Sdk.Dialects.SqlDialect dialect, string table)
    {
        var parts = table.Split('.', 2).Select(dialect.Unquote).ToArray();
        if (session is not ISchemaInspector inspector || parts.Length != 2)
        {
            return [];
        }

        var model = await inspector.InspectAsync(new InspectionScope { Schemas = [parts[0]] }).ConfigureAwait(true);
        var found = model.Descendants().FirstOrDefault(o => o.Kind is ObjectKind.Table or ObjectKind.View && o.Name == parts[1]);
        return found?.ChildrenOf(ObjectKind.PrimaryKey).FirstOrDefault()?.Key?.Columns ?? [];
    }
}
