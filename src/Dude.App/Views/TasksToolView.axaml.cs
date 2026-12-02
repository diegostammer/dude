using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class TasksToolView : UserControl
{
    public TasksToolView() => AvaloniaXamlLoader.Load(this);
}
