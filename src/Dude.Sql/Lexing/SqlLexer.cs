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

    /// <summary>A server-side variable: MySQL's @user and @@[global.|session.]system variables, SQL Server's @local variables and @@functions.</summary>
    ServerVariable,

    /// <summary>A client command line run by the tool, not the server: sqlcmd's :setvar, :r, :connect, … and !! lines.</summary>
    ClientCommand,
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
/// dollar quoting, quoted identifiers, numbers, operators, bind parameters and ${variables}; in MySQL also executable
/// comments, whose markers (/*!80013 and */) are comment tokens around ordinary code tokens when the server runs them,
/// double-quoted strings, character set introducers, @ and @@ variables, := and the client's \g and \G; in SQL Server
/// [bracketed] names, money constants, @variables and @@functions, #temporary names, $(sqlcmd variables) and sqlcmd
/// command lines. Every character of the input belongs to exactly one token, so joining the token texts gives the input
/// back.
/// </summary>
public static class SqlLexer
{
    private const string OperatorChars = "+-*/<>=~!@#%^&|`?";

    private static readonly Func<char, bool> Digit = char.IsAsciiDigit;

    /// <summary>Characters of an unquoted @ or @@ variable name (dots for scopes and component variables).</summary>
    private static readonly Func<char, bool> VariableChar = ch => char.IsLetterOrDigit(ch) || ch is '_' or '$' or '.';

    /// <summary>Character sets MySQL and MariaDB accept as string introducers (_utf8mb4'…').</summary>
    private static readonly HashSet<string> Charsets = new(StringComparer.OrdinalIgnoreCase)
    {
        "armscii8", "ascii", "big5", "binary", "cp1250", "cp1251", "cp1256", "cp1257", "cp850", "cp852", "cp866", "cp932", "dec8",
        "eucjpms", "euckr", "filename", "gb18030", "gb2312", "gbk", "geostd8", "greek", "hebrew", "hp8", "keybcs2", "koi8r", "koi8u",
        "latin1", "latin2", "latin5", "latin7", "macce", "macroman", "sjis", "swe7", "tis620", "ucs2", "ujis", "utf16", "utf16le",
        "utf32", "utf8", "utf8mb3", "utf8mb4",
    };

    /// <summary>The commands sqlcmd reads from a line that starts with ":".</summary>
    private static readonly HashSet<string> SqlCmdNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "setvar", "r", "connect", "on", "out", "error", "perftrace", "exit", "quit", "reset", "ed", "list", "listvar", "serverlist", "help", "xml",
    };

    public static IReadOnlyList<Token> Tokenize(string sql, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = new List<Token>();
        var i = 0;
        var executable = false;
        while (i < sql.Length)
        {
            Token token;
            if (executable && sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
            {
                // The end of an executable comment whose code was read as tokens.
                token = Make(TokenKind.BlockComment, sql, i, i + 2);
                executable = false;
            }
            else
            {
                token = Next(sql, i, dialect);
                executable |= IsExecutableOpener(token);
            }

            tokens.Add(token);
            i = token.End;
        }

        return tokens;
    }

    /// <summary>The opening marker of an executable comment the server runs (/*!, /*!80013, /*M!100301), followed by code tokens.</summary>
    public static bool IsExecutableOpener(Token token) =>
        token.Kind == TokenKind.BlockComment && !token.Unterminated && token.Text.Length >= 3 && token.Text[2] is '!' or 'M' && !token.Text.EndsWith("*/", StringComparison.Ordinal);

    /// <summary>An executable comment's opener or closer: comment tokens that tools removing comments must keep.</summary>
    public static bool IsExecutableMarker(Token token) => IsExecutableOpener(token) || (token.Kind == TokenKind.BlockComment && token.Text == "*/");

    /// <summary>The mysql client's \g or \G (the only two-character punctuation).</summary>
    public static bool IsClientTerminator(Token token) => token.Kind == TokenKind.Punctuation && token.Length == 2;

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

        // MySQL needs whitespace (or a control character, or the end) after "--": "1--1" is arithmetic.
        if ((c == '-' && At(i + 1) == '-' && !(dialect.DashCommentNeedsSpace && i + 2 < s.Length && s[i + 2] > ' '))
            || dialect.ExtraLineComments.Any(m => string.CompareOrdinal(s, i, m, 0, m.Length) == 0))
        {
            var end = s.IndexOf('\n', i);
            return Make(TokenKind.LineComment, s, i, end < 0 ? s.Length : end);
        }

        if (dialect.SqlCmdCommands && (c == ':' || (c == '!' && At(i + 1) == '!')) && AtLineStart(s, i) && (c == '!' || (At(i + 1) == '!' && At(i + 2) == '!') || SqlCmdNames.Contains(s[(i + 1)..Scan(s, i + 1, char.IsAsciiLetter)])))
        {
            var end = s.IndexOf('\n', i);
            return Make(TokenKind.ClientCommand, s, i, end < 0 ? s.Length : end);
        }

        if (c == '/' && At(i + 1) == '*')
        {
            return dialect.ExecutableComments && ExecutableOpener(s, i, dialect) is { } opener ? opener : BlockComment(s, i, dialect.NestedBlockComments);
        }

        if (c == '$' && At(i + 1) == '{')
        {
            var close = s.IndexOf('}', i + 2);
            return close < 0 ? Make(TokenKind.Unknown, s, i, i + 1) : Make(TokenKind.Variable, s, i, close + 1);
        }

        if (c == '$' && At(i + 1) == '(' && dialect.SqlCmdCommands)
        {
            var close = s.IndexOf(')', i + 2);
            return close < 0 ? Make(TokenKind.Unknown, s, i, i + 1) : Make(TokenKind.Variable, s, i, close + 1);
        }

        if (dialect.MoneyLiterals && TSqlDialect.CurrencySymbols.Contains(c, StringComparison.Ordinal))
        {
            // $12.50, £3: money constants; $IDENTITY, $ACTION: pseudo-columns.
            if (char.IsAsciiDigit(At(i + 1)) || (At(i + 1) == '.' && char.IsAsciiDigit(At(i + 2))))
            {
                var number = Number(s, i + 1);
                return Make(TokenKind.Number, s, i, number.End);
            }

            if (c == '$' && char.IsAsciiLetter(At(i + 1)))
            {
                return Make(TokenKind.Keyword, s, i, Scan(s, i + 1, ch => char.IsAsciiLetterOrDigit(ch) || ch == '_'));
            }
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

        if (c == '\'' || (c == '"' && dialect.DoubleQuotedStrings))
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

        if (dialect.TempTableNames && c == '#' && (char.IsLetterOrDigit(At(i + 1)) || At(i + 1) is '_' or '#'))
        {
            // #local and ##global temporary tables.
            return Make(TokenKind.Identifier, s, i, Scan(s, i + 1, TSqlName));
        }

        if (char.IsLetter(c) || c == '_')
        {
            var end = Scan(s, i, dialect.TempTableNames ? TSqlName : PlainName);
            var word = s[i..end];
            if (dialect.CharsetIntroducers && c == '_' && Charsets.Contains(word[1..]))
            {
                // _utf8mb4'text' is one string; an introducer standing apart (_binary 0x41) reads as a keyword.
                return end < s.Length && (s[end] == '\'' || (s[end] == '"' && dialect.DoubleQuotedStrings))
                    ? QuotedString(s, i, end, dialect.BackslashEscapes)
                    : Make(TokenKind.Keyword, s, i, end);
            }

            return Make(dialect.Keywords.Contains(word) ? TokenKind.Keyword : TokenKind.Identifier, s, i, end);
        }

        if (c == '@' && dialect.LocalVariables)
        {
            // @local variables and parameters, @@functions.
            var end = Scan(s, At(i + 1) == '@' ? i + 2 : i + 1, TSqlName);
            return end == i + 1 ? Make(TokenKind.Operator, s, i, i + 1) : Make(TokenKind.ServerVariable, s, i, end);
        }

        if (c == '@' && dialect.ServerVariables)
        {
            return ServerVariable(s, i, dialect);
        }

        if (c == ':' && At(i + 1) == '=' && dialect.ColonAssignment)
        {
            return Make(TokenKind.Operator, s, i, i + 2);
        }

        if (c == '\\' && At(i + 1) is 'g' or 'G' && !char.IsLetterOrDigit(At(i + 2)) && dialect.ClientTerminators)
        {
            return Make(TokenKind.Punctuation, s, i, i + 2);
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

    /// <summary>Characters after the first of a SQL Server name or variable: letters, digits, _, @, # and $.</summary>
    private static readonly Func<char, bool> TSqlName = ch => char.IsLetterOrDigit(ch) || ch is '_' or '@' or '#' or '$';

    /// <summary>A character of a plain identifier after its first.</summary>
    private static readonly Func<char, bool> PlainName = ch => char.IsLetterOrDigit(ch) || ch is '_' or '$';

    /// <summary>Only spaces and tabs stand between the line's start and <paramref name="i"/>.</summary>
    private static bool AtLineStart(string s, int i)
    {
        for (var k = i - 1; k >= 0 && s[k] != '\n'; k--)
        {
            if (s[k] is not (' ' or '\t' or '\r'))
            {
                return false;
            }
        }

        return true;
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

    /// <summary>
    /// The opener of an executable comment the server runs ("/*!", "/*!80013", "/*M!100301"), or null for a comment
    /// that stays a comment: an ordinary one, or one for another product or a newer version.
    /// </summary>
    private static Token? ExecutableOpener(string s, int i, SqlDialect dialect)
    {
        var mariaDb = i + 3 < s.Length && s[i + 2] == 'M' && s[i + 3] == '!';
        var bang = mariaDb ? i + 3 : i + 2;
        if (bang >= s.Length || s[bang] != '!')
        {
            return null;
        }

        var digitsEnd = Scan(s, bang + 1, Digit);
        var digits = digitsEnd - bang - 1 is 5 or 6 ? s[(bang + 1)..digitsEnd] : string.Empty;
        return dialect.RunsExecutableComment(mariaDb, digits) ? Make(TokenKind.BlockComment, s, i, bang + 1 + digits.Length) : null;
    }

    /// <summary>@name, @'name', @`name`, @"name" (user variables) or @@[scope.]name (system variables).</summary>
    private static Token ServerVariable(string s, int i, SqlDialect dialect)
    {
        var next = i + 1 < s.Length ? s[i + 1] : '\0';
        if (next == '@')
        {
            return Make(TokenKind.ServerVariable, s, i, Scan(s, i + 2, VariableChar));
        }

        if (next == '\'' || next == '"' || next == dialect.IdentifierOpenQuote)
        {
            var quoted = next == '\'' || (next == '"' && dialect.DoubleQuotedStrings) ? QuotedString(s, i + 1, i + 1, dialect.BackslashEscapes) : Delimited(s, i + 1, i + 1, next, next == dialect.IdentifierOpenQuote ? dialect.IdentifierCloseQuote : next);
            return new Token(TokenKind.ServerVariable, i, quoted.End - i, s[i..quoted.End]) { Unterminated = quoted.Unterminated };
        }

        var end = Scan(s, i + 1, VariableChar);
        return end == i + 1 ? Make(TokenKind.Operator, s, i, i + 1) : Make(TokenKind.ServerVariable, s, i, end);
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

    /// <summary>A '…' (or "…") string starting at <paramref name="start"/> whose opening quote is at <paramref name="quote"/>; a doubled quote always escapes it.</summary>
    private static Token QuotedString(string s, int start, int quote, bool backslash)
    {
        var mark = s[quote];
        var i = quote + 1;
        while (i < s.Length)
        {
            if (backslash && s[i] == '\\')
            {
                i += 2;
            }
            else if (s[i] == mark)
            {
                if (i + 1 < s.Length && s[i + 1] == mark)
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
