using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Object search: Enter searches, double-clicking a result shows it in the explorer.</summary>
public sealed partial class FindObjectsView : UserControl
{
    public FindObjectsView() => AvaloniaXamlLoader.Load(this);

    private void OnTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is FindObjectsViewModel search)
        {
            search.SearchCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnResultDoubleTapped(object? sender, TappedEventArgs e) => (DataContext as FindObjectsViewModel)?.LocateCommand.Execute(null);
}
