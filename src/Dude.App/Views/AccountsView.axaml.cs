using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class AccountsView : UserControl
{
    public AccountsView() => AvaloniaXamlLoader.Load(this);
}
