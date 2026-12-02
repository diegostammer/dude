using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class LogToolView : UserControl
{
    public LogToolView() => AvaloniaXamlLoader.Load(this);
}
