using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Formatting;

public enum WordCase
{
    AsIs,
    Upper,
    Lower,
}

/// <summary>How aliases of columns and tables are written.</summary>
public enum AliasStyle
{
    /// <summary>As the author wrote them.</summary>
    AsIs,

    /// <summary>Always with AS ("total AS t").</summary>
    WithAs,

    /// <summary>Without AS ("total t").</summary>
    WithoutAs,
}

/// <summary>SQL Server's square brackets around names.</summary>
public enum BracketStyle
{
    AsIs,

    /// <summary>Taken off names that need none ([orders] becomes orders, [order date] stays).</summary>
    Remove,
}

/// <summary>A code style: how the formatter lays SQL out.</summary>
public sealed record FormatOptions
{
    public WordCase KeywordCase { get; init; } = WordCase.Upper;

    /// <summary>Case of unquoted identifiers (AsIs keeps what the user typed).</summary>
    public WordCase IdentifierCase { get; init; } = WordCase.AsIs;

    public int IndentSize { get; init; } = 4;

    public bool UseTabs { get; init; }

    /// <summary>Put each item of select lists, SET lists and GROUP/ORDER BY lists on its own line.</summary>
    public bool OneItemPerLine { get; init; } = true;

    /// <summary>"a\n, b" instead of "a,\nb".</summary>
    public bool LeadingCommas { get; init; }

    /// <summary>Break before AND / OR in conditions.</summary>
    public bool BreakBeforeLogicalOperators { get; init; } = true;

    /// <summary>Blank line between statements.</summary>
    public bool BlankLineBetweenStatements { get; init; } = true;

    /// <summary>Lay out the values of multi-row INSERT statements in aligned columns.</summary>
    public bool AlignInsertValues { get; init; }

    /// <summary>Values longer than this are left out of the INSERT alignment.</summary>
    public int AlignedValueMaxWidth { get; init; } = 30;

    /// <summary>Re-indent dollar-quoted procedural bodies (PL/pgSQL) by their blocks.</summary>
    public bool FormatProceduralBodies { get; init; }

    /// <summary>In procedural bodies, align the types of DECLARE sections.</summary>
    public bool AlignDeclarations { get; init; } = true;

    /// <summary>In procedural bodies, align the := of consecutive assignments.</summary>
    public bool AlignAssignments { get; init; } = true;

    /// <summary>Put each parameter of CREATE FUNCTION / PROCEDURE on its own line.</summary>
    public bool ParametersOnePerLine { get; init; }

    /// <summary>The ON of a JOIN on a line of its own (otherwise it follows the joined table).</summary>
    public bool BreakBeforeOn { get; init; } = true;

    /// <summary>Aliases in select lists, FROM and JOIN with or without AS.</summary>
    public AliasStyle AliasStyle { get; init; } = AliasStyle.AsIs;

    /// <summary>Line up the AS of a list's items, one item per line.</summary>
    public bool AlignAliases { get; init; }

    /// <summary>SQL Server's square brackets around names.</summary>
    public BracketStyle Brackets { get; init; } = BracketStyle.AsIs;
}

/// <summary>
/// Formats SQL from its tokens. Data statements (SELECT, WITH, INSERT, UPDATE, DELETE, VALUES, MERGE) get the full
/// layout: one clause per line, list items and AND/OR on their own lines, indented subqueries and CASE blocks. Other
/// statements (DDL, transaction control, …) keep their line structure and only get keyword and identifier casing.
/// Comments, strings and dollar-quoted bodies are verbatim; text between "-- @formatter:off" and "-- @formatter:on"
/// is left exactly as written. In dialects with procedural blocks (MySQL) statements end where the script splitter ends
/// them: BEGIN … END bodies stay whole, DELIMITER lines are kept and change the delimiter, \g and \G end statements.
/// </summary>
public static partial class SqlFormatter
{
    private const string Off = "@formatter:off";
    private const string On = "@formatter:on";

    private static readonly HashSet<string> DataVerbs = new(StringComparer.OrdinalIgnoreCase) { "select", "with", "insert", "update", "delete", "values", "merge", "table", "replace" };

    /// <summary>Words that start a clause on a new line (the first word of two-word clauses).</summary>
    private static readonly HashSet<string> ClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "from", "where", "group", "having", "order", "limit", "offset", "returning", "values", "set", "window", "union",
        "except", "intersect", "insert", "update", "delete", "with", "fetch",
    };

    /// <summary>
    /// Words the formatter cases as keywords besides the dialect's reserved words: clause words and common type names.
    /// Non-reserved keywords often used as names (name, type, value, key, year, …) keep the case the author gave them.
    /// </summary>
    private static readonly HashSet<string> CommonKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "by", "set", "values", "update", "insert", "delete", "begin", "commit", "rollback", "savepoint", "release", "conflict", "do", "nothing",
        "returns", "language", "replace", "function", "procedure", "trigger", "view", "index", "sequence", "schema", "database", "if", "exists",
        "add", "alter", "drop", "rename", "cascade", "restrict", "over", "partition", "rows", "range", "nulls", "first", "last", "filter",
        "within", "between", "ilike", "like", "similar", "outer", "join", "inner", "left", "right", "full", "cross", "natural", "lateral",
        "temp", "temporary", "unlogged", "materialized", "recursive", "explain", "analyze", "vacuum", "truncate", "copy", "grant", "revoke",
        "comment", "is", "isnull", "notnull", "returning", "show", "reset", "call", "work", "transaction", "isolation", "level", "read",
        "write", "only", "concurrently", "no", "action", "deferrable", "initially", "immediate", "deferred", "start", "increment",
        "int", "integer", "bigint", "smallint", "serial", "bigserial", "numeric", "decimal", "real", "double", "precision", "text", "varchar",
        "char", "character", "varying", "boolean", "bool", "date", "time", "timestamp", "timestamptz", "interval", "uuid", "json", "jsonb",
        "bytea", "zone", "with", "without",
    };

    /// <summary>MySQL words cased as keywords too (in other dialects some of them are common names).</summary>
    private static readonly HashSet<string> MySqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "end", "duplicate", "engine", "auto_increment", "charset", "definer", "elseif", "repeat", "until", "while", "loop", "leave",
        "iterate", "handler", "event", "each", "row", "before", "after", "schedule", "every", "starts", "ends", "signed", "unsigned",
        "zerofill", "algorithm", "invoker", "sql", "security", "deterministic", "modifies", "reads", "contains", "data", "returns",
        "status", "variables", "processlist", "tables", "columns", "databases", "full", "global", "session", "names", "warnings",
        "errors", "engines", "grants", "triggers", "events", "plugins", "describe", "use", "straight_join", "ignore", "high_priority",
        "low_priority", "delayed", "quick", "sql_calc_found_rows", "sql_no_cache", "regexp", "rlike", "xor", "div", "mod", "tinyint",
        "mediumint", "datetime", "year", "tinytext", "mediumtext", "longtext", "blob", "tinyblob", "mediumblob", "longblob", "enum",
        "binary", "varbinary", "float", "bit", "geometry", "point",
    };

    private static readonly HashSet<string> JoinWords = new(StringComparer.OrdinalIgnoreCase) { "join", "left", "right", "full", "inner", "outer", "cross", "natural" };

    /// <summary>Clauses whose commas separate list items (one per line).</summary>
    private static readonly HashSet<string> ListClauses = new(StringComparer.OrdinalIgnoreCase) { "select", "set", "group", "order", "returning", "values" };

    public static string Format(string sql, SqlDialect dialect, FormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        options ??= new FormatOptions();
        var output = new Writer(options);
        var statement = new List<Token>();
        var tokens = SqlLexer.Tokenize(sql, dialect);
        if (dialect.OptionalTerminators)
        {
            return FormatTSql(sql, tokens, output, options, dialect);
        }

        var blocks = new BlockTracker(dialect);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.LineComment && token.Text.Contains(Off, StringComparison.Ordinal))
            {
                FlushStatement(output, statement, options, dialect);
                blocks.Reset();
                var end = tokens.Skip(i + 1).FirstOrDefault(t => t.Kind == TokenKind.LineComment && t.Text.Contains(On, StringComparison.Ordinal));
                var verbatimEnd = end.Text is null ? sql.Length : end.End;
                output.Verbatim(sql[token.Start..verbatimEnd]);
                while (i + 1 < tokens.Count && tokens[i + 1].Start < verbatimEnd)
                {
                    i++;
                }

                continue;
            }

            if (dialect.ProceduralBlocks)
            {
                i = Procedural(sql, tokens, i, statement, blocks, output, options, dialect);
                continue;
            }

            statement.Add(token);
            if (token.IsSymbol(";") && Depth(statement) == 0)
            {
                FlushStatement(output, statement, options, dialect);
            }
        }

        FlushStatement(output, statement, options, dialect);
        return output.Result();
    }

    /// <summary>Delimiter and BEGIN … END tracking of a script with procedural blocks, as the script splitter does it.</summary>
    private sealed class BlockTracker(SqlDialect dialect)
    {
        private readonly List<Token> _significant = [];

        public string Delimiter { get; set; } = ";";

        public int Depth { get; private set; }

        public bool Empty => _significant.Count == 0;

        public void Add(Token token)
        {
            _significant.Add(token);
            Depth = ScriptSplitter.BlockDepth(_significant, Depth, dialect, Delimiter);
        }

        public void Reset()
        {
            _significant.Clear();
            Depth = 0;
        }
    }

    /// <summary>
    /// One token of a script in a dialect with procedural blocks: DELIMITER lines are kept and change the delimiter,
    /// statements end at the delimiter (or \g, \G) outside BEGIN … END. Returns the index of the last token used.
    /// </summary>
    private static int Procedural(string sql, IReadOnlyList<Token> tokens, int i, List<Token> statement, BlockTracker blocks, Writer output, FormatOptions options, SqlDialect dialect)
    {
        var token = tokens[i];
        if (blocks.Empty && token.Is("delimiter") && (i == 0 || tokens[i - 1].Kind == TokenKind.Whitespace && (i == 1 || tokens[i - 1].Text.Contains('\n', StringComparison.Ordinal))))
        {
            var lineEnd = sql.IndexOf('\n', token.Start) is var newline and >= 0 ? newline : sql.Length;
            var line = sql[token.Start..lineEnd].TrimEnd();
            FlushStatement(output, statement, options, dialect);
            if (line[9..].Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var word, ..])
            {
                blocks.Delimiter = word;
            }

            output.Directive(line);
            while (i + 1 < tokens.Count && tokens[i + 1].Start < lineEnd)
            {
                i++;
            }

            return i;
        }

        if (ScriptSplitter.DelimiterInWord(token, blocks.Delimiter) is var cut and > 0)
        {
            // "END$$": the word, then the delimiter.
            var word = token.Text[..cut];
            var part = new Token(dialect.Keywords.Contains(word) ? TokenKind.Keyword : TokenKind.Identifier, token.Start, cut, word);
            blocks.Add(part);
            statement.Add(part);
            if (blocks.Depth == 0)
            {
                FlushStatement(output, statement, options, dialect);
                output.Append(token.Text[cut..], space: false);
                blocks.Reset();
            }
            else
            {
                statement.Add(new Token(TokenKind.Identifier, token.Start + cut, token.Length - cut, token.Text[cut..]));
            }

            return i;
        }

        if (!token.IsTrivia)
        {
            blocks.Add(token);
        }

        var terminator = SqlLexer.IsClientTerminator(token);
        var delimiter = blocks.Delimiter;
        if (blocks.Depth == 0 && !token.IsTrivia && token.Kind is not (TokenKind.String or TokenKind.QuotedIdentifier)
            && (terminator || string.CompareOrdinal(sql, token.Start, delimiter, 0, delimiter.Length) == 0))
        {
            if (delimiter == ";" && token.IsSymbol(";"))
            {
                // The plain ";" ends statements just as in other dialects.
                statement.Add(token);
                FlushStatement(output, statement, options, dialect);
            }
            else
            {
                FlushStatement(output, statement, options, dialect);
                var end = terminator ? token.End : token.Start + delimiter.Length;
                output.Append(sql[token.Start..end], space: false);
                while (i + 1 < tokens.Count && tokens[i + 1].Start < end)
                {
                    i++;
                }
            }

            blocks.Reset();
            return i;
        }

        statement.Add(token);
        return i;
    }

    /// <summary>Removes comments (keeping MySQL's executable ones) and collapses whitespace to single spaces where needed.</summary>
    public static string Minify(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var result = new StringBuilder(sql.Length);
        Token previous = default;
        foreach (var token in SqlLexer.Tokenize(sql, dialect).Where(t => !t.IsTrivia || SqlLexer.IsExecutableMarker(t)))
        {
            if (result.Length > 0 && (Wordy(previous) || SqlLexer.IsExecutableOpener(previous)) && (Wordy(token) || SqlLexer.IsExecutableMarker(token)))
            {
                result.Append(' ');
            }

            result.Append(token.Text);
            previous = token;
        }

        return result.ToString();
    }

    private static bool Wordy(Token t) => t.Kind is TokenKind.Keyword or TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.Number or TokenKind.String or TokenKind.Parameter or TokenKind.Variable or TokenKind.Operator;

    private static int Depth(List<Token> tokens) => tokens.Count(t => t.IsSymbol("(")) - tokens.Count(t => t.IsSymbol(")"));

    private static void FlushStatement(Writer output, List<Token> tokens, FormatOptions options, SqlDialect dialect)
    {
        if (tokens.All(t => t.Kind == TokenKind.Whitespace))
        {
            tokens.Clear();
            return;
        }

        output.StartStatement();
        var first = tokens.FirstOrDefault(t => !t.IsTrivia && !t.IsSymbol("("));
        string Case(Token token, Token before) => Cased(token, options, dialect, before);
        if ((options.AlignInsertValues ? FormatterExtras.AlignedInsert(tokens, options, Case) : null) is { } aligned)
        {
            output.Verbatim(aligned);
        }
        else if (dialect.OptionalTerminators && TSqlRoutine(tokens, options, dialect) is { } routine)
        {
            output.Verbatim(routine);
        }
        else if (FormatterExtras.Procedural(tokens, options, dialect, Case) is { } procedural)
        {
            output.Verbatim(procedural);
        }
        else if (first.Text is not null && DataVerbs.Contains(first.Text))
        {
            var start = output.Length;
            LayOut(output, tokens, options, dialect);
            if (options.AlignAliases)
            {
                output.AlignAliases(start);
            }
        }
        else
        {
            // Keep the author's layout; only change the case of words.
            Token before = default;
            var cased = new StringBuilder();
            foreach (var token in tokens)
            {
                cased.Append(Cased(token, options, dialect, before));
                before = token.IsTrivia ? before : token;
            }

            output.Verbatim(cased.ToString().Trim());
        }

        tokens.Clear();
    }

    private static void LayOut(Writer output, List<Token> tokens, FormatOptions options, SqlDialect dialect)
    {
        var significant = tokens.Where(t => t.Kind != TokenKind.Whitespace).ToList();
        var depth = 0;
        var parens = new Stack<(bool Subquery, int Depth)>();
        var cases = new Stack<int>();
        string? clause = null;
        string? previousWord = null;
        string? lastKeyword = null;
        Token previous = default;
        var topParens = new Stack<bool>();
        var closedTop = false;
        for (var i = 0; i < significant.Count; i++)
        {
            var token = significant[i];
            var next = i + 1 < significant.Count ? significant[i + 1] : default;
            var afterTop = closedTop;
            closedTop = false;
            if (token.Kind == TokenKind.LineComment)
            {
                output.Append(token.Text, space: true);
                output.Break(clause is not null && ListClauses.Contains(clause) ? depth + 1 : output.LineIndent);
                previous = token;
                continue;
            }

            var word = token.Kind is TokenKind.Keyword ? token.Text.ToLowerInvariant() : null;
            var text = Cased(token, options, dialect, previous);
            if (token.IsSymbol("("))
            {
                var subquery = next.Is("select") || next.Is("with") || next.Is("values");
                parens.Push((subquery, depth));
                topParens.Push(previous.Is("top"));
                var spaced = previous.Kind == TokenKind.Keyword || previous.IsSymbol(",") || previous.Kind == TokenKind.Operator
                    || (lastKeyword == "into" && (previous.Kind == TokenKind.Identifier || previous.Kind == TokenKind.QuotedIdentifier));
                output.Append(text, space: spaced);
                if (subquery)
                {
                    depth++;
                    output.Break(depth);
                }

                previous = token;
                previousWord = null;
                continue;
            }

            if (token.IsSymbol(")"))
            {
                var (subquery, before) = parens.Count > 0 ? parens.Pop() : (false, depth);
                closedTop = topParens.Count > 0 && topParens.Pop();
                if (subquery)
                {
                    depth = before;
                    output.Break(depth);
                }

                output.Append(text, space: false);
                previous = token;
                continue;
            }

            if (token.IsSymbol(","))
            {
                var listClause = clause is not null && ListClauses.Contains(clause) && (parens.Count == 0 || parens.Peek().Subquery) && cases.Count == 0;
                if (options.OneItemPerLine && listClause)
                {
                    if (options.LeadingCommas)
                    {
                        output.Break(depth + 1);
                        output.Append(", ", space: false);
                        output.Glue();
                    }
                    else
                    {
                        output.Append(",", space: false);
                        output.Break(depth + 1);
                    }
                }
                else
                {
                    output.Append(",", space: false);
                }

                previous = token;
                continue;
            }

            var afterDot = previous.IsSymbol(".") || token.IsSymbol(".") || previous.Text == "::" || token.Text == "::";
            if (word is not null && !afterDot)
            {
                lastKeyword = word;
                if (word == "case")
                {
                    output.Append(text, space: true);
                    cases.Push(output.LineIndent);
                    previous = token;
                    previousWord = word;
                    continue;
                }

                if (cases.Count > 0 && word is "when" or "else")
                {
                    output.Break(cases.Peek() + 1);
                    output.Append(text, space: false);
                    previous = token;
                    previousWord = word;
                    continue;
                }

                if (cases.Count > 0 && word == "end")
                {
                    output.Break(cases.Pop());
                    output.Append(text, space: false);
                    previous = token;
                    previousWord = word;
                    continue;
                }

                var join = JoinWords.Contains(word) && !JoinWords.Contains(previousWord ?? string.Empty);
                var conflict = word == "on" && (next.Is("conflict") || next.Is("duplicate"));
                var secondOfPair = word is "by" or "all" or "into" or "conflict"
                    || (word == "from" && previousWord == "delete")
                    || (word is "update" or "set" or "select" && clause == "conflict")
                    || (word == "values" && (previousWord == "default" || clause == "conflict"));
                var clauseWord = ClauseWords.Contains(word) || (dialect.OptionalTerminators && word is "output" or "option");
                if ((clauseWord || join || conflict) && !secondOfPair && previous.Text is not null)
                {
                    clause = join ? "join" : conflict ? "conflict" : word;
                    output.Break(depth);
                    output.Append(text, space: false);
                    previous = token;
                    previousWord = word;
                    continue;
                }

                if (previous.Text is null)
                {
                    clause = word;
                }

                if (word == "on" && clause == "join")
                {
                    if (options.BreakBeforeOn)
                    {
                        output.Break(depth + 1);
                    }

                    output.Append(text, space: !options.BreakBeforeOn);
                    previous = token;
                    previousWord = word;
                    continue;
                }

                if (word == "as" && options.AliasStyle == AliasStyle.WithoutAs && InAliasList(clause, parens, cases)
                    && next.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
                {
                    previousWord = word;
                    continue; // the alias follows without AS
                }

                if (options.BreakBeforeLogicalOperators && word is "and" or "or" && previousWord != "between" && clause is "where" or "having" or "join")
                {
                    output.Break(depth + 1);
                    output.Append(text, space: false);
                    previous = token;
                    previousWord = word;
                    continue;
                }
            }

            var value = previous.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier or TokenKind.String
                || (previous.Kind == TokenKind.Number && previousWord != "top") || (previous.IsSymbol(")") && !afterTop);
            if (options.AliasStyle == AliasStyle.WithAs && token.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier && !afterDot && !next.IsSymbol(".")
                && value && InAliasList(clause, parens, cases))
            {
                output.Append(Cased(new Token(TokenKind.Keyword, 0, 2, "as"), options, dialect, previous), space: true);
            }

            output.Append(text, space: !(afterDot || previous.IsSymbol("(") || token.IsSymbol(";") || token.IsSymbol("[") || token.IsSymbol("]") || previous.IsSymbol("[")));
            if (word is not null)
            {
                previousWord = word;
            }

            previous = token;
        }
    }

    /// <summary>Where a name after a value is an alias: the select list, FROM and JOIN, outside brackets and CASE.</summary>
    private static bool InAliasList(string? clause, Stack<(bool Subquery, int Depth)> parens, Stack<int> cases) =>
        clause is "select" or "from" or "join" && (parens.Count == 0 || parens.Peek().Subquery) && cases.Count == 0;

    private static string Cased(Token token, FormatOptions options, SqlDialect dialect, Token previous)
    {
        if (options.Brackets == BracketStyle.Remove && dialect.OptionalTerminators && token.Kind == TokenKind.QuotedIdentifier && token.Text.Length > 2 && token.Text[0] == '['
            && token.Text[1..^1] is var name && PlainName().IsMatch(name) && !dialect.ReservedWords.Contains(name))
        {
            token = token with { Kind = TokenKind.Identifier, Text = name };
        }

        // "key" is a keyword in PRIMARY KEY / FOREIGN KEY and a name anywhere else.
        var keyword = token.Kind == TokenKind.Keyword
            && (dialect.ReservedWords.Contains(token.Text) || CommonKeywords.Contains(token.Text) || (token.Is("key") && (previous.Is("primary") || previous.Is("foreign")))
                || (dialect.ProceduralBlocks && MySqlKeywords.Contains(token.Text))
                || (dialect.OptionalTerminators && (dialect.DataTypes.Contains(token.Text) || TSqlKeywords.Contains(token.Text))));
        var wanted = keyword ? options.KeywordCase
            : token.Kind is TokenKind.Identifier or TokenKind.Keyword ? options.IdentifierCase
            : WordCase.AsIs;
        return wanted switch
        {
            WordCase.Upper => token.Text.ToUpperInvariant(),
            WordCase.Lower => token.Text.ToLowerInvariant(),
            _ => token.Text,
        };
    }

    /// <summary>Accumulates formatted text, tracking indentation.</summary>
    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial System.Text.RegularExpressions.Regex PlainName();

    /// <summary>A list item that ends in "AS alias", with or without its comma.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?<head>.*\S) (?<as>[Aa][Ss] [^\s'"",()]+,?)$")]
    private static partial System.Text.RegularExpressions.Regex AliasedItem();

    private sealed class Writer(FormatOptions options)
    {
        private readonly StringBuilder _text = new();
        private bool _glue;
        private bool _attached;
        private bool _join;
        private bool _inline;
        private string? _pending;

        /// <summary>Indentation level of the current line.</summary>
        public int LineIndent { get; private set; }

        public int Length => _text.Length;

        /// <summary>
        /// Lines up the AS of the aliased items of each list written since <paramref name="start"/>: runs of lines ending in
        /// "AS alias," and the last one in "AS alias".
        /// </summary>
        public void AlignAliases(int start)
        {
            var lines = _text.ToString(start, _text.Length - start).Split('\n');
            var run = new List<int>();
            for (var i = 0; i <= lines.Length; i++)
            {
                var item = i < lines.Length ? AliasedItem().Match(lines[i]) : null;
                if (item is { Success: true } && !item.Groups["head"].Value.Contains("--", StringComparison.Ordinal))
                {
                    run.Add(i);
                    if (lines[i].EndsWith(','))
                    {
                        continue;
                    }
                }

                if (run.Count > 1)
                {
                    var width = run.Max(l => AliasedItem().Match(lines[l]).Groups["head"].Length);
                    foreach (var l in run)
                    {
                        var match = AliasedItem().Match(lines[l]);
                        lines[l] = match.Groups["head"].Value.PadRight(width) + " " + match.Groups["as"].Value;
                    }
                }

                run.Clear();
            }

            _text.Length = start;
            _text.Append(string.Join('\n', lines));
        }

        /// <summary>Indentation levels of the statements (T-SQL blocks), under every line of a statement's layout.</summary>
        public int Indent { get; set; }

        /// <summary>The next statement follows on the same line ("ELSE IF").</summary>
        public void JoinNext() => _join = true;

        /// <summary>The next statement follows right below, without a blank line.</summary>
        public void Attach() => _attached = true;

        public void StartStatement()
        {
            LineIndent = 0;
            TrimTrailing();
            if (_join)
            {
                // Same line: Append puts its space, Verbatim one of its own.
                _join = false;
                _inline = true;
                _attached = false;
                return;
            }

            if (_text.Length > 0)
            {
                _text.Append(options.BlankLineBetweenStatements && !_attached ? "\n\n" : "\n");
            }

            _attached = false;
            _pending = Indent > 0 ? Spaces(Indent) : null;
        }

        /// <summary>A line after the statement just written (SQL Server's GO), followed by a blank line.</summary>
        public void Trailer(string line)
        {
            TrimTrailing();
            if (_text.Length > 0)
            {
                _text.Append('\n');
            }

            _text.Append(line);
            _attached = false;
            _pending = null;
        }

        private string Spaces(int depth) => options.UseTabs ? new string('\t', depth) : new string(' ', depth * options.IndentSize);

        /// <summary>The statement's indentation, before its first word.</summary>
        private void WritePending()
        {
            if (_pending is not null && Last == '\n')
            {
                _text.Append(_pending);
            }

            _pending = null;
        }

        /// <summary>A client directive line (DELIMITER //), kept as written right above the statement after it.</summary>
        public void Directive(string line)
        {
            StartStatement();
            _text.Append(line);
            _attached = true;
        }

        /// <summary>The last character written; a new line when nothing is written yet.</summary>
        private char Last => _text.Length > 0 ? _text[^1] : '\n';

        public void Append(string text, bool space)
        {
            WritePending();
            _inline = false;
            if (space && !_glue && Last is not ('\n' or ' ' or '\t'))
            {
                _text.Append(' ');
            }

            _glue = false;
            _text.Append(text);
        }

        /// <summary>The next word follows without an extra space (after a leading comma).</summary>
        public void Glue() => _glue = true;

        public void Verbatim(string text)
        {
            if (_inline)
            {
                _text.Append(' ');
                _inline = false;
            }
            else
            {
                StartLineIfNeeded();
                WritePending();
            }

            _text.Append(text);
        }

        public void Break(int depth)
        {
            TrimTrailing();
            if (Last != '\n')
            {
                _text.Append('\n');
            }

            _text.Append(Spaces(Indent + depth));
            LineIndent = depth;
            _pending = null;
        }

        private void StartLineIfNeeded()
        {
            if (Last != '\n')
            {
                TrimTrailing();
                _text.Append('\n');
            }
        }

        private void TrimTrailing()
        {
            while (_text.Length > 0 && _text[^1] is ' ' or '\t')
            {
                _text.Length--;
            }
        }

        public string Result()
        {
            TrimTrailing();
            return _text.Length == 0 ? string.Empty : _text.ToString().TrimEnd('\n') + "\n";
        }
    }
}
