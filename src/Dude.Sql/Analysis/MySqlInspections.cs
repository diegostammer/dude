using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Dude.Sql.Scripts;

namespace Dude.Sql.Analysis;

/// <summary>MySQL's own inspections: LOAD statement paths, syntax older servers reject, and spaces before function parentheses.</summary>
public static partial class SqlInspections
{
    /// <summary>A LOAD file path with single backslashes: MySQL reads them as escapes (C:\temp becomes C:&lt;tab&gt;emp).</summary>
    public const string LoadBackslash = "load-backslash";

    /// <summary>A relative LOAD path without LOCAL: the server looks for it in its own data directory.</summary>
    public const string LoadRelative = "load-relative";

    /// <summary>Syntax that MySQL accepts only from 8.0 on, on an older MySQL server.</summary>
    public const string MySql8Syntax = "mysql8-syntax";

    /// <summary>A space between a built-in function's name and its parenthesis: without IGNORE_SPACE MySQL reads the name as an identifier.</summary>
    public const string FunctionSpace = "function-space";

    /// <summary>
    /// The built-in functions whose name must touch the parenthesis unless sql_mode has IGNORE_SPACE (MySQL reference manual,
    /// "Function Name Parsing and Resolution").
    /// </summary>
    private static readonly HashSet<string> SpaceSensitive = new(
        ("adddate bit_and bit_or bit_xor cast count curdate curtime date_add date_sub extract group_concat max mid min now position " +
        "session_user std stddev stddev_pop stddev_samp subdate substr substring sum sysdate system_user trim variance var_pop var_samp")
            .Split(' '),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Words before a name that make it a table, not a function call (INSERT INTO sum (a) …).</summary>
    private static readonly HashSet<string> TableIntroducers = new(["into", "table", "from", "join", "update", "references", "exists", "procedure", "function"], StringComparer.OrdinalIgnoreCase);

    private static void InspectMySql(ScriptStatement statement, IReadOnlyList<Token> tokens, SqlDialect dialect, List<SqlInspection> found)
    {
        InspectLoadPath(statement, tokens, dialect, found);
        if (dialect.ServerVersion is { } version && version.Major < 8 && !string.Equals(dialect.Product, "MariaDB", StringComparison.OrdinalIgnoreCase))
        {
            InspectMySql8Syntax(statement, tokens, found);
        }

        if (!dialect.Modes.Contains("IGNORE_SPACE") && !dialect.Modes.Contains("ANSI"))
        {
            InspectFunctionSpacing(statement, tokens, found);
        }
    }

    private static void InspectLoadPath(ScriptStatement statement, IReadOnlyList<Token> tokens, SqlDialect dialect, List<SqlInspection> found)
    {
        if (tokens.Count < 4 || !tokens[0].Is("load") || !(tokens[1].Is("data") || tokens[1].Is("xml")))
        {
            return;
        }

        var infile = -1;
        for (var i = 2; i < tokens.Count - 1 && infile < 0; i++)
        {
            infile = tokens[i].Is("infile") && tokens[i + 1].Kind == TokenKind.String ? i : -1;
        }

        if (infile < 0)
        {
            return;
        }

        var literal = tokens[infile + 1];
        var open = literal.Text.IndexOfAny(['\'', '"']) + 1; // after a prefix such as N or _utf8mb4
        var path = literal.Text[open..^1];
        var start = statement.Start + literal.Start;
        if (dialect.BackslashEscapes && path.Replace("\\\\", string.Empty, StringComparison.Ordinal).Contains('\\', StringComparison.Ordinal))
        {
            var fixedPath = path.Replace("\\\\", "/", StringComparison.Ordinal).Replace('\\', '/');
            found.Add(new SqlInspection(LoadBackslash, start, literal.Length, literal.Text, literal.Text[..open] + fixedPath + literal.Text[^1]));
        }

        var local = tokens.Take(infile).Any(t => t.Is("local"));
        var absolute = path.StartsWith('/') || path.StartsWith('\\') || (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':');
        if (!local && !absolute)
        {
            found.Add(new SqlInspection(LoadRelative, start, literal.Length, literal.Text, null));
        }
    }

    private static void InspectMySql8Syntax(ScriptStatement statement, IReadOnlyList<Token> tokens, List<SqlInspection> found)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var next = i + 1 < tokens.Count ? tokens[i + 1] : default;
            var previous = i > 0 ? tokens[i - 1] : default;
            var feature = token switch
            {
                _ when i == 0 && token.Is("with") => "WITH",
                _ when token.Is("over") && (next.IsSymbol("(") || next.Kind == TokenKind.Identifier) => "OVER",
                _ when token.Is("lateral") || token.Is("intersect") || token.Is("except") || token.Is("nowait") => token.Text.ToUpperInvariant(),
                _ when token.Is("skip") && next.Is("locked") => "SKIP LOCKED",
                _ when token.Is("json_table") && next.IsSymbol("(") => "JSON_TABLE",
                _ when token.Is("role") && (previous.Is("create") || previous.Is("drop")) => previous.Text.ToUpperInvariant() + " ROLE",
                _ when (token.Is("persist") || token.Is("persist_only")) && previous.Is("set") => "SET " + token.Text.ToUpperInvariant(),
                _ => null,
            };
            if (feature is not null)
            {
                found.Add(new SqlInspection(MySql8Syntax, statement.Start + token.Start, token.Length, feature, null));
            }
        }
    }

    private static void InspectFunctionSpacing(ScriptStatement statement, IReadOnlyList<Token> tokens, List<SqlInspection> found)
    {
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var token = tokens[i];
            var gap = statement.Text[token.End..tokens[i + 1].Start];
            if (token.Kind is TokenKind.Keyword or TokenKind.Identifier && SpaceSensitive.Contains(token.Text) && tokens[i + 1].IsSymbol("(")
                && gap.Length > 0 && string.IsNullOrWhiteSpace(gap) && (i == 0 || !(TableIntroducers.Contains(tokens[i - 1].Text) || tokens[i - 1].IsSymbol("."))))
            {
                found.Add(new SqlInspection(FunctionSpace, statement.Start + token.End, gap.Length, token.Text, string.Empty));
            }
        }
    }
}
