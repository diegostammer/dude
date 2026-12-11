using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// The console view's result grids, plan tabs, lists and keys when the view has no console behind it any more, has no
/// window, or is asked for something with nothing chosen.
/// </summary>
public class QueryConsoleViewGridTests
{
    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource { Name = "Grid", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    private static ColumnInfo Column(int ordinal, string name, string type = "text") => new() { Ordinal = ordinal, Name = name, TypeName = type };

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Harness.Pump();
    }

    private static MenuItem Item(ContextMenu menu, string key) => menu.Items.OfType<MenuItem>().First(i => (i.Header as string) == Loc.Instance[key]);

    private static void Key(Control target, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers, Source = target });
        Harness.Pump();
    }

    /// <summary>A console shown in the window with one result tab selected.</summary>
    private static (QueryConsoleViewModel Console, QueryConsoleView View, DataGrid Grid) Shown(Harness h, ResultTabViewModel result)
    {
        var console = h.ViewModel.OpenConsole(Unreachable(h));
        console.Results.Add(result);
        console.SelectedResult = result;
        Harness.Pump();
        var view = h.ViewOf(console);
        var grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible);
        return (console, view, grid);
    }

    [AvaloniaFact]
    public void Copying_values_wrapping_and_revealing_need_a_cell_and_a_console()
    {
        using var h = new Harness();
        var result = new ResultTabViewModel("r", [Column(0, "id", "int"), Column(1, "secret")], "select 1");
        result.Rows.Add([1, "pw"]);
        result.Rows.Add([2, "pw2"]);
        result.Masked.Add(1);
        var (console, view, grid) = Shown(h, result);
        var copies = new List<string>();
        console.CopyRequested += (_, text) => copies.Add(text);
        var menu = grid.ContextMenu!;

        // Nothing selected: no value to copy, the reveal takes the first masked column.
        grid.SelectedItem = null;
        Click(Item(menu, "Console.CopyValue"));
        Click(Item(menu, "Console.RevealColumn"));
        copies.ShouldBeEmpty();

        // A result without rows has no current column: nothing to wrap.
        var empty = new ResultTabViewModel("empty", [Column(0, "secret")], "select 1 where false");
        empty.Masked.Add(0);
        console.Results.Add(empty);
        console.SelectedResult = empty;
        Harness.Pump();
        var emptyGrid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible && g != grid);
        Click(Item(emptyGrid.ContextMenu!, "Console.WrapColumn"));
        Click(Item(emptyGrid.ContextMenu!, "Console.CopyValue"));
        Click(Item(emptyGrid.ContextMenu!, "Console.RevealColumn"));
        empty.WrappedColumns.ShouldBeEmpty();
        console.SelectedResult = result;
        Harness.Pump();

        // A cell: its value, the masked one hidden; its column wrapped.
        grid.SelectedIndex = 0;
        grid.CurrentColumn = grid.Columns[0];
        Click(Item(menu, "Console.CopyValue"));
        Click(Item(menu, "Console.WrapColumn"));
        grid.CurrentColumn = grid.Columns[1];
        Click(Item(menu, "Console.CopyValueQuoted"));
        copies.ShouldBe(["1", "'" + ColumnMasking.Mask + "'"]);
        Click(Item(menu, "Console.RevealColumn"));

        // The view let go of its console: the menu does nothing.
        var tsv = Item(menu, "Table.Copy");
        var export = Item(menu, "Console.Export");
        var value = Item(menu, "Console.CopyValue");
        view.DataContext = null;
        Harness.Pump();
        Click(tsv);
        Click(export);
        Click(value);
        copies.Count.ShouldBe(2);
        view.DataContext = console;
    }

    [AvaloniaFact]
    public void An_editable_grid_copies_by_its_buffer_columns_and_leaves_keys_typed_in_a_cell_to_the_cell()
    {
        using var h = new Harness();
        var result = new ResultTabViewModel("people",
        [
            Column(0, "id", "int") with { IsKey = true, Source = new ColumnSource("public", "people", "id") },
            Column(1, "name") with { Source = new ColumnSource("public", "people", "name") },
        ], "select id, name from people");
        result.Rows.Add([1, "Ann"]);
        result.MakeEditable().ShouldBeTrue();
        var (console, view, grid) = Shown(h, result);
        var copies = new List<string>();
        console.CopyRequested += (_, text) => copies.Add(text);
        grid.SelectedIndex = 0;
        grid.CurrentColumn = grid.Columns[1];
        Click(Item(grid.ContextMenu!, "Console.CopyValue"));
        Click(Item(grid.ContextMenu!, "Console.WrapColumn"));
        copies.ShouldBe(["Ann"]);

        // A key typed into a cell being edited is the cell's: Delete there does not delete the row.
        var u = new User(h);
        grid = view.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible); // the wrap drew the tab anew
        u.ClickCell(grid, 0, "name");
        u.Press(PhysicalKey.F2);
        u.Press(PhysicalKey.Delete);
        u.Press(PhysicalKey.Z);
        u.Press(PhysicalKey.Escape);
        result.Buffer!.Rows.ShouldHaveSingleItem(); // the row is still there: the keys went to the cell

        // The result made editable again: its tab is drawn anew.
        result.Buffer.RevertAll();
        result.MakeEditable().ShouldBeTrue();
        Harness.Pump();
    }

    [AvaloniaFact]
    public void Links_without_a_follower_plans_without_a_console_and_every_result_change_redraw_the_tab()
    {
        using var h = new Harness();
        var result = new ResultTabViewModel("links", [Column(0, "site__format__link")], "select 1");
        result.Rows.Add(["https://example.org"]);
        var (console, view, _) = Shown(h, result);
        var link = view.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "https://example.org");
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // nobody follows links of this result
        Harness.Pump();

        // Each property of a result that the tab shows redraws it.
        result.Title = "renamed";
        result.IsPinned = true;
        result.ShowFieldTypes = true;
        result.ShowChart = true;
        result.WrapText = true;
        result.ToggleWrap(0);
        result.Filter = "x";
        Harness.Pump();

        // The comparison list (one other tab to offer) and the settings, with the console there.
        view.FindControl<TabItem>("HistoryTab")!.IsSelected = true; // the list is on the local history tab
        Harness.Pump();
        var compare = view.FindControl<ComboBox>("CompareWith")!;
        compare.ItemsSource = new[] { "other tab" };
        compare.IsDropDownOpen = true;
        Harness.Pump();
        compare.IsDropDownOpen = false;
        h.Services.Settings.Save();
        Harness.Pump();

        // A plan tab: copied, saved, or not asked for a file; then without a console.
        var plan = new ResultTabViewModel("plan", new PlanViewModel(new Dude.Sdk.Plans.QueryPlan(new Dude.Sdk.Plans.PlanNode("Seq Scan"), "raw", "text")), "select 1");
        console.Results.Add(plan);
        console.SelectedResult = plan;
        Harness.Pump();
        var planView = view.GetVisualDescendants().OfType<PlanView>().First(p => p.IsEffectivelyVisible);
        var copy = planView.FindControl<Button>("CopyPlan")!;
        var save = planView.FindControl<Button>("SavePlan")!;
        void Press(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Harness.Pump();
        }

        console.SaveFile = null;
        Press(save);
        console.SaveFile = (_, _) => Task.FromResult<string?>(null);
        Press(save);
        console.SaveFile = (_, _) => Task.FromResult<string?>(string.Empty);
        Press(save);
        console.Output.ShouldNotContain(o => o.StartsWith(Loc.Instance.Format("Plan.Saved", string.Empty), StringComparison.Ordinal));
        view.DataContext = null;
        Harness.Pump();
        Press(copy);
        Press(save);
        view.DataContext = console;

        // Settings changed just before the console left: the redraw that follows has no console to refresh.
        h.Services.Settings.Save();
        view.DataContext = null;
        Harness.Pump();
    }

    [AvaloniaFact]
    public void Lists_combos_settings_and_keys_of_a_view_without_a_console_do_nothing()
    {
        using var h = new Harness();
        var view = new QueryConsoleView();
        var window = new Window { Width = 800, Height = 600, Content = view };
        window.Show();
        Harness.Pump();

        // Log and schema lists filled by hand, the comparison combo opened, the settings changed.
        var log = view.FindControl<ListBox>("LogList")!;
        log.ItemsSource = new[] { new ConsoleLogRow(DateTimeOffset.Now, Dude.Core.History.RunStatus.Succeeded, 1, 1, "select 1", 0) };
        log.SelectedIndex = 0;
        log.SelectedIndex = -1;
        var schemas = view.FindControl<ListBox>("SchemaList")!;
        schemas.ItemsSource = new[] { new ConsoleSchemaChoice("public", 3) };
        schemas.SelectedIndex = 0;
        schemas.SelectedIndex = -1;
        view.FindControl<TabItem>("HistoryTab")!.IsSelected = true; // the list is on the local history tab
        Harness.Pump();
        var compare = view.FindControl<ComboBox>("CompareWith")!;
        compare.ItemsSource = new[] { "other tab" };
        compare.IsDropDownOpen = true;
        Harness.Pump();
        compare.IsDropDownOpen = false;
        h.Services.Settings.Save();
        Harness.Pump();

        // Keys reach the editor with nothing to act on.
        var editor = view.GetVisualDescendants().OfType<TextEditor>().First();
        Key(editor.TextArea, Avalonia.Input.Key.Tab);
        Key(editor.TextArea, Avalonia.Input.Key.Back);
        Key(editor.TextArea, Avalonia.Input.Key.V, KeyModifiers.Control);
        window.Close();
    }

    [AvaloniaFact]
    public void A_console_view_out_of_any_window_cannot_copy_paste_or_focus_and_extra_carets_take_only_plain_keys()
    {
        using var h = new Harness();
        h.Services.Settings.Current.Editor.StripCodeOnPaste = true;
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h)) { Text = "select 1, 2" };
        var view = new QueryConsoleView { DataContext = console };
        Harness.Pump();
        console.CopyLog(); // no window: no clipboard
        console.FocusResults();
        Harness.Pump();
        var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault() ?? view.FindControl<TextEditor>("Editor")!;
        Key(editor.TextArea, Avalonia.Input.Key.V, KeyModifiers.Control);
        editor.Text.ShouldBe("select 1, 2");

        // Extra carets: plain Back, Delete and Escape act; with a modifier or another key they do not.
        console.AddCaret(8);
        Key(editor.TextArea, Avalonia.Input.Key.Back, KeyModifiers.Shift);
        Key(editor.TextArea, Avalonia.Input.Key.A);
        console.ExtraCarets.Count.ShouldBe(1);
        Key(editor.TextArea, Avalonia.Input.Key.Delete);
        Key(editor.TextArea, Avalonia.Input.Key.Back);
        Key(editor.TextArea, Avalonia.Input.Key.Escape);
        console.ExtraCarets.ShouldBeEmpty();

        // Tab with a selection, with a modifier, and off any template's name.
        Key(editor.TextArea, Avalonia.Input.Key.Tab, KeyModifiers.Shift);
        editor.Select(0, 3);
        Key(editor.TextArea, Avalonia.Input.Key.Tab);
    }

    [AvaloniaFact]
    public void Outline_entries_past_the_text_are_not_folded()
    {
        using var h = new Harness();
        var console = h.ViewModel.OpenConsole(Unreachable(h), "select 1\nfrom t;");
        h.ViewOf(console);
        console.Outline.Add(new OutlineItem(1, 0, 9999, "gone"));
        console.SqlCmdMode = !console.SqlCmdMode; // the dialect changes: the folds are made again
        Harness.Pump();
        console.Outline.Remove(console.Outline[^1]);
    }

    [AvaloniaFact]
    public void An_inline_result_outside_the_text_views_window_keeps_its_place()
    {
        var block = new Border();
        QueryConsoleView.HangUnderLine(block, new TextBlock());
        block.RenderTransform.ShouldBeNull();
    }
}
