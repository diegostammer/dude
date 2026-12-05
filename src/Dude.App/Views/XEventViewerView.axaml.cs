using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The events of a session or of .xel files; it reads them while shown and keeps the selected event in view.</summary>
public sealed partial class XEventViewerView : UserControl
{
    public XEventViewerView()
    {
        AvaloniaXamlLoader.Load(this);
        foreach (var grid in new[] { this.FindControl<DataGrid>("Events")!, this.FindControl<DataGrid>("Counters")! })
        {
            grid.SelectionChanged += (_, _) =>
            {
                if (grid.SelectedItem is { } item)
                {
                    grid.ScrollIntoView(item, null);
                }
            };
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is XEventViewerViewModel viewer)
        {
            viewer.EnsureStarted();
            viewer.Shown(true);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as XEventViewerViewModel)?.Shown(false);
    }
}
