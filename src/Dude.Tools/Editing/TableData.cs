using System.Globalization;
using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;

namespace Dude.Tools.Editing;

/// <summary>One column of a server-side ORDER BY.</summary>
public sealed record SortKey(string Column, bool Descending = false);

/// <summary>A page of a table's rows as the data editor asks for it: filter, sort and paging run on the server.</summary>
public sealed record TableDataRequest(TableRef Table)
{
    /// <summary>A condition typed by the user or built by quick filters (without the WHERE keyword).</summary>
    public string? Where { get; init; }

    /// <summary>Sort columns, first one first.</summary>
    public IReadOnlyList<SortKey> Order { get; init; } = [];

    /// <summary>Raw ORDER BY text typed by the user; replaces <see cref="Order"/> when set.</summary>
    public string? OrderBy { get; init; }

    public long Offset { get; init; }

    /// <summary>Rows per page; 0 fetches every row.</summary>
    public int PageSize { get; init; } = 500;

    /// <summary>Also select the engine's row id (see <see cref="SqlDialect.RowIdSelect"/>) as <see cref="TableDataSql.RowIdAlias"/>.</summary>
    public bool IncludeRowId { get; init; }
}

/// <summary>SQL for the data editor: page queries, row counts and quick filters.</summary>
public static class TableDataSql
{
    /// <summary>Name of the hidden column that carries the row id.</summary>
    public const string RowIdAlias = "dude_row_id";

    public static string Select(TableDataRequest request, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(dialect);
        var table = request.Table.ToSql(dialect);
        var sql = new StringBuilder("SELECT ");
        if (request.IncludeRowId && dialect.RowIdSelect is { } rowId)
        {
            sql.Append(rowId).Append(" AS ").Append(dialect.QuoteIfNeeded(RowIdAlias)).Append(", ").Append(table).Append(".*");
        }
        else
        {
            sql.Append('*');
        }

        sql.Append(" FROM ").Append(table).Append(WhereClause(request.Where));
        var order = string.IsNullOrWhiteSpace(request.OrderBy)
            ? string.Join(", ", request.Order.Select(k => dialect.QuoteIfNeeded(k.Column) + (k.Descending ? " DESC" : string.Empty)))
            : request.OrderBy.Trim();
        if (order.Length > 0)
        {
            sql.Append(" ORDER BY ").Append(order);
        }
        else if (request.PageSize > 0 && dialect.LimitNeedsOrderBy)
        {
            sql.Append(" ORDER BY (SELECT NULL)");
        }

        if (request.PageSize > 0)
        {
            sql.Append(' ').Append(dialect.LimitClause(request.PageSize, request.Offset));
        }

        return sql.ToString();
    }

    /// <summary>Counts the rows the filter matches.</summary>
    public static string Count(TableDataRequest request, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(dialect);
        return "SELECT count(*) FROM " + request.Table.ToSql(dialect) + WhereClause(request.Where);
    }

    /// <summary>
    /// "UPDATE table SET column = value [WHERE …]": one column of every row matching a condition. The value is SQL
    /// (a literal or an expression) as it goes into the statement.
    /// </summary>
    public static string BulkUpdate(TableRef table, string column, string valueSql, string? where, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);
        return $"UPDATE {table.ToSql(dialect)} SET {dialect.QuoteIfNeeded(column)} = {valueSql}{WhereClause(where)}";
    }

    private static string WhereClause(string? where) => string.IsNullOrWhiteSpace(where) ? string.Empty : " WHERE " + where.Trim();

    /// <summary>"column = value", or "column IS NULL" for NULL.</summary>
    public static string EqualTo(string column, object? value, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var name = dialect.QuoteIfNeeded(column);
        return IsNull(value) ? name + " IS NULL" : name + " = " + dialect.Literal(value);
    }

    /// <summary>"column &lt;&gt; value", or "column IS NOT NULL" for NULL.</summary>
    public static string NotEqualTo(string column, object? value, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var name = dialect.QuoteIfNeeded(column);
        return IsNull(value) ? name + " IS NOT NULL" : name + " <> " + dialect.Literal(value);
    }

    /// <summary>The column's text contains <paramref name="text"/> (wildcards in the text match literally).</summary>
    public static string Contains(string column, string text, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);
        var escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        return $"CAST({dialect.QuoteIfNeeded(column)} AS {dialect.TextCastType}) LIKE {dialect.StringLiteral("%" + escaped + "%")} ESCAPE {dialect.StringLiteral("\\")}";
    }

    /// <summary>"column IN (…)" from selected values; NULLs become "OR column IS NULL".</summary>
    public static string In(string column, IEnumerable<object?> values, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(dialect);
        var name = dialect.QuoteIfNeeded(column);
        var list = values.ToList();
        var literals = list.Where(v => !IsNull(v)).Select(dialect.Literal).Distinct(StringComparer.Ordinal).ToList();
        var hasNull = list.Exists(IsNull);
        var condition = literals.Count == 0 ? string.Empty : $"{name} IN ({string.Join(", ", literals)})";
        return hasNull
            ? condition.Length == 0 ? name + " IS NULL" : $"({condition} OR {name} IS NULL)"
            : condition.Length == 0 ? "1 = 0" : condition;
    }

    /// <summary>Joins conditions with AND, skipping blanks.</summary>
    public static string? And(params string?[] conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        var parts = conditions.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).ToList();
        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => string.Join(" AND ", parts.Select(p => "(" + p + ")")),
        };
    }

    private static bool IsNull(object? value) => value is null or DBNull;
}

/// <summary>How edited rows are found again: by a key, by the engine's row id, or by all their values.</summary>
public sealed record RowIdentity(IReadOnlyList<string> Columns, bool IsUnique, bool UsesRowId = false)
{
    /// <summary>True when the table can be edited at all (materialised views cannot).</summary>
    public bool CanEdit { get; init; } = true;

    /// <summary>
    /// Picks the identity for a table: a user-chosen (virtual) key, the primary key, a unique key whose columns are all
    /// NOT NULL, the engine's row id, or else every column (then an edit must match exactly one row).
    /// </summary>
    public static RowIdentity Choose(DbObject table, SqlDialect dialect, IReadOnlyList<string>? virtualKey = null)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);
        var columns = table.ChildrenOf(ObjectKind.Column).OrderBy(c => c.Column!.Position).ToList();
        var editable = table.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.ForeignTable;
        if (virtualKey is { Count: > 0 })
        {
            return new RowIdentity(virtualKey, true) { CanEdit = editable };
        }

        if (table.ChildrenOf(ObjectKind.PrimaryKey).FirstOrDefault() is { Key: { } primary })
        {
            return new RowIdentity(primary.Columns, true) { CanEdit = editable };
        }

        var notNull = columns.Where(c => !c.Column!.Nullable).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        if (table.ChildrenOf(ObjectKind.UniqueKey).Select(k => k.Key).FirstOrDefault(k => k is not null && k.Columns.All(notNull.Contains)) is { } unique)
        {
            return new RowIdentity(unique.Columns, true) { CanEdit = editable };
        }

        if (table.Kind == ObjectKind.Table && dialect.RowIdColumn is { } rowId)
        {
            return new RowIdentity([rowId], true, UsesRowId: true) { CanEdit = editable };
        }

        return new RowIdentity([.. columns.Select(c => c.Name)], false) { CanEdit = editable };
    }
}

/// <summary>Statistics of selected cells (status bar, calc panel).</summary>
public sealed record CellStatistics(int Count, int Nulls, int Distinct, decimal? Sum, decimal? Average, object? Min, object? Max)
{
    public static CellStatistics Of(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var list = values.Select(v => v is DBNull ? null : v).ToList();
        var present = list.Where(v => v is not null).Select(v => v!).ToList();
        var numbers = present.Select(Number).ToList();
        var numeric = present.Count > 0 && numbers.TrueForAll(n => n.HasValue);
        decimal? sum = numeric ? numbers.Sum(n => n!.Value) : null;
        var comparable = present.Count > 0 && present.TrueForAll(v => v is IComparable) && present.Select(v => numeric ? typeof(decimal) : v.GetType()).Distinct().Count() == 1;
        var ordered = !comparable ? [] : numeric ? present.OrderBy(v => Number(v)).ToList() : present.OrderBy(v => v, Comparer<object>.Default).ToList();
        return new CellStatistics(
            list.Count,
            list.Count - present.Count,
            present.Distinct().Count(),
            sum,
            numeric ? sum!.Value / present.Count : null,
            comparable ? ordered[0] : null,
            comparable ? ordered[^1] : null);
    }

    private static decimal? Number(object value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long or ulong or decimal => Convert.ToDecimal(value, CultureInfo.InvariantCulture),
        float f when float.IsFinite(f) => (decimal)f,
        double d when double.IsFinite(d) && Math.Abs(d) < 7.9e28 => (decimal)d,
        _ => null,
    };
}

/// <summary>A table a joined result's columns come from: its key's and its columns' ordinals in the result.</summary>
public sealed record SourceTable(TableRef Table, IReadOnlyList<int> KeyOrdinals, IReadOnlyList<int> Ordinals);

/// <summary>A query result that can be edited like a table: where its rows come from and how they are found again.</summary>
public sealed record EditableResult(TableRef Table, IReadOnlyList<ColumnInfo> Columns, RowIdentity Identity)
{
    /// <summary>For a result joined from several tables, each editable table (see <see cref="EditBuffer.Sources"/>).</summary>
    public IReadOnlyList<SourceTable> Sources { get; init; } = [];

    /// <summary>
    /// A result is editable when its columns come from one table (others, such as expressions, stay read-only) and it
    /// includes that table's key. Columns are renamed to their table column names (an alias is not a column), and a
    /// column selected twice is edited only through its first occurrence.
    /// </summary>
    public static EditableResult? Of(IReadOnlyList<ColumnInfo> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var sources = columns.Where(c => c.Source is not null).Select(c => (c.Source!.Schema, c.Source.Table)).Distinct().ToList();
        if (sources.Count == 0)
        {
            return null;
        }

        // Per table, a column selected twice is edited only through its first occurrence; a table without its key in the
        // result is read-only; columns that come from no table (expressions) are read-only.
        var seen = new HashSet<(string?, string, string)>();
        var renamed = columns.Select(c => c.Source is { } source && seen.Add((source.Schema, source.Table, source.Column))
            ? c with { Name = source.Column }
            : c with { IsGenerated = true }).ToList();
        var tables = new List<SourceTable>();
        foreach (var (schema, table) in sources)
        {
            var mine = renamed.Where(c => !c.IsGenerated && c.Source!.Schema == schema && c.Source.Table == table).ToList();
            var key = mine.Where(c => c.IsKey).Select(c => c.Ordinal).ToList();
            if (key.Count == 0)
            {
                foreach (var column in mine)
                {
                    renamed[renamed.IndexOf(column)] = column with { IsGenerated = true };
                }

                continue;
            }

            tables.Add(new SourceTable(new TableRef(schema, table), key, [.. mine.Select(c => c.Ordinal)]));
        }

        if (tables.Count == 0)
        {
            return null;
        }

        var first = tables[0];
        return new EditableResult(first.Table, renamed, new RowIdentity([.. first.KeyOrdinals.Select(i => renamed[i].Name)], true))
        {
            Sources = sources.Count > 1 ? tables : [],
        };
    }
}
