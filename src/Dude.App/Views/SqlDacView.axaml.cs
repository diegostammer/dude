using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class SqlDacView : UserControl
{
    public SqlDacView() => AvaloniaXamlLoader.Load(this);
}
