using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Export;
using Dude.Tools.Import;
using SortKey = Dude.Tools.Editing.SortKey;

namespace Dude.App.ViewModels;

/// <summary>A grid row of the table editor: shows an <see cref="EditRow"/>'s values and writes edits back through the buffer.</summary>
public sealed class GridRow(EditBuffer buffer, EditRow row) : INotifyPropertyChanged
{
    public EditRow Row => row;

    public RowState State => row.State;

    /// <summary>The value of a column (setting it stages an edit; text "NULL" is not special, use Set NULL).</summary>
    public object? this[int column]
    {
        get => row.Values[column];
        set
        {
            // Committing an untouched NULL cell gives "": that is not an edit.
            if (!Equals(row.Values[column], value) && !(row.Values[column] is null && value is ""))
            {
                buffer.SetValue(row, column, value);
            }
        }
    }

    /// <summary>Per column: the cell has a pending edit.</summary>
    public bool[] Changed => [.. Enumerable.Range(0, row.Values.Length).Select(row.IsChanged)];

    /// <summary>Per column: shown text for DEFAULT and SQL-expression edits (and unset cells of new rows, which get their default), else null.</summary>
    public string?[] Pending => [.. Enumerable.Range(0, row.Values.Length).Select(i => row.EditOf(i) switch
    {
        { IsDefault: true } => "DEFAULT",
        { Expression: { } sql } => sql,
        null when row.State == RowState.Inserted => "DEFAULT",
        _ => null,
    })];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Tells the grid to re-read the row (after an edit, undo or revert).</summary>
    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Changed)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Pending)));
    }
}

/// <summary>
/// The data editor of a table or view: a page of rows read with a server-side filter, sort and paging; edits are
/// staged (coloured, undoable) and submitted as one transaction, or joined to an open manual transaction.
/// </summary>
public sealed partial class TableEditorViewModel : DudeDocument, IDataSourceDocument
{
    public const string KindName = "table";

    public const int DefaultPageSize = 500;

    /// <summary>Page sizes offered in the toolbar (0 = all rows).</summary>
    public static IReadOnlyList<int> PageSizes { get; } = [100, 500, 1000, 5000, 0];

    private readonly AppServices _services;
    private readonly Func<DbObject?> _metadata;
    private Connection? _connection;
    private DbObject? _model;

    public TableEditorViewModel(AppServices services, DataSource source, TableRef table, Func<DbObject?>? metadata = null, string? id = null)
        : base(KindName, id ?? NewId(source, table), table.Name)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        _services = services;
        _metadata = metadata ?? (() => null);
        Source = source;
        Table = table;
        PageSize = DefaultPageSize;
    }

    public DataSource Source { get; private set; }

    public override string? TabColor => Color;

    public override string? TabIcon => DataSourceLook.Icon(_services, Source);

    /// <summary>The data source was edited: follow its new colour and icon.</summary>
    public void SourceChanged(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;

        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(Color));
        NotifyTabLook();
    }

    public TableRef Table { get; }

    /// <summary>"table:{data source}:{schema}:{table}:{tab}" (names escaped), so a restored tab knows what to open.</summary>
    public static string NewId(DataSource source, TableRef table)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(table);
        return $"{KindName}:{source.Id:N}:{Uri.EscapeDataString(table.Schema ?? string.Empty)}:{Uri.EscapeDataString(table.Name)}:{Guid.NewGuid():N}";
    }

    /// <summary>The table named in a tab id made by <see cref="NewId"/>.</summary>
    public static TableRef? TableOf(string id) =>
        id.Split(':') is [KindName, _, var schema, var name, _] && name.Length > 0
            ? new TableRef(schema.Length == 0 ? null : Uri.UnescapeDataString(schema), Uri.UnescapeDataString(name))
            : null;

    public override string ObjectKey => $"{KindName}:{Source.Id:N}:{Table.Schema}.{Table.Name}";

    public SqlDialect Dialect => _services.Drivers.Get(Source.DriverId).Dialect;

    public string Color => DataSourceLook.Color(_services, Source);

    /// <summary>The loaded page; null until the first load.</summary>
    [ObservableProperty]
    public partial EditBuffer? Buffer { get; private set; }

    public ObservableCollection<GridRow> Rows { get; } = [];

    /// <summary>Visible columns (the hidden row id is left out); their ordinals index the row values.</summary>
    public ObservableCollection<ColumnInfo> Columns { get; } = [];

    [ObservableProperty]
    public partial string Where { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string OrderBy { get; set; } = string.Empty;

    /// <summary>Header-click sort (server side), first key first.</summary>
    public ObservableCollection<SortKey> Sort { get; } = [];

    [ObservableProperty]
    public partial int PageSize { get; set; }

    [ObservableProperty]
    public partial long Offset { get; set; }

    /// <summary>Rows matching the filter, once counted.</summary>
    [ObservableProperty]
    public partial long? TotalRows { get; set; }

    [ObservableProperty]
    public partial bool HasMore { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; set; }

    /// <summary>The DML that Submit would run, shown in the preview pane.</summary>
    [ObservableProperty]
    public partial string? PreviewText { get; set; }

    [ObservableProperty]
    public partial string? SelectionSummary { get; set; }

    [ObservableProperty]
    public partial bool InTransaction { get; set; }

    public bool CanEdit => Buffer?.Identity.CanEdit == true && !Source.ReadOnly;

    public bool HasChanges => Buffer?.HasChanges == true;

    public string PageText => Rows.Count == 0
        ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.PageEmpty"], TotalRows?.ToString("N0", CultureInfo.CurrentCulture) ?? "?")
        : string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.Page"], Offset + 1, Offset + Rows.Count(r => r.State != RowState.Inserted), TotalRows?.ToString("N0", CultureInfo.CurrentCulture) ?? "?");

    /// <summary>Raised after columns change (the view rebuilds its grid columns).</summary>
    public event EventHandler? ColumnsChanged;

    private async Task<Connection> ConnectionAsync()
    {
        if (_connection is { IsStale: false } open && open.Session.IsOpen)
        {
            open.Touch();
            return open;
        }

        _connection = await _services.Connections.OpenAsync(Source, _services.DataSources).ConfigureAwait(true);
        return _connection;
    }

    /// <summary>
    /// The page request. Without a chosen order, rows are ordered by the primary (or unique) key so pages stay stable
    /// while rows change; heap order moves after every update.
    /// </summary>
    private TableDataRequest Request(RowIdentity? identity) => new(Table)
    {
        Where = Where,
        OrderBy = OrderBy,
        Order = Sort.Count > 0 || !string.IsNullOrWhiteSpace(OrderBy) || identity is not { IsUnique: true, UsesRowId: false }
            ? [.. Sort]
            : [.. identity.Columns.Select(c => new SortKey(c))],
        Offset = Offset,
        PageSize = PageSize,
        IncludeRowId = identity?.UsesRowId == true,
    };

    /// <summary>The table's metadata from the explorer, or read on demand.</summary>
    private async Task<DbObject?> ModelAsync(Connection connection)
    {
        if (_model is not null)
        {
            return _model;
        }

        _model = _metadata()?.Descendants().FirstOrDefault(Matches);
        if (_model is null && connection.Session is ISchemaInspector inspector && Table.Schema is { } schema)
        {
            var model = await inspector.InspectAsync(new InspectionScope { Schemas = [schema] }).ConfigureAwait(true);
            _model = model.Descendants().FirstOrDefault(Matches);
        }

        return _model;
    }

    private bool Matches(DbObject o) =>
        o.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable
        && o.Name == Table.Name && o.Ancestor(ObjectKind.Schema)?.Name == Table.Schema;

    /// <summary>Reads the current page (asks first when there are unsaved changes).</summary>
    [RelayCommand]
    public async Task ReloadAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusIsError = false;
        try
        {
            var connection = await ConnectionAsync().ConfigureAwait(true);
            var model = await ModelAsync(connection).ConfigureAwait(true);
            var identity = model is null ? new RowIdentity([], false) { CanEdit = false } : RowIdentity.Choose(model, Dialect);
            var page = Request(identity) with { PageSize = PageSize == 0 ? 0 : PageSize + 1 }; // one extra row tells whether there is a next page
            IReadOnlyList<ColumnInfo> columns = [];
            var rows = new List<object?[]>();
            string? error = null;
            var started = DateTimeOffset.Now;
            await foreach (var e in connection.Session.ExecuteAsync(TableDataSql.Select(page, Dialect), new ExecutionOptions { MaxValueLength = 100_000 }).ConfigureAwait(true))
            {
                switch (e)
                {
                    case ResultSetStarted s:
                        columns = s.Columns;
                        break;
                    case RowsChunk chunk:
                        rows.AddRange(chunk.Rows);
                        break;
                    case RequestCompleted { Error: { } failed }:
                        error = failed.Text;
                        break;
                }
            }

            if (error is not null)
            {
                Status = error;
                StatusIsError = true;
                return;
            }

            HasMore = PageSize > 0 && rows.Count > PageSize;
            if (HasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }
            else
            {
                TotalRows = Offset + rows.Count; // the last page tells the total
            }

            var columnsChanged = Buffer is null || !Buffer.Columns.Select(c => c.Name).SequenceEqual(columns.Select(c => c.Name));
            var buffer = new EditBuffer(Table, model is null ? columns : EditBuffer.MarkGenerated(columns, model), identity);
            buffer.Load(rows);
            buffer.Changed += (_, _) => OnBufferChanged();
            Buffer = buffer;
            if (columnsChanged)
            {
                Columns.Clear();
                foreach (var column in columns.Where(c => c.Ordinal != buffer.RowIdOrdinal))
                {
                    Columns.Add(column);
                }

                ColumnsChanged?.Invoke(this, EventArgs.Empty);
            }

            RebuildRows();
            InTransaction = connection.Session.TransactionStatus != TransactionStatus.Idle;
            Status = string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.Loaded"], rows.Count, (DateTimeOffset.Now - started).TotalMilliseconds);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or TimeoutException or System.Data.Common.DbException or OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(PageText));
        }
    }

    private void RebuildRows()
    {
        Rows.Clear();
        foreach (var row in Buffer!.Rows)
        {
            Rows.Add(new GridRow(Buffer, row));
        }
    }

    private void OnBufferChanged()
    {
        // Keep wrappers for rows that are still there (the grid keeps its selection), add new ones, drop removed ones.
        var buffer = Buffer!;
        var wrappers = Rows.ToDictionary(r => r.Row);
        Rows.Clear();
        foreach (var row in buffer.Rows)
        {
            var wrapper = wrappers.TryGetValue(row, out var kept) ? kept : new GridRow(buffer, row);
            Rows.Add(wrapper);
            wrapper.Refresh();
        }

        PreviewText = buffer.HasChanges ? string.Join(";\n", buffer.Preview(_services.Drivers.Get(Source.DriverId).CreateDmlBuilder()).Select(s => s.Preview)) + ";" : null;
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(PageText));
    }

    // ---- Paging, sorting, filtering --------------------------------------------------------------

    [RelayCommand]
    public Task FirstPageAsync()
    {
        Offset = 0;
        return ReloadAsync();
    }

    [RelayCommand]
    public Task NextPageAsync()
    {
        if (!HasMore)
        {
            return Task.CompletedTask;
        }

        Offset += PageSize;
        return ReloadAsync();
    }

    [RelayCommand]
    public Task PreviousPageAsync()
    {
        Offset = Math.Max(0, Offset - PageSize);
        return ReloadAsync();
    }

    [RelayCommand]
    public async Task LastPageAsync()
    {
        await CountRowsAsync().ConfigureAwait(true);
        if (TotalRows is { } total && PageSize > 0)
        {
            Offset = Math.Max(0, (total - 1) / PageSize * PageSize);
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Counts the rows the filter matches (on demand: it can be slow on large tables).</summary>
    [RelayCommand]
    public async Task CountRowsAsync()
    {
        var connection = await ConnectionAsync().ConfigureAwait(true);
        await foreach (var e in connection.Session.ExecuteAsync(TableDataSql.Count(Request(null), Dialect)).ConfigureAwait(true))
        {
            switch (e)
            {
                case RowsChunk { Rows: [[var count, ..], ..] }:
                    TotalRows = Convert.ToInt64(count, CultureInfo.InvariantCulture);
                    break;
                case RequestCompleted { Error: { } failed }:
                    Status = failed.Text;
                    StatusIsError = true;
                    break;
            }
        }

        OnPropertyChanged(nameof(PageText));
    }

    /// <summary>Header click: sort by the column (ascending, then descending, then off); with <paramref name="add"/> it adds a sort level.</summary>
    public Task ToggleSortAsync(string column, bool add = false)
    {
        var existing = Sort.FirstOrDefault(k => k.Column == column);
        if (!add)
        {
            Sort.Clear();
        }
        else if (existing is not null)
        {
            Sort.Remove(existing);
        }

        if (existing is null)
        {
            Sort.Add(new SortKey(column));
        }
        else if (!existing.Descending)
        {
            Sort.Add(existing with { Descending = true });
        }

        OrderBy = string.Empty;
        Offset = 0;
        return ReloadAsync();
    }

    /// <summary>Filters by a cell's value (or excludes it).</summary>
    public Task FilterByValueAsync(int column, object? value, bool exclude = false)
    {
        var name = Buffer!.Columns[column].Name;
        var condition = exclude ? TableDataSql.NotEqualTo(name, value, Dialect) : TableDataSql.EqualTo(name, value, Dialect);
        Where = TableDataSql.And(Where, condition) ?? string.Empty;
        Offset = 0;
        TotalRows = null;
        return ReloadAsync();
    }

    [RelayCommand]
    public Task ApplyFilterAsync()
    {
        Offset = 0;
        TotalRows = null;
        return ReloadAsync();
    }

    [RelayCommand]
    public Task ClearFilterAsync()
    {
        Where = string.Empty;
        OrderBy = string.Empty;
        Sort.Clear();
        return ApplyFilterAsync();
    }

    // ---- Editing ---------------------------------------------------------------------------------

    /// <summary>Rows selected in the grid (set by the view).</summary>
    public IReadOnlyList<GridRow> SelectedRows { get; set; } = [];

    /// <summary>Cells selected in the grid as (row, column ordinal) (set by the view).</summary>
    public IReadOnlyList<(GridRow Row, int Column)> SelectedCells { get; set; } = [];

    /// <summary>Updates the status-bar statistics of the selected cells.</summary>
    public void SelectionChanged()
    {
        if (SelectedCells.Count < 2)
        {
            SelectionSummary = null;
            return;
        }

        var stats = CellStatistics.Of(SelectedCells.Select(c => c.Row[c.Column]));
        SelectionSummary = stats.Sum is { } sum
            ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.StatsNumbers"], stats.Count, sum, stats.Average, stats.Min, stats.Max)
            : string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.StatsValues"], stats.Count, stats.Distinct, stats.Nulls);
    }

    private bool Guard()
    {
        if (CanEdit)
        {
            return true;
        }

        Status = Loc.Instance[Source.ReadOnly ? "Table.ReadOnlySource" : "Table.ReadOnly"];
        StatusIsError = true;
        return false;
    }

    [RelayCommand]
    public void AddRow()
    {
        if (Guard())
        {
            var index = SelectedRows.Count > 0 ? Buffer!.Rows.ToList().IndexOf(SelectedRows[^1].Row) + 1 : Buffer!.Rows.Count;
            Buffer.AddRow(index);
        }
    }

    [RelayCommand]
    public void DuplicateRows()
    {
        if (Guard())
        {
            foreach (var row in SelectedRows.ToList())
            {
                Buffer!.DuplicateRow(row.Row);
            }
        }
    }

    [RelayCommand]
    public void DeleteRows()
    {
        if (Guard() && SelectedRows.Count > 0)
        {
            Buffer!.Delete(SelectedRows.Select(r => r.Row));
        }
    }

    private void SetCells(CellAssignment value)
    {
        if (Guard() && SelectedCells.Count > 0)
        {
            try
            {
                Buffer!.SetMany(SelectedCells.Select(c => (c.Row.Row, c.Column)), value);
            }
            catch (InvalidOperationException e)
            {
                Status = e.Message;
                StatusIsError = true;
            }
        }
    }

    [RelayCommand]
    public void SetNull() => SetCells(new CellAssignment(string.Empty, null));

    [RelayCommand]
    public void SetDefault() => SetCells(CellAssignment.Default(string.Empty));

    /// <summary>Sets the selected cells to a SQL expression (now(), gen_random_uuid(), …).</summary>
    public void SetExpression(string sql)
    {
        if (!string.IsNullOrWhiteSpace(sql))
        {
            SetCells(CellAssignment.Sql(string.Empty, sql.Trim()));
        }
    }

    [RelayCommand]
    public void RevertSelected()
    {
        Buffer?.Revert(SelectedRows.Select(r => r.Row));
    }

    [RelayCommand]
    public void RevertAll() => Buffer?.RevertAll();

    [RelayCommand]
    public void Undo() => Buffer?.Undo();

    [RelayCommand]
    public void Redo() => Buffer?.Redo();

    /// <summary>Pastes clipboard text (tab-separated, as spreadsheets copy) at the first selected cell.</summary>
    public void Paste(string text)
    {
        if (!Guard() || string.IsNullOrEmpty(text))
        {
            return;
        }

        var data = TabularReaders.ReadCsv(text, new CsvReadOptions { Delimiter = text.Contains('\t', StringComparison.Ordinal) ? '\t' : null, Header = false, NullValues = [] });
        var start = SelectedCells.Count > 0 ? SelectedCells[0] : (Row: (GridRow?)null, Column: 0);
        var rowIndex = start.Row is null ? Buffer!.Rows.Count : Buffer!.Rows.ToList().IndexOf(start.Row.Row);
        Buffer.Paste(rowIndex, start.Column, [.. data.Rows.Select(r => (IReadOnlyList<string?>)[.. r.Select(v => v?.ToString())])]);
    }

    /// <summary>The selected rows (or all) as text in a format: TSV for spreadsheets, SQL INSERTs, JSON, Markdown, …</summary>
    public Task<string> CopyAsync(ExportFormat format = ExportFormat.Tsv, bool header = true)
    {
        var rows = (SelectedRows.Count > 0 ? SelectedRows : Rows).Select(r => r.Row.Values);
        return RowExporter.ToTextAsync(Buffer?.Columns ?? [], rows, ExportOptions.For(format) with
        {
            TableName = Dialect.Qualify(Table.Schema, Table.Name),
            Header = header,
            Columns = [.. Columns.Select(c => c.Ordinal)],
        }, Dialect);
    }

    /// <summary>Runs the pending changes (in auto-commit mode they are committed; in a manual transaction they join it).</summary>
    [RelayCommand]
    public Task SubmitAsync() => SubmitAsync(commit: false);

    /// <summary>Runs the pending changes and commits the open manual transaction.</summary>
    [RelayCommand]
    public Task SubmitAndCommitAsync() => SubmitAsync(commit: true);

    private async Task SubmitAsync(bool commit)
    {
        if (Buffer is not { HasChanges: true } buffer || IsBusy)
        {
            return;
        }

        IsBusy = true;
        string message;
        try
        {
            var connection = await ConnectionAsync().ConfigureAwait(true);
            var changes = buffer.Changes();
            var result = await ChangeSubmitter.SubmitAsync(connection.Session, _services.Drivers.Get(Source.DriverId).CreateDmlBuilder(), [.. changes.Select(c => c.Change)], commit).ConfigureAwait(true);
            InTransaction = connection.Session.TransactionStatus != TransactionStatus.Idle;
            if (!result.Succeeded)
            {
                Status = result.Failure switch
                {
                    SubmitFailure.RowNotFound => string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.RowGone"], result.Error),
                    SubmitFailure.TooManyRows => string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.TooManyRows"], result.Error),
                    _ => result.Error,
                };
                StatusIsError = true;
                return;
            }

            message = string.Format(CultureInfo.CurrentCulture, Loc.Instance[InTransaction ? "Table.SubmittedPending" : "Table.Submitted"], result.RowsAffected);
        }
        finally
        {
            IsBusy = false;
        }

        await ReloadAsync().ConfigureAwait(true);
        if (!StatusIsError)
        {
            Status = message; // the reload's "n rows" would hide what was saved
        }
    }

    [RelayCommand]
    public async Task CommitAsync()
    {
        if (_connection is { } connection)
        {
            await connection.Session.CommitAsync().ConfigureAwait(true);
            InTransaction = false;
            Status = Loc.Instance["Console.Committed"];
        }
    }

    [RelayCommand]
    public async Task RollbackAsync()
    {
        if (_connection is { } connection)
        {
            await connection.Session.RollbackAsync().ConfigureAwait(true);
            InTransaction = false;
            Status = Loc.Instance["Console.RolledBack"];
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    public async ValueTask CloseConnectionAsync()
    {
        if (_connection is { } connection)
        {
            _connection = null;
            await connection.DisposeAsync().ConfigureAwait(true);
        }
    }

    public override Dictionary<string, string> CaptureState() => new()
    {
        ["dataSource"] = Source.Id.ToString("N"),
        ["schema"] = Table.Schema ?? string.Empty,
        ["table"] = Table.Name,
        ["where"] = Where,
        ["orderBy"] = OrderBy,
    };

    public override void RestoreState(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        base.RestoreState(state);
        Where = state.GetValueOrDefault("where") ?? string.Empty;
        OrderBy = state.GetValueOrDefault("orderBy") ?? string.Empty;
    }
}
