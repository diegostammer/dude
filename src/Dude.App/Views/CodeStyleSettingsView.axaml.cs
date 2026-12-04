using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class CodeStyleSettingsView : UserControl
{
    public CodeStyleSettingsView() => AvaloniaXamlLoader.Load(this);
}
