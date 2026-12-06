using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The storage account browser shown in the backup, restore, BACPAC and storage tabs.</summary>
public sealed partial class StorageBrowserView : UserControl
{
    public StorageBrowserView() => AvaloniaXamlLoader.Load(this);
}
