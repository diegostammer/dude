using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The schema comparison tab.</summary>
public sealed partial class SchemaCompareView : UserControl
{
    public SchemaCompareView() => AvaloniaXamlLoader.Load(this);
}
