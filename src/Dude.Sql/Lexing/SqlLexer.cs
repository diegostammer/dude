using Dude.Sdk.Dialects;

namespace Dude.Sql.Lexing;

/// <summary>Token categories, as editors color them and analyzers read them.</summary>
public enum TokenKind
{
    Whitespace,
    LineComment,
    BlockComment,
    Keyword,
    Identifier,

    /// <summary>A delimited identifier ("Name", `name`, [name]).</summary>
    QuotedIdentifier,
    String,
    Number,
    Operator,

    /// <summary>( ) , ; . and similar.</summary>
    Punctuation,

    /// <summary>A bind parameter: ?, $1, :name, @name.</summary>
    Parameter,

    /// <summary>A ${name} script variable.</summary>
    Variable,

    /// <summary>Anything the lexer does not understand (kept so that text round-trips).</summary>
    Unknown,
}

/// <summary>One token: its kind, where it is, and its exact text.</summary>
public readonly record struct Token(TokenKind Kind, int Start, int Length, string Text)
{
    public int End => Start + Length;

    /// <summary>A string, quoted identifier or block comment that runs to the end of the input without closing.</summary>
    public bool Unterminated { get; init; }

    public bool IsTrivia => Kind is TokenKind.Whitespace or TokenKind.LineComment or TokenKind.BlockComment;

    /// <summary>True for a keyword or identifier spelled <paramref name="word"/> (any case).</summary>
    public bool Is(string word) => Kind is TokenKind.Keyword or TokenKind.Identifier && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);

    public bool IsSymbol(string symbol) => Kind is TokenKind.Punctuation or TokenKind.Operator && Text == symbol;
}

/// <summary>
/// Splits SQL into tokens following a dialect's rules: comments (nested where allowed), standard and escape strings,
/// dollar quoting, quoted identifiers, numbers, operators, bind parameters and ${variables}. Every character of the
/// input belongs to exactly one token, so joining the token texts gives the input back.
/// </summary>
public static class SqlLexer
{
    private const string OperatorChars = "+-*/<>=~!@#%^&|`?";

    private static readonly Func<char, bool> Digit = char.IsAsciiDigit;

    public static IReadOnlyList<Token> Tokenize(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = new List<Token>();
        var i = 0;
        while (i < sql.Length)
        {
            var token = Next(sql, i, dialect);
            tokens.Add(token);
            i = token.End;
        }

        return tokens;
    }

    /// <summary>Tokens without whitespace and comments.</summary>
    public static IReadOnlyList<Token> Significant(string sql, SqlDialect dialect) => [.. Tokenize(sql, dialect).Where(t => !t.IsTrivia)];

    private static Token Next(string s, int i, SqlDialect dialect)
    {
        var c = s[i];
        char At(int k) => k < s.Length ? s[k] : '\0';

        if (char.IsWhiteSpace(c))
        {
            var end = i;
            while (end < s.Length && char.IsWhiteSpace(s[end]))
            {
                end++;
            }

            return Make(TokenKind.Whitespace, s, i, end);
        }

        if (c == '-' && At(i + 1) == '-' || dialect.ExtraLineComments.Any(m => string.CompareOrdinal(s, i, m, 0, m.Length) == 0))
        {
            var end = s.IndexOf('\n', i);
            return Make(TokenKind.LineComment, s, i, end < 0 ? s.Length : end);
        }

        if (c == '/' && At(i + 1) == '*')
        {
            return BlockComment(s, i, dialect.NestedBlockComments);
        }

        if (c == '$' && At(i + 1) == '{')
        {
            var close = s.IndexOf('}', i + 2);
            return close < 0 ? Make(TokenKind.Unknown, s, i, i + 1) : Make(TokenKind.Variable, s, i, close + 1);
        }

        if (c == '$' && dialect.DollarQuotedStrings && DollarTag(s, i) is { } tag)
        {
            var close = s.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
            return close < 0
                ? Make(TokenKind.String, s, i, s.Length) with { Unterminated = true }
                : Make(TokenKind.String, s, i, close + tag.Length);
        }

        if (c == '$' && char.IsAsciiDigit(At(i + 1)))
        {
            return Make(TokenKind.Parameter, s, i, Scan(s, i + 1, Digit));
        }

        // Prefixed strings: E'…' (escapes), B'…', X'…', N'…', U&'…'.
        if (char.IsAsciiLetter(c) && At(i + 1) == '\'' && "EeBbXxNn".Contains(c, StringComparison.Ordinal))
        {
            return QuotedString(s, i, i + 1, dialect.BackslashEscapes || dialect.EscapeStringPrefixes.Contains(c, StringComparison.Ordinal));
        }

        if ((c is 'U' or 'u') && At(i + 1) == '&' && At(i + 2) is '\'' or '"')
        {
            return At(i + 2) == '\''
                ? QuotedString(s, i, i + 2, false)
                : Delimited(s, i, i + 2, '"', '"');
        }

        if (c == '\'')
        {
            return QuotedString(s, i, i, dialect.BackslashEscapes);
        }

        if (c == dialect.IdentifierOpenQuote)
        {
            return Delimited(s, i, i, dialect.IdentifierOpenQuote, dialect.IdentifierCloseQuote);
        }

        if (c == '"')
        {
            return Delimited(s, i, i, '"', '"');
        }

        // ".5" is a number, but not after another dot ("1..10" is a range in PL/pgSQL).
        if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(At(i + 1)) && !(i > 0 && s[i - 1] == '.')))
        {
            return Number(s, i);
        }

        if (char.IsLetter(c) || c == '_')
        {
            var end = Scan(s, i, ch => char.IsLetterOrDigit(ch) || ch is '_' or '$');
            var word = s[i..end];
            return Make(dialect.Keywords.Contains(word) ? TokenKind.Keyword : TokenKind.Identifier, s, i, end);
        }

        // Named parameters :name and @name; "::" is a cast, "@@" a system variable in some dialects.
        if ((c == ':' || c == '@') && (char.IsLetter(At(i + 1)) || At(i + 1) == '_') && !(c == ':' && i > 0 && s[i - 1] == ':'))
        {
            return Make(TokenKind.Parameter, s, i, Scan(s, i + 1, ch => char.IsLetterOrDigit(ch) || ch == '_'));
        }

        if (c == '?' && !OperatorChars.Contains(At(i + 1), StringComparison.Ordinal))
        {
            return Make(TokenKind.Parameter, s, i, i + 1);
        }

        if (c == ':' && At(i + 1) == ':')
        {
            return Make(TokenKind.Operator, s, i, i + 2);
        }

        if ("(),;.[]{}:".Contains(c, StringComparison.Ordinal))
        {
            return Make(TokenKind.Punctuation, s, i, i + 1);
        }

        if (OperatorChars.Contains(c, StringComparison.Ordinal))
        {
            var end = Scan(s, i, ch => OperatorChars.Contains(ch, StringComparison.Ordinal));
            return Make(TokenKind.Operator, s, i, end);
        }

        return Make(TokenKind.Unknown, s, i, i + 1);
    }

    private static Token Make(TokenKind kind, string s, int start, int end) => new(kind, start, end - start, s[start..end]);

    private static int Scan(string s, int start, Func<char, bool> accept)
    {
        var end = start;
        while (end < s.Length && accept(s[end]))
        {
            end++;
        }

        return end;
    }

    /// <summary>"$$" or "$tag$" at <paramref name="i"/>, or null.</summary>
    internal static string? DollarTag(string s, int i)
    {
        var end = i + 1;
        while (end < s.Length && (char.IsLetterOrDigit(s[end]) || s[end] == '_'))
        {
            end++;
        }

        // A tag cannot start with a digit ($1 is a parameter).
        return end < s.Length && s[end] == '$' && !(end > i + 1 && char.IsAsciiDigit(s[i + 1])) ? s[i..(end + 1)] : null;
    }

    private static Token BlockComment(string s, int start, bool nested)
    {
        var depth = 0;
        var i = start;
        while (i < s.Length)
        {
            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*' && (nested || depth == 0))
            {
                depth++;
                i += 2;
            }
            else if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return Make(TokenKind.BlockComment, s, start, i);
                }
            }
            else
            {
                i++;
            }
        }

        return Make(TokenKind.BlockComment, s, start, s.Length) with { Unterminated = true };
    }

    /// <summary>A '…' string starting at <paramref name="start"/> whose opening quote is at <paramref name="quote"/>; '' always escapes a quote.</summary>
    private static Token QuotedString(string s, int start, int quote, bool backslash)
    {
        var i = quote + 1;
        while (i < s.Length)
        {
            if (backslash && s[i] == '\\')
            {
                i += 2;
            }
            else if (s[i] == '\'')
            {
                if (i + 1 < s.Length && s[i + 1] == '\'')
                {
                    i += 2;
                }
                else
                {
                    return Make(TokenKind.String, s, start, i + 1);
                }
            }
            else
            {
                i++;
            }
        }

        return Make(TokenKind.String, s, start, s.Length) with { Unterminated = true };
    }

    private static Token Delimited(string s, int start, int quote, char open, char close)
    {
        _ = open;
        var i = quote + 1;
        while (i < s.Length)
        {
            if (s[i] == close)
            {
                if (i + 1 < s.Length && s[i + 1] == close)
                {
                    i += 2;
                    continue;
                }

                return Make(TokenKind.QuotedIdentifier, s, start, i + 1);
            }

            i++;
        }

        return Make(TokenKind.QuotedIdentifier, s, start, s.Length) with { Unterminated = true };
    }

    private static Token Number(string s, int start)
    {
        if (s[start] == '0' && start + 1 < s.Length && "xXoObB".Contains(s[start + 1], StringComparison.Ordinal))
        {
            return Make(TokenKind.Number, s, start, Scan(s, start + 2, ch => char.IsAsciiHexDigit(ch) || ch == '_'));
        }

        var i = Scan(s, start, ch => char.IsAsciiDigit(ch) || ch == '_');
        if (i < s.Length && s[i] == '.' && !(i + 1 < s.Length && s[i + 1] == '.'))
        {
            i = Scan(s, i + 1, ch => char.IsAsciiDigit(ch) || ch == '_');
        }

        if (i < s.Length && s[i] is 'e' or 'E' && i + 1 < s.Length && (char.IsAsciiDigit(s[i + 1]) || (s[i + 1] is '+' or '-' && i + 2 < s.Length && char.IsAsciiDigit(s[i + 2]))))
        {
            i = Scan(s, i + 2, Digit);
        }

        return Make(TokenKind.Number, s, start, i);
    }
}
