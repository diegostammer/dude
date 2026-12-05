using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>Starts, stops and checks a MySQL server and edits its options file.</summary>
public sealed partial class MySqlServerControlView : UserControl
{
    public MySqlServerControlView() => AvaloniaXamlLoader.Load(this);
}
