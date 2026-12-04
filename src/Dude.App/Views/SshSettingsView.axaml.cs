using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class SshSettingsView : UserControl
{
    public SshSettingsView() => AvaloniaXamlLoader.Load(this);
}
