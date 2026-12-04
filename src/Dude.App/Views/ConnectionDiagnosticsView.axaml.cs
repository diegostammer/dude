using Avalonia;
using Avalonia.Controls;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The connection diagnosis tab: result, what to check, the details, run again and copy the report.</summary>
public partial class ConnectionDiagnosticsView : UserControl
{
    public ConnectionDiagnosticsView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as ConnectionDiagnosticsViewModel)?.EnsureStarted();
    }
}
