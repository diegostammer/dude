using System.Text.RegularExpressions;

namespace Dude.Tools.Debugging;

/// <summary>A routine call found in a statement: SELECT f(…), SELECT * FROM f(…) or CALL p(…), with its literal arguments.</summary>
public sealed partial record RoutineCall(string? Schema, string Name, IReadOnlyList<string?> Arguments)
{
    [GeneratedRegex(@"^\s*(?:CALL|SELECT\s+(?:\*\s+FROM\s+)?)\s*((?:""[^""]+""|[\w$]+)(?:\.(?:""[^""]+""|[\w$]+))?)\s*\((.*)\)\s*(?:AS\s+\w+\s*)?;?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Call();

    [GeneratedRegex(@"::[\w\s\[\]().,""]+$")]
    private static partial Regex Cast();

    /// <summary>The call in <paramref name="sql"/>, or null when the statement is not a single routine call.</summary>
    public static RoutineCall? Parse(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var match = Call().Match(sql);
        if (!match.Success)
        {
            return null;
        }

        var names = SplitTopLevel(match.Groups[1].Value, '.').Select(Unquote).ToList();
        var arguments = SplitTopLevel(match.Groups[2].Value, ',').Where(a => a.Trim().Length > 0).Select(Value).ToList();
        return new RoutineCall(names.Count == 2 ? names[0] : null, names[^1], arguments);
    }

    /// <summary>The value of a literal argument: quotes and a trailing cast removed; NULL is null.</summary>
    private static string? Value(string argument)
    {
        var text = Cast().Replace(argument.Trim(), string.Empty).Trim();
        if (text.Equals("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return text.Length >= 2 && text[0] == '\'' && text[^1] == '\'' ? text[1..^1].Replace("''", "'", StringComparison.Ordinal) : text;
    }

    private static string Unquote(string name) => name.Length >= 2 && name[0] == '"' && name[^1] == '"' ? name[1..^1] : name.ToLowerInvariant();

    /// <summary>Splits at <paramref name="separator"/> outside quotes and parentheses.</summary>
    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }
}
