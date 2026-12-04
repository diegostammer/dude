namespace Dude.Sql.Editing;

/// <summary>One caret of a multi-caret edit: a selection (<c>Length</c> may be 0) with the caret at its end.</summary>
public readonly record struct CaretRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Editing at several carets at once: typing and deleting at every caret, adding carets on the lines above and
/// below, and selecting the next occurrence of the selected text. Works on plain text; the editor applies results.
/// </summary>
public static class MultiCaret
{
    /// <summary>Carets in text order with overlapping ones merged.</summary>
    public static IReadOnlyList<CaretRange> Normalize(IEnumerable<CaretRange> carets)
    {
        ArgumentNullException.ThrowIfNull(carets);
        var merged = new List<CaretRange>();
        foreach (var caret in carets.OrderBy(c => c.Start).ThenBy(c => c.Length))
        {
            if (merged.Count > 0 && caret.Start <= merged[^1].End && (caret.Length > 0 || merged[^1].Length > 0 || caret.Start == merged[^1].Start))
            {
                var last = merged[^1];
                merged[^1] = new CaretRange(last.Start, Math.Max(last.End, caret.End) - last.Start);
            }
            else
            {
                merged.Add(caret);
            }
        }

        return merged;
    }

    /// <summary>Replaces each caret's selection with <paramref name="typed"/>; the carets end after what was typed.</summary>
    public static (string Text, IReadOnlyList<CaretRange> Carets) Type(string text, IEnumerable<CaretRange> carets, string typed)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(typed);
        return Apply(text, Normalize(carets), c => (c.Start, c.Length, typed));
    }

    /// <summary>Deletes each caret's selection, or the character before (backward) or after it.</summary>
    public static (string Text, IReadOnlyList<CaretRange> Carets) Delete(string text, IEnumerable<CaretRange> carets, bool backward)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Apply(text, Normalize(carets), c =>
            c.Length > 0 ? (c.Start, c.Length, string.Empty)
            : backward ? (Math.Max(0, c.Start - 1), c.Start > 0 ? 1 : 0, string.Empty)
            : (c.Start, c.Start < text.Length ? 1 : 0, string.Empty));
    }

    private static (string Text, IReadOnlyList<CaretRange> Carets) Apply(string text, IReadOnlyList<CaretRange> carets, Func<CaretRange, (int Start, int Length, string Insert)> edit)
    {
        var builder = new System.Text.StringBuilder(text);
        var result = new List<CaretRange>();
        var shift = 0;
        foreach (var caret in carets)
        {
            var (start, length, insert) = edit(caret);
            builder.Remove(start + shift, length).Insert(start + shift, insert);
            result.Add(new CaretRange(start + shift + insert.Length, 0));
            shift += insert.Length - length;
        }

        return (builder.ToString(), result);
    }

    /// <summary>A caret on the line <paramref name="lines"/> above (negative) or below, at the same column (or the line's end); null past the text.</summary>
    public static CaretRange? Vertical(string text, int offset, int lines)
    {
        ArgumentNullException.ThrowIfNull(text);
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        var line = starts.FindLastIndex(s => s <= offset);
        var target = line + lines;
        if (target < 0 || target >= starts.Count)
        {
            return null;
        }

        var column = offset - starts[line];
        var end = target + 1 < starts.Count ? starts[target + 1] - 1 : text.Length;
        return new CaretRange(Math.Min(starts[target] + column, end), 0);
    }

    /// <summary>The next occurrence of <paramref name="word"/> after <paramref name="after"/> (wrapping) that no caret holds yet; null when there is none.</summary>
    public static CaretRange? NextOccurrence(string text, string word, int after, IEnumerable<CaretRange> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        var used = taken.Select(c => c.Start).ToHashSet();
        var all = SqlEditing.Occurrences(text, word).Where(i => !used.Contains(i)).ToList();
        return all.Count == 0 ? null : new CaretRange(all.FirstOrDefault(i => i >= after, all[0]), word.Length);
    }
}
