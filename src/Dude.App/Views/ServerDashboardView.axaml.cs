using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>A server's headline numbers with small charts, and every counter it reports.</summary>
public sealed partial class ServerDashboardView : UserControl
{
    public ServerDashboardView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as MonitorDocument)?.EnsureStarted();
    }
}
