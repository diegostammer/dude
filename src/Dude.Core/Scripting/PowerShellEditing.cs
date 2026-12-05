namespace Dude.Core.Scripting;

/// <summary>A part of a script that can be folded away: from <see cref="Start"/> to <see cref="End"/>, shown as <see cref="Label"/>.</summary>
public sealed record PsFold(int Start, int End, string Label);

/// <summary>A change to a text: <see cref="Length"/> characters at <see cref="Offset"/> become <see cref="Text"/>.</summary>
public readonly record struct TextEdit(int Offset, int Length, string Text);

/// <summary>Editing help for PowerShell scripts: folding, bracket matching and line comments.</summary>
public static class PowerShellEditing
{
    /// <summary>
    /// What folds in a script: script blocks ({ … }), block comments, here-strings and #region … #endregion — each
    /// only when it spans more than one line. Ordered by where they start.
    /// </summary>
    public static IReadOnlyList<PsFold> Folds(string text, IReadOnlyList<PsToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        var folds = new List<PsFold>();
        var blocks = new Stack<int>();
        var regions = new Stack<(int Start, string Label)>();
        foreach (var token in tokens)
        {
            var first = text[token.Start];
            var value = text.Substring(token.Start, token.Length);
            if (token.Kind == PsTokenKind.Bracket && first == '{')
            {
                blocks.Push(token.Start);
            }
            else if (token.Kind == PsTokenKind.Bracket && first == '}' && blocks.TryPop(out var open))
            {
                Add(open, token.End, "{…}");
            }
            else if (token.Kind == PsTokenKind.Comment && first == '<')
            {
                Add(token.Start, token.End, "<#…#>");
            }
            else if (token.Kind == PsTokenKind.Comment && value.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) && regions.TryPop(out var region))
            {
                Add(region.Start, token.End, region.Label);
            }
            else if (token.Kind == PsTokenKind.Comment && value.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
            {
                var name = value["#region".Length..].Trim();
                regions.Push((token.Start, name.Length > 0 ? name : "#region"));
            }
            else if (token.Kind == PsTokenKind.String && first == '@')
            {
                Add(token.Start, token.End, value[..2] + "…");
            }
        }

        return [.. folds.OrderBy(f => f.Start)];

        void Add(int start, int end, string label)
        {
            if (text.AsSpan(start, end - start).Contains('\n'))
            {
                folds.Add(new PsFold(start, end, label));
            }
        }
    }

    /// <summary>
    /// The bracket at the caret (or just before it) and the one that matches it, as (opening, closing) offsets; null
    /// when the caret is not at a bracket or the bracket has no partner. Brackets in strings and comments do not count.
    /// </summary>
    public static (int Open, int Close)? MatchingBracket(string text, IReadOnlyList<PsToken> tokens, int caret)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(tokens);
        var brackets = tokens.Where(t => t.Kind == PsTokenKind.Bracket).ToList();
        var index = brackets.FindIndex(t => t.Start == caret);
        if (index < 0)
        {
            index = brackets.FindIndex(t => t.Start == caret - 1);
        }

        if (index < 0)
        {
            return null;
        }

        var bracket = text[brackets[index].Start];
        var opening = "({[".Contains(bracket, StringComparison.Ordinal);
        var partner = opening ? ")}]"["({[".IndexOf(bracket, StringComparison.Ordinal)] : "({["[")}]".IndexOf(bracket, StringComparison.Ordinal)];
        var step = opening ? 1 : -1;
        var depth = 0;
        for (var i = index; i >= 0 && i < brackets.Count; i += step)
        {
            var c = text[brackets[i].Start];
            depth += c == bracket ? 1 : c == partner ? -1 : 0;
            if (depth == 0)
            {
                return opening ? (brackets[index].Start, brackets[i].Start) : (brackets[i].Start, brackets[index].Start);
            }
        }

        return null;
    }

    /// <summary>
    /// Comments or uncomments the lines of the selection with "#": when every line with text is a comment, the "#"
    /// (and one space after it) goes; otherwise "# " is put before each line with text, at the smallest indentation.
    /// A selection that ends at the start of a line leaves that line alone.
    /// </summary>
    public static TextEdit ToggleComment(string text, int selectionStart, int selectionEnd)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        if (end > start && text[end - 1] == '\n')
        {
            end--;
        }

        var first = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;

        var last = text.IndexOf('\n', end);
        last = last < 0 ? text.Length : last;
        var lines = text[first..last].Split('\n');
        var content = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        string[] changed;
        if (content.Count > 0 && content.All(l => l.TrimStart().StartsWith('#')))
        {
            changed = [.. lines.Select(Uncomment)];
        }
        else
        {
            var indent = content.Count == 0 ? 0 : content.Min(l => l.Length - l.TrimStart().Length);
            changed = [.. lines.Select(l => content.Count > 0 && string.IsNullOrWhiteSpace(l) ? l : l.Insert(Math.Min(indent, l.Length), "# "))];
        }

        return new TextEdit(first, last - first, string.Join('\n', changed));

        static string Uncomment(string line)
        {
            var at = line.Length - line.TrimStart().Length;
            if (at >= line.Length)
            {
                return line;
            }

            var remove = line.Length > at + 1 && line[at + 1] == ' ' ? 2 : 1;
            return line.Remove(at, remove);
        }
    }
}
