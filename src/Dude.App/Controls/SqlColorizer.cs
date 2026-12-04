using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Dude.Sdk.Dialects;
using Dude.Sql.Lexing;

namespace Dude.App.Controls;

/// <summary>Colours SQL in a read-only text view with DUDE's own lexer (DDL tabs).</summary>
public sealed class SqlColorizer(SqlDialect dialect) : DocumentColorizingTransformer
{
    private static readonly IBrush Keyword = new SolidColorBrush(Color.Parse("#4F8FE8"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#5FA35F"));
    private static readonly IBrush Number = new SolidColorBrush(Color.Parse("#C9853B"));
    private static readonly IBrush Comment = new SolidColorBrush(Color.Parse("#8A8A8A"));
    private static readonly IBrush Special = new SolidColorBrush(Color.Parse("#B26ADB"));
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
                TokenKind.Keyword => Keyword,
                TokenKind.String => Text,
                TokenKind.Number => Number,
                TokenKind.LineComment or TokenKind.BlockComment => Comment,
                TokenKind.Parameter or TokenKind.Variable or TokenKind.QuotedIdentifier => Special,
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
