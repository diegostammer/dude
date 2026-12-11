using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Scripts;

/// <summary>One piece of a script: a SQL statement, or a client command such as <c>@set</c> handled by DUDE.</summary>
public sealed record ScriptStatement(string Text, int Start, int End)
{
    /// <summary>1-based line of the first character.</summary>
    public int Line { get; init; } = 1;

    /// <summary>Name of the client command ("set", "include", "echo", …) when this is one; null for SQL.</summary>
    public string? ClientCommand { get; init; }

    /// <summary>Text after the client command name.</summary>
    public string Arguments { get; init; } = string.Empty;

    public bool IsClientCommand => ClientCommand is not null;

    /// <summary>Comments just above the statement (not a trailing comment of the previous one), without markers; used to title results.</summary>
    public string? LeadingComment { get; init; }

    /// <summary>The statement ended with the mysql client's \G: its rows are shown vertically, one column per line.</summary>
    public bool Vertical { get; init; }

    /// <summary>How many times the batch runs: the count after its batch separator ("GO 5"); 1 otherwise.</summary>
    public int Repeat { get; init; } = 1;

    public bool Contains(int position) => position >= Start && position <= End;
}

/// <summary>How to pick "the statement at the caret".</summary>
public enum CaretStatementMode
{
    /// <summary>The statement between delimiters around the caret; on blank space after a statement, that statement.</summary>
    Delimiters,

    /// <summary>The block of non-empty lines around the caret (scripts without semicolons).</summary>
    BlankLines,
}

/// <summary>Options of the splitter.</summary>
public sealed record SplitOptions
{
    /// <summary>Statement delimiter; changes when the script says <c>DELIMITER xx</c> (if allowed).</summary>
    public string Delimiter { get; init; } = ";";

    /// <summary>Honour MySQL-style <c>DELIMITER xx</c> lines.</summary>
    public bool AllowDelimiterCommand { get; init; } = true;

    /// <summary>A line holding only this word ends a batch (e.g. "GO"); null to disable.</summary>
    public string? BatchSeparator { get; init; }

    /// <summary>Lines starting with this prefix are DUDE client commands (@set, @include, …).</summary>
    public string ClientCommandPrefix { get; init; } = "@";

    /// <summary>Also treat psql backslash commands (\set, \i, \echo, …) as client commands.</summary>
    public bool PsqlCommands { get; init; } = true;

    /// <summary>Drop comments from the statement text that is sent to the server.</summary>
    public bool StripComments { get; init; }

    /// <summary>
    /// In dialects with sqlcmd commands (SQL Server), lines starting with ":" (:setvar, :r, :on error, …) and "!!" are
    /// client commands; off, they are sent to the server like any other text.
    /// </summary>
    public bool SqlCmdMode { get; init; } = true;
}

/// <summary>
/// Splits scripts into statements, respecting strings, comments, dollar quotes and procedural blocks. A line
/// <c>-- @block</c> starts a block that is sent as one statement, delimiters and all, up to a line <c>-- @endblock</c>.
/// Like the mysql client, <c>DELIMITER xx</c> lines change the delimiter, \g and \G end a statement whatever the
/// delimiter, and executable comments (/*!40101 … */) that start a statement belong to it. In dialects with a batch
/// separator (SQL Server's GO) the pieces are batches, "GO 5" runs one five times, and sqlcmd command lines (:setvar,
/// :r, :on error, !! …) are client commands, also in the middle of a batch (they run before it and leave its text).
/// </summary>
public static class ScriptSplitter
{
    public static IReadOnlyList<ScriptStatement> Split(string script, SqlDialect dialect, SplitOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        options ??= new SplitOptions();
        var batchSeparator = options.BatchSeparator ?? dialect.BatchSeparator;
        var delimiter = batchSeparator is null ? options.Delimiter : null;
        var tokens = SqlLexer.Tokenize(script, dialect);
        var statements = new List<ScriptStatement>();
        var start = -1;
        var gap = 0;
        var previousEndLine = 0;
        var blockDepth = 0;
        var marked = false;
        var significant = new List<Token>();

        void Flush(int end, bool vertical = false, int repeat = 1)
        {
            if (start >= 0)
            {
                var text = Text(script, tokens, start, end, options.StripComments, options.SqlCmdMode);
                if (text.Trim().Length > 0)
                {
                    statements.Add(new ScriptStatement(text.Trim(), start, end)
                    {
                        Line = LineOf(script, start),
                        LeadingComment = LeadingComment(script, tokens, gap, start, previousEndLine),
                        Vertical = vertical,
                        Repeat = repeat,
                    });
                    previousEndLine = LineOf(script, end);
                }
            }

            start = -1;
            gap = end;
            blockDepth = 0;
            significant.Clear();
        }

        for (var t = 0; t < tokens.Count; t++)
        {
            var token = tokens[t];
            var atLineStart = LineStartBefore(script, token.Start);

            // Whole-line constructs: client commands, DELIMITER, batch separators.
            if (atLineStart && start < 0 && !token.IsTrivia && LineCommand(script, token.Start, options, dialect.Name == "MySQL") is { } command)
            {
                var lineEnd = LineEnd(script, token.Start);
                if (command.Name.Equals("delimiter", StringComparison.OrdinalIgnoreCase))
                {
                    // Like the mysql client: the first word is the new delimiter ("DELIMITER // -- note").
                    if (command.Arguments.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var word, ..])
                    {
                        delimiter = word;
                    }
                }
                else
                {
                    statements.Add(new ScriptStatement(script[token.Start..lineEnd].TrimEnd(), token.Start, lineEnd)
                    {
                        Line = LineOf(script, token.Start),
                        ClientCommand = command.Name.ToLowerInvariant(),
                        Arguments = command.Arguments,
                    });
                }

                t = SkipTo(tokens, t, lineEnd);
                continue;
            }

            if (atLineStart && token.Kind == TokenKind.LineComment && Marker(token.Text) is { } marker)
            {
                if (marker == !marked)
                {
                    Flush(token.Start);
                    marked = marker;
                }

                continue;
            }

            if (token.Kind == TokenKind.ClientCommand && options.SqlCmdMode && !marked)
            {
                // sqlcmd: ":setvar name value", ":r file", ":on error exit", "!! dir" (in a batch too: it runs before the batch).
                statements.Add(SqlCmdCommand(script, token));
                continue;
            }

            if (atLineStart && batchSeparator is { } separator && token.Is(separator) && SeparatorCount(script, token, separator) is { } count)
            {
                Flush(token.Start, repeat: count);
                t = SkipTo(tokens, t, LineEnd(script, token.Start));
                continue;
            }

            // An executable comment's opener (/*!40101) starts the statement its code belongs to.
            if (start < 0 && (!token.IsTrivia || SqlLexer.IsExecutableOpener(token)))
            {
                start = token.Start;
            }

            if (!marked && DelimiterInWord(token, delimiter) is var cut and > 0)
            {
                // "END$$": MySQL names may hold "$", but the client cuts at the delimiter first.
                significant.Add(new Token(TokenKind.Identifier, token.Start, cut, token.Text[..cut]));
                blockDepth = BlockDepth(significant, blockDepth, dialect, delimiter);
                if (blockDepth == 0)
                {
                    Flush(token.Start + cut);
                }

                continue;
            }

            if (!token.IsTrivia)
            {
                significant.Add(token);
                blockDepth = BlockDepth(significant, blockDepth, dialect, delimiter);
            }

            if (delimiter is not null && !marked && blockDepth == 0 && SqlLexer.IsClientTerminator(token))
            {
                Flush(token.Start, vertical: token.Text[1] == 'G');
                continue;
            }

            if (delimiter is not null && !marked && blockDepth == 0 && token.Kind is not (TokenKind.String or TokenKind.QuotedIdentifier) && !token.IsTrivia && Matches(script, token.Start, delimiter))
            {
                // Multi-character delimiters may span several tokens ("$$", "//"): consume them.
                var end = token.Start + delimiter.Length;
                Flush(token.Start);
                t = SkipTo(tokens, t, end);
            }
        }

        Flush(script.Length);
        return statements;
    }

    /// <summary>True for a <c>-- @block</c> line, false for <c>-- @endblock</c>, null for other comments.</summary>
    private static bool? Marker(string comment) => comment.TrimStart('-', '#').Trim().ToLowerInvariant() switch
    {
        "@block" => true,
        "@endblock" => false,
        _ => null,
    };

    /// <summary>The statement at <paramref name="caret"/>, or null when the script is empty.</summary>
    public static ScriptStatement? StatementAt(string script, int caret, SqlDialect dialect, CaretStatementMode mode = CaretStatementMode.Delimiters, SplitOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        caret = Math.Clamp(caret, 0, script.Length);
        if (mode == CaretStatementMode.BlankLines)
        {
            return BlockAt(script, caret);
        }

        var statements = Split(script, dialect, options);
        // Inside (or touching) a statement, else the closest one before the caret, else the first one after it.
        return statements.FirstOrDefault(s => s.Contains(caret))
            ?? statements.LastOrDefault(s => s.End <= caret)
            ?? statements.FirstOrDefault();
    }

    private static ScriptStatement? BlockAt(string script, int caret)
    {
        var lines = script.Split('\n');
        var offsets = new int[lines.Length];
        for (int i = 0, offset = 0; i < lines.Length; offset += lines[i].Length + 1, i++)
        {
            offsets[i] = offset;
        }

        var line = Array.FindLastIndex(offsets, o => o <= caret);
        if (lines[line].Trim().Length == 0)
        {
            // On a blank line: take the block just above.
            while (line > 0 && lines[line].Trim().Length == 0)
            {
                line--;
            }

            if (lines[line].Trim().Length == 0)
            {
                return null;
            }
        }

        var first = line;
        while (first > 0 && lines[first - 1].Trim().Length > 0)
        {
            first--;
        }

        var last = line;
        while (last + 1 < lines.Length && lines[last + 1].Trim().Length > 0)
        {
            last++;
        }

        var start = offsets[first];
        var end = offsets[last] + lines[last].Length;
        return new ScriptStatement(script[start..end].Trim().TrimEnd(';').TrimEnd(), start, end) { Line = first + 1 };
    }

    /// <summary>
    /// Tracks blocks whose bodies contain the delimiter: PostgreSQL's BEGIN ATOMIC … END, and BEGIN … END
    /// (with nested CASE … END) in dialects with procedural blocks.
    /// </summary>
    internal static int BlockDepth(List<Token> tokens, int depth, SqlDialect dialect, string? delimiter)
    {
        var last = tokens[^1];
        var previous = tokens.Count > 1 ? tokens[^2] : default;
        if (last.Is("atomic") && previous.Is("begin"))
        {
            return depth + 1;
        }

        if (dialect.ProceduralBlocks)
        {
            // BEGIN inside a statement (CREATE PROCEDURE … BEGIN) opens a block. A statement that starts with BEGIN is
            // an anonymous block too, unless the delimiter, TRANSACTION, WORK or TRAN follows (then it starts a transaction).
            if (last.Is("begin") && tokens.Count > 1)
            {
                return depth + 1;
            }

            if (tokens.Count == 2 && previous.Is("begin")
                && !(last.Text == delimiter || last.Is("transaction") || last.Is("work") || last.Is("tran")))
            {
                return depth + 1;
            }
        }

        // Inside a block, CASE and statement-level IF/LOOP/WHILE/REPEAT open a level that END closes. The word after
        // END ("END IF", "END CASE") closes, so it does not open; IF elsewhere is a function call (MySQL's IF(a, b, c)).
        if (depth > 0 && !previous.Is("end"))
        {
            var statementStart = previous.IsSymbol(";") || previous.IsSymbol(":") || previous.Is("begin") || previous.Is("then") || previous.Is("else") || previous.Is("do");
            if (last.Is("case") || (statementStart && (last.Is("if") || last.Is("loop") || last.Is("while") || last.Is("repeat"))))
            {
                return depth + 1;
            }
        }

        return depth > 0 && last.Is("end") ? depth - 1 : depth;
    }

    /// <summary>Where a delimiter other than ";" starts inside a word ("END$$"), or -1.</summary>
    internal static int DelimiterInWord(Token token, string? delimiter) =>
        delimiter is null or ";" || token.Kind is not (TokenKind.Identifier or TokenKind.Keyword or TokenKind.Number) ? -1 : token.Text.IndexOf(delimiter, 1, StringComparison.Ordinal);

    private sealed record LineCommandInfo(string Name, string Arguments);

    /// <param name="mysql">MySQL's dialect: the mysql client's "source file" and "\. file" lines include the file (like @include).</param>
    private static LineCommandInfo? LineCommand(string script, int position, SplitOptions options, bool mysql)
    {
        var lineEnd = LineEnd(script, position);
        var line = script[position..lineEnd].Trim();
        if (options.AllowDelimiterCommand && (line.StartsWith("delimiter ", StringComparison.OrdinalIgnoreCase) || line.Equals("delimiter", StringComparison.OrdinalIgnoreCase)))
        {
            return new LineCommandInfo("delimiter", line[9..].Trim());
        }

        if (mysql && (line.StartsWith("source ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("\\. ", StringComparison.Ordinal)))
        {
            return new LineCommandInfo("include", line[(line[0] == '\\' ? 3 : 7)..].Trim().TrimEnd(';').Trim());
        }

        string? prefix = null;
        if (options.ClientCommandPrefix.Length > 0 && line.StartsWith(options.ClientCommandPrefix, StringComparison.Ordinal))
        {
            prefix = options.ClientCommandPrefix;
        }
        else if (options.PsqlCommands && line.StartsWith('\\'))
        {
            prefix = "\\";
        }

        if (prefix is null)
        {
            return null;
        }

        var body = line[prefix.Length..];
        var nameEnd = 0;
        while (nameEnd < body.Length && (char.IsLetterOrDigit(body[nameEnd]) || body[nameEnd] == '_'))
        {
            nameEnd++;
        }

        // "@name" right after a prefix but not a word (e.g. "@@version") is SQL, not a command.
        return nameEnd == 0 ? null : new LineCommandInfo(body[..nameEnd], body[nameEnd..].Trim());
    }

    internal static bool LineStartBefore(string script, int position)
    {
        for (var i = position - 1; i >= 0; i--)
        {
            if (script[i] == '\n')
            {
                return true;
            }

            if (!char.IsWhiteSpace(script[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The run count when the line of <paramref name="token"/> is the batch separator alone, with a count ("GO 5") or a
    /// trailing comment ("GO -- next"); null when the line holds more.
    /// </summary>
    internal static int? SeparatorCount(string script, Token token, string word)
    {
        var line = script[(token.Start + word.Length)..LineEnd(script, token.Start)];
        var comment = line.IndexOf("--", StringComparison.Ordinal);
        var rest = (comment < 0 ? line : line[..comment]).Trim();
        if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && !line.StartsWith("--", StringComparison.Ordinal))
        {
            return null; // "GOTO", "GO;"
        }

        return rest.Length == 0 ? 1
            : int.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) && count > 0 ? count
            : null;
    }

    /// <summary>A sqlcmd command line as a client command: ":setvar a 1" is "setvar" with "a 1", ":on error exit" is "on error" with "exit", "!! dir" is "!!" with "dir".</summary>
    private static ScriptStatement SqlCmdCommand(string script, Token token)
    {
        var line = token.Text.TrimEnd();
        string name, arguments;
        var shell = line.IndexOf("!!", StringComparison.Ordinal);
        if (shell is 0 or 1)
        {
            (name, arguments) = ("!!", line[(shell + 2)..].Trim()); // "!! command" and ":!! command"
        }
        else
        {
            var nameEnd = 1;
            while (nameEnd < line.Length && char.IsAsciiLetter(line[nameEnd]))
            {
                nameEnd++;
            }

            (name, arguments) = (line[1..nameEnd].ToLowerInvariant(), line[nameEnd..].Trim());
            if (name == "on" && arguments.StartsWith("error", StringComparison.OrdinalIgnoreCase))
            {
                (name, arguments) = ("on error", arguments[5..].Trim());
            }
        }

        return new ScriptStatement(line, token.Start, token.Start + line.Length) { Line = LineOf(script, token.Start), ClientCommand = name, Arguments = arguments };
    }

    internal static int LineEnd(string script, int position)
    {
        var end = script.IndexOf('\n', position);
        return end < 0 ? script.Length : end;
    }

    private static int SkipTo(IReadOnlyList<Token> tokens, int index, int position)
    {
        while (index + 1 < tokens.Count && tokens[index + 1].Start < position)
        {
            index++;
        }

        return index;
    }

    private static bool Matches(string script, int position, string delimiter) => string.CompareOrdinal(script, position, delimiter, 0, delimiter.Length) == 0;

    internal static int LineOf(string script, int position)
    {
        var line = 1;
        for (var i = 0; i < position && i < script.Length; i++)
        {
            if (script[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    /// <summary>Comment text between <paramref name="from"/> and <paramref name="to"/>, skipping comments on the previous statement's last line.</summary>
    private static string? LeadingComment(string script, IReadOnlyList<Token> tokens, int from, int to, int previousEndLine)
    {
        var comments = tokens
            .Where(t => t.Start >= from && t.End <= to && t.Kind is TokenKind.LineComment or TokenKind.BlockComment && LineOf(script, t.Start) != previousEndLine)
            .Select(t => t.Kind == TokenKind.LineComment ? t.Text.TrimStart('-', '#').Trim() : t.Text.TrimStart('/').TrimStart('*').TrimEnd('/').TrimEnd('*').Trim())
            .ToList();
        return comments.Count == 0 ? null : string.Join('\n', comments);
    }

    /// <summary>The statement's text; sqlcmd command lines inside it (client commands of their own) are left out.</summary>
    private static string Text(string script, IReadOnlyList<Token> tokens, int start, int end, bool stripComments, bool sqlCmd) =>
        stripComments || (sqlCmd && tokens.Any(t => t.Kind == TokenKind.ClientCommand && t.Start > start && t.End <= end))
            ? string.Concat(tokens.Where(t => t.Start >= start && t.End <= end).Select(t => t.Kind switch
            {
                TokenKind.LineComment or TokenKind.BlockComment when stripComments && !SqlLexer.IsExecutableMarker(t) => " ",
                TokenKind.ClientCommand when sqlCmd => string.Empty,
                _ => t.Text,
            }))
            : script[start..end];
}
