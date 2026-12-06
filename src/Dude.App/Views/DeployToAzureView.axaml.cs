using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class DeployToAzureView : UserControl
{
    public DeployToAzureView() => AvaloniaXamlLoader.Load(this);
}
