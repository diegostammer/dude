using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>The "Connect to Azure Storage" tab.</summary>
public sealed partial class AzureStorageView : UserControl
{
    public AzureStorageView() => AvaloniaXamlLoader.Load(this);
}
