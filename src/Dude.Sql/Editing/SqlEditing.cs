using System.Globalization;
using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Formatting;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>Programming languages SQL can be copied into as a string literal.</summary>
public enum CodeLanguage
{
    CSharp,
    Java,
    JavaScript,
    Python,
}

/// <summary>
/// Text operations of the SQL editor: words and their occurrences, bracket matching, comment toggling, case and
/// whitespace transforms, IN lists, string literals for program code (and back), block completion and previews.
/// Everything works on plain strings so that editors stay thin.
/// </summary>
public static class SqlEditing
{
    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    /// <summary>The identifier-like word around <paramref name="offset"/> (touching it on either side), or null.</summary>
    public static (int Start, int Length)? WordAt(string text, int offset)
    {
        ArgumentNullException.ThrowIfNull(text);
        offset = Math.Clamp(offset, 0, text.Length);
        var start = offset;
        while (start > 0 && IsWord(text[start - 1]))
        {
            start--;
        }

        var end = offset;
        while (end < text.Length && IsWord(text[end]))
        {
            end++;
        }

        return end > start ? (start, end - start) : null;
    }

    /// <summary>
    /// Where <paramref name="word"/> occurs in <paramref name="text"/>, ignoring case. Identifier-like words only match
    /// whole words; other text (a selection with spaces or symbols) matches anywhere.
    /// </summary>
    public static IReadOnlyList<int> Occurrences(string text, string word)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(word);
        var found = new List<int>();
        if (word.Length == 0)
        {
            return found;
        }

        var whole = word.All(IsWord);
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (!whole || ((i == 0 || !IsWord(text[i - 1])) && (i + word.Length == text.Length || !IsWord(text[i + word.Length]))))
            {
                found.Add(i);
            }
        }

        return found;
    }

    /// <summary>The next (or previous) occurrence of <paramref name="word"/> after (before) <paramref name="from"/>, wrapping around.</summary>
    public static int? NextOccurrence(string text, string word, int from, bool forward)
    {
        var all = Occurrences(text, word);
        if (all.Count == 0)
        {
            return null;
        }

        return forward
            ? all.FirstOrDefault(i => i > from, all[0])
            : all.LastOrDefault(i => i < from, all[^1]);
    }

    /// <summary>
    /// The bracket pair next to the caret: the bracket just after it, else the one just before it, with its partner.
    /// Brackets in strings and comments do not count. Null when there is no bracket or it has no partner.
    /// </summary>
    public static (int Open, int Close)? MatchingBracket(string text, int caret, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        var brackets = SqlLexer.Tokenize(text, dialect)
            .Where(t => t.Kind is TokenKind.Punctuation or TokenKind.Operator && t.Length == 1 && "()[]{}".Contains(t.Text[0], StringComparison.Ordinal))
            .ToList();
        var at = brackets.FindIndex(t => t.Start == caret);
        if (at < 0)
        {
            at = brackets.FindIndex(t => t.End == caret);
        }

        if (at < 0)
        {
            return null;
        }

        var token = brackets[at];
        var kind = "()[]{}".IndexOf(token.Text[0], StringComparison.Ordinal);
        var (open, close) = ("()[]{}"[kind & ~1], "()[]{}"[kind | 1]);
        var forward = token.Text[0] == open;
        var depth = 0;
        for (var i = at; i >= 0 && i < brackets.Count; i += forward ? 1 : -1)
        {
            var c = brackets[i].Text[0];
            depth += c == open ? 1 : c == close ? -1 : 0;
            if (depth == 0)
            {
                return forward ? (token.Start, brackets[i].Start) : (brackets[i].Start, token.Start);
            }
        }

        return null;
    }

    /// <summary>
    /// Comments out whole lines with <c>--</c>, or removes the comment markers when every non-blank line already
    /// has one. The markers go at the smallest indentation so the block stays aligned.
    /// </summary>
    public static string ToggleLineComments(string lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var rows = lines.Split('\n');
        var filled = rows.Where(r => r.Trim().Length > 0).ToList();
        if (filled.Count == 0)
        {
            return lines;
        }

        if (filled.All(r => r.TrimStart().StartsWith("--", StringComparison.Ordinal)))
        {
            return string.Join('\n', rows.Select(r =>
            {
                var at = r.IndexOf("--", StringComparison.Ordinal);
                if (at < 0 || r[..at].Trim().Length > 0)
                {
                    return r;
                }

                var after = at + 2 < r.Length && r[at + 2] == ' ' ? at + 3 : at + 2;
                return r[..at] + r[after..];
            }));
        }

        var indent = filled.Min(r => r.Length - r.TrimStart().Length);
        return string.Join('\n', rows.Select(r => r.Trim().Length == 0 ? r : r[..indent] + "-- " + r[indent..]));
    }

    /// <summary>Wraps text in <c>/* */</c>, or unwraps it when it already is one block comment.</summary>
    public static string ToggleBlockComment(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length >= 4 && trimmed.StartsWith("/*", StringComparison.Ordinal) && trimmed.EndsWith("*/", StringComparison.Ordinal))
        {
            var start = text.IndexOf("/*", StringComparison.Ordinal);
            var end = text.LastIndexOf("*/", StringComparison.Ordinal);
            return (text[..start] + text[(start + 2)..end].Trim(' ') + text[(end + 2)..]).TrimEnd(' ');
        }

        return "/* " + text + " */";
    }

    /// <summary>Whether <paramref name="c"/> is invisible in text: a zero-width character, a control character (other than tab and line ends) or a special space.</summary>
    public static bool IsInvisible(char c) =>
        c is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\u00AD' || IsSpecialSpace(c) || (char.IsControl(c) && c is not ('\t' or '\n' or '\r'));

    private static bool IsSpecialSpace(char c) => c is '\u00A0' or '\u202F' or '\u205F' or '\u3000' or (>= '\u2000' and <= '\u200A');

    /// <summary>The offsets of the invisible characters in <paramref name="text"/> (see <see cref="IsInvisible"/>).</summary>
    public static IEnumerable<int> InvisibleCharacters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (IsInvisible(text[i]))
            {
                yield return i;
            }
        }
    }

    /// <summary>The text without its invisible characters; special spaces become plain spaces.</summary>
    public static string RemoveInvisible(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (IsSpecialSpace(c))
            {
                builder.Append(' ');
            }
            else if (!IsInvisible(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>Removes the spaces and tabs around every line.</summary>
    public static string TrimLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join('\n', text.Split('\n').Select(l => l.Trim(' ', '\t', '\r')));
    }

    /// <summary>
    /// Turns values (one per line, or separated by commas or tabs) into a parenthesised IN list: numbers stay as they
    /// are, everything else becomes a quoted string. Quotes around a value are removed first.
    /// </summary>
    public static string ToInList(string text, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);
        var values = text.Split(['\n', '\r', ',', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => v.Length >= 2 && v[0] == v[^1] && v[0] is '\'' or '"' ? v[1..^1] : v)
            .Select(v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? v : dialect.StringLiteral(v));
        return "(" + string.Join(", ", values) + ")";
    }

    /// <summary>Removes comments (not MySQL's executable ones, which hold code); lines left empty by it go too.</summary>
    public static string StripComments(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var builder = new StringBuilder();
        foreach (var token in SqlLexer.Tokenize(sql, dialect))
        {
            if (token.Kind is not (TokenKind.LineComment or TokenKind.BlockComment) || SqlLexer.IsExecutableMarker(token))
            {
                builder.Append(token.Text);
            }
        }

        var lines = builder.ToString().Split('\n').Select(l => l.TrimEnd()).ToList();
        var original = sql.Split('\n');
        // Removing comments never adds lines: there are never more lines left than the original has.
        return string.Join('\n', lines.Where((l, i) => l.Length > 0 || original[i].Trim().Length == 0)).Trim('\n');
    }

    /// <summary>SQL as a string literal of a programming language, one line per source line.</summary>
    public static string QuoteFor(string sql, CodeLanguage language)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var lines = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        static string Escape(string line) => line.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);
        if (language == CodeLanguage.Python)
        {
            return "(" + string.Join("\n ", lines.Select((l, i) => "\"" + Escape(l) + (i < lines.Length - 1 ? "\\n" : string.Empty) + "\"")) + ")";
        }

        return string.Join(" +\n", lines.Select((l, i) => "\"" + Escape(l) + (i < lines.Length - 1 ? "\\n" : string.Empty) + "\"")) + ";";
    }

    /// <summary>
    /// Undoes <see cref="QuoteFor"/> on pasted code: when the text is only double-quoted string literals (C# verbatim
    /// ones included) joined by +, &amp;, . or line continuations, returns their contents unescaped and concatenated;
    /// otherwise returns the text unchanged.
    /// </summary>
    public static string StripCode(string pasted)
    {
        ArgumentNullException.ThrowIfNull(pasted);
        var text = pasted.Trim();
        var builder = new StringBuilder();
        var i = 0;
        void SkipSpace()
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] is '(' or ')'))
            {
                i++;
            }
        }

        SkipSpace();
        while (i < text.Length)
        {
            var verbatim = text[i] == '@' && i + 1 < text.Length && text[i + 1] == '"';
            if (verbatim)
            {
                i++;
            }

            if (text[i] != '"')
            {
                return pasted;
            }

            i++;
            var closed = false;
            while (i < text.Length && !closed)
            {
                var c = text[i++];
                if (verbatim && c == '"' && i < text.Length && text[i] == '"')
                {
                    builder.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    closed = true;
                }
                else if (!verbatim && c == '\\' && i < text.Length)
                {
                    var e = text[i++];
                    builder.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => e });
                }
                else
                {
                    builder.Append(c);
                }
            }

            if (!closed)
            {
                return pasted;
            }

            SkipSpace();
            if (i < text.Length && text[i] is '+' or '&' or '.' or '\\')
            {
                i++;
                SkipSpace();
            }
            else if (i < text.Length && text[i] == ';')
            {
                i++;
                SkipSpace();
                if (i < text.Length)
                {
                    return pasted;
                }
            }
        }

        return builder.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// What Enter should add after a line that opens a block: END for BEGIN and CASE, END LOOP for LOOP, END IF for
    /// IF … THEN. Null when the line opens nothing.
    /// </summary>
    public static string? BlockEnd(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        // Words only: the line may open a dollar-quoted body ("DO $$ BEGIN") that a lexer would read as one string.
        var code = line.Split("--", 2)[0];
        var words = code.Split([' ', '\t', '\r', '$', ';', '('], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return null;
        }

        return words[^1].ToUpperInvariant() switch
        {
            "BEGIN" => "END;",
            "LOOP" => "END LOOP;",
            "CASE" => "END",
            "THEN" when words[0].Equals("if", StringComparison.OrdinalIgnoreCase) => "END IF;",
            _ => null,
        };
    }

    /// <summary>The line with its keywords in <paramref name="wordCase"/>.</summary>
    public static string Recase(string line, SqlDialect dialect, WordCase wordCase)
    {
        var builder = new StringBuilder(line.Length);
        foreach (var token in SqlLexer.Tokenize(line, dialect))
        {
            builder.Append(token.Kind != TokenKind.Keyword ? token.Text : wordCase switch
            {
                WordCase.Upper => token.Text.ToUpperInvariant(),
                WordCase.Lower => token.Text.ToLowerInvariant(),
                _ => token.Text,
            });
        }

        return builder.ToString();
    }

    /// <summary>
    /// Where word-wise caret movement stops when it also stops inside identifiers: at underscores and where a lower
    /// case letter meets an upper case one ("order_line", "orderLine").
    /// </summary>
    public static int WordPartBoundary(string text, int offset, bool forward)
    {
        ArgumentNullException.ThrowIfNull(text);
        var i = Math.Clamp(offset, 0, text.Length);
        if (forward)
        {
            if (i == text.Length)
            {
                return i;
            }

            if (!IsWord(text[i]))
            {
                while (i < text.Length && !IsWord(text[i]))
                {
                    i++;
                }

                return i;
            }

            for (i++; i < text.Length && IsWord(text[i]); i++)
            {
                if (text[i] == '_' && text[i - 1] != '_')
                {
                    while (i < text.Length && text[i] == '_')
                    {
                        i++;
                    }

                    return i;
                }

                if (char.IsUpper(text[i]) && char.IsLower(text[i - 1]))
                {
                    return i;
                }
            }

            return i;
        }

        while (i > 0 && !IsWord(text[i - 1]))
        {
            i--;
        }

        while (i > 0 && text[i - 1] == '_')
        {
            i--;
        }

        if (i == 0)
        {
            return 0;
        }

        i--;
        while (i > 0 && IsWord(text[i - 1]) && text[i - 1] != '_' && !(char.IsUpper(text[i]) && char.IsLower(text[i - 1])))
        {
            i--;
        }

        return i;
    }

    /// <summary>
    /// When <paramref name="offset"/> is inside a plain '…' string literal, the text that splits it there into two
    /// literals joined by || on a new line (keeping <paramref name="indent"/>); otherwise null.
    /// </summary>
    public static string? SplitString(string text, int offset, SqlDialect dialect, string indent = "")
    {
        ArgumentNullException.ThrowIfNull(text);
        var inside = SqlLexer.Tokenize(text, dialect)
            .Any(t => t.Kind == TokenKind.String && t.Text[0] == '\'' && !t.Unterminated && offset > t.Start && offset < t.End);
        return inside ? "' ||\n" + indent + "'" : null;
    }

    /// <summary>
    /// A read-only SELECT of the rows an UPDATE or DELETE would change (same table, same WHERE), or null for other
    /// statements and for joined forms (UPDATE … FROM, DELETE … USING, WHERE CURRENT OF).
    /// </summary>
    public static string? DmlPreview(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = SqlLexer.Significant(sql, dialect);
        if (tokens.Count < 2)
        {
            return null;
        }

        int targetStart;
        string stop;
        if (tokens[0].Is("update"))
        {
            targetStart = 1;
            stop = "set";
        }
        else if (tokens[0].Is("delete") && tokens[1].Is("from"))
        {
            targetStart = 2;
            stop = "where";
        }
        else
        {
            return null;
        }

        if (targetStart < tokens.Count && tokens[targetStart].Is("only"))
        {
            targetStart++;
        }

        int depth = 0, where = -1, end = tokens.Count, targetEnd = -1;
        for (var i = targetStart; i < tokens.Count; i++)
        {
            var t = tokens[i];
            depth += t.IsSymbol("(") ? 1 : t.IsSymbol(")") ? -1 : 0;
            if (depth != 0)
            {
                continue;
            }

            if (targetEnd < 0 && (t.Is(stop) || t.Is("where") || t.IsSymbol(";")))
            {
                targetEnd = i;
            }

            if (t.Is("from") || t.Is("using") || t.Is("current"))
            {
                return null;
            }

            if (t.Is("where") && where < 0)
            {
                where = i;
            }

            if (t.Is("returning") || t.IsSymbol(";"))
            {
                end = i;
                break;
            }
        }

        if (targetEnd < 0)
        {
            targetEnd = end;
        }

        if (targetEnd <= targetStart)
        {
            return null;
        }

        var target = sql[tokens[targetStart].Start..tokens[targetEnd - 1].End];
        var filter = where >= 0 && where < end ? " " + sql[tokens[where].Start..tokens[end - 1].End] : string.Empty;
        return $"SELECT * FROM {target}{filter}";
    }
}
