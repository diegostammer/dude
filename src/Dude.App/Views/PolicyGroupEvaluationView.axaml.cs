using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>Policies of one server evaluated on every server of a group, with a line per server and per target.</summary>
public sealed partial class PolicyGroupEvaluationView : UserControl
{
    public PolicyGroupEvaluationView() => AvaloniaXamlLoader.Load(this);
}
