using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Formatting;

public enum WordCase
{
    AsIs,
    Upper,
    Lower,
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
}

/// <summary>
/// Formats SQL from its tokens. Data statements (SELECT, WITH, INSERT, UPDATE, DELETE, VALUES, MERGE) get the full
/// layout: one clause per line, list items and AND/OR on their own lines, indented subqueries and CASE blocks. Other
/// statements (DDL, transaction control, …) keep their line structure and only get keyword and identifier casing.
/// Comments, strings and dollar-quoted bodies are verbatim; text between "-- @formatter:off" and "-- @formatter:on"
/// is left exactly as written.
/// </summary>
public static class SqlFormatter
{
    private const string Off = "@formatter:off";
    private const string On = "@formatter:on";

    private static readonly HashSet<string> DataVerbs = new(StringComparer.OrdinalIgnoreCase) { "select", "with", "insert", "update", "delete", "values", "merge", "table" };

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
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == TokenKind.LineComment && token.Text.Contains(Off, StringComparison.Ordinal))
            {
                FlushStatement(output, statement, options, dialect);
                var end = tokens.Skip(i + 1).FirstOrDefault(t => t.Kind == TokenKind.LineComment && t.Text.Contains(On, StringComparison.Ordinal));
                var verbatimEnd = end.Text is null ? sql.Length : end.End;
                output.Verbatim(sql[token.Start..verbatimEnd]);
                while (i + 1 < tokens.Count && tokens[i + 1].Start < verbatimEnd)
                {
                    i++;
                }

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

    /// <summary>Removes comments and collapses whitespace to single spaces where needed.</summary>
    public static string Minify(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var result = new StringBuilder(sql.Length);
        Token previous = default;
        foreach (var token in SqlLexer.Tokenize(sql, dialect).Where(t => !t.IsTrivia))
        {
            if (result.Length > 0 && Wordy(previous) && Wordy(token))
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
        else if (FormatterExtras.Procedural(tokens, options, dialect, Case) is { } procedural)
        {
            output.Verbatim(procedural);
        }
        else if (first.Text is not null && DataVerbs.Contains(first.Text))
        {
            LayOut(output, tokens, options, dialect);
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
        for (var i = 0; i < significant.Count; i++)
        {
            var token = significant[i];
            var next = i + 1 < significant.Count ? significant[i + 1] : default;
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
                var conflict = word == "on" && next.Is("conflict");
                var secondOfPair = word is "by" or "all" or "into" or "conflict"
                    || (word == "from" && previousWord == "delete")
                    || (word is "update" or "set" or "select" && clause == "conflict")
                    || (word == "values" && previousWord == "default");
                if ((ClauseWords.Contains(word) || join || conflict) && !secondOfPair && previous.Text is not null)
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
                    output.Break(depth + 1);
                    output.Append(text, space: false);
                    previous = token;
                    previousWord = word;
                    continue;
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

            output.Append(text, space: !(afterDot || previous.IsSymbol("(") || token.IsSymbol(";") || token.IsSymbol("[") || token.IsSymbol("]") || previous.IsSymbol("[")));
            if (word is not null)
            {
                previousWord = word;
            }

            previous = token;
        }
    }

    private static string Cased(Token token, FormatOptions options, SqlDialect dialect, Token previous)
    {
        // "key" is a keyword in PRIMARY KEY / FOREIGN KEY and a name anywhere else.
        var keyword = token.Kind == TokenKind.Keyword
            && (dialect.ReservedWords.Contains(token.Text) || CommonKeywords.Contains(token.Text) || (token.Is("key") && (previous.Is("primary") || previous.Is("foreign"))));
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
    private sealed class Writer(FormatOptions options)
    {
        private readonly StringBuilder _text = new();
        private bool _glue;

        /// <summary>Indentation level of the current line.</summary>
        public int LineIndent { get; private set; }

        public void StartStatement()
        {
            LineIndent = 0;
            TrimTrailing();
            if (_text.Length > 0)
            {
                _text.Append(options.BlankLineBetweenStatements ? "\n\n" : "\n");
            }
        }

        /// <summary>The last character written; a new line when nothing is written yet.</summary>
        private char Last => _text.Length > 0 ? _text[^1] : '\n';

        public void Append(string text, bool space)
        {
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
            StartLineIfNeeded();
            _text.Append(text);
        }

        public void Break(int depth)
        {
            TrimTrailing();
            if (Last != '\n')
            {
                _text.Append('\n');
            }

            _text.Append(options.UseTabs ? new string('\t', depth) : new string(' ', depth * options.IndentSize));
            LineIndent = depth;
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
