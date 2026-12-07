using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class DatabaseOutputToolView : UserControl
{
    public DatabaseOutputToolView()
    {
        AvaloniaXamlLoader.Load(this);

        // A double click on a result opens it in a tab of its own.
        var results = this.FindControl<ListBox>("OutputResults")!;
        results.DoubleTapped += (_, _) =>
        {
            if (DataContext is DatabaseOutputToolViewModel tool && results.SelectedItem is ResultTabViewModel result)
            {
                tool.OpenResult(result);
            }
        };
    }
}
