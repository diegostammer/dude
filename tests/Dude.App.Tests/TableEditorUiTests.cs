using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The data editor operated as a user does: toolbar, keys, header clicks, cell menus and typing into cells.</summary>
[Collection(PostgresUiCollection.Name)]
public class TableEditorUiTests(PostgresUi pg)
{
    /// <summary>A schema of its own with a 120-row table, so other tests' data stays untouched.</summary>
    private static async Task<DataSource> Setup(Harness h, PostgresUi pg, string schema)
    {
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.parts (id serial PRIMARY KEY, name text NOT NULL, price numeric(8,2), qty int, note text);
            INSERT INTO {schema}.parts (name, price, qty) SELECT 'part ' || lpad(i::text, 3, '0'), i * 2, i % 7 FROM generate_series(1, 120) i;
            """);
        return source;
    }

    private static async Task<object?> Scalar(Harness h, DataSource source, string sql)
    {
        var active = h.ViewModel.Factory.ActiveDocument;
        var console = h.ViewModel.OpenConsole(source, sql);
        await console.RunScriptAsync();
        var value = console.Results.Single().Rows.Single()[0];
        h.ViewModel.Factory.CloseDockable(console);
        h.ViewModel.Factory.Show(active!);
        Harness.Pump();
        return value;
    }

    [AvaloniaFact]
    [Feature("GRID-0031", "GRID-0143", "GRID-0097", "GRID-0037", "GRID-0246", "GRID-0022")]
    public async Task Paging_sorting_filtering_and_history_from_the_toolbar_and_keys()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_paging");
        var editor = await u.OpenTable(h, "ed_paging", "parts");
        editor.Rows.Count.ShouldBe(120);
        h.Screenshot("60-table-editor");

        // Rows per page, then the paging buttons.
        u.Pick(T("Table.PageSize"), "100");
        await editor.Loaded();
        editor.Rows.Count.ShouldBe(100);
        u.Click(T("Table.NextPage"));
        await editor.Loaded();
        editor.Rows.Count.ShouldBe(20);
        editor.Offset.ShouldBe(100);
        u.Click(T("Table.PreviousPage"));
        await editor.Loaded();
        editor.Offset.ShouldBe(0);
        u.Click(T("Table.LastPage"));
        await Until(() => editor.Offset == 100 && !editor.IsBusy, "the last page");
        u.Click(T("Table.FirstPage"));
        await Until(() => editor.Offset == 0 && !editor.IsBusy, "the first page");
        u.Click(T("Table.Count"));
        await Until(() => editor.TotalRows == 120, "the count");

        // F5 reloads (a row added meanwhile shows up).
        await h.RunSql(editor.Source, "UPDATE ed_paging.parts SET note = 'fresh' WHERE id = 1");
        u.Click(h.Grid().Cell(0, "id"));
        u.Press(PhysicalKey.F5);
        await Until(() => editor.Rows[0][4] as string == "fresh", "the reload");
        u.Click(T("Table.Reload"));
        await editor.Loaded();

        // Header clicks sort on the server; Shift+click adds a level.
        var grid = h.Grid();
        u.ClickHeader(grid, "price");
        await editor.Loaded();
        u.ClickHeader(grid, "price");
        await editor.Loaded();
        editor.Sort.ShouldBe([new SortKey("price", Descending: true)]);
        editor.Rows[0][1].ShouldBe("part 120");
        u.ClickHeader(grid, "qty", shift: true);
        await editor.Loaded();
        editor.Sort.Count.ShouldBe(2);
        grid.Header("qty").Content.ShouldBe("qty ↑2");

        // WHERE and ORDER BY are applied with Enter.
        u.TypeInto(T("Table.Where"), "qty = 3");
        u.Press(PhysicalKey.Enter);
        await editor.Loaded();
        editor.Rows.Count.ShouldBe(17);
        u.TypeInto(T("Table.OrderBy"), "id DESC");
        u.Press(PhysicalKey.Enter);
        await editor.Loaded();
        editor.Rows[0][0].ShouldBe(115);

        // Back and Forward return to earlier filters, by button and by Alt+Left / Alt+Right.
        u.Click(T("Table.Back"));
        await editor.Loaded();
        editor.OrderBy.ShouldBe(string.Empty);
        editor.Where.ShouldBe("qty = 3");
        u.Click(T("Table.Forward"));
        await editor.Loaded();
        editor.OrderBy.ShouldBe("id DESC");
        u.Click(h.Grid().Cell(0, "id"));
        u.Press(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await editor.Loaded();
        editor.OrderBy.ShouldBe(string.Empty);
        u.Press(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        await editor.Loaded();
        editor.OrderBy.ShouldBe("id DESC");

        u.Click(T("Table.ClearFilter"));
        await editor.Loaded();
        editor.Where.ShouldBeEmpty();
        editor.Rows.Count.ShouldBe(100);

        // Go to row: the toolbar button and Ctrl+G; a row on another page loads that page.
        u.Click(T("Table.GoToRow"));
        await u.AnswerPrompt(h, "110");
        await Until(() => editor.Offset == 100 && editor.CurrentRow?.Row.Values[0] is 110, "row 110");
        u.Press(PhysicalKey.G, RawInputModifiers.Control);
        await u.AnswerPrompt(h, "5");
        await Until(() => editor.Offset == 0 && editor.CurrentRow?.Row.Values[0] is 5, "row 5");
        u.Press(PhysicalKey.G, RawInputModifiers.Control);
        await u.AnswerPrompt(h, "nonsense");
        editor.Status.ShouldBe(T("Table.BadRowNumber"));
        u.Press(PhysicalKey.G, RawInputModifiers.Control);
        await u.AnswerPrompt(h, "500");
        await Until(() => !editor.IsBusy && editor.Status == T("Table.BadRowNumber"), "row 500 to be missing");

        // All rows at once.
        u.Pick(T("Table.PageSize"), T("Table.AllRows"));
        await Until(() => editor.Rows.Count == 120, "all rows");
    }
}
