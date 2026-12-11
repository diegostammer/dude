using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The search tabs' quiet edges: nothing typed, nothing loaded, an unreachable server, nobody listening, views of another document.</summary>
[Collection(PostgresUiCollection.Name)]
public class SearchEdgeTests(PostgresUi pg)
{
    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    private static DbObject Model()
    {
        var db = new DbObject(ObjectKind.Database, "db");
        var table = db.Add(new DbObject(ObjectKind.Schema, "s")).Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "untyped")); // read without its type
        table.Add(new DbObject(ObjectKind.Column, "name") { Column = new ColumnDetails("text", true, 2) });
        return db;
    }

    [AvaloniaFact]
    public async Task Nothing_typed_searches_nothing()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        await u.ExpandSource(h, "Shop");
        u.Click(u.Find<Button>(T("Search.Objects")));
        var search = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindObjectsViewModel>();
        u.TypeInto(T("Search.Text"), "  ");
        u.Click(u.Find<Button>(T("Search.Find")));
        search.Results.ShouldBeEmpty();
        search.Status.ShouldBeNull();

        // Other keys in the search box only type.
        u.Click(u.Find<TextBox>(T("Search.Text")));
        u.Press(PhysicalKey.A);
        search.Results.ShouldBeEmpty();

        u.ChooseFromMenu(u.TreeRow("Shop"), T("Search.FindData"));
        var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
        u.Click(u.Find<Button>(T("Search.FindData")));
        find.IsBusy.ShouldBeFalse();
        find.Results.ShouldBeEmpty();
        find.Status.ShouldBeNull();

        // An exact, case-sensitive search compares the values as they are.
        u.TypeInto(T("Search.Value"), "Ada");
        u.Pick(T("Search.Mode"), "Exact");
        u.Check(T("Search.CaseSensitive"));
        find.Preview.ShouldContain("name = 'Ada'");
    }

    [AvaloniaFact]
    public async Task Data_search_without_a_loaded_tree_or_a_server_finds_nothing_and_says_why()
    {
        using var h = new Harness();
        var source = Unreachable(h);
        new FindInDataViewModel(h.Services, source, () => null).Columns().ShouldBeEmpty();

        var find = new FindInDataViewModel(h.Services, source, Model) { Text = "x" };
        find.Columns().Select(c => c.Column.Name).ShouldBe(["name"], "a column of no known type is neither text nor number");
        await find.SearchCommand.ExecuteAsync(null);
        find.StatusIsError.ShouldBeTrue();
        find.Status.ShouldNotBeNullOrEmpty();

        // Nobody listens for a match to open.
        find.Selected = new DataMatch("s", "t", "name", 1);
        find.OpenMatch();
        find.Selected = null;
        find.OpenMatch();
    }

    [AvaloniaFact]
    public async Task The_schema_chooser_loads_once_ticks_the_shown_schemas_and_reports_an_unreachable_server()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        var unreachable = new SchemaScopeViewModel(h.Services, explorer, Unreachable(h));
        await unreachable.EnsureLoadedAsync();
        unreachable.Status.ShouldNotBeNullOrEmpty();

        var source = pg.Add(h) with { VisibleSchemas = ["sales"] };
        var scope = new SchemaScopeViewModel(h.Services, explorer, source);
        await scope.EnsureLoadedAsync();
        await scope.EnsureLoadedAsync(); // loaded once
        scope.Schemas.Single(s => s.Name == "sales").IsChecked.ShouldBeTrue();
        scope.Schemas.Single(s => s.Name == "public").IsChecked.ShouldBeFalse();
        scope.Schemas.Count(s => s.Name == "sales").ShouldBe(1);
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
        ViewAttach.Cycle(h, () => new SchemaScopeView(), "not a document");
        var main = h.Window.Content;
        try
        {
            h.Window.Content = new FindObjectsView { DataContext = "not a document" };
            Harness.Pump();
            u.Click(u.Find<TextBox>(T("Search.Text")));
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
