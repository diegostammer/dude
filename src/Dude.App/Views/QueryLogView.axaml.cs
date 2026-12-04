using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class QueryLogView : UserControl
{
    public QueryLogView() => AvaloniaXamlLoader.Load(this);
}
