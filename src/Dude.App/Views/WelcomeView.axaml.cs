using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class WelcomeView : UserControl
{
    public WelcomeView() => AvaloniaXamlLoader.Load(this);
}
