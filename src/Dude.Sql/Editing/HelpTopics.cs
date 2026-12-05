using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.Sql.Editing;

/// <summary>What to look up in a server's reference help for the word at the caret.</summary>
public static class HelpTopics
{
    /// <summary>
    /// The searches for the keyword, function or type at <paramref name="caret"/>, most specific first: a keyword with the
    /// one before or after it ("CREATE TABLE"), then the word alone. Empty for names, strings and the like.
    /// </summary>
    public static IReadOnlyList<string> At(string text, int caret, SqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = SqlLexer.Significant(text, dialect);
        var index = -1;
        for (var i = 0; i < tokens.Count && index < 0; i++)
        {
            index = caret >= tokens[i].Start && caret <= tokens[i].End && tokens[i].Kind is TokenKind.Keyword or TokenKind.Identifier ? i : -1;
        }

        if (index < 0)
        {
            return [];
        }

        var token = tokens[index];
        var call = index + 1 < tokens.Count && tokens[index + 1].IsSymbol("(") && tokens[index + 1].Start == token.End;
        if (token.Kind != TokenKind.Keyword && !call && !dialect.Functions.Contains(token.Text) && !dialect.DataTypes.Contains(token.Text))
        {
            return [];
        }

        var word = token.Text.ToUpperInvariant();
        var searches = new List<string>();
        if (token.Kind == TokenKind.Keyword && index > 0 && tokens[index - 1].Kind == TokenKind.Keyword)
        {
            searches.Add(tokens[index - 1].Text.ToUpperInvariant() + " " + word);
        }

        if (token.Kind == TokenKind.Keyword && index + 1 < tokens.Count && tokens[index + 1].Kind == TokenKind.Keyword)
        {
            searches.Add(word + " " + tokens[index + 1].Text.ToUpperInvariant());
        }

        searches.Add(word);
        return searches;
    }
}
