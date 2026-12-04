using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The schema chooser of a data source; it loads the schema names when first shown.</summary>
public sealed partial class SchemaScopeView : UserControl
{
    public SchemaScopeView() => AvaloniaXamlLoader.Load(this);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = (DataContext as SchemaScopeViewModel)?.EnsureLoadedAsync();
    }
}
