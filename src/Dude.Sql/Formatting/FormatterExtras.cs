using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Formatting;

/// <summary>
/// The formatter's optional layouts: multi-row INSERT values aligned in columns, and procedural code (dollar-quoted
/// PL/pgSQL bodies, function parameters) indented and aligned.
/// </summary>
internal static class FormatterExtras
{
    private static readonly string[] Openers = ["declare", "begin", "loop"];

    /// <summary>Type names written with a size or precision right after them: numeric(10, 2).</summary>
    private static readonly HashSet<string> SizedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "numeric", "decimal", "varchar", "char", "character", "varying", "timestamp", "timestamptz", "time", "timetz", "interval", "bit", "float",
        "nvarchar", "nchar", "varbinary", "binary", "datetime2", "datetimeoffset", "vector",
    };

    /// <summary>PL/pgSQL words that take the keyword case inside bodies.</summary>
    /// <summary>MySQL compound-statement words, cased like keywords in bodies.</summary>
    private static readonly HashSet<string> CompoundWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "elseif", "repeat", "until", "leave", "iterate", "handler", "signal", "resignal", "do", "atomic", "sqlexception", "sqlwarning", "set", "default",
    };

    private static readonly HashSet<string> ProceduralWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "declare", "begin", "end", "if", "elsif", "else", "then", "loop", "while", "for", "foreach", "in", "reverse", "exit", "continue",
        "return", "next", "query", "perform", "raise", "notice", "warning", "info", "debug", "log", "exception", "when", "others", "get",
        "diagnostics", "found", "strict", "execute", "using", "into", "case", "constant", "alias", "record", "open", "fetch", "close", "cursor",
    };

    /// <summary>
    /// "INSERT … VALUES (…), (…)" with the values of all rows in aligned columns; values longer than
    /// <see cref="FormatOptions.AlignedValueMaxWidth"/> are left out of the alignment. Null when the statement is no such
    /// INSERT (fewer than two rows, comments inside, or something else).
    /// </summary>
    public static string? AlignedInsert(IReadOnlyList<Token> tokens, FormatOptions options, Func<Token, Token, string> cased)
    {
        var significant = tokens.Where(t => t.Kind != TokenKind.Whitespace).ToList();
        if (significant.Any(t => t.IsTrivia) || !significant[0].Is("insert"))
        {
            return null;
        }

        var values = significant.FindIndex(t => t.Is("values"));
        if (values < 0)
        {
            return null;
        }

        var rows = new List<List<string>>();
        var i = values + 1;
        while (i < significant.Count && significant[i].IsSymbol("("))
        {
            var (items, end) = Tuple(significant, i, cased);
            if (end < 0)
            {
                return null;
            }

            rows.Add(items);
            i = end + 1;
            if (i < significant.Count && significant[i].IsSymbol(","))
            {
                i++;
            }
        }

        if (rows.Count < 2)
        {
            return null;
        }

        var columns = rows.Max(r => r.Count);
        var widths = Enumerable.Range(0, columns)
            .Select(c => rows.Where(r => c < r.Count && r[c].Length <= options.AlignedValueMaxWidth).Select(r => r[c].Length).DefaultIfEmpty(0).Max())
            .ToList();
        // "INSERT INTO t (a, b)": a space before the column list.
        var header = significant.Take(values).ToList();
        var columnList = header.FindIndex(t => t.IsSymbol("("));
        var text = new StringBuilder(columnList < 0 ? Join(header, cased) : Join(header[..columnList], cased) + " " + Join(header[columnList..], cased));
        var valuesWord = cased(significant[values], significant[values - 1]);
        for (var r = 0; r < rows.Count; r++)
        {
            text.Append('\n').Append(r == 0 ? valuesWord + " (" : new string(' ', valuesWord.Length) + " (");
            for (var c = 0; c < rows[r].Count; c++)
            {
                var item = rows[r][c];
                text.Append(c == rows[r].Count - 1 ? item : (item + ",").PadRight(item.Length > options.AlignedValueMaxWidth ? item.Length + 2 : widths[c] + 2));
            }

            text.Append(r == rows.Count - 1 ? ")" : "),");
        }

        var rest = significant.Skip(i).ToList();
        if (rest.Count > 0)
        {
            var tail = Join(rest, cased);
            text.Append(tail == ";" ? ";" : "\n" + tail);
        }

        return text.ToString();
    }

    /// <summary>The items of a bracketed tuple starting at <paramref name="open"/>, and the index of its closing bracket (-1 when unclosed).</summary>
    private static (List<string> Items, int End) Tuple(List<Token> tokens, int open, Func<Token, Token, string> cased)
    {
        var items = new List<string>();
        var item = new List<Token>();
        var depth = 0;
        for (var i = open + 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (depth == 0 && (t.IsSymbol(",") || t.IsSymbol(")")))
            {
                items.Add(Join(item, cased));
                item.Clear();
                if (t.IsSymbol(")"))
                {
                    return (items, i);
                }

                continue;
            }

            depth += t.IsSymbol("(") ? 1 : t.IsSymbol(")") ? -1 : 0;
            item.Add(t);
        }

        return (items, -1);
    }

    /// <summary>Tokens joined with single spaces where words meet, none inside brackets or before commas.</summary>
    internal static string Join(List<Token> tokens, Func<Token, Token, string> cased)
    {
        var text = new StringBuilder();
        Token previous = default;
        foreach (var t in tokens)
        {
            var glued = text.Length == 0 || t.IsSymbol(",") || t.IsSymbol(")") || t.IsSymbol(";") || t.IsSymbol(".") || previous.IsSymbol(".")
                || t.Text is "[" or "]" || previous.Text == "["
                || previous.IsSymbol("(") || t.Text == "::" || previous.Text == "::" || (t.IsSymbol("(") && (previous.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier || SizedTypes.Contains(previous.Text)));
            text.Append(glued ? string.Empty : " ").Append(cased(t, previous));
            previous = t;
        }

        return text.ToString();
    }

    /// <summary>
    /// A procedural body (the text inside $$ … $$): re-indented by its blocks (DECLARE, BEGIN … END, IF … END IF,
    /// LOOP … END LOOP, EXCEPTION WHEN …), with declarations and assignments aligned when the options ask.
    /// </summary>
    /// <param name="body">The body text.</param>
    /// <param name="options">The code style.</param>
    /// <param name="dialect">The dialect the body is written in.</param>
    /// <param name="cased">Cases a token after the one before it.</param>
    /// <param name="compound">A MySQL compound statement: each DECLARE is a statement, ELSEIF, UNTIL and CASE … WHEN
    /// steps, and blocks open with DO, BEGIN and REPEAT at the end of a line too.</param>
    public static string ProceduralBody(string body, FormatOptions options, SqlDialect dialect, Func<Token, Token, string> cased, bool compound = false)
    {
        // Keywords inside the body follow the keyword case too.
        var casedBody = new StringBuilder();
        Token before = default;
        foreach (var token in SqlLexer.Tokenize(body, dialect))
        {
            casedBody.Append(token.Kind is TokenKind.Keyword or TokenKind.Identifier && (ProceduralWords.Contains(token.Text) || (compound && CompoundWords.Contains(token.Text)))
                ? options.KeywordCase switch
                {
                    WordCase.Upper => token.Text.ToUpperInvariant(),
                    WordCase.Lower => token.Text.ToLowerInvariant(),
                    _ => token.Text,
                }
                : cased(token, before));
            before = token.IsTrivia ? before : token;
        }

        body = casedBody.ToString();
        var indentUnit = options.UseTabs ? "\t" : new string(' ', options.IndentSize);
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var stack = new Stack<string>();
        var laid = new List<(int Depth, string Text, bool Declaration)>();
        foreach (var line in lines)
        {
            var lower = line.ToLowerInvariant();
            var first = lower.Split(' ', 2)[0].TrimEnd(';');
            var last = lower.TrimEnd(';').Split(' ')[^1];
            var top = stack.Count > 0 ? stack.Peek() : null;
            int at;
            if (first == "end")
            {
                if (top == "when")
                {
                    stack.Pop();
                }

                if (stack.Count > 0)
                {
                    stack.Pop();
                }

                at = stack.Count;
            }
            else if (compound && (first is "when" || (first == "else" && top == "when")) && top is "when" or "case")
            {
                // CASE … WHEN … THEN statements … ELSE statements … END CASE.
                if (top == "when")
                {
                    stack.Pop();
                }

                at = stack.Count;
                stack.Push("when");
            }
            else if (first is "else" or "elsif" || (compound && first is "elseif" or "until") || (first == "begin" && top == "declare"))
            {
                if (stack.Count > 0)
                {
                    stack.Pop();
                }

                at = stack.Count;
                stack.Push(first == "begin" ? "begin" : "block");
            }
            else if (first == "exception")
            {
                if (stack.Count > 0)
                {
                    stack.Pop();
                }

                at = stack.Count;
                stack.Push("exception");
            }
            else if (first == "when" && top is "when" or "exception")
            {
                if (top == "when")
                {
                    stack.Pop();
                }

                at = stack.Count;
                stack.Push("when");
            }
            else if (compound)
            {
                at = stack.Count;
                if ((first == "case" || last == "case") && !line.Contains(" end", StringComparison.OrdinalIgnoreCase))
                {
                    stack.Push("case");
                }
                else if (last is "then" or "loop" or "do" or "begin" or "repeat" || first is "begin" or "repeat" or "loop")
                {
                    stack.Push("block");
                }
            }
            else
            {
                at = stack.Count;
                if (Openers.Contains(first) || last is "then" or "loop")
                {
                    stack.Push(first == "declare" ? "declare" : "block");
                }
            }

            laid.Add((at, line, top == "declare" && first is not ("begin" or "declare") && line.Length > 0));
        }

        if (options.AlignDeclarations)
        {
            laid = Align(laid, l => l.Declaration, text => text.IndexOf(' ', StringComparison.Ordinal));
        }

        if (options.AlignAssignments)
        {
            laid = Align(laid, l => !l.Declaration && l.Text.Contains(" := ", StringComparison.Ordinal), text => text.IndexOf(" := ", StringComparison.Ordinal));
        }

        return "\n" + string.Join('\n', laid.Select(l => l.Text.Length == 0 ? string.Empty : string.Concat(Enumerable.Repeat(indentUnit, l.Depth)) + l.Text)) + "\n";
    }

    /// <summary>Pads runs of consecutive matching lines (same depth) so the text at <paramref name="split"/> lines up.</summary>
    private static List<(int Depth, string Text, bool Declaration)> Align(List<(int Depth, string Text, bool Declaration)> lines, Func<(int Depth, string Text, bool Declaration), bool> matches, Func<string, int> split)
    {
        var result = new List<(int Depth, string Text, bool Declaration)>(lines);
        var i = 0;
        while (i < result.Count)
        {
            var end = i;
            while (end < result.Count && matches(result[end]) && split(result[end].Text) > 0 && result[end].Depth == result[i].Depth)
            {
                end++;
            }

            if (end - i > 1)
            {
                var width = Enumerable.Range(i, end - i).Max(k => split(result[k].Text));
                for (var k = i; k < end; k++)
                {
                    var at = split(result[k].Text);
                    result[k] = result[k] with { Text = result[k].Text[..at].PadRight(width) + result[k].Text[at..] };
                }
            }

            i = Math.Max(end, i + 1);
        }

        return result;
    }

    /// <summary>A function's parameter list with each parameter on its own line, names aligned.</summary>
    public static string Parameters(IReadOnlyList<string> parameters, FormatOptions options)
    {
        var indent = options.UseTabs ? "\t" : new string(' ', options.IndentSize);
        var width = parameters.Select(p => p.IndexOf(' ', StringComparison.Ordinal)).DefaultIfEmpty(0).Max();
        var lines = parameters.Select(p => p.IndexOf(' ', StringComparison.Ordinal) is var at and > 0 ? p[..at].PadRight(width) + p[at..] : p);
        return "(\n" + string.Join(",\n", lines.Select(l => indent + l)) + "\n)";
    }

    /// <summary>
    /// CREATE FUNCTION / PROCEDURE and DO statements with their dollar-quoted bodies re-laid and (when asked) the
    /// parameters one per line; other statements unchanged (null).
    /// </summary>
    public static string? Procedural(IReadOnlyList<Token> tokens, FormatOptions options, SqlDialect dialect, Func<Token, Token, string> cased)
    {
        if (dialect.OptionalTerminators)
        {
            return null; // T-SQL routines have a layout of their own (SqlFormatter.TSqlRoutine)
        }

        var significant = tokens.Where(t => !t.IsTrivia).ToList();
        var compound = dialect.ProceduralBlocks;

        // CREATE [DEFINER = user@host] FUNCTION / PROCEDURE; in MySQL also triggers, events and BEGIN NOT ATOMIC blocks.
        var isRoutine = significant.Count > 2 && significant[0].Is("create") && significant.Take(compound ? 8 : 5).Any(t => t.Is("function") || t.Is("procedure"));
        var isBlock = compound && significant.Count > 0
            && (significant[0].Is("begin") || (significant[0].Is("create") && significant.Take(8).Any(t => t.Is("trigger") || t.Is("event"))));
        if (!(isRoutine || isBlock || (significant.Count > 0 && significant[0].Is("do"))) || !(options.FormatProceduralBodies || options.ParametersOnePerLine))
        {
            return null;
        }

        var text = new StringBuilder();
        Token previous = default;
        var parametersDone = !isRoutine || !options.ParametersOnePerLine;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (compound && options.FormatProceduralBodies && t.Is("begin") && parametersDone)
            {
                // A MySQL body: BEGIN … END to the end of the statement, re-laid by its blocks.
                var body = string.Concat(tokens.Skip(i).Select(b => b.Text));
                return (text.ToString().TrimEnd() + ProceduralBody(body, options, dialect, cased, compound: true)).Trim();
            }

            if (!parametersDone && t.IsSymbol("("))
            {
                parametersDone = true;
                var close = i + 1;
                var depth = 0;
                var parameters = new List<string>();
                var current = new List<Token>();
                for (; close < tokens.Count; close++)
                {
                    var p = tokens[close];
                    if (depth == 0 && (p.IsSymbol(",") || p.IsSymbol(")")))
                    {
                        if (current.Any(c => !c.IsTrivia))
                        {
                            parameters.Add(Join([.. current.Where(c => !c.IsTrivia)], cased));
                        }

                        current.Clear();
                        if (p.IsSymbol(")"))
                        {
                            break;
                        }

                        continue;
                    }

                    depth += p.IsSymbol("(") ? 1 : p.IsSymbol(")") ? -1 : 0;
                    current.Add(p);
                }

                text.Append(parameters.Count == 0 ? "()" : Parameters(parameters, options));
                i = close;
                previous = tokens[close];
                continue;
            }

            if (options.FormatProceduralBodies && t.Kind == TokenKind.String && t.Text.StartsWith('$') && t.Text.IndexOf('$', 1) is var tagEnd and > 0)
            {
                var tag = t.Text[..(tagEnd + 1)];
                var inner = t.Text[tag.Length..^tag.Length];
                text.Append(tag).Append(ProceduralBody(inner, options, dialect, cased)).Append(tag);
            }
            else
            {
                text.Append(cased(t, previous));
            }

            previous = t.IsTrivia ? previous : t;
        }

        return text.ToString().Trim();
    }
}
