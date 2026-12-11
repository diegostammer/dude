using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Formatting;

/// <summary>
/// Transact-SQL layout: GO lines and sqlcmd commands kept as written between batches, the statements of a batch told
/// apart without semicolons, BEGIN … END (and TRY / CATCH) blocks indented, the single statement after IF, ELSE or WHILE
/// indented, ELSE IF on one line, and procedures, functions, triggers and views laid out by their parameters and body.
/// </summary>
public static partial class SqlFormatter
{
    /// <summary>T-SQL words cased as keywords besides the reserved ones and the data types.</summary>
    private static readonly HashSet<string> TSqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "try", "catch", "tran", "nocount", "xact_abort", "output", "apply", "matched", "throw", "nolock", "identity_insert",
        "quoted_identifier", "ansi_nulls", "max", "returns", "readonly", "recompile", "schemabinding", "encryption", "inline",
        "caller", "owner", "atomic", "native_compilation", "isolation", "level", "committed", "uncommitted", "snapshot", "serializable",
    };

    /// <summary>Words after BEGIN that make it a statement rather than a block (BEGIN TRANSACTION, BEGIN DIALOG).</summary>
    private static readonly HashSet<string> BeginStatements = new(StringComparer.OrdinalIgnoreCase) { "tran", "transaction", "distributed", "dialog", "conversation" };

    /// <summary>Routines whose layout <see cref="TSqlRoutine"/> takes care of.</summary>
    private static readonly HashSet<string> Routines = new(StringComparer.OrdinalIgnoreCase) { "proc", "procedure", "function", "trigger", "view" };

    private static string FormatTSql(string sql, IReadOnlyList<Token> tokens, Writer output, FormatOptions options, SqlDialect dialect)
    {
        var batch = new List<Token>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.LineComment && token.Text.Contains(Off, StringComparison.Ordinal))
            {
                FlushBatch(output, batch, options, dialect);
                var end = tokens.Skip(i + 1).FirstOrDefault(t => t.Kind == TokenKind.LineComment && t.Text.Contains(On, StringComparison.Ordinal));
                var verbatimEnd = end.Text is null ? sql.Length : end.End;
                output.Verbatim(sql[token.Start..verbatimEnd]);
                i = Skip(tokens, i, verbatimEnd);
                continue;
            }

            if (token.Kind == TokenKind.ClientCommand)
            {
                FlushBatch(output, batch, options, dialect);
                output.Directive(token.Text.TrimEnd());
                continue;
            }

            if (token.Is(dialect.BatchSeparator!) && ScriptSplitter.LineStartBefore(sql, token.Start) && ScriptSplitter.SeparatorCount(sql, token, dialect.BatchSeparator!) is not null)
            {
                FlushBatch(output, batch, options, dialect);
                var lineEnd = ScriptSplitter.LineEnd(sql, token.Start);
                output.Trailer(sql[token.Start..lineEnd].Trim());
                i = Skip(tokens, i, lineEnd);
                continue;
            }

            batch.Add(token);
        }

        FlushBatch(output, batch, options, dialect);
        return output.Result();
    }

    private static int Skip(IReadOnlyList<Token> tokens, int i, int end)
    {
        while (i + 1 < tokens.Count && tokens[i + 1].Start < end)
        {
            i++;
        }

        return i;
    }

    /// <summary>Writes the statements of a batch, indented by their blocks.</summary>
    private static void FlushBatch(Writer output, List<Token> batch, FormatOptions options, SqlDialect dialect)
    {
        var positions = batch.Select((t, i) => (Token: t, Index: i)).Where(x => !x.Token.IsTrivia).Select(x => x.Index).ToList();
        if (positions.Count == 0)
        {
            FlushStatement(output, batch, options, dialect); // comments only
            return;
        }

        var starts = TSqlStatements.Starts([.. positions.Select(p => batch[p])]);
        var blocks = new Stack<(int Restore, int Indent)>();
        var level = 0;
        var pending = 0;
        for (var k = 0; k < starts.Count; k++)
        {
            var from = k == 0 ? 0 : positions[starts[k] - 1] + 1;
            var to = k + 1 < starts.Count ? positions[starts[k + 1] - 1] + 1 : batch.Count;
            var first = batch[positions[starts[k]]];
            var second = starts[k] + 1 < positions.Count ? batch[positions[starts[k] + 1]] : default;
            var word = first.Text.ToLowerInvariant();
            if (level > 0 || pending > 0 || word is "end" or "else" || (word == "begin" && second.Is("catch")))
            {
                output.Attach();
            }

            int indent;
            if (word == "begin" && !BeginStatements.Contains(second.Text ?? string.Empty))
            {
                indent = level + Math.Max(0, pending - 1);
                blocks.Push((level, indent));
                (level, pending) = (indent + 1, 0);
            }
            else if (word == "end" && blocks.Count > 0)
            {
                (level, indent) = blocks.Pop();
                pending = 0;
            }
            else if (word is "if" or "while" or "else")
            {
                indent = level + pending;
                pending++;
            }
            else
            {
                indent = level + pending;
                pending = 0;
            }

            output.Indent = indent;
            FlushStatement(output, batch[from..to], options, dialect);
            if (word == "else" && k + 1 < starts.Count && starts[k + 1] == starts[k] + 1 && batch[positions[starts[k + 1]]].Is("if"))
            {
                // ELSE IF on one line: the IF's body takes the indentation.
                output.JoinNext();
                pending--;
            }
        }

        output.Indent = 0;
        batch.Clear();
    }

    /// <summary>
    /// CREATE / ALTER PROCEDURE, FUNCTION, TRIGGER or VIEW: the parameters one per line (when the code style asks) and the
    /// body after AS laid out statement by statement (when procedural bodies are formatted); null for other statements
    /// or when the code style asks for neither.
    /// </summary>
    private static string? TSqlRoutine(List<Token> tokens, FormatOptions options, SqlDialect dialect)
    {
        var significant = tokens.Where(t => !t.IsTrivia).ToList();
        if (!(options.FormatProceduralBodies || options.ParametersOnePerLine) || !TSqlStatements.MustStartBatch(significant))
        {
            return null;
        }

        var kind = significant[significant[1].Is("or") ? 3 : 1];
        var body = BodyStart(significant, significant.IndexOf(kind));
        if (!Routines.Contains(kind.Text) || body < 0)
        {
            return null;
        }

        string Case(Token token, Token before) => Cased(token, options, dialect, before);
        var asToken = significant[body];
        var headerText = options.ParametersOnePerLine && !kind.Is("view") && !kind.Is("trigger")
            ? RoutineHeader(significant[..body], significant.IndexOf(kind), options, Case)
            : CasedText(tokens.TakeWhile(t => t.Start < asToken.Start), Case);
        var bodyTokens = tokens.SkipWhile(t => t.Start <= asToken.Start).ToList();
        string bodyText;
        if (options.FormatProceduralBodies)
        {
            var writer = new Writer(options);
            FlushBatch(writer, bodyTokens, options, dialect);
            bodyText = writer.Result().TrimEnd();
        }
        else
        {
            bodyText = CasedText(bodyTokens, Case);
        }

        return headerText + "\n" + Case(asToken, significant[body - 1]) + "\n" + bodyText;
    }

    /// <summary>Tokens as written, words in the code style's case, trimmed.</summary>
    private static string CasedText(IEnumerable<Token> tokens, Func<Token, Token, string> cased)
    {
        var text = new StringBuilder();
        Token before = default;
        foreach (var token in tokens)
        {
            text.Append(cased(token, before));
            before = token.IsTrivia ? before : token;
        }

        return text.ToString().Trim();
    }

    /// <summary>The index of the AS that starts a routine's body (not EXECUTE AS, not inside parentheses), or -1.</summary>
    private static int BodyStart(List<Token> significant, int from)
    {
        var depth = 0;
        for (var i = from; i < significant.Count; i++)
        {
            var token = significant[i];
            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            if (depth == 0 && token.Is("as") && !(significant[i - 1].Is("execute") || significant[i - 1].Is("exec")))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>"CREATE PROCEDURE p" with its parameters one per line (inside parentheses when written so), then RETURNS / WITH on lines of their own.</summary>
    private static string RoutineHeader(List<Token> header, int kind, FormatOptions options, Func<Token, Token, string> cased)
    {
        // The name: [schema.]name after the routine word.
        var nameEnd = kind + 2;
        while (nameEnd + 1 < header.Count && header[nameEnd].IsSymbol("."))
        {
            nameEnd += 2;
        }

        nameEnd = Math.Min(nameEnd, header.Count);
        var rest = nameEnd;
        var depth = 0;
        while (rest < header.Count && !(depth == 0 && (header[rest].Is("returns") || header[rest].Is("with") || header[rest].Is("for"))))
        {
            depth += header[rest].IsSymbol("(") ? 1 : header[rest].IsSymbol(")") ? -1 : 0;
            rest++;
        }

        var parameterTokens = header[nameEnd..rest];
        var parenthesized = parameterTokens.Count >= 2 && parameterTokens[0].IsSymbol("(") && parameterTokens[^1].IsSymbol(")");
        if (parenthesized)
        {
            parameterTokens = parameterTokens[1..^1];
        }

        var parameters = new List<string>();
        var current = new List<Token>();
        depth = 0;
        foreach (var token in parameterTokens.Append(new Token(TokenKind.Punctuation, 0, 1, ",")))
        {
            if (depth == 0 && token.IsSymbol(","))
            {
                if (current.Count > 0)
                {
                    parameters.Add(FormatterExtras.Join(current, cased));
                }

                current.Clear();
                continue;
            }

            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            current.Add(token);
        }

        var indent = options.UseTabs ? "\t" : new string(' ', options.IndentSize);
        var text = new StringBuilder(FormatterExtras.Join(header[..nameEnd], cased));
        text.Append(parenthesized ? " " + FormatterExtras.Parameters(parameters, options)
            : parameters.Count == 0 ? string.Empty
            : "\n" + indent + string.Join(",\n" + indent, parameters));
        if (rest < header.Count)
        {
            text.Append('\n').Append(FormatterExtras.Join(header[rest..], cased));
        }

        return text.ToString();
    }
}
