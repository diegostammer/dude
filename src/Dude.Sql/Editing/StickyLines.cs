namespace Dude.Sql.Editing;

/// <summary>
/// Sticky lines: the header lines of the constructs that enclose a line (its statement's first line, then each less
/// indented line above it that opens a block), so they can stay pinned at the top of the editor while scrolling.
/// </summary>
public static class StickyLines
{
    /// <summary>
    /// 0-based indexes of the headers of <paramref name="line"/> (outermost first, at most <paramref name="max"/>),
    /// looking no further up than <paramref name="statementStart"/>; none when the line is the statement's first.
    /// </summary>
    public static IReadOnlyList<int> Headers(IReadOnlyList<string> lines, int line, int statementStart, int max = 3)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (line <= statementStart || line >= lines.Count)
        {
            return [];
        }

        static int Indent(string text) => text.Length - text.TrimStart().Length;

        // The indentation that counts is the first non-blank line from here down.
        var below = line;
        while (below < lines.Count - 1 && lines[below].Trim().Length == 0)
        {
            below++;
        }

        var indent = Indent(lines[below]);
        var headers = new List<int>();
        for (var l = line - 1; l > statementStart; l--)
        {
            if (lines[l].Trim().Length > 0 && Indent(lines[l]) < indent)
            {
                headers.Add(l);
                indent = Indent(lines[l]);
            }
        }

        headers.Add(statementStart);
        headers.Reverse();
        return headers.Count > max ? headers[^max..] : headers;
    }
}
