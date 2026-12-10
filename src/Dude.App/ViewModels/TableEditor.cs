using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Core.Settings;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Export;
using Dude.Tools.Import;
using SortKey = Dude.Tools.Editing.SortKey;

namespace Dude.App.ViewModels;

/// <summary>How a grid shows cells beyond their values: column formats and heatmap colours (by column ordinal).</summary>
public sealed class GridLook
{
    /// <summary>Display text for a value, or null for the default text.</summary>
    public Func<int, object?, string?>? Format { get; init; }

    /// <summary>Cell background (#AARRGGBB) by row and column, or null.</summary>
    public Func<EditRow, int, string?>? Background { get; init; }

    /// <summary>Default cell text (format profile, hints), or null for the plain text.</summary>
    public Func<int, object?, string?>? Text { get; init; }
}

/// <summary>A grid row of the table editor: shows an <see cref="EditRow"/>'s values and writes edits back through the buffer.</summary>
public sealed class GridRow(EditBuffer buffer, EditRow row, GridLook? look = null) : INotifyPropertyChanged
{
    private string[]? _display;
    private string?[]? _tips;
    private string?[]? _backgrounds;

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

    /// <summary>Per column: the text shown in the cell (pending DEFAULT or expression, the column's format, or the value).</summary>
    public string[] Display => _display ??= [.. Pending.Select((pending, i) => pending ?? look?.Format?.Invoke(i, row.Values[i])
        ?? OneLine(look?.Text?.Invoke(i, row.Values[i]) ?? Text(row.Values[i], CultureInfo.CurrentCulture)))];

    /// <summary>The row starts a new band of equal values in the striped column (group striping).</summary>
    public bool Band { get; internal set; }

    /// <summary>Every other row, when rows are striped.</summary>
    public bool Odd { get; internal set; }

    /// <summary>The row matches a highlight rule.</summary>
    public bool Highlighted { get; internal set; }

    /// <summary>Per column: NULL, DEFAULT and SQL expressions are shown muted.</summary>
    public bool[] Muted => [.. Pending.Select((pending, i) => pending is not null || row.Values[i] is null)];

    /// <summary>Per column: "Original: …" on cells changed since they were read, else null.</summary>
    public string?[] Tips => _tips ??= [.. Enumerable.Range(0, row.Values.Length).Select(i => row.State == RowState.Modified && row.IsChanged(i)
        ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.Original"], Text(row.Original[i], CultureInfo.CurrentCulture))
        : null)];

    /// <summary>Per column: a background colour (heatmap), or null.</summary>
    public string?[] Backgrounds => _backgrounds ??= [.. Enumerable.Range(0, row.Values.Length).Select(i => look?.Background?.Invoke(row, i))];

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Text on one line: line breaks show as ↵ (the value panel shows the full text).</summary>
    public static string OneLine(string text) => text.Contains('\n', StringComparison.Ordinal) ? text.ReplaceLineEndings(" ↵ ") : text;

    /// <summary>Cell text: NULL shows as "NULL", binary as hex (the first 64 bytes).</summary>
    public static string Text(object? value, CultureInfo culture) => value switch
    {
        null => "NULL",
        byte[] bytes => "0x" + Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 64))),
        IFormattable f => f.ToString(null, culture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>Tells the grid to re-read the row (after an edit, undo or revert).</summary>
    public void Refresh()
    {
        _display = null;
        _tips = null;
        _backgrounds = null;
        foreach (var name in (string[])["Item[]", nameof(State), nameof(Changed), nameof(Pending), nameof(Display), nameof(Muted), nameof(Tips), nameof(Backgrounds), nameof(Band), nameof(Odd), nameof(Highlighted)])
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

/// <summary>Where a data editor is: its filter, sort and page (for Back and Forward).</summary>
public sealed record EditorPlace(string Where, string OrderBy, IReadOnlyList<SortKey> Sort, long Offset);

/// <summary>Rows to export: their columns, the rows (read when the export runs) and, when known, how many.</summary>
public sealed record ExportRequest(DataSource Source, string Name, IReadOnlyList<ColumnInfo> Columns, Func<CancellationToken, IAsyncEnumerable<object?[]>> Rows)
{
    public long? Count { get; init; }

    /// <summary>The rows selected in the grid, offered as "selection only".</summary>
    public IReadOnlyList<object?[]> Selection { get; init; } = [];

    /// <summary>The table, for SQL INSERT output.</summary>
    public TableRef? Table { get; init; }

    /// <summary>More tables exported with the same settings, one file each (named by ${table}).</summary>
    public IReadOnlyList<ExportRequest> More { get; init; } = [];
}

/// <summary>
/// The data editor of a table or view: a page of rows read with a server-side filter, sort and paging; edits are
/// staged (coloured, undoable) and submitted as one transaction, or joined to an open manual transaction.
/// </summary>
public sealed partial class TableEditorViewModel : DudeDocument, IDataSourceDocument, IAutoRefreshing
{
    public const string KindName = "table";

    public const int DefaultPageSize = 500;

    /// <summary>Page sizes offered in the toolbar (0 = all rows).</summary>
    public static IReadOnlyList<int> PageSizes { get; } = [100, 500, 1000, 5000, 0];

    /// <summary>Page sizes offered for this editor: the usual ones plus the configured one (0 = all, last).</summary>
    public IReadOnlyList<int> PageSizeChoices => [.. PageSizes.Union([PageSize]).OrderBy(s => s == 0 ? int.MaxValue : s)];

    private readonly AppServices _services;
    private readonly Func<DbObject?> _metadata;
    private Connection? _connection;
    private DbObject? _model;
    private DbObject? _root;
    private bool _countPending;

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
        PageSize = services.Settings.Current.DataEditor.PageSize;
        Value = new ValuePanelViewModel(this);
        InitTools();
        services.Unlocks.Changed += OnUnlocksChanged;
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
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(Watermark));
        OnPropertyChanged(nameof(WatermarkSize));
        OnPropertyChanged(nameof(WatermarkColor));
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

    /// <summary>
    /// The statement guard of the data source: read-only blocks edits (unless unlocked for a while), the confirming
    /// levels ask before a submit.
    /// </summary>
    public SafeModeLevel SafeMode => _services.Unlocks.Effective(Source, _services.DataSources.ConnectionTypes);

    /// <summary>The watermark drawn faintly behind the rows (the data source's own, else its connection type's), or null.</summary>
    public string? Watermark => WatermarkLook?.Text;

    private WatermarkLook? WatermarkLook => ConnectionTypes.WatermarkOf(Source, _services.DataSources.ConnectionTypes);

    public double WatermarkSize => WatermarkLook?.Size ?? 44;

    public string WatermarkColor => WatermarkLook?.Color ?? ConnectionTypes.NeutralColor;

    private void OnUnlocksChanged(object? sender, Guid id)
    {
        if (id == Source.Id)
        {
            OnPropertyChanged(nameof(CanEdit));
        }
    }

    /// <summary>The loaded page; null until the first load.</summary>
    [ObservableProperty]
    public partial EditBuffer? Buffer { get; private set; }

    /// <summary>The rows shown: the loaded page, less rows hidden by local filters.</summary>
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

    /// <summary>Key columns chosen by the user for a table without a primary key (empty: the table's own key).</summary>
    public IReadOnlyList<string> VirtualKey { get; private set; } = [];

    public bool CanEdit => Buffer?.Identity.CanEdit == true && SafeMode != SafeModeLevel.ReadOnly && _services.Settings.Policy.Allows(Restriction.DataEditing, Source);

    public bool HasChanges => Buffer?.HasChanges == true;

    public bool CanUndo => Buffer?.CanUndo == true;

    public bool CanRedo => Buffer?.CanRedo == true;

    /// <summary>"3 pending changes", or null when there are none.</summary>
    public string? ChangeCountText => Buffer is { ChangeCount: > 0 and var count }
        ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.PendingCount"], count)
        : null;

    /// <summary>How edited rows are found again: the key's columns, the row id, or all values.</summary>
    public string KeyText => Buffer?.Identity switch
    {
        null => string.Empty,
        { UsesRowId: true } identity => string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.KeyRowId"], identity.Columns[0]),
        { IsUnique: true } identity => string.Format(CultureInfo.CurrentCulture, Loc.Instance[VirtualKey.Count > 0 ? "Table.KeyVirtual" : "Table.Key"], string.Join(", ", identity.Columns)),
        _ => Loc.Instance["Table.NoKey"],
    };

    public string PageText => Rows.Count == 0
        ? string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.PageEmpty"], TotalRows?.ToString("N0", CultureInfo.CurrentCulture) ?? "?")
        : string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.Page"], Offset + 1, Offset + Buffer!.Rows.Count(r => r.State != RowState.Inserted), TotalRows?.ToString("N0", CultureInfo.CurrentCulture) ?? "?");

    /// <summary>Raised after columns change (the view rebuilds its grid columns).</summary>
    public event EventHandler? ColumnsChanged;

    /// <summary>Asks for a line of text (title, initial text, suggestions); set by the main window.</summary>
    public Func<string, string, Func<string, IEnumerable<string>>?, Task<string?>>? AskText { get; set; }

    /// <summary>Asks for a file to write or read (value panel: save or load a value); set by the main window.</summary>
    public Func<FileChoice, Task<string?>>? PickFile { get; set; }

    /// <summary>Asks a yes/no question (title, message); set by the main window.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>A data file was dropped on the grid: import it into this table.</summary>
    public event EventHandler<string>? ImportFileRequested;

    /// <summary>Imports a dropped data file (CSV, JSON, Excel) into this table.</summary>
    public void ImportFile(string path) => ImportFileRequested?.Invoke(this, path);

    /// <summary>The user asked to export rows to a file.</summary>
    public event EventHandler<ExportRequest>? ExportRequested;

    /// <summary>The user asked to open another table filtered by a condition (foreign keys, references).</summary>
    public event EventHandler<(TableRef Table, string Where)>? OpenTableRequested;

    private Task<string?> Ask(string titleKey, string text, Func<string, IEnumerable<string>>? suggest = null) =>
        AskText is null ? Task.FromResult<string?>(null) : AskText(Loc.Instance[titleKey], text, suggest);

    /// <summary>Failures worth showing to the user rather than ending the program (a lost or refused connection, a server error…).</summary>
    internal static bool Recoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    /// <summary>Shows a failure in the status line and as a notification.</summary>
    private void Fail(Exception e)
    {
        Status = e.Message;
        StatusIsError = true;
        _services.Notifications.Post(Table.Name, e.Message, Core.Notifications.NotificationSeverity.Error, "data-editor");
    }

    /// <summary>The connection, or null after showing why it could not be opened.</summary>
    private async Task<Connection?> TryConnectAsync()
    {
        try
        {
            return await ConnectionAsync().ConfigureAwait(true);
        }
        catch (Exception e) when (Recoverable(e))
        {
            Fail(e);
            return null;
        }
    }

    /// <summary>Runs a statement-level action; a failure is shown instead of thrown. True when it worked.</summary>
    private async Task<bool> GuardedAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
            return true;
        }
        catch (Exception e) when (Recoverable(e))
        {
            Fail(e);
            return false;
        }
    }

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
        Where = TableDataSql.And(Where, RulesWhere) ?? string.Empty,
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

        _root = _metadata();
        _model = _root?.Descendants().FirstOrDefault(Matches);
        if (_model is null && connection.Session is ISchemaInspector inspector && Table.Schema is { } schema)
        {
            _root = await inspector.InspectAsync(new InspectionScope { Schemas = [schema] }).ConfigureAwait(true);
            _model = _root.Descendants().FirstOrDefault(Matches);
        }

        return _model;
    }

    private static readonly HashSet<ObjectKind> TableKinds = [ObjectKind.Table, ObjectKind.View, ObjectKind.MaterializedView, ObjectKind.ForeignTable];

    private bool Matches(DbObject o) =>
        TableKinds.Contains(o.Kind)
        && o.Name == Table.Name && o.Ancestor(ObjectKind.Schema)?.Name == Table.Schema;

    private (object? Value, bool Set) _keyFilter;

    /// <summary>Shows only the row whose key has <paramref name="value"/> (the first key column), once the next read knows the key.</summary>
    public void FilterByKey(object? value) => _keyFilter = (value, true);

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
            var identity = model is null ? new RowIdentity([], false) { CanEdit = false } : RowIdentity.Choose(model, Dialect, VirtualKey);
            if (_keyFilter.Set && identity.Columns.Count > 0)
            {
                Where = $"{Dialect.QuoteIfNeeded(identity.Columns[0])} = {Dialect.Literal(_keyFilter.Value)}";
                _keyFilter = default;
            }

            var page = Request(identity) with { PageSize = PageSize == 0 ? 0 : PageSize + 1 }; // one extra row tells whether there is a next page
            IReadOnlyList<ColumnInfo> columns = [];
            var rows = new List<object?[]>();
            string? error = null;
            var started = DateTimeOffset.Now;
            await foreach (var e in connection.Session.ExecuteAsync(TableDataSql.Select(page, Dialect), new ExecutionOptions { MaxValueLength = _services.Settings.Current.DataEditor.MaxValueLength }).ConfigureAwait(true))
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
                WhereIsValid = false;
                StatusIsError = true;
                return;
            }

            WhereIsValid = Where.Trim().Length > 0 ? true : null;
            HasMore = PageSize > 0 && rows.Count > PageSize;
            if (HasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }
            else
            {
                TotalRows = Offset + rows.Count; // the last page tells the total
            }

            (columns, rows) = await ExpandedAsync(connection, columns, rows).ConfigureAwait(true);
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

                ResetColumnSettings();
                ColumnsChanged?.Invoke(this, EventArgs.Empty);
            }

            RebuildRows();
            if (_services.Settings.Current.DataEditor.AutoRecordMode)
            {
                IsTransposed = Rows.Count == 1; // one row reads better as a record
            }

            if (columnsChanged && TotalRows is null && _services.Settings.Current.DataEditor.CountOnOpen)
            {
                _countPending = true; // counted once the page is shown (the reload must finish first)
            }

            // InTransaction follows submits, commits and rollbacks: in manual mode a read also opens a transaction,
            // which holds nothing to commit.
            Status = string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.Loaded"], rows.Count, (DateTimeOffset.Now - started).TotalMilliseconds);
        }
        catch (Exception e) when (Recoverable(e))
        {
            Fail(e);
        }
        finally
        {
            IsBusy = false;
            NotifyEditState();
            OnPropertyChanged(nameof(KeyText));
            Value.Refresh();
            RefreshTools();
        }

        if (_countPending) // counted once the page is shown (only a page read in full asks for it)
        {
            _countPending = false;
            await CountRowsAsync().ConfigureAwait(true);
        }

        if (Buffer is not null)
        {
            await LoadRelationHintsAsync().ConfigureAwait(true);
        }
    }

    private void NotifyEditState()
    {
        IsPreview = IsPreview && !HasChanges; // a preview tab with edits stays
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(ChangeCountText));
        OnPropertyChanged(nameof(PageText));
    }

    /// <summary>
    /// Brings the shown rows in line with the buffer, moving, adding and removing only what changed, so the grid keeps
    /// its selection and current cell (wrappers of rows still there are kept).
    /// </summary>
    private void RebuildRows()
    {
        var buffer = Buffer!;
        var wrappers = Rows.ToDictionary(r => r.Row);
        var target = buffer.Rows.Where(Shown).Select(r => wrappers.TryGetValue(r, out var kept) ? kept : new GridRow(buffer, r, Look)).ToList();
        for (var i = 0; i < target.Count; i++)
        {
            if (i < Rows.Count && Rows[i] == target[i])
            {
                continue;
            }

            var at = Rows.IndexOf(target[i]);
            if (at > i)
            {
                Rows.Move(at, i);
            }
            else
            {
                Rows.Insert(i, target[i]);
            }
        }

        while (Rows.Count > target.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }

        Mark();
        foreach (var row in Rows)
        {
            row.Refresh();
        }
    }

    private void OnBufferChanged()
    {
        var buffer = Buffer!;
        RebuildRows();
        PreviewText = buffer.HasChanges ? string.Join(";\n", buffer.Preview(_services.Drivers.Get(Source.DriverId).CreateDmlBuilder()).Select(s => s.Preview)) + ";" : null;
        NotifyEditState();
        Value.Refresh();
        RefreshTools();
        if (SubmitAtOnce && buffer.HasChanges && !IsBusy)
        {
            _ = SubmitAsync(); // each change goes to the database as soon as it is made
        }
    }

    /// <summary>Sends every change at once instead of collecting changes for Submit.</summary>
    [ObservableProperty]
    public partial bool SubmitAtOnce { get; set; }

    // ---- Paging, sorting, filtering --------------------------------------------------------------

    [RelayCommand]
    public Task FirstPageAsync() => GoAsync(() => Offset = 0);

    [RelayCommand]
    public Task NextPageAsync() => HasMore ? GoAsync(() => Offset += PageSize) : Task.CompletedTask;

    [RelayCommand]
    public Task PreviousPageAsync() => GoAsync(() => Offset = Math.Max(0, Offset - PageSize));

    [RelayCommand]
    public async Task LastPageAsync()
    {
        await CountRowsAsync().ConfigureAwait(true);
        if (TotalRows is { } total && PageSize > 0)
        {
            await GoAsync(() => Offset = Math.Max(0, (total - 1) / PageSize * PageSize)).ConfigureAwait(true);
        }
    }

    /// <summary>Counts the rows the filter matches (on demand: it can be slow on large tables).</summary>
    [RelayCommand]
    public async Task CountRowsAsync()
    {
        if (await TryConnectAsync().ConfigureAwait(true) is not { } connection)
        {
            return;
        }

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
    public Task ToggleSortAsync(string column, bool add = false) => GoAsync(() =>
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
    });

    /// <summary>Filters by a cell's value (or excludes it).</summary>
    public Task FilterByValueAsync(int column, object? value, bool exclude = false)
    {
        if (FilterLocally(column, (exclude ? "!" : "=") + GridRow.Text(value, CultureInfo.CurrentCulture)))
        {
            return Task.CompletedTask;
        }

        var name = Buffer!.Columns[column].Name;
        return AddFilterAsync(exclude ? TableDataSql.NotEqualTo(name, value, Dialect) : TableDataSql.EqualTo(name, value, Dialect));
    }

    /// <summary>Filters by the current cell's value (or excludes it); nothing without a current cell.</summary>
    public Task FilterByCurrentValueAsync(bool exclude) =>
        SelectedCells is [var (row, column), ..] ? FilterByValueAsync(column, row[column], exclude) : Task.CompletedTask;

    /// <summary>Filters by the values of the selected cells of one column ("column IN (…)").</summary>
    public Task FilterBySelectedValuesAsync()
    {
        if (SelectedCells is not [var (row, column), ..] || FilterLocally(column, "=" + GridRow.Text(row[column], CultureInfo.CurrentCulture)))
        {
            return Task.CompletedTask;
        }

        return AddFilterAsync(TableDataSql.In(Buffer!.Columns[column].Name, SelectedCells.Select(c => c.Row[c.Column]), Dialect));
    }

    /// <summary>Asks for text and keeps rows whose current column contains it.</summary>
    public async Task FilterContainsAsync()
    {
        if (SelectedCells is [var (_, column), ..] && await Ask("Table.ContainsPrompt", string.Empty).ConfigureAwait(true) is { Length: > 0 } text
            && !FilterLocally(column, text))
        {
            await AddFilterAsync(TableDataSql.Contains(Buffer!.Columns[column].Name, text, Dialect)).ConfigureAwait(true);
        }
    }

    private Task AddFilterAsync(string condition) => GoAsync(() =>
    {
        Where = TableDataSql.And(Where, condition)!; // every filter added is a condition, so there is always one
        Offset = 0;
        TotalRows = null;
    });

    [RelayCommand]
    public Task ApplyFilterAsync() => GoAsync(() =>
    {
        Offset = 0;
        TotalRows = null;
    });

    [RelayCommand]
    public Task ClearFilterAsync() => GoAsync(() =>
    {
        Where = string.Empty;
        OrderBy = string.Empty;
        Sort.Clear();
        Offset = 0;
        TotalRows = null;
    });

    // ---- Back and forward ------------------------------------------------------------------------

    private readonly Tools.Grid.NavigationHistory<EditorPlace> _history = new();

    /// <summary>Where the editor is now (as typed: the WHERE text may not have been applied yet).</summary>
    private EditorPlace _place = new(string.Empty, string.Empty, [], 0);

    public bool CanGoBack => _history.CanGoBack;

    public bool CanGoForward => _history.CanGoForward;

    /// <summary>Moves somewhere (filter, sort, page) and remembers where it was for Back.</summary>
    private Task GoAsync(Action change)
    {
        change();
        var next = new EditorPlace(Where, OrderBy, [.. Sort], Offset);
        if (next.Where != _place.Where || next.OrderBy != _place.OrderBy || next.Offset != _place.Offset || !next.Sort.SequenceEqual(_place.Sort))
        {
            _history.Leave(_place);
            _place = next;
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
        }

        return ReloadAsync();
    }

    [RelayCommand]
    public Task BackAsync() => _history.TryBack(_place, out var place) ? ShowPlaceAsync(place) : Task.CompletedTask;

    [RelayCommand]
    public Task ForwardAsync() => _history.TryForward(_place, out var place) ? ShowPlaceAsync(place) : Task.CompletedTask;

    private Task ShowPlaceAsync(EditorPlace place)
    {
        _place = place;
        Where = place.Where;
        OrderBy = place.OrderBy;
        Sort.Clear();
        foreach (var key in place.Sort)
        {
            Sort.Add(key);
        }

        Offset = place.Offset;
        TotalRows = null;
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        return ReloadAsync();
    }

    // ---- Keys ----------------------------------------------------------------------------------

    /// <summary>Asks for the columns that identify a row (a virtual key), for tables without a primary key.</summary>
    public async Task ChooseKeyAsync()
    {
        var names = Columns.Select(c => c.Name).ToList();
        if (await Ask("Table.KeyPrompt", string.Join(", ", VirtualKey), text => names.Where(n => n.StartsWith(text.Split(',')[^1].Trim(), StringComparison.OrdinalIgnoreCase)).Select(n => n)).ConfigureAwait(true) is not { } answer)
        {
            return;
        }

        var key = answer.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (key.Find(k => !names.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            Status = string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.KeyUnknown"], unknown);
            StatusIsError = true;
            return;
        }

        VirtualKey = key;
        await ReloadAsync().ConfigureAwait(true);
    }

    // ---- Editing ---------------------------------------------------------------------------------

    /// <summary>Rows selected in the grid (set by the view).</summary>
    public IReadOnlyList<GridRow> SelectedRows { get; set; } = [];

    /// <summary>Cells selected in the grid as (row, column ordinal) (set by the view).</summary>
    public IReadOnlyList<(GridRow Row, int Column)> SelectedCells { get; set; } = [];

    /// <summary>Updates the status-bar statistics and the side panels for the selected cells.</summary>
    public void SelectionChanged()
    {
        foreach (var row in Rows)
        {
            row.Refresh(); // occurrences of the current value follow the selection
        }

        Value.Refresh();
        RefreshReferences();
        RefreshMap();
        _ = FollowDetailAsync();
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

        Status = _services.Refusal(Restriction.DataEditing, Source)
            ?? Loc.Instance[SafeMode == SafeModeLevel.ReadOnly ? "Table.ReadOnlySource" : "Table.ReadOnly"];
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

    /// <summary>Sets one cell (value panel, record view); errors (a read-only column) show in the status line.</summary>
    public void SetCell(GridRow row, int column, object? value)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!Guard())
        {
            return;
        }

        try
        {
            Buffer!.SetValue(row.Row, column, value);
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
            StatusIsError = true;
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

    /// <summary>Asks for a SQL expression and sets the selected cells to it.</summary>
    public async Task AskExpressionAsync()
    {
        if (Guard() && SelectedCells.Count > 0 && await Ask("Table.ExpressionPrompt", SelectedCells[0].Row.Row.EditOf(SelectedCells[0].Column)?.Expression ?? string.Empty).ConfigureAwait(true) is { } sql)
        {
            SetExpression(sql);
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
        var rows = (SelectedRows.Count > 0 ? SelectedRows : Rows).Select(r => Masked(r.Row.Values));
        return RowExporter.ToTextAsync(Buffer?.Columns ?? [], rows, ExportOptions.For(format) with
        {
            TableName = Dialect.Qualify(Table.Schema, Table.Name),
            Header = header,
            Columns = [.. VisibleColumns.Select(c => c.Ordinal).Where(o => format != ExportFormat.SqlInsert || !IsVirtual(o))], // INSERTs leave out expanded columns
        }, Dialect);
    }

    /// <summary>True while the grid (not a text box) has the keyboard focus; set by the view, used by the grid's shortcuts.</summary>
    public Func<bool> GridFocus { get; set; } = () => false;

    public bool IsGridFocused => GridFocus();

    /// <summary>The clipboard (set by the view).</summary>
    public Func<string, Task>? WriteClipboard { get; set; }

    public Func<Task<string?>>? ReadClipboard { get; set; }

    /// <summary>Copies the selected rows (or all) to the clipboard, in a format.</summary>
    public async Task CopyToClipboardAsync(ExportFormat format = ExportFormat.Tsv)
    {
        if (WriteClipboard is not null && _services.Allows(Restriction.Copy))
        {
            await WriteClipboard(await CopyAsync(format, header: format != ExportFormat.Tsv).ConfigureAwait(true)).ConfigureAwait(true);
        }
    }

    /// <summary>Copies the shown column names (tab-separated); with <paramref name="rows"/>, the names and the selected rows.</summary>
    public async Task CopyNamesAsync(bool rows)
    {
        var text = rows ? await CopyAsync(ExportFormat.Tsv, header: true).ConfigureAwait(true) : string.Join("\t", VisibleColumns.Select(c => c.Name));
        if (WriteClipboard is not null)
        {
            await WriteClipboard(text).ConfigureAwait(true);
        }
    }

    /// <summary>Pastes the clipboard's text at the current cell.</summary>
    public async Task PasteFromClipboardAsync()
    {
        if (ReadClipboard is not null && await ReadClipboard().ConfigureAwait(true) is { Length: > 0 } text)
        {
            Paste(text);
        }
    }

    /// <summary>Opens the export of this table: every row matching the filter (or the selected rows).</summary>
    [RelayCommand]
    public void Export()
    {
        var request = Request(null) with { PageSize = 0, Offset = 0 };
        var ordinals = Columns.Select(c => c.Ordinal).ToArray();
        ExportRequested?.Invoke(this, new ExportRequest(Source, Dialect.Qualify(Table.Schema, Table.Name), [.. Columns.Select((c, i) => c with { Ordinal = i })], ct => MaskedAsync(TableRows.ReadAsync(_services, Source, TableDataSql.Select(request, Dialect), ordinals, ct), ordinals))
        {
            Count = TotalRows,
            Selection = [.. SelectedRows.Select(r => (object?[])[.. ordinals.Select(i => Masked(r.Row.Values)[i])])],
            Table = Table,
        });
    }

    /// <summary>Exported rows (in the order of <paramref name="ordinals"/>) with hidden columns masked.</summary>
    private async IAsyncEnumerable<object?[]> MaskedAsync(IAsyncEnumerable<object?[]> rows, int[] ordinals)
    {
        await foreach (var row in rows.ConfigureAwait(false))
        {
            yield return [.. row.Select((v, i) => IsMasked(ordinals[i]) ? Core.Connections.ColumnMasking.Mask : v)];
        }
    }

    /// <summary>Runs the pending changes (in auto-commit mode they are committed; in a manual transaction they join it).</summary>
    [RelayCommand]
    public Task SubmitAsync() => SubmitAsync(commit: false);

    /// <summary>Runs the pending changes and commits the open manual transaction.</summary>
    [RelayCommand]
    public Task SubmitAndCommitAsync() => SubmitAsync(commit: true);

    /// <summary>Safe mode: asks before changes run on a guarded data source; true to go ahead.</summary>
    private async Task<bool> ConfirmSubmitAsync(EditBuffer buffer)
    {
        var ask = SafeMode switch
        {
            SafeModeLevel.ConfirmChanges => true,
            SafeModeLevel.ConfirmDestructive => buffer.Rows.Any(r => r.State == RowState.Deleted),
            _ => false,
        };
        if (!ask || Confirm is null)
        {
            return true;
        }

        var message = string.Format(CultureInfo.CurrentCulture, Loc.Instance["Table.ConfirmSubmit"], buffer.ChangeCount, Source.Name) + "\n\n" + PreviewText;
        return await Confirm(Loc.Instance["Table.Submit"], message).ConfigureAwait(true);
    }

    private async Task SubmitAsync(bool commit)
    {
        if (Buffer is not { HasChanges: true } buffer || IsBusy)
        {
            return;
        }

        if (!Guard())
        {
            return;
        }

        if (!await ConfirmSubmitAsync(buffer).ConfigureAwait(true))
        {
            Status = Loc.Instance["Table.SubmitDeclined"];
            StatusIsError = true;
            return;
        }

        IsBusy = true;
        string message;
        try
        {
            if (await TryConnectAsync().ConfigureAwait(true) is not { } connection)
            {
                return;
            }

            var changes = buffer.Changes();
            var result = await ChangeSubmitter.SubmitAsync(connection.Session, _services.Drivers.Get(Source.DriverId).CreateDmlBuilder(), [.. changes.Select(c => c.Change)], commit, Record).ConfigureAwait(true);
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
        catch (Exception e) when (Recoverable(e))
        {
            Fail(e); // the connection was lost while submitting: the changes stay pending
            return;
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

    /// <summary>Puts a statement a submit ran into the query history.</summary>
    private void Record(StatementRun run) => _services.History.Add(new HistoryEntry
    {
        DataSourceId = Source.Id,
        DataSourceName = Source.Name,
        Database = Source.Database,
        Schema = Table.Schema,
        Sql = run.Sql,
        Duration = run.Duration,
        Rows = run.RowsAffected,
        Status = run.Error is null ? RunStatus.Succeeded : RunStatus.Failed,
        Error = run.Error,
        Origin = "data editor",
    });

    [RelayCommand]
    public async Task CommitAsync()
    {
        if (_connection is { } connection && await GuardedAsync(() => connection.Session.CommitAsync()).ConfigureAwait(true))
        {
            InTransaction = false;
            Status = Loc.Instance["Console.Committed"];
        }
    }

    [RelayCommand]
    public async Task RollbackAsync()
    {
        if (_connection is { } connection && await GuardedAsync(() => connection.Session.RollbackAsync()).ConfigureAwait(true))
        {
            InTransaction = false;
            Status = Loc.Instance["Console.RolledBack"];
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    public async ValueTask CloseConnectionAsync()
    {
        StopAutoRefresh();
        _services.Unlocks.Changed -= OnUnlocksChanged;
        if (Detail is { } detail)
        {
            await detail.CloseConnectionAsync().ConfigureAwait(true);
        }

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
        _place = new EditorPlace(Where, OrderBy, [], 0);
    }
}
