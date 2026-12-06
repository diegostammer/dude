using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Dude.App.ViewModels;

namespace Dude.App.Views;

/// <summary>The SQL Server administration tab; it loads when first shown.</summary>
public sealed partial class MsAdminView : UserControl
{
    public MsAdminView()
    {
        AvaloniaXamlLoader.Load(this);

        // A field reached with the keyboard scrolls the form to show it; a field pressed with the mouse does not: the
        // form moving under the pointer between press and release would lose the click (a check box half hidden at the
        // form's edge did not tick).
        var form = this.FindControl<ScrollViewer>("FormScroll")!;
        form.AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer)
            {
                ((Control)e.Source!).BringIntoView();
            }
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as AdminDocument)?.EnsureStarted();
    }
}
