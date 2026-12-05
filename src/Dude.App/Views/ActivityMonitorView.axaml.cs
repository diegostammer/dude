using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Activity Monitor's tab: it loads when first shown and refreshes while on screen.</summary>
public sealed partial class ActivityMonitorView : UserControl
{
    public ActivityMonitorView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ActivityMonitorViewModel monitor)
        {
            monitor.EnsureStarted();
            monitor.Shown(true);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as ActivityMonitorViewModel)?.Shown(false);
    }
}
