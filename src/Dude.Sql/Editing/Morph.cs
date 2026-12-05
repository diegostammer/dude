namespace Dude.Sql.Editing;

/// <summary>How "Morph selection" rewrites a list: each item quoted, wrapped and joined.</summary>
public sealed record MorphOptions
{
    /// <summary>Put around each item: "'" (SQL strings), "\"" (identifiers) or empty.</summary>
    public string Quote { get; init; } = "'";

    public string Prefix { get; init; } = string.Empty;

    public string Suffix { get; init; } = string.Empty;

    /// <summary>Between items.</summary>
    public string Delimiter { get; init; } = ", ";

    /// <summary>One item per line (the delimiter ends each line but the last).</summary>
    public bool OnePerLine { get; init; }

    /// <summary>Wrap the whole list in parentheses, as for IN (…).</summary>
    public bool Parentheses { get; init; }
}

/// <summary>Morph selection: turns lines (or comma, tab or semicolon separated values) into a delimited, quoted list.</summary>
public static class Morph
{
    /// <summary>The items of a selection: its lines, or the values of a single line split at commas, tabs or semicolons.</summary>
    public static IReadOnlyList<string> Items(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 1 ? lines[0].Split([',', '\t', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : lines;
    }

    public static string Apply(string text, MorphOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var items = Items(text).Select(item =>
        {
            var escaped = options.Quote.Length == 0 ? item : item.Replace(options.Quote, options.Quote + options.Quote, StringComparison.Ordinal);
            return options.Prefix + options.Quote + escaped + options.Quote + options.Suffix;
        });
        var list = string.Join(options.OnePerLine ? options.Delimiter.TrimEnd() + "\n" : options.Delimiter, items);
        return options.Parentheses ? $"({list})" : list;
    }
}
