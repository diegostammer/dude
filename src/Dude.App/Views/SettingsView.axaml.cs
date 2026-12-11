using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);

        // Typing into a quick list's name, commands or shortcut selects that quick list (for "Remove").
        var quickLists = this.FindControl<ListBox>("QuickListBox")!;
        quickLists.AddHandler(GotFocusEvent, (_, e) =>
        {
            if (((Avalonia.StyledElement)e.Source!).DataContext is QuickListRowViewModel row) // focus is always on an element
            {
                quickLists.SelectedItem = row;
            }
        });
    }
}
