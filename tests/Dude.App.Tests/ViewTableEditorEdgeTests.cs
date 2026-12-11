using System.Reflection;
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
/// The data editor's view at its edges: buttons, keys and column moves without an editor; with one, the window's focus,
/// clipboard and launcher reached only once the view is in a window (the headless launcher opens nothing).
/// </summary>
public class ViewTableEditorEdgeTests
{
    private static void Click(Control view, string name) => view.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Reorder(DataGrid grid, string name) =>
        typeof(DataGrid).GetMethod("OnColumnReordered", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grid, [new DataGridColumnEventArgs(new DataGridTextColumn { Tag = name })]);

    private static KeyEventArgs Key(Avalonia.Input.Key key) => new() { RoutedEvent = InputElement.KeyDownEvent, Key = key };

    [AvaloniaFact]
    [Feature("GRID-0001")]
    public async Task The_view_acts_only_with_an_editor_and_reaches_the_window_only_inside_one()
    {
        using var h = new Harness();
        var view = new TableEditorView();
        var grid = view.FindControl<DataGrid>("Grid")!;
        var where = view.FindControl<TextBox>("WhereBox")!;

        // No editor: the buttons, Enter in the filter and a column moved do nothing.
        Click(view, "CompareButton");
        Click(view, "KeyButton");
        var enter = Key(Avalonia.Input.Key.Enter);
        where.RaiseEvent(enter);
        enter.Handled.ShouldBeFalse();
        Reorder(grid, "id");

        // An editor, the view in no window: no focus, clipboard or launcher to reach; nobody asks what to compare or key on.
        var source = h.Services.DataSources.Save(new DataSource { Name = "Here", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var table = new TableEditorViewModel(h.Services, source, new TableRef("public", "t"));
        view.DataContext = table;
        table.GridFocus().ShouldBeFalse();
        await table.WriteClipboard!("nowhere");
        (await table.ReadClipboard!()).ShouldBeNull();
        (await table.Launch!("https://example.org")).ShouldBeFalse();
        Click(view, "CompareButton");
        Click(view, "KeyButton");
        Reorder(grid, "id");
        var other = Key(Avalonia.Input.Key.A);
        where.RaiseEvent(other);
        other.Handled.ShouldBeFalse();

        // In a window: its focus (a text box is not the grid), clipboard and launcher.
        var window = new Window { Content = view };
        window.Show();
        Harness.Pump();
        table.GridFocus().ShouldBeFalse();
        where.Focus();
        Harness.Pump();
        table.GridFocus().ShouldBeFalse();
        grid.Focus();
        Harness.Pump();
        table.GridFocus().ShouldBeTrue();
        await table.WriteClipboard!("copied");
        (await table.ReadClipboard!()).ShouldBe("copied");
        (await table.Launch!("https://example.org")).ShouldBeFalse();
        (await table.Launch!(Path.Combine(h.Root, "a.txt"))).ShouldBeFalse();
        window.Close();
    }
}
