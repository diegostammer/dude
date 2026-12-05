using System.Collections.Frozen;

namespace Dude.Core.Scripting;

/// <summary>What a piece of a PowerShell script is, for colouring and editing.</summary>
public enum PsTokenKind
{
    Comment,
    String,
    Variable,
    Keyword,
    Operator,
    Parameter,
    Number,
    Type,
    Command,
    Bracket,
}

/// <summary>A piece of a PowerShell script: its kind and where it is in the text.</summary>
public readonly record struct PsToken(PsTokenKind Kind, int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// DUDE's own PowerShell lexer: comments (line and block), strings (quoted and here-strings), variables, keywords,
/// operators, parameters, numbers, type literals, commands (Verb-Noun) and brackets. It never fails: text it does not
/// know is left out of the tokens, and an unterminated string or comment runs to the end of the text.
/// </summary>
public static class PowerShellLexer
{
    private static readonly FrozenSet<string> Keywords = new[]
    {
        "begin", "break", "catch", "class", "clean", "configuration", "continue", "data", "define", "do", "dynamicparam",
        "else", "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from", "function", "hidden", "if",
        "in", "inlinescript", "parallel", "param", "process", "return", "sequence", "static", "switch", "throw", "trap",
        "try", "until", "using", "var", "while", "workflow",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Comparisons =
    [
        "eq", "ne", "gt", "ge", "lt", "le", "like", "notlike", "match", "notmatch", "contains", "notcontains", "in",
        "notin", "replace", "split",
    ];

    private static readonly FrozenSet<string> Operators = Comparisons
        .SelectMany(o => new[] { o, "c" + o, "i" + o })
        .Concat(["is", "isnot", "as", "and", "or", "xor", "not", "band", "bor", "bxor", "bnot", "shl", "shr", "f", "join"])
        .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tokens of <paramref name="text"/>, in order.</summary>
    public static IReadOnlyList<PsToken> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<PsToken>();
        var typeNext = false;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = At(text, i + 1);
            var start = i;
            PsTokenKind? kind = null;
            if (c == '<' && next == '#')
            {
                i = Until(text, "#>", i + 2);
                kind = PsTokenKind.Comment;
            }
            else if (c == '#')
            {
                i = LineEnd(text, i);
                kind = PsTokenKind.Comment;
            }
            else if (c == '@' && next is '\'' or '"' && OpensHereString(text, i + 2))
            {
                i = Until(text, "\n" + next + "@", i + 2);
                kind = PsTokenKind.String;
            }
            else if (c is '\'' or '"')
            {
                i = QuotedEnd(text, i, c);
                kind = PsTokenKind.String;
            }
            else if (c == '$' && next == '{')
            {
                i = Until(text, "}", i + 2);
                kind = PsTokenKind.Variable;
            }
            else if (c == '$' && next is '$' or '?' or '^')
            {
                i += 2;
                kind = PsTokenKind.Variable;
            }
            else if (c is '$' or '@' && IsWordStart(next))
            {
                i = VariableEnd(text, i + 1);
                kind = PsTokenKind.Variable;
            }
            else if (c is '(' or ')' or '{' or '}' or '[' or ']')
            {
                // "[" before a letter starts a type literal, unless it indexes what stands right before it.
                typeNext = c == '[' && char.IsAsciiLetter(next) && (i == 0 || !IsIndexed(text[i - 1]));
                tokens.Add(new PsToken(PsTokenKind.Bracket, i, 1));
                i++;
                continue;
            }
            else if (c == '-' && char.IsAsciiLetter(next))
            {
                i = WordEnd(text, i + 1, dashes: false);
                kind = Operators.Contains(text[(start + 1)..i]) ? PsTokenKind.Operator : PsTokenKind.Parameter;
            }
            else if (char.IsAsciiDigit(c))
            {
                i = NumberEnd(text, i);
                kind = PsTokenKind.Number;
            }
            else if (IsWordStart(c))
            {
                i = WordEnd(text, i, dashes: true);
                kind = Classify(text[start..i], typeNext);
            }
            else
            {
                // A backtick escapes the next character; anything else is punctuation or white space.
                i += c == '`' ? 2 : 1;
            }

            typeNext = false;
            if (kind is { } found)
            {
                tokens.Add(new PsToken(found, start, i - start));
            }
        }

        return tokens;
    }

    private static char At(string text, int index) => index < text.Length ? text[index] : '\0';

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>A "[" after these characters indexes ($a[0], $h[key], f()[1], $x[1][2]).</summary>
    private static bool IsIndexed(char before) => IsWordPart(before) || before is ')' or ']' or '}';

    private static int LineEnd(string text, int from)
    {
        var end = text.IndexOf('\n', from);
        return end < 0 ? text.Length : end;
    }

    /// <summary>The index after <paramref name="close"/>, searched from <paramref name="from"/> (the text's end when missing).</summary>
    private static int Until(string text, string close, int from)
    {
        var at = text.IndexOf(close, from, StringComparison.Ordinal);
        return at < 0 ? text.Length : at + close.Length;
    }

    /// <summary>A here-string opener ("@'" or "@\"") is followed by nothing but white space on its line.</summary>
    private static bool OpensHereString(string text, int from)
    {
        var end = LineEnd(text, from);
        return end < text.Length && string.IsNullOrWhiteSpace(text[from..end]);
    }

    /// <summary>
    /// The end of a quoted string: a doubled quote stands for itself, and in a double-quoted string a backtick
    /// escapes the next character.
    /// </summary>
    private static int QuotedEnd(string text, int start, char quote)
    {
        var i = start + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '`' && quote == '"')
            {
                i += 2;
            }
            else if (c == quote && At(text, i + 1) == quote)
            {
                i += 2;
            }
            else if (c == quote)
            {
                return i + 1;
            }
            else
            {
                i++;
            }
        }

        return text.Length;
    }

    /// <summary>The end of a variable name, with one scope or drive part ($env:PATH, $script:count).</summary>
    private static int VariableEnd(string text, int from)
    {
        var i = from;
        var scoped = false;
        while (i < text.Length && (IsWordPart(text[i]) || (text[i] == ':' && !scoped && IsWordStart(At(text, i + 1)))))
        {
            scoped |= text[i] == ':';
            i++;
        }

        return i;
    }

    /// <summary>The end of a word: letters, digits, "_" and "."; with <paramref name="dashes"/>, "-" too (Get-ChildItem).</summary>
    private static int WordEnd(string text, int from, bool dashes)
    {
        var i = from;
        while (i < text.Length && (IsWordPart(text[i]) || text[i] == '.' || (dashes && text[i] == '-')))
        {
            i++;
        }

        return i;
    }

    /// <summary>The end of a number: digits, letters (hex digits, exponents, suffixes such as kb) and a decimal point.</summary>
    private static int NumberEnd(string text, int from)
    {
        var i = from;
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || (text[i] == '.' && char.IsAsciiDigit(At(text, i + 1)))))
        {
            i++;
        }

        return i;
    }

    private static PsTokenKind? Classify(string word, bool type)
    {
        if (type)
        {
            return PsTokenKind.Type;
        }

        if (Keywords.Contains(word))
        {
            return PsTokenKind.Keyword;
        }

        // Verb-Noun: one dash between two names, no dots.
        var dash = word.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && dash < word.Length - 1 && word.IndexOf('-', dash + 1) < 0 && !word.Contains('.', StringComparison.Ordinal)
            ? PsTokenKind.Command
            : null;
    }
}
