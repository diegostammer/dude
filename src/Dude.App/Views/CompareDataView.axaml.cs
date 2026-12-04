using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The comparison of two tables' rows.</summary>
public sealed partial class CompareDataView : UserControl
{
    public CompareDataView() => AvaloniaXamlLoader.Load(this);
}
