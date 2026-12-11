using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Dude.Sdk.Dialects;
using Dude.Sdk.Sessions;
using Dude.Sql.Lexing;

namespace Dude.Sql.Scripts;

/// <summary>Which parameter markers a statement may use.</summary>
public sealed record ParameterStyle
{
    public bool QuestionMark { get; init; } = true;

    /// <summary>$1, $2, …</summary>
    public bool Dollar { get; init; } = true;

    /// <summary>:name</summary>
    public bool Colon { get; init; } = true;

    /// <summary>@name (in SQL Server only the variables the text does not declare)</summary>
    public bool At { get; init; }

    /// <summary>Extra patterns (regular expressions); group 1, when present, is the parameter name.</summary>
    public IReadOnlyList<string> CustomPatterns { get; init; } = [];

    /// <summary>Also find markers inside string literals (e.g. '%:term%').</summary>
    public bool InsideStrings { get; init; }
}

/// <summary>A parameter marker found in a statement.</summary>
public sealed record ParameterMarker(string Name, int Start, int Length)
{
    /// <summary>Positional markers (? and $n) have names "1", "2", …</summary>
    public bool IsPositional { get; init; }

    public bool InString { get; init; }
}

/// <summary>Finds parameter markers and binds or inlines their values.</summary>
public static partial class Parameters
{
    public static IReadOnlyList<ParameterMarker> Find(string sql, SqlDialect dialect, ParameterStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        style ??= new ParameterStyle();
        var markers = new List<ParameterMarker>();
        var questionMarks = 0;
        var declared = dialect.LocalVariables && style.At ? DeclaredVariables(sql, dialect) : null;
        foreach (var token in SqlLexer.Tokenize(sql, dialect))
        {
            switch (token.Kind)
            {
                case TokenKind.ServerVariable when declared is not null && token.Text[1] != '@' && !declared.Contains(token.Text):
                    // SQL Server: a variable the batch does not declare is a parameter to ask for.
                    markers.Add(new ParameterMarker(token.Text[1..], token.Start, token.Length));
                    break;
                case TokenKind.Parameter when token.Text == "?" && style.QuestionMark:
                    markers.Add(new ParameterMarker((++questionMarks).ToString(System.Globalization.CultureInfo.InvariantCulture), token.Start, 1) { IsPositional = true });
                    break;
                case TokenKind.Parameter when token.Text[0] == '$' && style.Dollar:
                    markers.Add(new ParameterMarker(token.Text[1..], token.Start, token.Length) { IsPositional = true });
                    break;
                case TokenKind.Parameter when (token.Text[0] == ':' && style.Colon) || (token.Text[0] == '@' && style.At):
                    markers.Add(new ParameterMarker(token.Text[1..], token.Start, token.Length));
                    break;
                case TokenKind.String when style.InsideStrings:
                    foreach (Match match in InString().Matches(token.Text))
                    {
                        if ((match.Value[0] == ':' && style.Colon) || (match.Value[0] == '@' && style.At))
                        {
                            markers.Add(new ParameterMarker(match.Value[1..], token.Start + match.Index, match.Length) { InString = true });
                        }
                    }

                    break;
            }
        }

        foreach (var pattern in style.CustomPatterns)
        {
            foreach (Match match in Regex.Matches(sql, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                if (!markers.Any(m => m.Start < match.Index + match.Length && match.Index < m.Start + m.Length))
                {
                    markers.Add(new ParameterMarker(match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1].Value : match.Value, match.Index, match.Length));
                }
            }
        }

        return [.. markers.OrderBy(m => m.Start)];
    }

    /// <summary>
    /// The @variables a T-SQL text declares: DECLARE @a int, @b TABLE (…), and the parameters of the procedure, function
    /// or trigger it creates (the names before its AS). Names keep their @; comparison ignores case.
    /// </summary>
    public static IReadOnlySet<string> DeclaredVariables(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = SqlLexer.Significant(sql, dialect);
        var routine = tokens.Count > 2 && (tokens[0].Is("create") || tokens[0].Is("alter"))
            && tokens.Take(4).Any(t => t.Is("procedure") || t.Is("proc") || t.Is("function"));
        var depth = 0;
        var declaring = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            depth += token.IsSymbol("(") ? 1 : token.IsSymbol(")") ? -1 : 0;
            if (routine && token.Is("as") && depth == 0 && !tokens[i - 1].Is("execute") && !tokens[i - 1].Is("exec"))
            {
                routine = false; // the body starts: its variables need DECLARE
            }

            if (token.Is("declare"))
            {
                declaring = true;
                continue;
            }

            // DECLARE @a int = 1, @b int: a name right after DECLARE or after a comma at the DECLARE's level.
            var listed = declaring && depth == 0 && (tokens[i - 1].Is("declare") || tokens[i - 1].IsSymbol(","));
            if (token.Kind == TokenKind.ServerVariable && (listed || (routine && depth <= 1 && (tokens[i - 1].IsSymbol(",") || tokens[i - 1].IsSymbol("(") || tokens[i - 1].Is("returns") || IsRoutineName(tokens, i - 1)))))
            {
                names.Add(token.Text);
            }
            else if (declaring && depth == 0 && !token.IsSymbol(",") && TSqlStatementStart(token))
            {
                declaring = false;
            }
        }

        return names;
    }

    /// <summary>The token is the (last part of the) name of the routine being created: the parameters follow it.</summary>
    private static bool IsRoutineName(IReadOnlyList<Token> tokens, int index) =>
        index >= 2 && tokens[index].Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier && (tokens[index - 1].Is("procedure") || tokens[index - 1].Is("proc") || tokens[index - 1].Is("function") || tokens[index - 1].IsSymbol("."));

    /// <summary>Words that end a DECLARE list (the next statement starts).</summary>
    private static bool TSqlStatementStart(Token token) => token.IsSymbol(";") || (token.Kind == TokenKind.Keyword && DeclareEnders.Contains(token.Text));

    private static readonly HashSet<string> DeclareEnders = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "set", "insert", "update", "delete", "if", "while", "begin", "exec", "execute", "print", "return", "open", "fetch", "with", "merge",
    };

    /// <summary>Distinct parameter names in order of first use (what a "parameters" prompt asks for).</summary>
    public static IReadOnlyList<string> Names(IReadOnlyList<ParameterMarker> markers)
    {
        ArgumentNullException.ThrowIfNull(markers);
        return [.. markers.Select(m => m.Name).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Replaces markers with the driver's positional placeholders (<paramref name="placeholder"/>(1), (2), …) and
    /// returns the bind values. List values (arrays, lists) become one placeholder per element: "(…, …)".
    /// Markers inside strings are inlined as text, since a placeholder cannot sit inside a literal.
    /// </summary>
    public static (string Sql, IReadOnlyList<QueryParameter> Values) Bind(string sql, IReadOnlyList<ParameterMarker> markers, IReadOnlyDictionary<string, object?> values, Func<int, string> placeholder)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(markers);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(placeholder);
        var bound = new List<QueryParameter>();
        var text = Rewrite(sql, markers, marker =>
        {
            var value = Value(values, marker);
            if (marker.InString)
            {
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Replace("'", "''", StringComparison.Ordinal) ?? string.Empty;
            }

            if (Elements(value) is { } list)
            {
                var parts = list.Select(element =>
                {
                    bound.Add(new QueryParameter(null, element));
                    return placeholder(bound.Count);
                });
                return "(" + string.Join(", ", parts) + ")";
            }

            bound.Add(new QueryParameter(null, value));
            return placeholder(bound.Count);
        });
        return (text, bound);
    }

    /// <summary>Replaces markers with SQL literals (for previews, history and engines without binding).</summary>
    public static string Inline(string sql, IReadOnlyList<ParameterMarker> markers, IReadOnlyDictionary<string, object?> values, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(values);
        return Rewrite(sql, markers, marker =>
        {
            var value = Value(values, marker);
            if (marker.InString)
            {
                return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Replace("'", "''", StringComparison.Ordinal) ?? string.Empty;
            }

            return Elements(value) is { } list ? "(" + string.Join(", ", list.Select(dialect.Literal)) + ")" : dialect.Literal(value);
        });
    }

    private static object? Value(IReadOnlyDictionary<string, object?> values, ParameterMarker marker) =>
        values.TryGetValue(marker.Name, out var value) ? value : throw new KeyNotFoundException($"No value was given for parameter {marker.Name}.");

    private static List<object?>? Elements(object? value) => value is IEnumerable sequence and not string and not byte[]? [.. sequence.Cast<object?>()] : null;

    private static string Rewrite(string sql, IReadOnlyList<ParameterMarker> markers, Func<ParameterMarker, string> replacement)
    {
        var builder = new StringBuilder(sql.Length);
        var position = 0;
        foreach (var marker in markers.OrderBy(m => m.Start))
        {
            builder.Append(sql, position, marker.Start - position).Append(replacement(marker));
            position = marker.Start + marker.Length;
        }

        return builder.Append(sql, position, sql.Length - position).ToString();
    }

    [GeneratedRegex(@"[:@][A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex InString();
}

/// <summary>Script variables: defined with <c>@set name = value</c> (or the variables panel), used as <c>${name}</c>.</summary>
public sealed partial class ScriptVariables
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> All => _values;

    public event EventHandler? Changed;

    public string? this[string name]
    {
        get => _values.GetValueOrDefault(name);
        set
        {
            if (value is null)
            {
                _values.Remove(name);
            }
            else
            {
                _values[name] = value;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Applies "name = value" (the arguments of @set); quotes around the value are removed.</summary>
    public void Set(string arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var equals = arguments.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            throw new FormatException($"Expected \"@set name = value\", got \"@set {arguments}\".");
        }

        var value = arguments[(equals + 1)..].Trim();
        if (value.Length >= 2 && value[0] == value[^1] && value[0] is '\'' or '"')
        {
            value = value[1..^1];
        }

        this[arguments[..equals].Trim()] = value;
    }

    /// <summary>
    /// Replaces ${name} with variable values in code and inside string literals (not in comments); unknown names stay.
    /// In dialects with sqlcmd commands $(name) is a variable too (set with :setvar), which falls back to the environment
    /// variable of that name, as in sqlcmd.
    /// </summary>
    public string Expand(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        if (!sql.Contains("${", StringComparison.Ordinal) && !(dialect.SqlCmdCommands && sql.Contains("$(", StringComparison.Ordinal)))
        {
            return sql;
        }

        var builder = new StringBuilder(sql.Length);
        foreach (var token in SqlLexer.Tokenize(sql, dialect))
        {
            builder.Append(token.Kind switch
            {
                TokenKind.Variable => Value(token.Text[2..^1], token.Text[1] == '(') ?? token.Text,
                TokenKind.String => (dialect.SqlCmdCommands ? SqlCmdVariableInText() : VariableInText()).Replace(token.Text, m => Value(m.Value[2..^1], m.Value[1] == '(') ?? m.Value),
                _ => token.Text,
            });
        }

        return builder.ToString();
    }

    /// <summary>A variable's value; for a sqlcmd $(name), the environment's when the script has none; null when unknown.</summary>
    private string? Value(string name, bool sqlCmd) =>
        _values.TryGetValue(name, out var value) ? value : sqlCmd ? Environment.GetEnvironmentVariable(name) : null;

    [GeneratedRegex(@"\$\{[^}]+\}")]
    private static partial Regex VariableInText();

    [GeneratedRegex(@"\$\{[^}]+\}|\$\([^)]+\)")]
    private static partial Regex SqlCmdVariableInText();
}
