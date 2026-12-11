using System.Text;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Dude.Tools.SqlServer;

/// <summary>A syntax error of a script: where it is and the parser's message.</summary>
public sealed record SyntaxError(int Start, int Length, string Message);

/// <summary>
/// Checks T-SQL syntax as the editor's text changes, with the parser of the server's compatibility level and its
/// QUOTED_IDENTIFIER setting. sqlcmd command lines and $(variables) are the tool's, so they are blanked out first,
/// and a console's own batch separator reads as GO.
/// </summary>
public static class TSqlSyntax
{
    /// <summary>The syntax errors of <paramref name="script"/> in the dialect's server.</summary>
    public static IReadOnlyList<SyntaxError> Check(string script, TSqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(dialect);
        var tokens = SqlLexer.Tokenize(script, dialect);
        using var reader = new StringReader(Prepare(script, tokens, dialect.BatchSeparator));
        Parser(dialect).Parse(reader, out var errors);
        return [.. errors.Select(e =>
        {
            var start = Math.Clamp(e.Offset, 0, script.Length);
            var token = tokens.FirstOrDefault(t => t.Start == start && !t.IsTrivia);
            return new SyntaxError(start, Math.Max(1, Math.Min(token.Length, script.Length - start)), e.Message);
        })];
    }

    /// <summary>The script with client commands and variables as spaces and the batch separator as GO (same offsets).</summary>
    private static string Prepare(string script, IReadOnlyList<Token> tokens, string? separator)
    {
        var text = new StringBuilder(script);
        foreach (var token in tokens.Where(t => t.Kind is TokenKind.ClientCommand or TokenKind.Variable))
        {
            for (var i = token.Start; i < token.End; i++)
            {
                text[i] = token.Kind == TokenKind.Variable && i == token.Start ? 'x' : ' '; // a command line ends before its line break
            }
        }

        if (separator is { Length: >= 2 } && !separator.Equals("GO", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var token in tokens.Where(t => t.Kind is TokenKind.Identifier or TokenKind.Keyword && t.Text.Equals(separator, StringComparison.OrdinalIgnoreCase)
                && script[..t.Start].TrimEnd(' ', '\t') is var before && (before.Length == 0 || before.EndsWith('\n'))))
            {
                text[token.Start] = 'G';
                text[token.Start + 1] = 'O';
                for (var i = token.Start + 2; i < token.End; i++)
                {
                    text[i] = ' ';
                }
            }
        }

        return text.ToString();
    }

    /// <summary>The parser of the server's compatibility level (or version), SQL Server 2025's when neither is known.</summary>
    private static TSqlParser Parser(TSqlDialect dialect)
    {
        var level = dialect.CompatibilityLevel ?? (dialect.ServerVersion is { } version ? version.Major * 10 : 170);
        var quoted = dialect.QuotedIdentifier;
        return level switch
        {
            <= 130 => new TSql130Parser(quoted),
            140 => new TSql140Parser(quoted),
            150 => new TSql150Parser(quoted),
            160 => new TSql160Parser(quoted),
            _ => new TSql170Parser(quoted),
        };
    }
}
