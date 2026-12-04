using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

public sealed partial class TerminalToolView : UserControl
{
    public TerminalToolView()
    {
        AvaloniaXamlLoader.Load(this);
        var input = this.FindControl<TextBox>("TerminalInput")!;
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && DataContext is TerminalToolViewModel terminal)
            {
                terminal.Send();
                e.Handled = true;
            }
        };
        var output = this.FindControl<TextBox>("TerminalOutput")!;
        output.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                output.CaretIndex = output.Text?.Length ?? 0; // follow the newest output
            }
        };
    }
}
