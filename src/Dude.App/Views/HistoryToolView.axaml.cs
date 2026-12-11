using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class HistoryToolView : UserControl
{
    public HistoryToolView()
    {
        AvaloniaXamlLoader.Load(this);

        // Double-clicking an entry opens it in a console, or runs it (Settings → Execution).
        this.FindControl<ListBox>("HistoryList")!.DoubleTapped += (_, _) => ((HistoryToolViewModel)DataContext!).Activate();
    }
}
