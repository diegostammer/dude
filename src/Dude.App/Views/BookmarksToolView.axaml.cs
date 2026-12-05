using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class BookmarksToolView : UserControl
{
    public BookmarksToolView()
    {
        AvaloniaXamlLoader.Load(this);

        // A double-click goes to the bookmark, as its Go to button does.
        this.FindControl<ListBox>("BookmarkList")!.DoubleTapped += (_, _) => ((BookmarksToolViewModel)DataContext!).GoTo();
    }
}
