using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class FileDocumentView : UserControl
{
    public FileDocumentView() => AvaloniaXamlLoader.Load(this);
}
