using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class ManagedInstanceLinkView : UserControl
{
    public ManagedInstanceLinkView() => AvaloniaXamlLoader.Load(this);
}
