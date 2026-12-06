using Dude.Sdk;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Editing;

public enum RowState
{
    Unchanged,
    Modified,
    Inserted,
    Deleted,
}

/// <summary>A row of the data editor: its values as read, its current values, and the edits made to it.</summary>
public sealed class EditRow
{
    internal EditRow(object?[] original, RowState state)
    {
        Original = original;
        Values = (object?[])original.Clone();
        Edits = new CellAssignment?[original.Length];
        State = state;
    }

    /// <summary>The values as read from the server (all NULL for a new row).</summary>
    public object?[] Original { get; private set; }

    /// <summary>The values shown: originals with edits applied (DEFAULT and SQL expressions show as null).</summary>
    public object?[] Values { get; private set; }

    /// <summary>Per column: the pending assignment, or null when the cell is unchanged.</summary>
    internal CellAssignment?[] Edits { get; private set; }

    public RowState State { get; internal set; }

    public bool IsChanged(int column) => Edits[column] is not null;

    /// <summary>The pending assignment of a cell (value, DEFAULT or SQL expression), or null.</summary>
    public CellAssignment? EditOf(int column) => Edits[column];

    internal (object?[] Original, object?[] Values, CellAssignment?[] Edits, RowState State) Snapshot() =>
        ((object?[])Original.Clone(), (object?[])Values.Clone(), (CellAssignment?[])Edits.Clone(), State);

    internal void Restore((object?[] Original, object?[] Values, CellAssignment?[] Edits, RowState State) snapshot)
    {
        Original = (object?[])snapshot.Original.Clone();
        Values = (object?[])snapshot.Values.Clone();
        Edits = (CellAssignment?[])snapshot.Edits.Clone();
        State = snapshot.State;
    }

    internal void Accept()
    {
        Original = (object?[])Values.Clone();
        Edits = new CellAssignment?[Values.Length];
        State = RowState.Unchanged;
    }
}

/// <summary>
/// Pending changes of a table's rows: edits are staged (and undoable) until submitted as INSERT, UPDATE and DELETE
/// statements, each row found again by its <see cref="RowIdentity"/>.
/// </summary>
public sealed class EditBuffer
{
    private readonly List<EditRow> _rows = [];
    private readonly Stack<Operation> _undo = new();
    private readonly Stack<Operation> _redo = new();
    private readonly int[] _keyOrdinals;

    public EditBuffer(TableRef table, IReadOnlyList<ColumnInfo> columns, RowIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(identity);
        Table = table;
        Columns = columns;
        Identity = identity;
        RowIdOrdinal = IndexOf(TableDataSql.RowIdAlias);
        _keyOrdinals = [.. identity.Columns.Select(c => identity.UsesRowId ? RowIdOrdinal : IndexOf(c))];
        if (identity.CanEdit && Array.IndexOf(_keyOrdinals, -1) >= 0)
        {
            throw new ArgumentException($"The result has no column for the key of {table.Name} ({string.Join(", ", identity.Columns)}).", nameof(columns));
        }
    }

    public TableRef Table { get; }

    /// <summary>
    /// For a result joined from several tables: each table, its key and the result columns that come from it. Edits
    /// become one UPDATE per table and row; rows cannot be added or deleted. Empty for a single table.
    /// </summary>
    public IReadOnlyList<SourceTable> Sources { get; init; } = [];

    /// <summary>Rows can be added, duplicated and deleted (not in a result joined from several tables).</summary>
    public bool CanAddRows => Sources.Count == 0;

    private void RequireRows()
    {
        if (!CanAddRows)
        {
            throw new InvalidOperationException("Rows of a result joined from several tables cannot be added or deleted; edit their values instead.");
        }
    }

    public IReadOnlyList<ColumnInfo> Columns { get; }

    public RowIdentity Identity { get; }

    /// <summary>Ordinal of the hidden row-id column, or -1.</summary>
    public int RowIdOrdinal { get; }

    public IReadOnlyList<EditRow> Rows => _rows;

    public bool HasChanges => _rows.Exists(r => r.State != RowState.Unchanged);

    public int ChangeCount => _rows.Count(r => r.State != RowState.Unchanged);

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Raised after any change of rows or cells (including undo, redo and reloads).</summary>
    public event EventHandler? Changed;

    private int IndexOf(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
        {
            if (string.Equals(Columns[i].Name, column, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Marks result columns that the table's metadata says are generated (computed), so they stay read-only, and those
    /// the server numbers (identity, AUTO_INCREMENT), which duplicated rows leave out.
    /// </summary>
    public static IReadOnlyList<ColumnInfo> MarkGenerated(IReadOnlyList<ColumnInfo> columns, Sdk.Metadata.DbObject table)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(table);
        var tableColumns = table.ChildrenOf(Sdk.Metadata.ObjectKind.Column).ToList();
        var generated = tableColumns.Where(c => c.Column?.GeneratedExpression is not null).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var numbered = tableColumns.Where(c => c.Column?.IsIdentity == true).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        return [.. columns.Select(c => generated.Contains(c.Name) ? c with { IsGenerated = true } : numbered.Contains(c.Name) ? c with { IsAutoIncrement = true } : c)];
    }

    /// <summary>Generated and row-id columns cannot be written.</summary>
    public bool IsReadOnly(int column) => !Identity.CanEdit || column == RowIdOrdinal || Columns[column].IsGenerated;

    /// <summary>Replaces the rows with freshly read ones; pending changes and history are dropped.</summary>
    public void Load(IEnumerable<object?[]> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _rows.Clear();
        _rows.AddRange(rows.Select(r => new EditRow((object?[])r.Clone(), RowState.Unchanged)));
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The condition that finds <paramref name="row"/> again by its unique key as read, or null when the rows have
    /// no unique key of real columns (a row id or no key).
    /// </summary>
    public string? KeyCondition(EditRow row, Sdk.Dialects.SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Identity is { IsUnique: true, UsesRowId: false, CanEdit: true } && _keyOrdinals.Length > 0
            ? TableDataSql.And([.. _keyOrdinals.Select(i => TableDataSql.EqualTo(Columns[i].Name, row.Original[i], dialect))])
            : null;
    }

    /// <summary>Puts a value read again (a long value read in full) into a cell without making it an edit.</summary>
    public void Fill(EditRow row, int column, object? value)
    {
        ArgumentNullException.ThrowIfNull(row);
        row.Original[column] = value;
        if (!row.IsChanged(column))
        {
            row.Values[column] = value;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---- Editing ----------------------------------------------------------------------------------

    /// <summary>Sets a cell to a value (null is SQL NULL).</summary>
    public void SetValue(EditRow row, int column, object? value) => SetMany([(row, column)], new CellAssignment(Columns[column].Name, value));

    /// <summary>Sets a cell to the column's DEFAULT.</summary>
    public void SetDefault(EditRow row, int column) => SetMany([(row, column)], CellAssignment.Default(Columns[column].Name));

    /// <summary>Sets a cell to a SQL expression (now(), gen_random_uuid(), …).</summary>
    public void SetExpression(EditRow row, int column, string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        SetMany([(row, column)], CellAssignment.Sql(Columns[column].Name, expression.Trim()));
    }

    /// <summary>Sets several cells (a multi-cell selection) to one value, as one undo step.</summary>
    public void SetMany(IEnumerable<(EditRow Row, int Column)> cells, CellAssignment value)
    {
        ArgumentNullException.ThrowIfNull(cells);
        ArgumentNullException.ThrowIfNull(value);
        var targets = cells.ToList();
        foreach (var (_, column) in targets)
        {
            if (IsReadOnly(column))
            {
                throw new InvalidOperationException($"Column {Columns[column].Name} cannot be changed.");
            }
        }

        Record(targets.Select(t => t.Row), () =>
        {
            foreach (var (row, column) in targets)
            {
                Assign(row, column, value with { Column = Columns[column].Name });
            }
        });
    }

    private static void Assign(EditRow row, int column, CellAssignment value)
    {
        var plain = !value.IsDefault && value.Expression is null;
        row.Values[column] = plain ? value.Value : null;
        row.Edits[column] = row.State != RowState.Inserted && plain && Equals(row.Original[column], value.Value) ? null : value;
        if (row.State != RowState.Inserted)
        {
            row.State = Array.TrueForAll(row.Edits, e => e is null) ? RowState.Unchanged : RowState.Modified;
        }
    }

    /// <summary>Adds an empty new row (columns left unset get their defaults on insert).</summary>
    public EditRow AddRow(int? index = null)
    {
        RequireRows();
        var row = new EditRow(new object?[Columns.Count], RowState.Inserted);
        Record([row], () => _rows.Insert(index ?? _rows.Count, row));
        return row;
    }

    /// <summary>
    /// Adds new rows in one step (one undo): each sets the given columns (by ordinal) to text values; columns left out
    /// and read-only ones stay unset and get their defaults on insert.
    /// </summary>
    public IReadOnlyList<EditRow> AddRows(IReadOnlyList<IReadOnlyDictionary<int, string?>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        RequireRows();
        var added = rows.Select(_ => new EditRow(new object?[Columns.Count], RowState.Inserted)).ToList();
        Record(added, () =>
        {
            _rows.AddRange(added);
            for (var r = 0; r < rows.Count; r++)
            {
                foreach (var (column, text) in rows[r].Where(c => c.Key < Columns.Count && !IsReadOnly(c.Key)))
                {
                    Assign(added[r], column, new CellAssignment(Columns[column].Name, text));
                }
            }
        });
        return added;
    }

    /// <summary>
    /// The rows of a CSV text as values for <see cref="AddRows"/>: when the first line names columns of the table
    /// (in any case), fields go to those columns and the others are left out; otherwise every line is data, in the
    /// table's column order. Empty fields and \N are NULL.
    /// </summary>
    public IReadOnlyList<IReadOnlyDictionary<int, string?>> CsvRows(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var data = Import.TabularReaders.ReadCsv(text);
        var ordinals = data.Columns.Select(n => Columns.ToList().FindIndex(c => string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (!ordinals.Exists(o => o >= 0))
        {
            data = Import.TabularReaders.ReadCsv(text, new Import.CsvReadOptions { Header = false });
            ordinals = [.. Enumerable.Range(0, data.Columns.Count)];
        }

        return [.. data.Rows.Select(r => (IReadOnlyDictionary<int, string?>)Enumerable.Range(0, ordinals.Count).Where(i => ordinals[i] >= 0)
            .ToDictionary(i => ordinals[i], i => (string?)r[i]))];
    }

    /// <summary>Adds a new row with the editable values of another row (not its row id, generated or server-numbered columns).</summary>
    public EditRow DuplicateRow(EditRow source)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireRows();
        var row = new EditRow(new object?[Columns.Count], RowState.Inserted);
        Record([row], () =>
        {
            for (var i = 0; i < Columns.Count; i++)
            {
                if (!IsReadOnly(i) && !Columns[i].IsAutoIncrement)
                {
                    Assign(row, i, new CellAssignment(Columns[i].Name, source.Values[i]) with { IsDefault = source.Edits[i]?.IsDefault ?? false, Expression = source.Edits[i]?.Expression });
                }
            }

            _rows.Insert(_rows.IndexOf(source) + 1, row);
        });
        return row;
    }

    /// <summary>Marks rows for deletion; new rows are simply removed.</summary>
    public void Delete(IEnumerable<EditRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        RequireRows();
        var targets = rows.ToList();
        if (!Identity.CanEdit)
        {
            throw new InvalidOperationException($"{Table.Name} cannot be changed.");
        }

        Record(targets, () =>
        {
            foreach (var row in targets)
            {
                if (row.State == RowState.Inserted)
                {
                    _rows.Remove(row);
                }
                else
                {
                    row.State = RowState.Deleted;
                }
            }
        });
    }

    /// <summary>Drops the pending changes of rows (new rows disappear, deleted rows come back).</summary>
    public void Revert(IEnumerable<EditRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var targets = rows.Where(r => r.State != RowState.Unchanged).ToList();
        Record(targets, () =>
        {
            foreach (var row in targets)
            {
                if (row.State == RowState.Inserted)
                {
                    _rows.Remove(row);
                }
                else
                {
                    row.Restore((row.Original, row.Original, new CellAssignment?[row.Original.Length], RowState.Unchanged));
                }
            }
        });
    }

    public void RevertAll() => Revert([.. _rows]);

    /// <summary>
    /// Pastes a block of text cells (from a spreadsheet or CSV) at a cell; read-only columns are skipped and rows past
    /// the end are added as new rows. Empty cells become NULL only when <paramref name="emptyIsNull"/> is set.
    /// </summary>
    public void Paste(int rowIndex, int column, IReadOnlyList<IReadOnlyList<string?>> cells, bool emptyIsNull = false)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (!Identity.CanEdit)
        {
            throw new InvalidOperationException($"{Table.Name} cannot be changed.");
        }

        var touched = new List<EditRow>();
        var added = new List<EditRow>();
        for (var r = 0; r < cells.Count; r++)
        {
            var row = rowIndex + r < _rows.Count ? _rows[rowIndex + r] : null;
            if (row is null)
            {
                row = new EditRow(new object?[Columns.Count], RowState.Inserted);
                added.Add(row);
            }

            touched.Add(row);
        }

        Record(touched, () =>
        {
            _rows.AddRange(added);
            for (var r = 0; r < cells.Count; r++)
            {
                for (var c = 0; c < cells[r].Count && column + c < Columns.Count; c++)
                {
                    if (!IsReadOnly(column + c))
                    {
                        var text = cells[r][c];
                        Assign(touched[r], column + c, new CellAssignment(Columns[column + c].Name, emptyIsNull && string.IsNullOrEmpty(text) ? null : text));
                    }
                }
            }
        });
    }

    // ---- Undo ---------------------------------------------------------------------------------

    private sealed record RowStep(EditRow Row, (object?[], object?[], CellAssignment?[], RowState) Before, int BeforeIndex, (object?[], object?[], CellAssignment?[], RowState) After, int AfterIndex);

    private sealed record Operation(IReadOnlyList<RowStep> Steps);

    private void Record(IEnumerable<EditRow> rows, Action change)
    {
        var targets = rows.Distinct().ToList();
        var before = targets.Select(r => (Row: r, State: r.Snapshot(), Index: _rows.IndexOf(r))).ToList();
        change();
        _undo.Push(new Operation([.. before.Select(b => new RowStep(b.Row, b.State, b.Index, b.Row.Snapshot(), _rows.IndexOf(b.Row)))]));
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.TryPop(out var operation))
        {
            Apply(operation, undo: true);
            _redo.Push(operation);
            Changed?.Invoke(this, EventArgs.Empty); // after the push, so listeners see CanRedo
        }
    }

    public void Redo()
    {
        if (_redo.TryPop(out var operation))
        {
            Apply(operation, undo: false);
            _undo.Push(operation);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(Operation operation, bool undo)
    {
        // Remove first (highest index first), then insert (lowest first), so positions stay right.
        var steps = operation.Steps.Select(s => (s.Row, State: undo ? s.Before : s.After, Index: undo ? s.BeforeIndex : s.AfterIndex)).ToList();
        foreach (var step in steps.Where(s => s.Index < 0))
        {
            _rows.Remove(step.Row);
        }

        foreach (var step in steps.OrderBy(s => s.Index))
        {
            step.Row.Restore(step.State);
            if (step.Index >= 0 && !_rows.Contains(step.Row))
            {
                _rows.Insert(Math.Min(step.Index, _rows.Count), step.Row);
            }
        }
    }

    // ---- Changes as SQL ------------------------------------------------------------------------

    /// <summary>The pending changes: deletes first (they free unique values), then updates, then inserts.</summary>
    public IReadOnlyList<(EditRow Row, RowChange Change)> Changes()
    {
        if (!CanAddRows)
        {
            return JoinedChanges();
        }

        var result = new List<(EditRow, RowChange)>();
        foreach (var kind in new[] { RowState.Deleted, RowState.Modified, RowState.Inserted })
        {
            foreach (var row in _rows.Where(r => r.State == kind))
            {
                var change = new RowChange(kind switch { RowState.Deleted => ChangeKind.Delete, RowState.Modified => ChangeKind.Update, _ => ChangeKind.Insert }, Table)
                {
                    Values = [.. row.Edits.Select((e, i) => e is null ? null : e with { TypeName = Columns[i].TypeName }).OfType<CellAssignment>()],
                    Key = kind == RowState.Inserted ? [] : [.. Identity.Columns.Select((c, i) => new KeyValuePair<string, object?>(c, row.Original[_keyOrdinals[i]]))],
                    KeyIsUnique = Identity.IsUnique,
                };
                result.Add((row, change));
            }
        }

        return result;
    }

    /// <summary>A joined result's edits: per modified row, one UPDATE for each table whose columns changed, found by that table's key.</summary>
    private List<(EditRow Row, RowChange Change)> JoinedChanges()
    {
        var result = new List<(EditRow, RowChange)>();
        foreach (var row in _rows.Where(r => r.State == RowState.Modified))
        {
            foreach (var source in Sources)
            {
                var edits = source.Ordinals.Select(i => row.Edits[i] is { } e ? e with { TypeName = Columns[i].TypeName } : null).OfType<CellAssignment>().ToList();
                if (edits.Count > 0)
                {
                    result.Add((row, new RowChange(ChangeKind.Update, source.Table)
                    {
                        Values = edits,
                        Key = [.. source.KeyOrdinals.Select(i => new KeyValuePair<string, object?>(Columns[i].Name, row.Original[i]))],
                        KeyIsUnique = true,
                    }));
                }
            }
        }

        return result;
    }

    /// <summary>The statements that would be run, for the "preview changes" view.</summary>
    public IReadOnlyList<GeneratedStatement> Preview(DmlBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return [.. Changes().Select(c => builder.Build(c.Change))];
    }

    /// <summary>Makes the current values the originals after a successful submit (deleted rows go away).</summary>
    public void AcceptChanges()
    {
        _rows.RemoveAll(r => r.State == RowState.Deleted);
        foreach (var row in _rows)
        {
            row.Accept();
        }

        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Why a submit stopped.</summary>
public enum SubmitFailure
{
    None,

    /// <summary>The server rejected a statement.</summary>
    ServerError,

    /// <summary>An UPDATE or DELETE matched no row: someone else changed or deleted it since it was read.</summary>
    RowNotFound,

    /// <summary>A change matched by non-unique values hit more than one row.</summary>
    TooManyRows,
}

/// <summary>One statement a submit ran, for the query history.</summary>
public sealed record StatementRun(string Sql, long RowsAffected, string? Error, TimeSpan Duration);

public sealed record SubmitResult(int Executed, long RowsAffected, SubmitFailure Failure = SubmitFailure.None, string? Error = null, int FailedIndex = -1)
{
    public bool Succeeded => Failure == SubmitFailure.None;
}

/// <summary>Runs pending row changes on a session, all or nothing.</summary>
public static class ChangeSubmitter
{
    /// <summary>
    /// Runs the changes. In auto-commit mode they run in one transaction that is committed (or rolled back on any
    /// failure). In a manual transaction they join it and stay uncommitted unless <paramref name="commit"/> is set; a
    /// failed statement is rolled back to its savepoint so the transaction stays usable.
    /// </summary>
    /// <param name="executed">Told about every statement run (the query history records them).</param>
    public static async Task<SubmitResult> SubmitAsync(IDbSession session, DmlBuilder builder, IReadOnlyList<RowChange> changes, bool commit = false, Action<StatementRun>? executed = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(changes);
        var mode = session.TransactionMode;
        var own = mode != TransactionMode.Manual;
        if (own)
        {
            await session.SetTransactionModeAsync(TransactionMode.Manual, cancellationToken).ConfigureAwait(false);
        }

        // The mode is given back whether the run ends or throws (a catch and rethrow rather than an awaiting finally).
        SubmitResult result;
        try
        {
            result = await RunAndEndAsync(session, builder, changes, own, commit, executed, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (own)
            {
                await session.SetTransactionModeAsync(mode, CancellationToken.None).ConfigureAwait(false);
            }

            throw e.Rethrow();
        }

        if (own)
        {
            await session.SetTransactionModeAsync(mode, CancellationToken.None).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>Runs the changes, then rolls back a failed run of DUDE's own transaction or commits a good one.</summary>
    private static async Task<SubmitResult> RunAndEndAsync(IDbSession session, DmlBuilder builder, IReadOnlyList<RowChange> changes, bool own, bool commit, Action<StatementRun>? executed, CancellationToken cancellationToken)
    {
        var result = await RunAsync(session, builder, changes, own, executed, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            if (own)
            {
                await session.RollbackAsync(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }

        if (own || commit)
        {
            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<SubmitResult> RunAsync(IDbSession session, DmlBuilder builder, IReadOnlyList<RowChange> changes, bool own, Action<StatementRun>? executed, CancellationToken cancellationToken)
    {
        long total = 0;
        for (var i = 0; i < changes.Count; i++)
        {
            var statement = builder.Build(changes[i]);
            long affected = 0;
            string? error = null;
            var options = new ExecutionOptions { Parameters = statement.Parameters, SavepointOnError = !own };
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await foreach (var e in session.ExecuteAsync(statement.Sql, options, cancellationToken).ConfigureAwait(false))
            {
                switch (e)
                {
                    case RowsAffected rows:
                        affected += rows.Count;
                        break;
                    case RequestCompleted { Error: { } failed }:
                        error = failed.Text;
                        break;
                }
            }

            executed?.Invoke(new StatementRun(statement.Preview, affected, error, System.Diagnostics.Stopwatch.GetElapsedTime(started)));
            if (error is not null)
            {
                return new SubmitResult(i, total, SubmitFailure.ServerError, error, i);
            }

            if (changes[i].Kind != ChangeKind.Insert && affected == 0)
            {
                return new SubmitResult(i, total, SubmitFailure.RowNotFound, statement.Preview, i);
            }

            if (changes[i].Kind != ChangeKind.Insert && affected > 1)
            {
                return new SubmitResult(i, total, SubmitFailure.TooManyRows, statement.Preview, i);
            }

            total += affected;
        }

        return new SubmitResult(changes.Count, total);
    }
}
