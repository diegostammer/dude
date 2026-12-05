using System.Text.RegularExpressions;

namespace Dude.Sql.Editing;

/// <summary>Where in a statement a server error points: from the server's character position, or from MySQL's "near '…' at line n".</summary>
public static partial class ErrorPositions
{
    /// <summary>
    /// The offending text of <paramref name="statement"/> as (start, length) within it: the word at the 1-based
    /// <paramref name="position"/> (PostgreSQL), the text MySQL quotes after "near" on its line, or else the statement's first line.
    /// </summary>
    public static (int Start, int Length) Locate(string statement, string message, int? position)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(message);
        if (statement.Length == 0)
        {
            return (0, 0);
        }

        if (position is { } at && at >= 1 && at <= statement.Length)
        {
            return Word(statement, at - 1);
        }

        var near = Near().Match(message);
        if (near.Success)
        {
            var lineStart = LineStart(statement, int.Parse(near.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
            var quoted = near.Groups[1].Value;
            if (quoted.Length == 0)
            {
                // Nothing left to read: the statement ended too early.
                var end = statement.TrimEnd().Length;
                return Word(statement, Math.Max(0, end - 1), backwards: true);
            }

            var probe = quoted.Split('\n')[0];
            probe = probe[..Math.Min(probe.Length, 40)];
            var found = statement.IndexOf(probe, lineStart, StringComparison.Ordinal);
            if (found < 0)
            {
                found = statement.IndexOf(probe, StringComparison.Ordinal);
            }

            if (found >= 0)
            {
                return Word(statement, found);
            }
        }

        var firstLine = statement.IndexOf('\n', StringComparison.Ordinal);
        return (0, firstLine < 0 ? statement.Length : firstLine);
    }

    /// <summary>The word (or single symbol) at <paramref name="index"/>; backwards: the one ending there.</summary>
    private static (int Start, int Length) Word(string text, int index, bool backwards = false)
    {
        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '@' or '`' or '"' or '\'' or '.';
        if (!IsWord(text[index]))
        {
            return (index, 1);
        }

        var start = index;
        var end = index;
        if (backwards)
        {
            while (start > 0 && IsWord(text[start - 1]))
            {
                start--;
            }
        }

        while (end < text.Length && IsWord(text[end]))
        {
            end++;
        }

        return (start, end - start);
    }

    /// <summary>The offset where 1-based line <paramref name="line"/> starts (the text's end when it has fewer lines).</summary>
    private static int LineStart(string text, int line)
    {
        var offset = 0;
        for (var n = 1; n < line && offset >= 0; n++)
        {
            offset = text.IndexOf('\n', offset);
            offset = offset < 0 ? -1 : offset + 1;
        }

        return offset < 0 ? text.Length : offset;
    }

    [GeneratedRegex(@"near '(.*)' at line (\d+)\s*$", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Near();
}
