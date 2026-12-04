using Avalonia.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>A result in its own tab: its rows read-only (masked values stay masked), or its plan.</summary>
public sealed class ResultDocumentView : UserControl
{
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Content = DataContext is ResultDocumentViewModel document ? QueryConsoleView.ResultBody(document.Result) : null;
    }
}
