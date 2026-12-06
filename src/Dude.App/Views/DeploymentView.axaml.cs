using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class DeploymentView : UserControl
{
    public DeploymentView() => AvaloniaXamlLoader.Load(this);
}
