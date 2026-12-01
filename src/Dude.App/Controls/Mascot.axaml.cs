using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Controls;

public sealed partial class Mascot : UserControl
{
    public Mascot() => AvaloniaXamlLoader.Load(this);
}
