using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class TodoToolView : UserControl
{
    public TodoToolView() => AvaloniaXamlLoader.Load(this);
}
