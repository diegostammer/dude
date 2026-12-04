using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The Files tool window; double-clicking a file opens it.</summary>
public sealed partial class FilesToolView : UserControl
{
    public FilesToolView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<TreeView>("FileTree")!.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is FilesToolViewModel { IsFileSelected: true } files)
        {
            files.OpenCommand.Execute(null);
        }
    }
}
