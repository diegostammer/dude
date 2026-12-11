using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The dependency tree of a SQL Server object; it loads when first shown.</summary>
public sealed partial class MsDependenciesView : UserControl
{
    public MsDependenciesView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as AdminDocument)?.EnsureStarted();
    }
}
