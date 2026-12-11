using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class FirewallRuleView : UserControl
{
    public FirewallRuleView() => AvaloniaXamlLoader.Load(this);
}
