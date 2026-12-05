using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>An INSERT … VALUES statement taken apart: what comes before the rows, the column names, the rows' values (as SQL), and what follows.</summary>
public sealed record InsertParts(string Head, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, string Tail)
{
    /// <summary>The statement with these rows (one per line), the head and tail as they were.</summary>
    public string Write(IEnumerable<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = rows.Select(r => "    (" + string.Join(", ", r.Select(v => v.Trim().Length == 0 ? "NULL" : v.Trim())) + ")").ToList();
        return Head.TrimEnd() + "\n" + string.Join(",\n", lines) + Tail;
    }
}

/// <summary>Reads the values of an INSERT statement so they can be edited as a table and written back.</summary>
public static class InsertValues
{
    /// <summary>The parts of an INSERT … VALUES statement, or null for any other statement.</summary>
    public static InsertParts? Parse(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = SqlLexer.Significant(sql, dialect);
        if (tokens.Count == 0 || !tokens[0].Is("insert"))
        {
            return null;
        }

        var values = tokens.ToList().FindIndex(t => t.Is("values"));
        if (values < 0)
        {
            return null;
        }

        // The column list: the bracket after the table name, before VALUES.
        var columns = new List<string>();
        var open = tokens.Take(values).ToList().FindIndex(t => t.IsSymbol("("));
        if (open >= 0)
        {
            columns.AddRange(tokens.Skip(open + 1).Take(values - open - 1).Where(t => t.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Keyword).Select(t => dialect.Unquote(t.Text)));
        }

        var rows = new List<IReadOnlyList<string>>();
        var i = values + 1;
        var end = tokens[values].End;
        while (i < tokens.Count && tokens[i].IsSymbol("("))
        {
            var row = new List<string>();
            var depth = 0;
            var itemStart = tokens[i].End;
            var j = i + 1;
            for (; j < tokens.Count; j++)
            {
                if (depth == 0 && (tokens[j].IsSymbol(",") || tokens[j].IsSymbol(")")))
                {
                    row.Add(sql[itemStart..tokens[j].Start].Trim());
                    itemStart = tokens[j].End;
                    if (tokens[j].IsSymbol(")"))
                    {
                        break;
                    }

                    continue;
                }

                depth += tokens[j].IsSymbol("(") ? 1 : tokens[j].IsSymbol(")") ? -1 : 0;
            }

            if (j >= tokens.Count)
            {
                return null;
            }

            rows.Add(row);
            end = tokens[j].End;
            i = j + 1;
            if (i < tokens.Count && tokens[i].IsSymbol(","))
            {
                i++;
            }
        }

        if (rows.Count == 0)
        {
            return null;
        }

        var width = Math.Max(columns.Count, rows.Max(r => r.Count));
        for (var c = columns.Count; c < width; c++)
        {
            columns.Add($"column{c + 1}");
        }

        return new InsertParts(sql[..tokens[values].End], columns, rows, sql[end..]);
    }
}
