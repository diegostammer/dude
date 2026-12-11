using Dude.Sdk.Dialects;
using Dude.Sdk.Editing;
using Dude.Sql.Lexing;

namespace Dude.Tools.Editing;

/// <summary>How the criteria pane sorts by a column.</summary>
public enum CriterionSort
{
    None,
    Ascending,
    Descending,
}

/// <summary>One row of the data editor's criteria pane: a column, a condition on it, and where it comes in the sort.</summary>
public sealed record GridCriterion(string Column, string Filter = "", CriterionSort Sort = CriterionSort.None, int SortOrder = 0);

/// <summary>The data editor's server-side filter: the WHERE condition and ORDER BY list (empty for none).</summary>
public sealed record GridFilter(string Where, string OrderBy);

/// <summary>
/// The data editor's query as its SQL and criteria panes show it: the SELECT the filter makes, the filter read back from
/// an edited SELECT of the same table, and the filter built from criteria (a condition and a sort per column).
/// </summary>
public static class GridQuery
{
    /// <summary>Words that start a condition on its own: "LIKE 'a%'", "IN (1, 2)", "IS NULL", "BETWEEN 1 AND 5", "NOT …".</summary>
    private static readonly string[] ConditionWords = ["LIKE", "IN", "IS", "BETWEEN", "NOT"];

    /// <summary>SELECT * FROM the table with the filter (all rows: the data editor pages them itself).</summary>
    public static string Text(TableRef table, GridFilter filter, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return TableDataSql.Select(new TableDataRequest(table) { Where = filter.Where, OrderBy = filter.OrderBy, PageSize = 0 }, dialect);
    }

    /// <summary>
    /// The filter of an edited "SELECT * FROM table [WHERE …] [ORDER BY …]" of the same table; null for any other
    /// statement (other columns, another table, a join, several statements), which the data editor cannot edit.
    /// </summary>
    public static GridFilter? Parse(string sql, TableRef table, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(table);
        var tokens = SqlLexer.Significant(sql, dialect).ToList();
        if (tokens.Count > 0 && tokens[^1].IsSymbol(";"))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        Token At(int index) => index < tokens.Count ? tokens[index] : default;
        if (!At(0).Is("SELECT") || !At(1).IsSymbol("*") || !At(2).Is("FROM"))
        {
            return null;
        }

        var name = new List<string>();
        var i = 3;
        while (At(i).Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
        {
            name.Add(dialect.Unquote(At(i).Text));
            i += At(i + 1).IsSymbol(".") ? 2 : 1;
        }

        if (name.Count == 0 || !Same(name[^1], table.Name) || (name.Count > 1 && !Same(name[^2], table.Schema ?? string.Empty)))
        {
            return null;
        }

        var where = string.Empty;
        if (At(i).Is("WHERE"))
        {
            var start = ++i;
            for (var depth = 0; i < tokens.Count && !(depth == 0 && At(i).Is("ORDER") && At(i + 1).Is("BY")); i++)
            {
                depth += At(i).IsSymbol("(") ? 1 : At(i).IsSymbol(")") ? -1 : 0;
            }

            if (i == start)
            {
                return null; // WHERE without a condition
            }

            where = sql[tokens[start].Start..tokens[i - 1].End];
        }

        var order = string.Empty;
        if (At(i).Is("ORDER") && At(i + 1).Is("BY") && i + 2 < tokens.Count)
        {
            order = sql[tokens[i + 2].Start..tokens[^1].End];
            i = tokens.Count;
        }

        return i == tokens.Count ? new GridFilter(where, order) : null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The filter of the criteria: the columns' conditions joined with AND, the sorted columns in their sort order. A
    /// condition that starts with an operator or LIKE, IN, IS, BETWEEN or NOT applies to its column as written; a number
    /// or a quoted string is compared for equality; any other text is compared as a string.
    /// </summary>
    public static GridFilter FromCriteria(IEnumerable<GridCriterion> criteria, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        ArgumentNullException.ThrowIfNull(dialect);
        var list = criteria.ToList();
        var where = string.Join(" AND ", list.Where(c => c.Filter.Trim().Length > 0).Select(c => Condition(c, dialect)));
        var order = string.Join(", ", list.Where(c => c.Sort != CriterionSort.None).OrderBy(c => c.SortOrder)
            .Select(c => dialect.QuoteIfNeeded(c.Column) + (c.Sort == CriterionSort.Descending ? " DESC" : string.Empty)));
        return new GridFilter(where, order);
    }

    private static string Condition(GridCriterion criterion, SqlDialect dialect)
    {
        var filter = criterion.Filter.Trim();
        var name = dialect.QuoteIfNeeded(criterion.Column);
        var tokens = SqlLexer.Significant(filter, dialect);
        if (tokens[0].Kind == TokenKind.Operator || ConditionWords.Any(tokens[0].Is))
        {
            return $"({name} {filter})";
        }

        return tokens is [{ Kind: TokenKind.Number or TokenKind.String }] ? $"{name} = {filter}" : $"{name} = {dialect.StringLiteral(filter)}";
    }
}
