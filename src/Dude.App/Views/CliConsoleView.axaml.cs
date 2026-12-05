using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Dude.App.Views;

/// <summary>A command-line client's tab; the output follows what it prints last.</summary>
public sealed partial class CliConsoleView : UserControl
{
    public CliConsoleView()
    {
        AvaloniaXamlLoader.Load(this);
        var output = this.FindControl<TextBox>("CliOutput")!;
        output.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty)
            {
                output.CaretIndex = output.Text?.Length ?? 0;
            }
        };
    }
}
