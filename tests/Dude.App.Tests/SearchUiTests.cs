using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>Finding objects by name, finding values in data, and choosing the schemas a data source shows — as a user does it.</summary>
[Collection(PostgresUiCollection.Name)]
public class SearchUiTests(PostgresUi pg)
{
    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    /// <summary>The cell of a result grid showing <paramref name="text"/>.</summary>
    private static TextBlock Cell(Harness h, string grid, string text) =>
        h.Window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == grid && g.IsEffectivelyVisible)
            .GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && t.IsEffectivelyVisible);

    private static void Search(User u, string text)
    {
        u.TypeInto(T("Search.Text"), text);
        u.Press(PhysicalKey.Enter);
    }

    [AvaloniaFact]
    [Feature("EXPL-0109", "EXPL-0111", "EXPL-0141", "EXPL-0223", "EXPL-0089", "EXPL-0108", "EXPL-0122", "EXPL-0124")]
    public async Task Objects_are_found_by_part_of_the_name_fuzzily_by_regex_and_in_comments_and_shown_in_the_tree()
    {
        var schema = Unique("find");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.customer_orders (id int PRIMARY KEY, order_total numeric);
            CREATE FUNCTION {schema}.compute_total() RETURNS int LANGUAGE sql AS 'SELECT 1';
            COMMENT ON FUNCTION {schema}.compute_total() IS 'sums every basket';
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            pg.Add(h, "Other");
            await u.ExpandSource(h, "Shop");
            u.Click(u.Find<Button>(T("Search.Objects")));
            var search = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindObjectsViewModel>();

            u.TypeInto(T("Search.Text"), "order_total");
            u.Click(u.Find<Button>(T("Search.Find")));
            await Until(() => search.Results.Count > 0, "the results");
            search.Results.ShouldContain(r => r.Name == "order_total" && r.Kind == "Column" && r.Location == $"shop.{schema}.customer_orders");
            h.Screenshot("search-objects");

            u.Pick(T("Search.Mode"), "Fuzzy");
            Search(u, "cmputtl");
            search.Results.First().Name.ShouldBe("compute_total");

            u.Pick(T("Search.Mode"), "Regex");
            Search(u, "^customer_.*s$");
            search.Results.Select(r => r.Name).ShouldContain("customer_orders");
            Search(u, "(");
            search.StatusIsError.ShouldBeTrue();

            u.Pick(T("Search.Mode"), "Exact");
            Search(u, "CUSTOMER_ORDERS");
            search.Results.Select(r => r.Name).ShouldContain("customer_orders");
            u.Check(T("Search.CaseSensitive"));
            Search(u, "CUSTOMER_ORDERS");
            search.Results.ShouldBeEmpty();
            u.Check(T("Search.CaseSensitive"), false);

            u.Pick(T("Search.Mode"), "Contains");
            Search(u, "basket");
            search.Results.ShouldBeEmpty();
            u.Check(T("Search.InComments"));
            Search(u, "basket");
            search.Results.Single().Name.ShouldBe("compute_total");
            u.Check(T("Search.InComments"), false);

            u.Pick(T("Search.Kind"), T("Explorer.Functions"));
            Search(u, "total");
            search.Results.Select(r => r.Name).ShouldBe(["compute_total"]);
            u.Pick(T("Search.Kind"), T("Search.AllKinds"));

            // Recent searches come back with a click.
            u.Click(u.Find<Button>("order_total"));
            search.Text.ShouldBe("order_total");

            // A data source not loaded yet is searched after loading it; the scope narrows to one data source.
            u.Pick(T("Search.Scope"), "Other");
            Search(u, "customer_orders");
            search.Results.ShouldBeEmpty();
            u.Check(T("Search.LoadOthers"));
            Search(u, "customer_orders");
            await Until(() => search.Results.Count > 0, "the other data source's results");
            search.Results.ShouldAllBe(r => r.DataSource == "Other");
            u.Pick(T("Search.Scope"), T("Search.AllSources"));

            // Double-clicking a result selects the object in the explorer.
            Search(u, "order_total");
            u.DoubleClick(Cell(h, "ResultsGrid", "order_total"));
            var selected = h.ViewModel.Factory.Explorer.Selected.ShouldBeOfType<ObjectNode>();
            selected.Label.ShouldBe("order_total");
            selected.Parent!.IsExpanded.ShouldBeTrue();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0069", "EXPL-0070", "EXPL-0071", "EXPL-0072", "EXPL-0152", "EXPL-0176")]
    public async Task Values_are_found_in_the_data_with_match_modes_column_kinds_and_a_preview()
    {
        var schema = Unique("data");
        await ExplorerUiTests.Sql(pg, $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.notes (id int PRIMARY KEY, body text, code varchar(10), amount int);
            INSERT INTO {schema}.notes VALUES (1, 'find the needle here', 'NEEDLE', 42), (2, 'nothing', 'hay', 7), (3, 'needle', 'x_1', 42);
            CREATE TABLE {schema}.others (id int, label text);
            INSERT INTO {schema}.others VALUES (1, 'a needle too');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(schema);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("notes"), T("Search.FindData"));
            var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            find.Target.ShouldBe($"{schema}.notes");

            u.TypeInto(T("Search.Value"), "needle");
            u.Click(u.Find<Expander>(T("Search.Preview")));
            find.Preview.ShouldContain($"FROM {schema}.notes WHERE body ILIKE '%needle%' LIMIT 100");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 2L), ("code", 1L)]);
            h.Screenshot("search-data");

            u.Check(T("Search.CaseSensitive"));
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the case-sensitive search");
            find.Results.Select(r => r.Column).ShouldBe(["body"]);
            u.Check(T("Search.CaseSensitive"), false);

            u.Pick(T("Search.Mode"), "Exact");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the exact search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 1L), ("code", 1L)]);
            u.Check(T("Search.CaseSensitive"));
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the exact case-sensitive search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 1L)]);
            u.Check(T("Search.CaseSensitive"), false);
            u.Pick(T("Search.Mode"), "StartsWith");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the starts-with search");
            find.Results.Select(r => r.Count).ShouldBe([1L, 1L]);
            u.Pick(T("Search.Mode"), "EndsWith");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the ends-with search");
            find.Results.Select(r => r.Column).ShouldContain("body");
            u.Pick(T("Search.Mode"), "Pattern");
            u.TypeInto(T("Search.Value"), "x\\_%");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the pattern search");
            find.Results.Select(r => r.Column).ShouldBe(["code"]);

            // Number columns, all columns and the limit per column.
            u.Pick(T("Search.Mode"), "Contains");
            u.TypeInto(T("Search.Value"), "42");
            u.Pick(T("Search.Columns"), T("Search.NumberColumns"));
            find.Preview.ShouldContain("amount = 42");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the number search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("amount", 2L)]);
            u.TypeInto(u.Find<TextBox>(T("Search.Limit")), "1");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the limited search");
            find.Results.Single().Count.ShouldBe(1L);
            u.Pick(T("Search.Columns"), T("Search.AllColumns"));
            u.TypeInto(T("Search.Value"), "1");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the all-columns search");
            find.Results.Select(r => r.Column).ShouldContain("code");

            // Double-clicking a match opens the table filtered to it.
            u.DoubleClick(Cell(h, "MatchesGrid", "code"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is TableEditorViewModel { IsBusy: false, Buffer: not null }, "the filtered table");
            var editor = (TableEditorViewModel)h.ViewModel.Factory.ActiveDocument!;
            editor.Where.ShouldBe("code ILIKE '%1%'");
            editor.Rows.Count.ShouldBe(1);

            // The whole schema, and the whole data source.
            u.ChooseFromMenu(u.TreeRow(schema), T("Search.FindData"));
            find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            u.TypeInto(T("Search.Value"), "needle");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the schema search");
            find.Results.Select(r => r.Table).ShouldBe(["notes", "notes", "others"], ignoreOrder: true);
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Search.FindData"));
            find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            find.Target.ShouldBe("Shop");
            u.TypeInto(T("Search.Value"), "a needle too");
            u.Pick(T("Search.Mode"), "Exact");
            u.Click(u.Find<Button>(T("Search.FindData")));
            await Until(() => !find.IsBusy, "the data source search");
            find.Results.Single().Schema.ShouldBe(schema);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0022", "EXPL-0066", "EXPL-0023", "EXPL-0024", "EXPL-0048", "EXPL-0142")]
    public async Task The_schemas_a_data_source_shows_are_ticked_or_matched_by_patterns()
    {
        var prefix = Unique("sco");
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {prefix}_a; CREATE SCHEMA {prefix}_b; CREATE SCHEMA {prefix}_c;");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            var shop = await u.ExpandSource(h, "Shop");
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Scope.Choose"));
            var scope = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaScopeViewModel>();
            await Until(() => scope.Schemas.Count > 0, "the schema list");
            scope.Schemas.Select(s => s.Name).ShouldContain($"{prefix}_a");
            scope.Summary.ShouldBe(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("Scope.Summary"), scope.Schemas.Count, scope.Schemas.Count));

            // Tick none, then one schema by hand, plus a pattern.
            u.Click(u.Find<Button>(T("Scope.None")));
            u.Check($"{prefix}_a");
            u.TypeInto(T("Scope.Patterns"), $"{prefix}_c*");
            scope.Summary.ShouldStartWith("2 ");
            h.Screenshot("schema-scope");
            u.Click(u.Find<Button>(T("Scope.Save")));
            await Until(() => shop is { IsLoading: false, Model: not null }, "the reload");
            h.Services.DataSources.Find(shop.Source.Id)!.VisibleSchemas.ShouldBe([$"{prefix}_a", $"{prefix}_c*"]);
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Schema).Select(n => n.Label).ShouldBe([$"{prefix}_a", $"{prefix}_c"]);

            // A regular expression.
            u.Click(u.Find<Button>(T("Scope.None")));
            u.TypeInto(T("Scope.Patterns"), $"/^{prefix}_[ab]$/");
            u.Click(u.Find<Button>(T("Scope.Save")));
            await Until(() => shop is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == $"{prefix}_b"), "the reload");
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Schema).Select(n => n.Label).ShouldBe([$"{prefix}_a", $"{prefix}_b"]);

            // Everything again.
            u.TypeInto(T("Scope.Patterns"), string.Empty);
            u.Click(u.Find<Button>(T("Scope.All")));
            u.Click(u.Find<ListBox>(T("Scope.Schemas")));
            u.Click(u.Find<Button>(T("Scope.Save")));
            await Until(() => shop is { IsLoading: false, Model: not null } && h.Nodes().Any(n => n.Label == "sales"), "the reload");
            h.Services.DataSources.Find(shop.Source.Id)!.VisibleSchemas.ShouldBeEmpty();
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {prefix}_a; DROP SCHEMA {prefix}_b; DROP SCHEMA {prefix}_c;");
        }
    }
}
