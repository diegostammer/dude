using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The search tabs' quiet edges: nobody listening, no server known yet, views of another document.</summary>
public class SearchEdgeListenerTests
{
    [AvaloniaFact]
    public void Explorer_search_requests_go_nowhere_without_a_listener_and_a_table_outside_a_schema_is_searched_alone()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var node = new DataSourceNode(explorer, new DataSource { Name = "S", SingleDatabase = true });
        var db = new DbObject(ObjectKind.Database, "db");
        var schema = db.Add(new DbObject(ObjectKind.Schema, "s"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        node.Adopt(db);
        var loose = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "loose"));

        // Nobody listens: nothing happens.
        explorer.FindObjects();
        foreach (var selected in new ExplorerNode[] { node, new ObjectNode(node, null, schema), new ObjectNode(node, null, table), loose })
        {
            explorer.Selected = selected;
            explorer.FindInData();
            explorer.ChooseSchemas();
        }

        // A table outside any schema is searched by its name alone.
        var asked = new List<(DataSourceNode Source, string? Schema, string? Table)>();
        explorer.FindInDataRequested += (_, request) => asked.Add(request);
        explorer.Selected = loose;
        explorer.FindInData();
        asked.ShouldBe([(node, null, "loose")]);
        explorer.Selected = null;
    }

    [AvaloniaFact]
    public void Data_search_uses_the_driver_dialect_until_the_server_is_known_and_opens_nothing_without_a_listener()
    {
        using var h = new Harness();
        var column = new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("text", true, 1) };
        var find = new FindInDataViewModel(h.Services, new DataSource { Name = "S" }, () => null) { Text = "x", Mode = MatchMode.Exact };
        find.Condition(column).ShouldBe("lower(c) = lower('x')");
        find.Server = () => null; // not connected yet
        find.Condition(column).ShouldBe("lower(c) = lower('x')");

        find.Selected = new DataMatch("s", "t", "c", 1);
        find.OpenMatch();
        find.Selected = null;
        find.OpenMatch();
        find.Results.ShouldBeEmpty();
    }

    private static void DoubleTap(Control target)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var press = new PointerEventArgs(InputElement.PointerPressedEvent, target, pointer, target, default, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
        target.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent, press));
    }

    [AvaloniaFact]
    public void Search_views_of_another_document_ignore_keys_and_double_clicks()
    {
        using var h = new Harness();
        var u = new User(h);
        var main = h.Window.Content;
        try
        {
            h.Window.Content = new SchemaScopeView { DataContext = "not a document" };
            Harness.Pump();

            h.Window.Content = new FindObjectsView { DataContext = "not a document" };
            Harness.Pump();
            u.Click(u.Find<TextBox>(T("Search.Text")));
            u.Press(PhysicalKey.A); // other keys only type
            u.Press(PhysicalKey.Enter);
            DoubleTap(u.Find<DataGrid>(T("Search.Results"))); // the empty grid lies under its placeholder

            h.Window.Content = new FindInDataView { DataContext = "not a document" };
            Harness.Pump();
            DoubleTap(u.Find<DataGrid>(T("Search.Results")));
        }
        finally
        {
            h.Window.Content = main;
            Harness.Pump();
        }
    }
}
