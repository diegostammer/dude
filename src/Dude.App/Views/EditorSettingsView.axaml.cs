using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class EditorSettingsView : UserControl
{
    public EditorSettingsView() => AvaloniaXamlLoader.Load(this);
}
