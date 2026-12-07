using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Editing;

namespace Dude.App.Tests;

/// <summary>
/// The data editor's view on its own: without its editor it ignores a double-click, Enter in the filter and the
/// picture button; with one, the grid counts as focused only in a window, on the grid and not in a text box, and a
/// picture is saved only to a file the user picks.
/// </summary>
public sealed class TableEditorViewEdgeTests
{
    private static readonly DataSource Nowhere = new() { Name = "Nowhere", Host = "127.0.0.1", Port = 1, Database = "none", User = "nobody", PasswordSource = PasswordSource.None };

    private static Window Show(Control content)
    {
        var window = new Window { Content = content, Width = 900, Height = 600 };
        window.Show();
        Harness.Pump();
        return window;
    }

    [AvaloniaFact]
    [Feature("GRID-0031", "GRID-0024")]
    public void Without_its_editor_the_view_ignores_a_double_click_enter_and_the_picture_button()
    {
        using var h = new Harness();
        var view = new TableEditorView();
        var window = Show(view);

        // A double-click on the grid (its panels, unbound, cover it, so the presses go to the grid itself).
        var grid = view.FindControl<DataGrid>("Grid")!;
        var mouse = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var left = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        grid.RaiseEvent(new PointerPressedEventArgs(grid, mouse, window, default, 0, left, KeyModifiers.None, 2));
        grid.RaiseEvent(new PointerReleasedEventArgs(grid, mouse, window, default, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        Harness.Pump();
        var where = view.FindControl<TextBox>("WhereBox")!;
        foreach (var key in new[] { Key.A, Key.Enter })
        {
            var press = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
            where.RaiseEvent(press);
            press.Handled.ShouldBeFalse();
        }

        view.FindControl<Button>("SaveMapButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Close();
    }

    [AvaloniaFact]
    [Feature("GRID-0031", "GRID-0199")]
    public void The_grid_is_focused_only_in_a_window_and_a_picture_needs_a_file()
    {
        using var h = new Harness();
        var editor = new TableEditorViewModel(h.Services, Nowhere, new TableRef(null, "t"));
        var view = new TableEditorView { DataContext = editor };
        editor.IsGridFocused.ShouldBeFalse("the view is in no window");

        var window = Show(view);
        var grid = view.FindControl<DataGrid>("Grid")!;
        grid.Focus();
        Harness.Pump();
        editor.IsGridFocused.ShouldBeTrue();
        view.FindControl<TextBox>("WhereBox")!.Focus();
        Harness.Pump();
        editor.IsGridFocused.ShouldBeFalse("typing a filter");

        // The picture button: nobody to ask for a file, then no file picked.
        var save = view.FindControl<Button>("SaveMapButton")!;
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var asked = 0;
        editor.PickFile = _ =>
        {
            asked++;
            return Task.FromResult<string?>(null);
        };
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Harness.Pump();
        asked.ShouldBe(1);
        window.Close();
    }
}
