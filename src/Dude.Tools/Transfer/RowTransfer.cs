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

    /// <summary>Reads the rows; the columns are named after <paramref name="expressions"/>.</summary>
    public static async Task<TabularData> ReadAsync(IDbSession source, SqlDialect dialect, TableRef table, IReadOnlyList<string> expressions, string? where = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sql = Query(dialect, table, expressions, where);
        var rows = new List<object?[]>();
        await foreach (var e in source.ExecuteAsync(sql, new ExecutionOptions { ChunkSize = 1000 }, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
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
