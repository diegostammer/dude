using System.Globalization;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;
using Dude.Tools.Values;

namespace Dude.App.ViewModels;

/// <summary>
/// Expanded columns of the data editor: the parts of nested values (array items, JSON members, composite fields)
/// and the columns of the rows a foreign key refers to, shown as read-only columns after the table's own. They are
/// computed on every read and filtered on the loaded rows.
/// </summary>
public sealed partial class TableEditorViewModel
{
    /// <summary>An expanded column: the nested parts of a column, or the referenced row's columns through a foreign key.</summary>
    private sealed record Expansion(string Column, bool Reference);

    private readonly List<Expansion> _expansions = [];

    /// <summary>Names of the expanded (read-only, computed) columns of the current read.</summary>
    private readonly HashSet<string> _virtualNames = [];

    /// <summary>True for an expanded column (not stored in the table).</summary>
    public bool IsVirtual(int ordinal) => Buffer is { } buffer && ordinal < buffer.Columns.Count && _virtualNames.Contains(buffer.Columns[ordinal].Name);

    public bool HasExpansions => _expansions.Count > 0;

    /// <summary>Shows the current column's array items, JSON members or composite fields as columns.</summary>
    public Task ExpandCurrentColumnAsync() => ExpandAsync(reference: false);

    /// <summary>Shows the columns of the rows the current foreign-key column refers to.</summary>
    public Task ExpandReferenceAsync() => ExpandAsync(reference: true);

    private async Task ExpandAsync(bool reference)
    {
        if (CurrentColumn is not { } ordinal || IsVirtual(ordinal) || (reference && ForeignKeyOf(ordinal) is null))
        {
            return;
        }

        var expansion = new Expansion(Buffer!.Columns[ordinal].Name, reference);
        if (!_expansions.Contains(expansion))
        {
            _expansions.Add(expansion);
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Removes every expanded column.</summary>
    public async Task CollapseAsync()
    {
        if (_expansions.Count > 0)
        {
            _expansions.Clear();
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Adds the expanded columns to a read's columns and rows.</summary>
    private async Task<(IReadOnlyList<ColumnInfo> Columns, List<object?[]> Rows)> ExpandedAsync(Connection connection, IReadOnlyList<ColumnInfo> columns, List<object?[]> rows)
    {
        _virtualNames.Clear();
        if (_expansions.Count == 0)
        {
            return (columns, rows);
        }

        var added = new List<(ColumnInfo Info, Func<object?[], object?> Value)>();
        foreach (var expansion in _expansions)
        {
            var source = columns.First(c => c.Name == expansion.Column).Ordinal;
            if (!expansion.Reference)
            {
                foreach (var key in Tools.Values.Expansion.Keys(rows.Select(r => r[source])))
                {
                    added.Add((new ColumnInfo { Ordinal = 0, Name = expansion.Column + key, TypeName = "text", IsGenerated = true }, r => Tools.Values.Expansion.Part(r[source], key)));
                }
            }
            else if (_model?.ChildrenOf(ObjectKind.ForeignKey).Select(k => k.Key).OfType<KeyDetails>()
                .FirstOrDefault(k => k.Columns is [var only] && only == expansion.Column && k.ReferencedColumns.Count == 1) is { ReferencedTable: { } table } key)
            {
                var (referencedColumns, referenced) = await ReferencedRowsAsync(connection, new TableRef(key.ReferencedSchema, table), key.ReferencedColumns[0], rows.Select(r => r[source])).ConfigureAwait(true);
                foreach (var column in referencedColumns.Where(c => c.Name != key.ReferencedColumns[0]))
                {
                    added.Add((new ColumnInfo { Ordinal = 0, Name = $"{expansion.Column}→{column.Name}", TypeName = column.TypeName, ClrType = column.ClrType, IsGenerated = true },
                        r => r[source] is { } value && referenced.TryGetValue(GridRow.Text(value, CultureInfo.InvariantCulture), out var row) ? row[column.Ordinal] : null));
                }
            }
        }

        var all = columns.Concat(added.Select((a, i) => a.Info with { Ordinal = columns.Count + i })).ToList();
        foreach (var (info, _) in added)
        {
            _virtualNames.Add(info.Name);
        }

        return (all, [.. rows.Select(r => r.Concat(added.Select(a => a.Value(r))).ToArray())]);
    }

    /// <summary>The referenced table's rows with the given keys, by the key's text.</summary>
    private async Task<(IReadOnlyList<ColumnInfo> Columns, Dictionary<string, object?[]> Rows)> ReferencedRowsAsync(Connection connection, TableRef table, string keyColumn, IEnumerable<object?> keys)
    {
        var values = keys.Where(k => k is not null).Distinct().ToList();
        IReadOnlyList<ColumnInfo> columns = [];
        var rows = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        if (values.Count == 0)
        {
            return (columns, rows);
        }

        await foreach (var e in connection.Session.ExecuteAsync($"SELECT * FROM {table.ToSql(Dialect)} WHERE {TableDataSql.In(keyColumn, values, Dialect)}").ConfigureAwait(true))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = started.Columns;
                    break;
                case RowsChunk chunk:
                    var key = columns.First(c => c.Name == keyColumn).Ordinal;
                    foreach (var row in chunk.Rows)
                    {
                        rows[GridRow.Text(row[key], CultureInfo.InvariantCulture)] = row;
                    }

                    break;
            }
        }

        return (columns, rows);
    }

    /// <summary>Server filters on an expanded column become a filter of the loaded rows (the server has no such column).</summary>
    private bool FilterLocally(int column, string condition)
    {
        if (!IsVirtual(column))
        {
            return false;
        }

        _columnFilters[column] = condition;
        ApplyLocalFilters();
        Status = Loc.Instance["Table.FilteredLocally"];
        StatusIsError = false;
        return true;
    }
}
