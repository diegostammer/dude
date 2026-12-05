using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class TemplateExplorerToolView : UserControl
{
    public TemplateExplorerToolView()
    {
        AvaloniaXamlLoader.Load(this);

        // A double-click on a template opens it, as its Open button does.
        this.FindControl<TreeView>("TemplateTree")!.DoubleTapped += (_, _) => (DataContext as TemplateExplorerToolViewModel)?.Open();
    }
}
