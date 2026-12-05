using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Dude.Tools.Import;

namespace Dude.Tools.Transfer;

/// <summary>
/// Reads the rows a transfer copies: the chosen columns (or expressions that convert them) of a table, optionally
/// filtered. The result feeds <see cref="ImportRunner"/>, which writes them with column mapping, duplicate handling and
/// batched commits.
/// </summary>
public static class RowTransfer
{
    /// <summary>The SELECT that reads <paramref name="expressions"/> from <paramref name="table"/>.</summary>
    public static string Query(SqlDialect dialect, TableRef table, IReadOnlyList<string> expressions, string? where = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(expressions);
        if (expressions.Count == 0)
        {
            throw new ArgumentException("Choose at least one column.", nameof(expressions));
        }

        var sql = $"SELECT {string.Join(", ", expressions)} FROM {table.ToSql(dialect)}";
        return string.IsNullOrWhiteSpace(where) ? sql : $"{sql} WHERE {where.Trim()}";
    }

    /// <summary>
    /// CREATE TABLE IF NOT EXISTS (on SQL Server, IF OBJECT_ID(…) IS NULL CREATE TABLE) for copied rows: the target columns with the types the source's result gave them,
    /// translated for the target's engine.
    /// </summary>
    public static string CreateTable(TableRef table, IReadOnlyList<string> columns, IReadOnlyList<ColumnInfo> types, SqlDialect from, SqlDialect to)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(to);
        var sql = TypeInference.CreateTable(table, columns, [.. columns.Select((_, i) => i < types.Count ? TypeMapping.Translate(types[i], from, to) : TypeInference.TypeName(InferredType.Text, to))], to);

        // SQL Server has no IF NOT EXISTS on CREATE TABLE: it asks whether the name is a table.
        return to.Name == TSqlDialect.DialectName
            ? $"IF OBJECT_ID({to.StringLiteral(table.ToSql(to))}, N'U') IS NULL {sql}"
            : "CREATE TABLE IF NOT EXISTS" + sql["CREATE TABLE".Length..];
    }

    /// <summary>Reads the rows; the columns are named after <paramref name="expressions"/>, and their types go to <paramref name="columns"/>.</summary>
    public static async Task<TabularData> ReadAsync(IDbSession source, SqlDialect dialect, TableRef table, IReadOnlyList<string> expressions, string? where = null,
        CancellationToken cancellationToken = default, Action<IReadOnlyList<ColumnInfo>>? columns = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sql = Query(dialect, table, expressions, where);
        var rows = new List<object?[]>();
        await foreach (var e in source.ExecuteAsync(sql, new ExecutionOptions { ChunkSize = 1000 }, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case ResultSetStarted set:
                    columns?.Invoke(set.Columns);
                    break;
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows.Select(r => r.Select(v => v is DBNull ? null : v).ToArray()));
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return new TabularData(expressions, rows);
    }
}
