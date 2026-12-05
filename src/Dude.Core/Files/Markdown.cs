using System.Text;

namespace Dude.Core.Files;

/// <summary>How a piece of text inside a Markdown block looks.</summary>
public enum MarkdownStyle
{
    Plain,
    Bold,
    Italic,
    Code,

    /// <summary>==highlighted== text.</summary>
    Highlight,
    Link,
}

/// <summary>A run of text in one style (a link keeps its address).</summary>
public sealed record MarkdownSpan(string Text, MarkdownStyle Style, string? Url = null);

/// <summary>What a Markdown block is.</summary>
public enum MarkdownBlockKind
{
    Heading,
    Paragraph,
    Bullet,
    Numbered,
    Quote,
    Code,
    Rule,
}

/// <summary>A block of a Markdown document: its kind, level (heading level or list depth), spans and, for code, the text.</summary>
public sealed record MarkdownBlock(MarkdownBlockKind Kind, IReadOnlyList<MarkdownSpan> Spans, int Level = 0, string? Code = null, string? Marker = null)
{
    public string Text => Code ?? string.Concat(Spans.Select(s => s.Text));
}

/// <summary>A small Markdown reader for the preview and reader mode: headings, paragraphs, lists, quotes, fenced code, rules and inline styles.</summary>
public static class Markdown
{
    public static IReadOnlyList<MarkdownBlock> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var blocks = new List<MarkdownBlock>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraph = new StringBuilder();
        void Flush()
        {
            if (paragraph.Length > 0)
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, Inline(paragraph.ToString())));
                paragraph.Clear();
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            var indent = line.Length - line.TrimStart().Length;
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal); i++)
                {
                    code.Add(lines[i]);
                }

                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Code, [], Code: string.Join('\n', code), Marker: trimmed[3..].Trim()));
            }
            else if (trimmed.Length == 0)
            {
                Flush();
            }
            else if (trimmed.StartsWith('#') && trimmed.TrimStart('#').StartsWith(' '))
            {
                Flush();
                var level = trimmed.Length - trimmed.TrimStart('#').Length;
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading, Inline(trimmed[level..].Trim()), Math.Min(level, 6)));
            }
            else if (trimmed is "---" or "***" or "___")
            {
                Flush();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Rule, []));
            }
            else if (trimmed.Length > 1 && trimmed[0] is '-' or '*' or '+' && trimmed[1] == ' ')
            {
                Flush();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Bullet, Inline(trimmed[2..]), indent / 2, Marker: "•"));
            }
            else if (NumberedMarker(trimmed) is { } number)
            {
                Flush();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Numbered, Inline(trimmed[(number.Length + 2)..]), indent / 2, Marker: number + "."));
            }
            else if (trimmed.StartsWith('>'))
            {
                Flush();
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Quote, Inline(trimmed[1..].Trim())));
            }
            else
            {
                paragraph.Append(paragraph.Length == 0 ? string.Empty : " ").Append(trimmed);
            }
        }

        Flush();
        return blocks;
    }

    private static string? NumberedMarker(string line)
    {
        var digits = line.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && line.Length > digits + 1 && line[digits] == '.' && line[digits + 1] == ' ' ? line[..digits] : null;
    }

    /// <summary>Splits a line into styled spans: **bold**, *italic* or _italic_, `code`, ==highlight== and [text](url).</summary>
    public static IReadOnlyList<MarkdownSpan> Inline(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var spans = new List<MarkdownSpan>();
        var plain = new StringBuilder();
        void Add(MarkdownSpan span)
        {
            if (plain.Length > 0)
            {
                spans.Add(new MarkdownSpan(plain.ToString(), MarkdownStyle.Plain));
                plain.Clear();
            }

            spans.Add(span);
        }

        var i = 0;
        while (i < text.Length)
        {
            if (Delimited(text, i, "**") is { } bold)
            {
                Add(new MarkdownSpan(bold, MarkdownStyle.Bold));
                i += bold.Length + 4;
            }
            else if (Delimited(text, i, "==") is { } mark)
            {
                Add(new MarkdownSpan(mark, MarkdownStyle.Highlight));
                i += mark.Length + 4;
            }
            else if (Delimited(text, i, "`") is { } code)
            {
                Add(new MarkdownSpan(code, MarkdownStyle.Code));
                i += code.Length + 2;
            }
            else if ((Delimited(text, i, "*") ?? Delimited(text, i, "_")) is { } italic)
            {
                Add(new MarkdownSpan(italic, MarkdownStyle.Italic));
                i += italic.Length + 2;
            }
            else if (text[i] == '[' && text.IndexOf("](", i, StringComparison.Ordinal) is var middle and > 0
                && text.IndexOf(')', middle) is var end and > 0)
            {
                Add(new MarkdownSpan(text[(i + 1)..middle], MarkdownStyle.Link, text[(middle + 2)..end]));
                i = end + 1;
            }
            else
            {
                plain.Append(text[i]);
                i++;
            }
        }

        if (plain.Length > 0)
        {
            spans.Add(new MarkdownSpan(plain.ToString(), MarkdownStyle.Plain));
        }

        return spans;
    }

    /// <summary>The text between <paramref name="mark"/> at <paramref name="start"/> and the next one, or null.</summary>
    private static string? Delimited(string text, int start, string mark)
    {
        if (string.CompareOrdinal(text, start, mark, 0, mark.Length) != 0)
        {
            return null;
        }

        var end = text.IndexOf(mark, start + mark.Length, StringComparison.Ordinal);
        return end > start + mark.Length ? text[(start + mark.Length)..end] : null;
    }

    /// <summary>Wraps the selected text in ==…== (the highlight shortcut), or removes the marks when it has them.</summary>
    public static (string Text, int Start, int Length) ToggleHighlight(string text, int start, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        start = Math.Clamp(start, 0, text.Length);
        length = Math.Clamp(length, 0, text.Length - start);
        var selected = text.Substring(start, length);
        if (selected.Length >= 4 && selected.StartsWith("==", StringComparison.Ordinal) && selected.EndsWith("==", StringComparison.Ordinal))
        {
            return (text.Remove(start, length).Insert(start, selected[2..^2]), start, length - 4);
        }

        return (text.Remove(start, length).Insert(start, "==" + selected + "=="), start, length + 4);
    }
}
