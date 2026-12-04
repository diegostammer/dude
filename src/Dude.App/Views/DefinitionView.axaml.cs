using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using AvaloniaEdit;
using Dude.App.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>An object's DDL, read-only and coloured as SQL.</summary>
public sealed partial class DefinitionView : UserControl
{
    private readonly TextEditor _editor;

    public DefinitionView()
    {
        AvaloniaXamlLoader.Load(this);
        _editor = this.FindControl<TextEditor>("Editor")!;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DefinitionDocumentViewModel document)
        {
            document.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DefinitionDocumentViewModel.Text))
                {
                    _editor.Text = document.Text;
                }
            };
            _editor.Text = document.Text;
            _editor.TextArea.TextView.LineTransformers.Clear();
            _editor.TextArea.TextView.LineTransformers.Add(new SqlColorizer(document.Dialect));
        }
    }
}
