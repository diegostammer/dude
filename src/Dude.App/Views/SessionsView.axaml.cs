using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>Sessions with blocking chains, cancel and terminate; a second tab lists locks.</summary>
public sealed partial class SessionsView : UserControl
{
    public SessionsView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as MonitorDocument)?.EnsureStarted();
    }
}
