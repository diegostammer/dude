using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The data editor section at the end of the execution settings page.</summary>
public sealed partial class DataEditorSettingsView : UserControl
{
    public DataEditorSettingsView() => AvaloniaXamlLoader.Load(this);
}
