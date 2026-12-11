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

    /// <summary>The syntax colour of each kind of token that has one.</summary>
    private static readonly Dictionary<TokenKind, int> Colours = new()
    {
        [TokenKind.Keyword] = 0,
        [TokenKind.String] = 1,
        [TokenKind.Number] = 2,
        [TokenKind.LineComment] = 3,
        [TokenKind.BlockComment] = 3,
        [TokenKind.Parameter] = 4,
        [TokenKind.Variable] = 4,
        [TokenKind.QuotedIdentifier] = 4,
        [TokenKind.ServerVariable] = 4,
        [TokenKind.ClientCommand] = 4,
    };

    /// <summary>The shading behind sqlcmd command lines (:setvar, :r, !! …): the tool runs them, not the server.</summary>
    public static readonly IImmutableSolidColorBrush CommandShade = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x38, 0x80, 0x80, 0x80));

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

            if (!Colours.TryGetValue(token.Kind, out var colour))
            {
                continue;
            }

            var brush = Brush(colour);
            var italic = token.Kind is TokenKind.LineComment or TokenKind.BlockComment;
            var shaded = token.Kind == TokenKind.ClientCommand;
            ChangeLinePart(Math.Max(token.Start, line.Offset), Math.Min(token.End, line.EndOffset), element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                if (shaded)
                {
                    element.TextRunProperties.SetBackgroundBrush(CommandShade);
                }

                if (italic)
                {
                    element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
                }
            });
        }
    }
}
