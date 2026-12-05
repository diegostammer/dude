using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

public sealed partial class AuditLogView : UserControl
{
    public AuditLogView() => AvaloniaXamlLoader.Load(this);
}
