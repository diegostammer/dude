using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The server's variables; a double-click on one edits its value.</summary>
public sealed partial class ServerVariablesView : UserControl
{
    private int _clicks;

    public ServerVariablesView()
    {
        AvaloniaXamlLoader.Load(this);
        var grid = this.FindControl<DataGrid>("VariablesGrid")!;
        grid.AddHandler(PointerPressedEvent, (_, e) => _clicks = e.ClickCount, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(PointerReleasedEvent, OnVariableReleased, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as MonitorDocument)?.EnsureStarted();
    }

    /// <summary>A double-click on a variable starts editing its value.</summary>
    private void OnVariableReleased(object? sender, Avalonia.Input.PointerReleasedEventArgs e)
    {
        if (_clicks >= 2 && DataContext is ServerVariablesViewModel { HasSelection: true, IsSystem: true })
        {
            var box = this.FindControl<TextBox>("NewValueBox")!;
            box.Focus();
            box.SelectAll();
            _clicks = 0;
        }
    }
}
