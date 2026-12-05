using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The SQL Server backup tab; it loads when first shown.</summary>
public sealed partial class MsBackupView : UserControl
{
    public MsBackupView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as AdminDocument)?.EnsureStarted();
    }
}
