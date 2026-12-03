using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class DataSourceEditorView : UserControl
{
    public DataSourceEditorView() => AvaloniaXamlLoader.Load(this);
}
