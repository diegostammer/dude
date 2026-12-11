using System.Text;

namespace Dude.Sql.Editing;

/// <summary>
/// Edits of whole lines: commenting out and back in (one level at a time), indenting and outdenting, and turning
/// leading spaces into tabs and tabs into spaces.
/// </summary>
public static class LineEditing
{
    /// <summary>Comments out every non-blank line with <c>-- </c> at the smallest indentation (lines already commented get another level).</summary>
    public static string CommentLines(string lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var rows = lines.Split('\n');
        var filled = rows.Where(r => r.Trim().Length > 0).ToList();
        if (filled.Count == 0)
        {
            return lines;
        }

        var indent = filled.Min(r => r.Length - r.TrimStart().Length);
        return string.Join('\n', rows.Select(r => r.Trim().Length == 0 ? r : r[..indent] + "-- " + r[indent..]));
    }

    /// <summary>Removes one <c>--</c> (and the space after it) from each line that starts with one; other lines stay.</summary>
    public static string UncommentLines(string lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join('\n', lines.Split('\n').Select(r =>
        {
            var at = r.Length - r.TrimStart().Length;
            if (!r.AsSpan(at).StartsWith("--", StringComparison.Ordinal))
            {
                return r;
            }

            var after = at + 2 < r.Length && r[at + 2] == ' ' ? at + 3 : at + 2;
            return r[..at] + r[after..];
        }));
    }

    /// <summary>Indents every non-blank line by one unit (<paramref name="unit"/>: a tab or spaces).</summary>
    public static string Indent(string lines, string unit)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join('\n', lines.Split('\n').Select(r => r.Trim().Length == 0 ? r : unit + r));
    }

    /// <summary>Removes one level of indentation (a tab, or up to <paramref name="tabSize"/> spaces) from each line.</summary>
    public static string Outdent(string lines, int tabSize)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join('\n', lines.Split('\n').Select(r =>
        {
            if (r.StartsWith('\t'))
            {
                return r[1..];
            }

            var spaces = 0;
            while (spaces < tabSize && spaces < r.Length && r[spaces] == ' ')
            {
                spaces++;
            }

            return r[spaces..];
        }));
    }

    /// <summary>The leading white space of each line as tabs (and the spaces left over), counting a tab as <paramref name="tabSize"/> columns.</summary>
    public static string Tabify(string lines, int tabSize)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return string.Join('\n', lines.Split('\n').Select(r =>
        {
            var width = Width(r, tabSize, out var length);
            return new string('\t', width / tabSize) + new string(' ', width % tabSize) + r[length..];
        }));
    }

    /// <summary>Every tab of the lines as the spaces up to the next tab stop.</summary>
    public static string Untabify(string lines, int tabSize)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder();
        var column = 0;
        foreach (var c in lines)
        {
            if (c == '\t')
            {
                var spaces = tabSize - (column % tabSize);
                text.Append(' ', spaces);
                column += spaces;
                continue;
            }

            text.Append(c);
            column = c == '\n' ? 0 : column + 1;
        }

        return text.ToString();
    }

    /// <summary>The columns of a line's leading white space, and how many characters it takes.</summary>
    private static int Width(string line, int tabSize, out int length)
    {
        var width = 0;
        length = 0;
        while (length < line.Length && line[length] is ' ' or '\t')
        {
            width = line[length] == '\t' ? (width / tabSize + 1) * tabSize : width + 1;
            length++;
        }

        return width;
    }
}
