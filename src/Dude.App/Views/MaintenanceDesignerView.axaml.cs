using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Dude.App.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The maintenance plan designer: a toolbox whose tasks are dragged onto the subplan's canvas.</summary>
public sealed partial class MaintenanceDesignerView : UserControl
{
    private PointerPressedEventArgs? _pressed;

    private Point _pressedAt;

    public MaintenanceDesignerView()
    {
        AvaloniaXamlLoader.Load(this);
        var toolbox = this.FindControl<ItemsControl>("Toolbox")!;
        toolbox.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _pressed = e;
            _pressedAt = e.GetPosition(this);
        }, RoutingStrategies.Tunnel);
        toolbox.AddHandler(PointerMovedEvent, OnToolboxMoved, RoutingStrategies.Tunnel);
        toolbox.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ((AdminDocument)DataContext!).EnsureStarted(); // a tab's view is shown with its document
    }

    /// <summary>A task of the toolbox dragged past a few pixels starts a drag the canvas takes.</summary>
    private async void OnToolboxMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || Point.Distance(e.GetPosition(this), _pressedAt) < 6)
        {
            return;
        }

        _pressed = null;
        var item = new DataTransferItem();
        item.Set(MaintenanceCanvas.TaskFormat, (string)((Control)pressed.Source!).DataContext!);
        var data = new DataTransfer();
        data.Add(item);
        await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy).ConfigureAwait(true);
    }
}
