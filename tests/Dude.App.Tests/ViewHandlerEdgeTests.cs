using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Sdk.Sessions;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the small views' handlers in one place: a view with its view model or without one (or with another),
/// a listener set or not, a row of the right kind or not, attached to a window or not.
/// </summary>
public class ViewHandlerEdgeTests
{
    private const string Showplan = """<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Constant Scan" LogicalOp="Constant Scan" /></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>""";

    private static void Click(Control view, string name) => view.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static TappedEventArgs DoubleTap(Avalonia.Visual root)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var args = new PointerEventArgs(InputElement.PointerPressedEvent, root, pointer, root, default, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
        return new TappedEventArgs(InputElement.DoubleTappedEvent, args);
    }

    private static Window Show(Control content, object? dataContext = null)
    {
        var window = new Window { Content = content, DataContext = dataContext };
        window.Show();
        Harness.Pump();
        return window;
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_plan_view_copies_saves_and_opens_its_text_only_where_someone_listens()
    {
        using var h = new Harness();
        var plan = new SqlPlanViewModel("p", Showplan).Plan;

        // Not in a window and without listeners: nothing happens.
        var view = new PlanView { DataContext = plan };
        Click(view, "CopyPlan");
        Click(view, "SavePlan");
        Click(view, "OpenPlanRaw");

        // Listeners hear the buttons.
        var heard = new List<string>();
        view.CopyRequested += (_, _) => heard.Add("copy");
        view.SaveRequested += (_, _) => heard.Add("save");
        Click(view, "CopyPlan");
        Click(view, "SavePlan");
        heard.ShouldBe(["copy", "save"]);

        // In a window that is not a main window the text has nowhere to go; in the main window's it opens as a tab.
        var window = Show(view);
        Click(view, "OpenPlanRaw");
        window.Content = null;
        window.Close();
        window = Show(view, h.ViewModel);
        var before = h.ViewModel.Factory.OpenDocuments.Count;
        Click(view, "OpenPlanRaw");
        h.ViewModel.Factory.OpenDocuments.Count.ShouldBe(before + 1);
        window.Close();
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_chart_view_follows_its_chart_and_a_chart_without_a_view_saves_nothing()
    {
        var columns = new[] { new ColumnInfo { Ordinal = 0, Name = "n", TypeName = "int" } };
        var first = new ResultChartViewModel("a", "SELECT 1", columns, [[1]]);
        var second = new ResultChartViewModel("b", "SELECT 2", columns, [[2]]);
        var view = new ResultChartView { DataContext = first };
        view.DataContext = second;
        view.DataContext = "not a chart";
        view.DataContext = null;
        first.CopyImage(); // its view let go of it
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task A_chart_saved_without_a_view_only_says_so()
    {
        var columns = new[] { new ColumnInfo { Ordinal = 0, Name = "n", TypeName = "int" } };
        var chart = new ResultChartViewModel("a", "SELECT 1", columns, [[1]]) { SaveFile = (_, _) => Task.FromResult<string?>("/tmp/nowhere.png") };
        await chart.SaveImageAsync();
        chart.Status.ShouldNotBeNull().ShouldContain("/tmp/nowhere.png");
        var heard = new List<string?>();
        chart.ImageRequested += (_, request) => heard.Add(request.Item2);
        await chart.SaveImageAsync();
        heard.ShouldBe(["/tmp/nowhere.png"]);
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void Tool_views_act_only_with_their_view_model_and_rows_of_their_kind()
    {
        using var h = new Harness();
        var factory = h.ViewModel.Factory;

        // The terminal: Enter without its view model, another key; the output follows its text, even none.
        var terminal = new TerminalToolView();
        var input = terminal.FindControl<TextBox>("TerminalInput")!;
        var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
        input.RaiseEvent(enter);
        enter.Handled.ShouldBeFalse();
        terminal.DataContext = factory.Terminal;
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.A });
        var output = terminal.FindControl<TextBox>("TerminalOutput")!;
        output.Text = "line";
        output.CaretIndex.ShouldBe(4);
        output.Text = null;
        output.CaretIndex.ShouldBe(0);

        // Templates: a double-click without the view model, and with nothing chosen.
        var templates = new TemplateExplorerToolView();
        var tree = templates.FindControl<TreeView>("TemplateTree")!;
        tree.RaiseEvent(DoubleTap(tree));
        templates.DataContext = factory.TemplateExplorer;
        tree.RaiseEvent(DoubleTap(tree));

        // Files: selection and double-clicks without the view model, on a folder, and on a file.
        var files = new FilesToolView();
        var fileTree = files.FindControl<TreeView>("FileTree")!;
        fileTree.RaiseEvent(new SelectionChangedEventArgs(SelectingItemsControl.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
        fileTree.RaiseEvent(DoubleTap(fileTree));
        files.DataContext = factory.Files;
        fileTree.RaiseEvent(new SelectionChangedEventArgs(SelectingItemsControl.SelectionChangedEvent, Array.Empty<object>(), Array.Empty<object>()));
        factory.Files.IsFileSelected.ShouldBeFalse();
        fileTree.RaiseEvent(DoubleTap(fileTree));

        // Output results: a double-click without the view model, on no result, and on a result.
        var outputs = new DatabaseOutputToolView();
        var list = outputs.FindControl<ListBox>("OutputResults")!;
        list.RaiseEvent(DoubleTap(list));
        outputs.DataContext = factory.DatabaseOutputTool;
        list.RaiseEvent(DoubleTap(list));
        var result = new ResultTabViewModel("r", [], "SELECT 1");
        list.ItemsSource = new[] { result };
        list.SelectedItem = result;
        list.RaiseEvent(DoubleTap(list));
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public async Task The_details_pane_and_the_import_view_without_their_view_model_or_a_window()
    {
        using var h = new Harness();

        // Details: a double-click without the pane's view model, then with it but no row chosen.
        var details = new ExplorerDetailsView();
        var grid = details.FindControl<DataGrid>("Grid")!;
        grid.RaiseEvent(DoubleTap(grid));
        var pane = new ExplorerDetailsViewModel(h.ViewModel.Factory.Explorer);
        pane.Columns[^1].IsShown = !pane.Columns[^1].IsShown; // nobody listens yet
        details.DataContext = pane;
        grid.RaiseEvent(DoubleTap(grid));
        var changed = 0;
        pane.ColumnsChanged += (_, _) => changed++;
        pane.Columns[^1].IsShown = !pane.Columns[^1].IsShown;
        changed.ShouldBe(1);

        // The import view reads no clipboard while it is in no window, and the window's when it is.
        var source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, PasswordSource = Dude.Core.Connections.PasswordSource.None });
        var import = new ImportViewModel(h.Services, source, "public", "t");
        var view = new ImportView { DataContext = import };
        (await import.ReadClipboard!()).ShouldBeNull();
        var window = Show(view);
        await window.Clipboard!.SetTextAsync("a,b");
        (await import.ReadClipboard!()).ShouldBe("a,b");
        window.Close();
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void Enter_sends_a_terminal_line_a_details_row_opens_and_focus_in_a_quick_list_selects_it()
    {
        using var h = new Harness();
        var factory = h.ViewModel.Factory;

        // Enter in the terminal with its view model sends the line: here to no shell, which it says.
        var terminal = new TerminalToolView { DataContext = factory.Terminal };
        factory.Terminal.Profile = null;
        var enter = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
        terminal.FindControl<TextBox>("TerminalInput")!.RaiseEvent(enter);
        enter.Handled.ShouldBeTrue();
        factory.Terminal.Output.ShouldContain(Localization.Loc.Instance["Terminal.NoShell"]);

        // A double-click on a row of the details pane goes to its object.
        var details = new ExplorerDetailsView { DataContext = new ExplorerDetailsViewModel(factory.Explorer) };
        var grid = details.FindControl<DataGrid>("Grid")!;
        var folder = new FolderNode("Fleet");
        var row = new DetailRow(folder, "Fleet", "Folder", "Fleet", string.Empty, null, null, string.Empty, string.Empty, string.Empty);
        grid.ItemsSource = new[] { row };
        grid.SelectedItem = row;
        grid.RaiseEvent(DoubleTap(grid));
        factory.Explorer.Selected.ShouldBe(folder);

        // Focus inside a quick list's row selects that quick list; focus on the list itself selects nothing.
        var settings = new SettingsView();
        var quickLists = settings.FindControl<ListBox>("QuickListBox")!;
        var quick = new QuickListRowViewModel("q", "Cmd.NewConsole", string.Empty);
        quickLists.ItemsSource = new[] { quick };
        var window = Show(settings);
        quickLists.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));
        quickLists.SelectedItem.ShouldBeNull();
        quickLists.ContainerFromIndex(0)!.RaiseEvent(new FocusChangedEventArgs(InputElement.GotFocusEvent));
        quickLists.SelectedItem.ShouldBe(quick);
        window.Close();

        // An accessible name with no action key still names its title.
        NameWith.Title.Convert("Welcome", typeof(string), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(": Welcome");
    }

    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void A_shortcut_shown_in_a_menu_is_none_for_no_text()
    {
        var gesture = Converters.Gesture;
        gesture.Convert(null, typeof(KeyGesture), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBeNull();
        gesture.Convert(string.Empty, typeof(KeyGesture), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBeNull();
        gesture.Convert("Ctrl+1", typeof(KeyGesture), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(KeyGesture.Parse("Ctrl+D1"));
    }
}
