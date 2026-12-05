using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The Projects tool window; double-clicking a file opens it (comparisons and publish profiles in their tools).</summary>
public sealed partial class SqlProjectsToolView : UserControl
{
    public SqlProjectsToolView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<TreeView>("ProjectTree")!.AddHandler(DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is SqlProjectsToolViewModel tool)
        {
            tool.OpenNode(tool.Selected);
        }
    }
}
