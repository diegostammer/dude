using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Scripts;

/// <summary>The subqueries of a statement around a position: the queries in parentheses that contain it.</summary>
public static class Subqueries
{
    /// <summary>
    /// The parenthesised queries (SELECT, WITH, VALUES or TABLE) of <paramref name="statement"/> that contain
    /// <paramref name="position"/>, innermost first, as (start, length) of the query text without its parentheses.
    /// </summary>
    public static IReadOnlyList<(int Start, int Length)> At(string statement, int position, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = SqlLexer.Significant(statement, dialect);
        var found = new List<(int Start, int Length)>();
        var open = new Stack<int>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                open.Push(i);
            }
            else if (tokens[i].IsSymbol(")") && open.TryPop(out var first)
                && first + 1 < i && tokens[first + 1] is var head && (head.Is("select") || head.Is("with") || head.Is("values") || head.Is("table"))
                && position > tokens[first].Start && position <= tokens[i].Start)
            {
                found.Add((head.Start, tokens[i - 1].End - head.Start));
            }
        }

        return found;
    }
}
