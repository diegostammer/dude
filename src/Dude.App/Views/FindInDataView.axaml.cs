using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Data search: double-clicking a match opens the table filtered to it.</summary>
public sealed partial class FindInDataView : UserControl
{
    public FindInDataView() => AvaloniaXamlLoader.Load(this);

    private void OnMatchDoubleTapped(object? sender, TappedEventArgs e) => (DataContext as FindInDataViewModel)?.OpenMatchCommand.Execute(null);
}
