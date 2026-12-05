using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlSearchUiTests(MySqlServerUi my) : MySqlSearchUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbSearchUiTests(MySqlServerUi my) : MySqlSearchUiTestsBase(my, mariaDb: true);

/// <summary>
/// Finding things on MySQL and MariaDB as a user does: objects by name, values in the data (every match mode, regular
/// expressions, non-text columns), the databases a data source shows, filters, virtual objects, dragging to a console.
/// </summary>
public abstract class MySqlSearchUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static TextBlock Cell(Harness h, string grid, string text) =>
        h.Window.GetVisualDescendants().OfType<DataGrid>().Single(g => g.Name == grid && g.IsEffectivelyVisible)
            .GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == text && t.IsEffectivelyVisible);

    private static async Task Find(User u, FindInDataViewModel find, string what)
    {
        u.Click(u.Find<Button>(T("Search.FindData")));
        await Until(() => !find.IsBusy, what);
        find.StatusIsError.ShouldBeFalse(find.Status);
    }

    [AvaloniaFact]
    [Feature("EXPL-0109", "EXPL-0111", "EXPL-0141")]
    public async Task Objects_are_found_by_name_and_in_routine_comments()
    {
        var db = await My.NewDatabaseAsync("find", """
            CREATE TABLE customer_orders (id INT PRIMARY KEY, order_total DECIMAL(8,2));
            CREATE FUNCTION compute_total() RETURNS INT DETERMINISTIC COMMENT 'sums every basket' RETURN 1;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Click(u.Find<Button>(T("Search.Objects")));
            var search = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindObjectsViewModel>();
            u.TypeInto(T("Search.Text"), "order_total");
            u.Click(u.Find<Button>(T("Search.Find")));
            await Until(() => search.Results.Count > 0, "the results");
            search.Results.ShouldContain(r => r.Name == "order_total" && r.Kind == "Column" && r.Location.EndsWith($"{db}.customer_orders", StringComparison.Ordinal));
            u.Pick(T("Search.Mode"), "Regex");
            u.TypeInto(T("Search.Text"), "^customer_.*s$");
            u.Press(PhysicalKey.Enter);
            search.Results.Select(r => r.Name).ShouldContain("customer_orders");
            u.Pick(T("Search.Mode"), "Contains");
            u.Check(T("Search.InComments"));
            u.TypeInto(T("Search.Text"), "basket");
            u.Press(PhysicalKey.Enter);
            search.Results.Single().Name.ShouldBe("compute_total");
            u.DoubleClick(Cell(h, "ResultsGrid", "compute_total"));
            h.ViewModel.Factory.Explorer.Selected.ShouldBeOfType<ObjectNode>().Label.ShouldBe("compute_total");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0069", "EXPL-0070", "EXPL-0071", "EXPL-0072", "EXPL-0170", "EXPL-0171")]
    public async Task Values_are_found_in_mysql_data_by_every_match_mode()
    {
        var db = await My.NewDatabaseAsync("data", """
            CREATE TABLE notes (id INT PRIMARY KEY, body TEXT, code VARCHAR(10) COLLATE utf8mb4_bin, amount INT UNSIGNED, kind ENUM('Needle', 'hay'), extra JSON);
            INSERT INTO notes VALUES (1, 'find the needle here', 'NEEDLE', 42, 'Needle', '{"tag": "needle"}'), (2, 'nothing', 'hay', 7, 'hay', NULL),
              (3, 'needle', 'x_1', 42, 'hay', '{"n": 1}');
            CREATE TABLE others (id INT, label VARCHAR(30));
            INSERT INTO others VALUES (1, 'a needle too');
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(u.TreeRow("notes"), T("Search.FindData"));
            var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            find.Target.ShouldBe($"{db}.notes");

            // Contains: case-insensitive whatever the collation; ENUM and JSON columns are text.
            u.TypeInto(T("Search.Value"), "needle");
            u.Click(u.Find<Expander>(T("Search.Preview")));
            find.Preview.ShouldContain($"FROM {db}.notes WHERE LOWER(body) LIKE LOWER('%needle%') LIMIT 100");
            await Find(u, find, "the search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 2L), ("code", 1L), ("kind", 1L), ("extra", 1L)]);
            h.Screenshot(MariaDb ? "mariadb-search-data" : "mysql-search-data");
            u.Check(T("Search.CaseSensitive"));
            await Find(u, find, "the case-sensitive search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "extra"]);
            u.Check(T("Search.CaseSensitive"), false);
            u.Pick(T("Search.Mode"), "Exact");
            await Find(u, find, "the exact search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("body", 1L), ("code", 1L), ("kind", 1L)]);
            u.Pick(T("Search.Mode"), "StartsWith");
            await Find(u, find, "the starts-with search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "code", "kind"]);
            u.Pick(T("Search.Mode"), "EndsWith");
            await Find(u, find, "the ends-with search");
            find.Results.Select(r => r.Column).ShouldContain("body");
            u.Pick(T("Search.Mode"), "Pattern");
            u.TypeInto(T("Search.Value"), "x\\_%");
            await Find(u, find, "the pattern search");
            find.Results.Select(r => r.Column).ShouldBe(["code"]);

            // REGEXP, case-insensitive and then case-sensitive.
            u.Pick(T("Search.Mode"), "Regex");
            u.TypeInto(T("Search.Value"), "^nee+dle$");
            await Find(u, find, "the regular expression search");
            find.Results.Select(r => r.Column).ShouldBe(["body", "code", "kind"]);
            u.Check(T("Search.CaseSensitive"));
            await Find(u, find, "the case-sensitive regular expression search");
            find.Results.Select(r => r.Column).ShouldBe(["body"]);
            u.Check(T("Search.CaseSensitive"), false);

            // Number columns, then every column (JSON and numbers cast to text).
            u.Pick(T("Search.Mode"), "Contains");
            u.TypeInto(T("Search.Value"), "42");
            u.Pick(T("Search.Columns"), T("Search.NumberColumns"));
            find.Preview.ShouldContain("amount = 42");
            await Find(u, find, "the number search");
            find.Results.Select(r => (r.Column, r.Count)).ShouldBe([("amount", 2L)]);
            u.Pick(T("Search.Columns"), T("Search.AllColumns"));
            u.TypeInto(T("Search.Value"), "tag");
            find.Preview.ShouldContain("LOWER(CAST(amount AS CHAR)) LIKE");
            await Find(u, find, "the all-columns search");
            find.Results.Select(r => r.Column).ShouldBe(["extra"]);

            // Double-clicking a match opens the table filtered to it.
            u.DoubleClick(Cell(h, "MatchesGrid", "extra"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is TableEditorViewModel { IsBusy: false, Buffer: not null }, "the filtered table");
            var editor = (TableEditorViewModel)h.ViewModel.Factory.ActiveDocument!;
            editor.Where.ShouldBe(MariaDb ? "LOWER(extra) LIKE LOWER('%tag%')" : "LOWER(CAST(extra AS CHAR)) LIKE LOWER('%tag%')", "MariaDB's JSON is text");
            editor.Rows.Count.ShouldBe(1);

            // The whole database, and the whole data source.
            u.ChooseFromMenu(u.TreeRow(db), T("Search.FindData"));
            find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            u.TypeInto(T("Search.Value"), "needle");
            await Find(u, find, "the database search");
            find.Results.Select(r => r.Table).ShouldBe(["notes", "notes", "notes", "notes", "others"], ignoreOrder: true);
            u.ChooseFromMenu(u.TreeRow("Shop"), T("Search.FindData"));
            find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInDataViewModel>();
            u.TypeInto(T("Search.Value"), "a needle too");
            u.Pick(T("Search.Mode"), "Exact");
            await Find(u, find, "the data source search");
            find.Results.Single().Schema.ShouldBe(db);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0022", "EXPL-0107", "EXPL-0155")]
    public async Task The_databases_shown_are_chosen_and_filtered()
    {
        var prefix = $"sco_{Guid.NewGuid():N}"[..12];
        await My.SqlAsync($"CREATE DATABASE {prefix}_a; CREATE DATABASE {prefix}_b; CREATE TABLE {prefix}_a.a_x (id INT); CREATE TABLE {prefix}_a.a_y (id INT); CREATE TABLE {prefix}_a.keep (id INT);", null);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var shop = await u.ExpandSource(h, "Shop");

            // Only the databases ticked or matched show.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Scope.Choose"));
            var scope = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SchemaScopeViewModel>();
            await Until(() => scope.Schemas.Count > 0, "the database list");
            scope.Schemas.Select(s => s.Name).ShouldContain($"{prefix}_a");
            u.Click(u.Find<Button>(T("Scope.None")));
            u.TypeInto(T("Scope.Patterns"), $"{prefix}_*");
            u.Click(u.Find<Button>(T("Scope.Save")));
            await Until(() => shop is { IsLoading: false, Model: not null } && !h.Nodes().Any(n => n.Label == "shop"), "the reload");
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Kind == Sdk.Metadata.ObjectKind.Schema).Select(n => n.Label).ShouldBe([$"{prefix}_a", $"{prefix}_b"]);

            // A filter on one database, from the tree.
            u.ChooseFromMenu(u.TreeRow($"{prefix}_a"), T("Filters.Here"));
            u.Answer("a_%");
            u.Answer("a_y");
            u.Open($"{prefix}_a");
            u.Open(T("Explorer.Tables"));
            h.Nodes().OfType<ObjectNode>().Where(n => n.Model.Parent?.Name == $"{prefix}_a").Select(n => n.Label).ShouldBe(["a_x"]);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.SqlAsync($"DROP DATABASE IF EXISTS {prefix}_a; DROP DATABASE IF EXISTS {prefix}_b;", null);
        }
    }

    [AvaloniaFact]
    [Feature("EXPL-0074", "EXPL-0076", "EXPL-0077", "EDIT-0080")]
    public async Task Virtual_objects_and_dragged_tables_work_on_mysql()
    {
        var db = await My.NewDatabaseAsync("virt", """
            CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(20));
            CREATE TABLE orders (id INT PRIMARY KEY, customer_id INT, total DECIMAL(8,2));
            INSERT INTO customers VALUES (1, 'Ada');
            INSERT INTO orders VALUES (1, 1, 10.5);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = My.Add(h);
            await u.ExpandSource(h, "Shop");
            u.Open(db);
            u.Open(T("Explorer.Tables"));

            // A virtual foreign key, a virtual column queried in a console.
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.AddKey"));
            u.Answer($"customer_id -> {db}.customers(id)");
            u.Open("orders");
            u.OpenGroup(h, "orders", T("Explorer.ForeignKeys"));
            h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "orders_customer_id_vfk").IsVirtual.ShouldBeTrue();
            u.ChooseFromMenu(u.TreeRow("orders_customer_id_vfk"), T("Virtual.GoToReferenced"));
            h.ViewModel.Factory.Explorer.Selected.ShouldBeOfType<ObjectNode>().Model.Name.ShouldBe("customers");
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.AddColumn"));
            u.Answer("doubled");
            u.Answer("total * 2");
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Virtual.Menu"), T("Virtual.Query"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel, "the console");
            var query = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
            query.Text.ShouldContain("(total * 2) AS doubled");
            u.Click(h.In<Button>(query, T("Console.RunScript")));
            await Until(() => !query.IsRunning && query.Results.Count == 1, "the virtual column");
            query.Results[0].Rows[0][^1]!.ToString().ShouldBe("21.00");

            // A virtual view of a MySQL monitoring query; opening it runs the query.
            u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.More"), T("Virtual.AddView"));
            u.Answer("processes");
            u.Answer("SELECT ID, USER FROM information_schema.PROCESSLIST");
            u.Open(T("Explorer.Views"));
            u.ChooseFromMenu(u.TreeRow("processes"), T("Explorer.Open"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is QueryConsoleViewModel { Text: "SELECT ID, USER FROM information_schema.PROCESSLIST" }, "the view's console");

            // A table dragged from the tree onto a console: its name, or a SELECT of it with Ctrl.
            var console = h.ViewModel.OpenConsole(source);
            var editor = h.EditorOf(console);
            var drag = ExplorerToolView.DragKey(h.Nodes().OfType<ObjectNode>().Single(n => n.Label == "customers"));
            drag.ShouldBe($"object:{source.Id:N}:{db}.customers");
            u.Drag(u.TreeRow("customers"), QueryConsoleUserExtensions.ObjectDrag(source.Id, $"{db}.customers"), editor);
            console.Text.ShouldBe($"{db}.customers");
            u.Write(h, console, string.Empty);
            h.DropOn(editor, QueryConsoleUserExtensions.ObjectDrag(source.Id, $"{db}.customers"), RawInputModifiers.Control);
            console.Text.ShouldBe($"SELECT * FROM {db}.customers;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the dragged table's rows");
            console.Results[0].Rows.Count.ShouldBe(1);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
