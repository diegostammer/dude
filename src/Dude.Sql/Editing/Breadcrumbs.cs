using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>One step of the path to the caret: a label and the offset (in the statement) it starts at.</summary>
public sealed record Crumb(string Label, int Offset);

/// <summary>
/// The structural path of the caret inside a statement: the statement's verb, the common table expression or
/// subquery it is in, and the clause (FROM, WHERE, GROUP BY, …) at each level.
/// </summary>
public static class Breadcrumbs
{
    private static readonly string[] Clauses =
        ["select", "from", "where", "group", "having", "order", "limit", "offset", "set", "values", "returning", "join", "on", "using", "into", "window"];

    private static readonly string[] Verbs = ["select", "insert", "update", "delete", "merge", "with", "create", "alter", "drop", "values", "call", "do", "replace"];

    public static IReadOnlyList<Crumb> At(string statement, int caret, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var tokens = SqlLexer.Significant(statement, dialect).Where(t => t.Start < caret).ToList();
        var crumbs = new List<Crumb>();
        if (tokens.Count == 0)
        {
            return crumbs;
        }

        // Levels: the statement, then each open bracket the caret is inside of.
        var levels = new List<(int Start, string? Name)> { (0, null) };
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsSymbol("("))
            {
                // "name AS (" is a common table expression.
                var name = i >= 2 && tokens[i - 1].Is("as") && tokens[i - 2].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier ? tokens[i - 2].Text : null;
                levels.Add((i + 1, name));
            }
            else if (tokens[i].IsSymbol(")") && levels.Count > 1)
            {
                levels.RemoveAt(levels.Count - 1);
            }
        }

        if (Verbs.FirstOrDefault(v => tokens[0].Is(v)) is { } verb)
        {
            crumbs.Add(new Crumb(verb.ToUpperInvariant(), tokens[0].Start));
        }

        for (var level = 0; level < levels.Count; level++)
        {
            var start = levels[level].Start;
            var end = level + 1 < levels.Count ? levels[level + 1].Start - 1 : tokens.Count;
            if (level > 0)
            {
                var open = tokens[start - 1].Start;
                crumbs.Add(new Crumb(levels[level].Name ?? (start < tokens.Count && tokens[start].Is("select") ? "(SELECT …)" : "( … )"), open));
            }

            // The last clause keyword at this level (not inside deeper brackets).
            Crumb? clause = null;
            var depth = 0;
            for (var i = start; i < end; i++)
            {
                depth = Math.Max(0, depth + (tokens[i].IsSymbol("(") ? 1 : tokens[i].IsSymbol(")") ? -1 : 0));
                if (depth == 0 && tokens[i].Kind == TokenKind.Keyword && Clauses.FirstOrDefault(c => tokens[i].Is(c)) is { } word && (level > 0 || i > 0))
                {
                    clause = new Crumb(word is "group" or "order" ? word.ToUpperInvariant() + " BY" : word.ToUpperInvariant(), tokens[i].Start);
                }
            }

            if (clause is not null)
            {
                crumbs.Add(clause);
            }
        }

        return crumbs;
    }
}
