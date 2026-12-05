using System.Text.RegularExpressions;

namespace Dude.Tools.Values;

/// <summary>Languages a text value can be highlighted as.</summary>
public enum CodeLanguage
{
    None,
    Json,
    Xml,
    Html,
    Css,
}

/// <summary>What a highlighted piece of text is.</summary>
public enum TokenKind
{
    Text,
    Tag,
    Attribute,
    String,
    Number,
    Keyword,
    Comment,
    Punctuation,
}

/// <summary>A piece of highlighted text.</summary>
public sealed record Token(string Text, TokenKind Kind);

/// <summary>Splits JSON, XML, HTML or CSS text into coloured pieces (a light tokenizer, forgiving of broken text).</summary>
public static partial class Highlighter
{
    private static readonly TokenKind[] Kinds = [TokenKind.Tag, TokenKind.Attribute, TokenKind.String, TokenKind.Number, TokenKind.Keyword, TokenKind.Comment, TokenKind.Punctuation];

    /// <summary>The language text looks like: JSON, HTML, XML, or none.</summary>
    public static CodeLanguage Detect(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.TrimStart();
        return start.StartsWith('{') || start.StartsWith('[') ? CodeLanguage.Json
            : start.StartsWith("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ? CodeLanguage.Html
            : start.StartsWith('<') ? CodeLanguage.Xml
            : CodeLanguage.None;
    }

    /// <summary>The pieces of <paramref name="text"/>; plain text is one piece.</summary>
    public static IReadOnlyList<Token> Tokens(string text, CodeLanguage language)
    {
        ArgumentNullException.ThrowIfNull(text);
        var regex = language switch
        {
            CodeLanguage.Json => JsonRegex(),
            CodeLanguage.Xml or CodeLanguage.Html => MarkupRegex(),
            CodeLanguage.Css => CssRegex(),
            _ => null,
        };
        if (regex is null)
        {
            return [new Token(text, TokenKind.Text)];
        }

        var tokens = new List<Token>();
        var at = 0;
        foreach (Match match in regex.Matches(text))
        {
            if (match.Index > at)
            {
                tokens.Add(new Token(text[at..match.Index], TokenKind.Text));
            }

            tokens.Add(new Token(match.Value, Kinds.First(k => match.Groups[k.ToString()].Success)));
            at = match.Index + match.Length;
        }

        if (at < text.Length)
        {
            tokens.Add(new Token(text[at..], TokenKind.Text));
        }

        return tokens;
    }

    [GeneratedRegex("""(?<Attribute>"(?:[^"\\]|\\.)*"(?=\s*:))|(?<String>"(?:[^"\\]|\\.)*")|(?<Number>-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)|(?<Keyword>\b(?:true|false|null)\b)|(?<Punctuation>[{}\[\],:])""")]
    private static partial Regex JsonRegex();

    [GeneratedRegex("""(?<Comment><!--[\s\S]*?-->)|(?<Tag></?[\w:.-]+|/?>|<!DOCTYPE)|(?<Attribute>[\w:.-]+(?==))|(?<String>"[^"]*"|'[^']*')""", RegexOptions.IgnoreCase)]
    private static partial Regex MarkupRegex();

    [GeneratedRegex("""(?<Comment>/\*[\s\S]*?\*/)|(?<Tag>[.#]?[\w-]+(?=\s*\{))|(?<Attribute>[\w-]+(?=\s*:))|(?<String>"[^"]*"|'[^']*')|(?<Number>-?\d+(?:\.\d+)?(?:px|em|rem|%)?)|(?<Punctuation>[{};:])""")]
    private static partial Regex CssRegex();
}
