using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.App.Controls;

/// <summary>Colours SQL with DUDE's own lexer, so highlighting follows the dialect exactly (consoles and DDL tabs), in the syntax colours in use.</summary>
public sealed class SqlColorizer(SqlDialect dialect) : DocumentColorizingTransformer
{
    /// <summary>A syntax colour of the scheme in use (Settings › Appearance, or the custom theme).</summary>
    private static IBrush Brush(int kind) => Services.ThemeService.SyntaxBrushes[kind];
    private IReadOnlyList<Token> _tokens = [];
    private ITextSourceVersion? _version;

    protected override void ColorizeLine(DocumentLine line)
    {
        var document = CurrentContext.Document;
        if (_version is null || !document.Version.Equals(_version))
        {
            _tokens = SqlLexer.Tokenize(document.Text, dialect);
            _version = document.Version;
        }

        foreach (var token in _tokens)
        {
            if (token.End <= line.Offset || token.Start >= line.EndOffset)
            {
                continue;
            }

            var brush = token.Kind switch
            {
                TokenKind.Keyword => Brush(0),
                TokenKind.String => Brush(1),
                TokenKind.Number => Brush(2),
                TokenKind.LineComment or TokenKind.BlockComment => Brush(3),
                TokenKind.Parameter or TokenKind.Variable or TokenKind.QuotedIdentifier => Brush(4),
                _ => null,
            };
            if (brush is null)
            {
                continue;
            }

            var italic = token.Kind is TokenKind.LineComment or TokenKind.BlockComment;
            ChangeLinePart(Math.Max(token.Start, line.Offset), Math.Min(token.End, line.EndOffset), element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                if (italic)
                {
                    element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
                }
            });
        }
    }
}
