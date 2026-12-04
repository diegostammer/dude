using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Dude.Core.Files;

namespace Dude.App.Controls;

/// <summary>Shows Markdown text rendered: headings, paragraphs, lists, quotes, code blocks, rules, bold, italic, code, highlights and links.</summary>
public sealed class MarkdownView : ContentControl
{
    public static readonly StyledProperty<string?> MarkdownProperty = AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    /// <summary>Larger type for reading (reader mode).</summary>
    public static readonly StyledProperty<double> BaseSizeProperty = AvaloniaProperty.Register<MarkdownView, double>(nameof(BaseSize), 13);

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public double BaseSize
    {
        get => GetValue(BaseSizeProperty);
        set => SetValue(BaseSizeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == BaseSizeProperty)
        {
            Content = Render(Markdown ?? string.Empty, BaseSize);
        }
    }

    /// <summary>The rendered blocks, one control each, top to bottom.</summary>
    internal static StackPanel Render(string text, double size)
    {
        var panel = new StackPanel { Spacing = size * 0.6 };
        foreach (var block in Core.Files.Markdown.Parse(text))
        {
            panel.Children.Add(block.Kind switch
            {
                MarkdownBlockKind.Rule => new Border { Height = 1, Background = Brushes.Gray, Margin = new Thickness(0, 4) },
                MarkdownBlockKind.Code => new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80)),
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(4),
                    Child = new SelectableTextBlock { Text = block.Code, FontFamily = new FontFamily("monospace"), FontSize = size, TextWrapping = TextWrapping.Wrap },
                },
                MarkdownBlockKind.Quote => new Border
                {
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 0, 0, 0),
                    Child = Paragraph(block, size, FontStyle.Italic),
                },
                MarkdownBlockKind.Bullet or MarkdownBlockKind.Numbered => new DockPanel
                {
                    Margin = new Thickness(12 + (block.Level * 16), 0, 0, 0),
                    Children = { Marker(block.Marker!, size), Paragraph(block, size) },
                },
                _ => Paragraph(block, size),
            });
        }

        return panel;
    }

    private static TextBlock Marker(string marker, double size)
    {
        var text = new TextBlock { Text = marker, FontSize = size, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(text, Avalonia.Controls.Dock.Left);
        return text;
    }

    private static SelectableTextBlock Paragraph(MarkdownBlock block, double size, FontStyle style = FontStyle.Normal)
    {
        var heading = block.Kind == MarkdownBlockKind.Heading;
        var paragraph = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = heading ? size * (2.0 - (block.Level * 0.15)) : size,
            FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
            FontStyle = style,
            Inlines = [],
        };
        foreach (var span in block.Spans)
        {
            var run = new Run(span.Text);
            switch (span.Style)
            {
                case MarkdownStyle.Bold:
                    run.FontWeight = FontWeight.Bold;
                    break;
                case MarkdownStyle.Italic:
                    run.FontStyle = FontStyle.Italic;
                    break;
                case MarkdownStyle.Code:
                    run.FontFamily = new FontFamily("monospace");
                    break;
                case MarkdownStyle.Highlight:
                    run.Background = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xD3, 0x3D));
                    break;
                case MarkdownStyle.Link:
                    run.TextDecorations = TextDecorations.Underline;
                    run.Foreground = new SolidColorBrush(Color.FromRgb(0x2F, 0x81, 0xF7));
                    break;
            }

            paragraph.Inlines!.Add(run);
        }

        return paragraph;
    }
}
