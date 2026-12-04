using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Dude.App.ViewModels;
using Dude.Tools.Values;

namespace Dude.App.Views;

/// <summary>The data editor's value panel: the current cell as text, JSON, XML, hex, an image, a time or an array.</summary>
public sealed partial class ValuePanelView : UserControl
{
    private readonly SelectableTextBlock _highlighted;
    private ValuePanelViewModel? _panel;

    public ValuePanelView()
    {
        AvaloniaXamlLoader.Load(this);
        _highlighted = this.FindControl<SelectableTextBlock>("Highlighted")!;
    }

    /// <summary>Colours of the highlighted view's pieces.</summary>
    internal static IBrush? BrushOf(TokenKind kind) => kind switch
    {
        TokenKind.Tag => Brushes.SteelBlue,
        TokenKind.Attribute => Brushes.MediumPurple,
        TokenKind.String => Brushes.SeaGreen,
        TokenKind.Number => Brushes.DarkOrange,
        TokenKind.Keyword => Brushes.RoyalBlue,
        TokenKind.Comment => Brushes.Gray,
        TokenKind.Punctuation => Brushes.SlateGray,
        _ => null,
    };

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_panel is not null)
        {
            _panel.PropertyChanged -= OnPanelChanged;
        }

        _panel = DataContext as ValuePanelViewModel;
        if (_panel is not null)
        {
            _panel.PropertyChanged += OnPanelChanged;
        }
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ValuePanelViewModel.Tokens))
        {
            _highlighted.Inlines = [.. _panel!.Tokens.Select(t => new Run(t.Text) { Foreground = BrushOf(t.Kind) })];
        }
    }
}
