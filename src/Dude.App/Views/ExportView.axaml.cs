using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The export dialog: format, file and options, progress and cancel.</summary>
public sealed partial class ExportView : UserControl
{
    public ExportView() => AvaloniaXamlLoader.Load(this);
}
