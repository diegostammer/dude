using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The data editor operated as a user does: toolbar, keys, header clicks, cell menus and typing into cells.</summary>
[Collection(PostgresUiCollection.Name)]
public class TableEditorUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return GridUserExtensions.DropTestSchemas(pg);
    }

    /// <summary>A schema of its own with a 120-row table, so other tests' data stays untouched.</summary>
    private static async Task<DataSource> Setup(Harness h, PostgresUi pg, string schema, string extra = "")
    {
        var source = pg.Add(h);
        await h.RunSql(source, $"""
            DROP SCHEMA IF EXISTS {schema} CASCADE;
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.parts (id serial PRIMARY KEY, name text NOT NULL, price numeric(8,2), qty int, note text);
            INSERT INTO {schema}.parts (name, price, qty) SELECT 'part ' || lpad(i::text, 3, '0'), i * 2, i % 7 FROM generate_series(1, 120) i;
            {extra}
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
    [Feature("GRID-0117", "GRID-0031", "GRID-0143", "GRID-0097", "GRID-0037", "GRID-0246", "GRID-0022")]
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
        u.Button(T("Table.NextPage"));
        await editor.Loaded();
        editor.Rows.Count.ShouldBe(20);
        editor.Offset.ShouldBe(100);
        u.Button(T("Table.PreviousPage"));
        await editor.Loaded();
        editor.Offset.ShouldBe(0);
        u.Button(T("Table.LastPage"));
        await Until(() => editor.Offset == 100 && !editor.IsBusy, "the last page");
        u.Button(T("Table.FirstPage"));
        await Until(() => editor.Offset == 0 && !editor.IsBusy, "the first page");
        u.Button(T("Table.Count"));
        await Until(() => editor.TotalRows == 120, "the count");

        // F5 reloads (a row added meanwhile shows up).
        await h.RunSql(editor.Source, "UPDATE ed_paging.parts SET note = 'fresh' WHERE id = 1");
        u.Click(h.Grid().Cell(0, "id"));
        u.Press(PhysicalKey.F5);
        await Until(() => editor.Rows[0][4] as string == "fresh", "the reload");
        u.Button(T("Table.Reload"));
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

        // Back and Forward return to earlier filters, by button and by Alt+Shift+Left / Alt+Shift+Right.
        u.Button(T("Table.Back"));
        await editor.Loaded();
        editor.OrderBy.ShouldBe(string.Empty);
        editor.Where.ShouldBe("qty = 3");
        u.Button(T("Table.Forward"));
        await editor.Loaded();
        editor.OrderBy.ShouldBe("id DESC");
        u.Click(h.Grid().Cell(0, "id"));
        u.Press(PhysicalKey.ArrowLeft, RawInputModifiers.Alt | RawInputModifiers.Shift);
        await editor.Loaded();
        editor.OrderBy.ShouldBe(string.Empty);
        u.Press(PhysicalKey.ArrowRight, RawInputModifiers.Alt | RawInputModifiers.Shift);
        await editor.Loaded();
        editor.OrderBy.ShouldBe("id DESC");

        u.Button(T("Table.ClearFilter"));
        await editor.Loaded();
        editor.Where.ShouldBeEmpty();
        editor.Rows.Count.ShouldBe(100);

        // Go to row: the toolbar button and Ctrl+G; a row on another page loads that page.
        u.Button(T("Table.GoToRow"));
        await u.AnswerPrompt(h, "110");
        await Until(() => editor.Offset == 100 && editor.CurrentRow?.Row.Values[0] is 110, "row 110");
        u.Press(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        await u.AnswerPrompt(h, "5");
        await Until(() => editor.Offset == 0 && editor.CurrentRow?.Row.Values[0] is 5, "row 5");
        u.Press(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        await u.AnswerPrompt(h, "nonsense");
        editor.Status.ShouldBe(T("Table.BadRowNumber"));
        u.Press(PhysicalKey.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        await u.AnswerPrompt(h, "500");
        await Until(() => !editor.IsBusy && editor.Status == T("Table.BadRowNumber"), "row 500 to be missing");

        // All rows at once.
        u.Pick(T("Table.PageSize"), T("Table.AllRows"));
        await Until(() => editor.Rows.Count == 120, "all rows");
    }

    private static DataGridRow ShownRow(DataGrid grid, int row)
    {
        var item = grid.ItemsSource!.Cast<object>().ElementAt(row);
        grid.ScrollIntoView(item, null);
        Harness.Pump();
        return grid.GetVisualDescendants().OfType<DataGridRow>().First(r => r.DataContext == item && r.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    [Feature("DATA-0070", "DATA-0003", "DATA-0011", "DATA-0012", "DATA-0016", "DATA-0052", "DATA-0060", "DATA-0084", "DATA-0045", "GRID-0099", "GRID-0146", "GRID-0196", "IOEX-0013")]
    public async Task Cells_are_edited_by_typing_menus_and_shortcuts_then_submitted()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_edit");
        var editor = await u.OpenTable(h, "ed_edit", "parts");
        var grid = h.Grid();

        // Typing into a cell stages an edit: the cell is tinted, the tooltip shows the original, the count goes up.
        u.EditCell(grid, 0, "note", "hello");
        await Until(() => editor.Rows[0][4] as string == "hello", "the edit");
        editor.Rows[0].Tips[4].ShouldBe(string.Format(T("Table.Original"), "NULL"));
        editor.ChangeCountText.ShouldBe(string.Format(T("Table.PendingCount"), 1));
        ShownRow(grid, 0).Classes.ShouldContain("modified");
        h.Screenshot("61-table-editor-edited");

        // Undo and Redo: toolbar buttons and keys (with the grid focused).
        u.Button(T("Table.Undo"));
        editor.Rows[0][4].ShouldBeNull();
        u.Button(T("Table.Redo"));
        editor.Rows[0][4].ShouldBe("hello");
        u.ClickCell(grid, 0, "id");
        u.Press(PhysicalKey.Z, RawInputModifiers.Control);
        editor.Rows[0][4].ShouldBeNull();
        u.Press(PhysicalKey.Y, RawInputModifiers.Control);
        editor.Rows[0][4].ShouldBe("hello");
        u.Press(PhysicalKey.Z, RawInputModifiers.Control);
        u.Press(PhysicalKey.Z, RawInputModifiers.Control | RawInputModifiers.Shift);
        editor.Rows[0][4].ShouldBe("hello");

        // NULL, DEFAULT and a SQL expression from the menu and Ctrl+Alt+N; Revert from the menu.
        u.ClickCell(grid, 1, "price");
        u.Press(PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Alt);
        editor.Rows[1][2].ShouldBeNull();
        u.ChooseFromCellMenu(grid, 2, "qty", T("Table.SetNull"));
        editor.Rows[2][3].ShouldBeNull();
        u.ChooseFromCellMenu(grid, 2, "qty", T("Table.SetDefault"));
        editor.Rows[2].Pending[3].ShouldBe("DEFAULT");
        u.ChooseFromCellMenu(grid, 3, "note", T("Table.SetExpression"));
        await u.AnswerPrompt(h, "upper('x')");
        editor.Rows[3].Pending[4].ShouldBe("upper('x')");
        u.ChooseFromCellMenu(grid, 3, "note", T("Table.Revert"));
        editor.Rows[3].State.ShouldBe(RowState.Unchanged);

        // Rows: Alt+Insert, the toolbar, the menu, Ctrl+D and Delete.
        var count = editor.Rows.Count;
        u.Press(PhysicalKey.Insert, RawInputModifiers.Alt);
        editor.Rows.Count.ShouldBe(count + 1);
        u.Button(T("Table.AddRow"));
        u.ChooseFromCellMenu(grid, 5, "name", T("Table.AddRow"));
        editor.Rows.Count.ShouldBe(count + 3);
        u.ClickCell(grid, 10, "name");
        u.Button(T("Table.Duplicate"));
        u.ClickCell(grid, 10, "name");
        u.Press(PhysicalKey.D, RawInputModifiers.Control);
        u.ChooseFromCellMenu(grid, 10, "name", T("Table.Duplicate"));
        editor.Rows.Count.ShouldBe(count + 6);
        editor.Rows.Count(r => r.State == RowState.Inserted).ShouldBe(6);
        u.ClickCell(grid, 20, "name");
        u.Press(PhysicalKey.Delete);
        editor.Rows[20].State.ShouldBe(RowState.Deleted);
        ShownRow(grid, 20).Classes.ShouldContain("deleted");
        u.ClickCell(grid, 21, "name");
        u.Button(T("Table.Delete"));
        u.ChooseFromCellMenu(grid, 22, "name", T("Table.Delete"));
        editor.Rows.Count(r => r.State == RowState.Deleted).ShouldBe(3);
        ShownRow(grid, editor.Rows.ToList().FindIndex(r => r.State == RowState.Inserted)).Classes.ShouldContain("inserted");

        // Revert all, then a real change: the preview shows the SQL, Submit saves it.
        u.Button(T("Table.RevertAll"));
        editor.HasChanges.ShouldBeFalse();
        u.EditCell(grid, 0, "note", "saved");
        u.ClickCell(grid, 5, "name");
        u.Press(PhysicalKey.Delete);
        var preview = u.Find<Expander>(T("Table.Preview"));
        u.Click(preview.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
        preview.IsExpanded.ShouldBeTrue();
        editor.PreviewText.ShouldNotBeNull().ShouldContain("DELETE FROM ed_edit.parts WHERE id = 6");
        u.Button(T("Table.Submit"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
        editor.Status.ShouldBe(string.Format(T("Table.Submitted"), 2));
        (await Scalar(h, source, "SELECT note || (SELECT count(*) FROM ed_edit.parts) FROM ed_edit.parts WHERE id = 1")).ShouldBe("saved119");

        // Ctrl+Enter submits too; the statements are in the query history.
        u.EditCell(grid, 1, "note", "by key");
        u.ClickCell(grid, 1, "id");
        u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the Ctrl+Enter submit");
        (await Scalar(h, source, "SELECT note FROM ed_edit.parts WHERE id = 2")).ShouldBe("by key");
        u.EditCell(grid, 1, "note", "from the palette");
        u.RunFromPalette(T("Cmd.SubmitChanges"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the palette submit");
        h.Services.History.Search(new Core.History.HistoryQuery { Text = "ed_edit.parts" }).Select(e => e.Origin).ShouldContain("data editor");

        // Copy: Ctrl+C (tab-separated), the menu's TSV, INSERT and JSON; paste with Ctrl+V and the menu.
        u.ClickCell(grid, 0, "name");
        u.Press(PhysicalKey.C, RawInputModifiers.Control);
        await Until(() => h.ClipboardText().Result?.StartsWith("1\tpart 001", StringComparison.Ordinal) == true, "the copied row");
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.CopyInsert"));
        await Until(() => h.ClipboardText().Result?.StartsWith("INSERT INTO ed_edit.parts", StringComparison.Ordinal) == true, "the INSERT");
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.CopyJson"));
        await Until(() => h.ClipboardText().Result?.Contains("\"name\": \"part 001\"", StringComparison.Ordinal) == true, "the JSON");
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.Copy"));
        await Until(() => h.ClipboardText().Result?.StartsWith("1\t", StringComparison.Ordinal) == true, "the TSV");
        await h.SetClipboardText("first\nsecond");
        u.ClickCell(grid, 2, "note");
        u.Press(PhysicalKey.V, RawInputModifiers.Control);
        await Until(() => editor.Rows[2][4] as string == "first" && editor.Rows[3][4] as string == "second", "the paste");
        await h.SetClipboardText("third");
        u.ChooseFromCellMenu(grid, 4, "note", T("Table.Paste"));
        await Until(() => editor.Rows[4][4] as string == "third", "the menu paste");
        u.Button(T("Table.RevertAll"));
    }

    [AvaloniaFact]
    [Feature("DATA-0016", "DATA-0062", "DATA-0018")]
    public async Task Manual_transactions_are_committed_or_rolled_back_from_the_toolbar()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_tx");
        h.Services.DataSources.Save(source with { TransactionMode = Sdk.Sessions.TransactionMode.Manual });
        var editor = await u.OpenTable(h, "ed_tx", "parts");
        var grid = h.Grid();

        // In a manual transaction Submit leaves the change pending; Commit keeps it.
        u.EditCell(grid, 0, "note", "one");
        u.Button(T("Table.Submit"));
        await Until(() => editor.InTransaction && !editor.IsBusy, "the open transaction");
        editor.Status.ShouldBe(string.Format(T("Table.SubmittedPending"), 1));
        h.Screenshot("62-table-editor-transaction");
        u.Button(T("Console.Commit"));
        await Until(() => !editor.InTransaction, "the commit");
        (await Scalar(h, source, "SELECT note FROM ed_tx.parts WHERE id = 1")).ShouldBe("one");

        // Rollback throws the change away.
        u.EditCell(grid, 1, "note", "two");
        u.Button(T("Table.Submit"));
        await Until(() => editor.InTransaction && !editor.IsBusy, "the second transaction");
        u.Button(T("Console.Rollback"));
        await Until(() => !editor.InTransaction && !editor.IsBusy, "the rollback");
        editor.Rows[1][4].ShouldBeNull();

        // Submit and commit does both at once.
        u.EditCell(grid, 2, "note", "three");
        u.Button(T("Table.Submit"));
        await Until(() => editor.InTransaction && !editor.IsBusy, "the third transaction");
        u.EditCell(grid, 3, "note", "four");
        u.Button(T("Table.SubmitCommit"));
        await Until(() => !editor.InTransaction && !editor.IsBusy, "the submit and commit");
        (await Scalar(h, source, "SELECT string_agg(note, ',' ORDER BY id) FROM ed_tx.parts WHERE id IN (3, 4)")).ShouldBe("three,four");
    }

    [AvaloniaFact]
    [Feature("DATA-0043", "DATA-0018", "DATA-0047")]
    public async Task Read_only_sources_views_and_safe_mode_guard_the_grid()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_safe");
        await h.RunSql(source, "CREATE MATERIALIZED VIEW ed_safe.frozen AS SELECT * FROM ed_safe.parts WHERE id < 5;");

        // A read-only data source: edit actions say so instead of editing.
        h.Services.DataSources.Save(source with { ReadOnly = true });
        var editor = await u.OpenTable(h, "ed_safe", "parts");
        editor.CanEdit.ShouldBeFalse();
        var grid = h.Grid();
        u.ClickCell(grid, 0, "name");
        u.Press(PhysicalKey.Delete);
        editor.Status.ShouldBe(T("Table.ReadOnlySource"));
        editor.StatusIsError.ShouldBeTrue();
        u.Press(PhysicalKey.Insert, RawInputModifiers.Alt);
        editor.HasChanges.ShouldBeFalse();
        h.Screenshot("63-table-editor-read-only");

        // Unlocked for a while (from a console), the read-only source can be edited, with confirmations.
        h.Services.Unlocks.Unlock(source.Id, TimeSpan.FromMinutes(5));
        editor.CanEdit.ShouldBeTrue();
        editor.SafeMode.ShouldBe(SafeModeLevel.ConfirmChanges);
        h.Services.Unlocks.Lock(source.Id);
        editor.CanEdit.ShouldBeFalse();

        // Confirm changes: No keeps them pending, Yes saves them.
        h.Services.DataSources.Save(h.Services.DataSources.Find(source.Id)! with { ReadOnly = false, SafeMode = SafeModeLevel.ConfirmChanges });
        u.Button(T("Table.Reload"));
        await editor.Loaded();
        editor.CanEdit.ShouldBeTrue();
        u.EditCell(grid, 0, "note", "careful");
        u.Button(T("Table.Submit"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the confirmation");
        h.ViewModel.Confirm.Message.ShouldContain("UPDATE ed_safe.parts SET note = 'careful'");
        u.Click(u.Find<Button>("ConfirmNo"));
        await Until(() => editor.Status == T("Table.SubmitDeclined"), "the declined submit");
        editor.HasChanges.ShouldBeTrue();
        u.Button(T("Table.Submit"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the second confirmation");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the confirmed submit");

        // Confirm destructive changes: only deletes ask.
        h.Services.DataSources.Save(h.Services.DataSources.Find(source.Id)! with { SafeMode = SafeModeLevel.ConfirmDestructive });
        u.EditCell(grid, 1, "note", "fine");
        u.Button(T("Table.Submit"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the unguarded update");
        u.ClickCell(grid, 2, "name");
        u.Press(PhysicalKey.Delete);
        u.Button(T("Table.Submit"));
        await Until(() => h.ViewModel.Confirm.IsOpen, "the delete confirmation");
        u.Click(u.Find<Button>("ConfirmYes"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the delete");
        (await Scalar(h, source, "SELECT count(*) FROM ed_safe.parts")).ShouldBe(119L);

        // A materialized view cannot be edited.
        var frozen = await u.OpenTable(h, "ed_safe", "frozen", group: "Explorer.MaterializedViews");
        frozen.CanEdit.ShouldBeFalse();
        u.ClickCell(h.Grid(), 0, "name");
        u.Press(PhysicalKey.D, RawInputModifiers.Control);
        frozen.Status.ShouldBe(T("Table.ReadOnly"));
    }

    [AvaloniaFact]
    [Feature("GRID-0024", "GRID-0124", "GRID-0051", "GRID-0052", "GRID-0160", "GRID-0170", "GRID-0103", "GRID-0104", "GRID-0059", "GRID-0090")]
    public async Task Cell_menus_filter_on_the_server_and_on_loaded_rows_and_group_them()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_filter");
        var editor = await u.OpenTable(h, "ed_filter", "parts");
        var grid = h.Grid();

        // Server-side filters from a cell: its value, all but its value, the selected values, text it contains.
        u.ChooseFromCellMenu(grid, 0, "qty", T("Table.FilterValue"));
        await editor.Loaded();
        editor.Where.ShouldBe("qty = 1");
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.ExcludeValue"));
        await editor.Loaded();
        editor.Where.ShouldBe("(qty = 1) AND (name <> 'part 001')");
        editor.Rows.Count.ShouldBe(17);
        u.Button(T("Table.ClearFilter"));
        await editor.Loaded();
        u.ClickCell(grid, 0, "qty");
        u.ClickCell(grid, 2, "qty", RawInputModifiers.Shift);
        u.ChooseFromMenu(grid.Cell(2, "qty"), T("Table.FilterSelected"));
        await editor.Loaded();
        editor.Where.ShouldBe("qty IN (1, 2, 3)");
        u.Button(T("Table.ClearFilter"));
        await editor.Loaded();
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.FilterContains"));
        await u.AnswerPrompt(h, "t 11");
        await Until(() => editor.Rows.Count == 10 && !editor.IsBusy, "the contains filter");
        u.Button(T("Table.ClearFilter"));
        await editor.Loaded();

        // Filters on the loaded rows: a condition per column, and text in any cell.
        u.ChooseFromCellMenu(grid, 0, "price", T("Table.FilterLocal"));
        await u.AnswerPrompt(h, ">200");
        editor.Rows.Count.ShouldBe(20);
        editor.LocalFilterText.ShouldBe("price: >200");
        u.TypeInto(T("Table.QuickFilter"), "part 11");
        editor.Rows.Count.ShouldBe(10);
        h.Screenshot("64-table-editor-local-filters");
        u.Button(T("Table.ClearLocalFilters"));
        editor.Rows.Count.ShouldBe(120);
        editor.QuickFilter.ShouldBeEmpty();

        // Groups: by a column from the menu, statistics of another column, duplicates only, one group's rows.
        u.ChooseFromCellMenu(grid, 0, "qty", T("Table.GroupByColumn"));
        editor.IsGroupsOpen.ShouldBeTrue();
        editor.Groups.Count.ShouldBe(7);
        u.Pick(T("Table.GroupValues"), "price");
        editor.Groups.Single(g => g.Value == "0").Sum.ShouldBe(2142.00m.ToString(System.Globalization.CultureInfo.CurrentCulture));
        u.Pick(T("Table.GroupBy"), "name");
        u.Check(T("Table.DuplicatesOnly"));
        editor.Groups.ShouldBeEmpty();
        u.Check(T("Table.DuplicatesOnly"), false);
        u.Pick(T("Table.GroupBy"), "qty");
        h.Screenshot("65-table-editor-groups");
        var group = editor.Groups.Single(g => g.Value == "3");
        u.Button(group.ShowLabel);
        editor.Rows.Count.ShouldBe(17);
        editor.Rows.ShouldAllBe(r => (int)r.Row.Values[3]! == 3);
        u.Button(T("Table.ClearLocalFilters"));
        u.Toggle(T("Table.Groups"));
        editor.IsPanelOpen.ShouldBeFalse();

        // A heatmap colours a numeric column from low to high.
        u.ChooseFromCellMenu(grid, 0, "price", T("Table.HeatmapToggle"));
        editor.Rows[0].Backgrounds[2].ShouldBe(Tools.Grid.Heatmap.Color(0));
        editor.Rows[^1].Backgrounds[2].ShouldBe(Tools.Grid.Heatmap.Color(1));
        h.Screenshot("66-table-editor-heatmap");
        u.ChooseFromCellMenu(grid, 0, "price", T("Table.HeatmapToggle"));
        editor.Rows[0].Backgrounds[2].ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("GRID-0023", "GRID-0088", "GRID-0093", "GRID-0158", "GRID-0041", "GRID-0042", "GRID-0043", "GRID-0044", "GRID-0094", "GRID-0118", "GRID-0144", "GRID-0159", "GRID-0068", "GRID-0164", "GRID-0039", "GRID-0244", "GRID-0147", "GRID-0245", "GRID-0098", "GRID-0168")]
    public async Task Columns_are_managed_rows_transposed_and_cells_found()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_columns");
        var editor = await u.OpenTable(h, "ed_columns", "parts");
        var grid = h.Grid();

        // The column manager: hide, show all, pin, move, format and heatmap; fit and reset widths.
        u.Toggle(T("Table.Columns"));
        editor.IsColumnsOpen.ShouldBeTrue();
        u.Check(string.Format(T("Table.ShowColumn"), "note"), false);
        grid.Columns.Select(c => c.Tag).ShouldBe(["id", "name", "price", "qty"]);
        editor.HiddenText.ShouldBe(string.Format(T("Table.HiddenColumns"), 1));
        u.Button(T("Table.ShowAll"));
        grid.Columns.Count.ShouldBe(5);
        u.Check(string.Format(T("Table.PinColumn"), "price"));
        grid.Columns[0].Tag.ShouldBe("price");
        grid.FrozenColumnCount.ShouldBe(1);
        u.Check(string.Format(T("Table.PinColumn"), "price"), false);
        u.Button(string.Format(T("Table.MoveDown"), "id"));
        grid.Columns.Select(c => c.Tag).ShouldBe(["name", "id", "price", "qty", "note"]);
        u.Button(string.Format(T("Table.MoveUp"), "id"));
        grid.Columns[0].Tag.ShouldBe("id");
        u.Pick(string.Format(T("Table.FormatColumn"), "price"), "1,234.50");
        editor.Rows[0].Display[2].ShouldBe(2m.ToString("N2", System.Globalization.CultureInfo.CurrentCulture));
        u.Pick(string.Format(T("Table.FormatColumn"), "qty"), "12.5 %");
        editor.Rows[0].Display[3].ShouldBe("100 %");
        u.Check(string.Format(T("Table.HeatmapColumn"), "qty"));
        editor.Rows[0].Backgrounds[3].ShouldNotBeNull();
        h.Screenshot("67-table-editor-columns");
        u.Button(T("Table.FitColumns"));
        grid.Columns.ShouldAllBe(c => c.Width.IsStar);
        u.Button(T("Table.ResetWidths"));
        grid.Columns.ShouldAllBe(c => c.Width.IsAuto);
        u.Button(T("Table.ClosePanel"));
        editor.IsPanelOpen.ShouldBeFalse();

        // The cell menu hides and pins the current column too.
        u.ChooseFromCellMenu(grid, 0, "note", T("Table.HideColumn"));
        grid.Columns.Count.ShouldBe(4);
        u.ChooseFromCellMenu(grid, 0, "qty", T("Table.PinToggle"));
        grid.Columns[0].Tag.ShouldBe("qty");

        // The transposed view shows columns as rows.
        u.Toggle(T("Table.Transpose"));
        editor.TransposedRows.Select(r => r.Column).ShouldBe(["qty", "id", "name", "price"]);
        var transposed = h.EditorView().FindControl<DataGrid>("TransposedGrid")!;
        u.Click(transposed.GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible));
        transposed.SelectedItem.ShouldBe(editor.TransposedRows[0]);
        h.Screenshot("68-table-editor-transposed");
        u.Toggle(T("Table.Transpose"));

        // Find in the loaded cells: Ctrl+Shift+F, Enter and Shift+Enter, the buttons, Escape.
        u.ClickCell(h.Grid(), 0, "name");
        u.Press(PhysicalKey.F, RawInputModifiers.Control | RawInputModifiers.Shift);
        editor.IsFindOpen.ShouldBeTrue();
        u.Type("part 05");
        u.Press(PhysicalKey.F3); // other keys are left to the text box
        u.Press(PhysicalKey.Enter);
        editor.CurrentRow!.Row.Values[0].ShouldBe(50);
        u.Press(PhysicalKey.Enter);
        editor.CurrentRow!.Row.Values[0].ShouldBe(51);
        u.Press(PhysicalKey.Enter, RawInputModifiers.Shift);
        editor.CurrentRow!.Row.Values[0].ShouldBe(50);
        u.Button(T("Table.FindNext"));
        editor.CurrentRow!.Row.Values[0].ShouldBe(51);
        u.Button(T("Table.FindPrevious"));
        editor.CurrentRow!.Row.Values[0].ShouldBe(50);
        u.TypeInto(T("Table.FindText"), "no such text");
        u.Press(PhysicalKey.Enter);
        editor.FindStatus.ShouldBe(T("Table.NoMatch"));
        u.Press(PhysicalKey.Escape);
        editor.IsFindOpen.ShouldBeFalse();
        u.Button(T("Table.Find"));
        editor.IsFindOpen.ShouldBeTrue();
        u.Button(T("Table.CloseFind"));
        editor.IsFindOpen.ShouldBeFalse();

        // Auto-refresh reloads every few seconds, and stops.
        await h.RunSql(editor.Source, "UPDATE ed_columns.parts SET note = 'later' WHERE id = 1");
        u.Pick(T("Table.AutoRefresh"), TableEditorViewModel.IntervalText(5));
        editor.AutoRefreshSeconds.ShouldBe(5);
        await Until(() => editor.Rows.First(r => (int)r.Row.Values[0]! == 1).Row.Values[4] as string == "later", "the automatic reload", 20);
        u.Pick(T("Table.AutoRefresh"), T("Table.AutoRefreshOff"));
        editor.AutoRefreshSeconds.ShouldBe(0);
    }

    [AvaloniaFact]
    [Feature("GRID-0101", "GRID-0025", "GRID-0054", "GRID-0102", "GRID-0127", "GRID-0167", "GRID-0238", "GRID-0075", "GRID-0145")]
    public async Task Keys_related_rows_and_comparisons()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_links");
        await h.RunSql(source, """
            CREATE TABLE ed_links.owners (id int PRIMARY KEY, name text);
            CREATE TABLE ed_links.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_links.owners, name text);
            CREATE TABLE ed_links.loose (code text, label text);
            INSERT INTO ed_links.owners VALUES (1, 'Ada'), (2, 'Grace');
            INSERT INTO ed_links.pets VALUES (10, 1, 'Rex'), (11, 1, 'Tom'), (12, 2, 'Kit');
            INSERT INTO ed_links.loose VALUES ('a', 'one'), ('b', 'two');
            CREATE TABLE ed_links.parts_copy AS SELECT * FROM ed_links.parts WHERE id <> 7;
            ALTER TABLE ed_links.parts_copy ADD PRIMARY KEY (id);
            UPDATE ed_links.parts_copy SET name = 'changed' WHERE id = 3;
            INSERT INTO ed_links.parts_copy VALUES (500, 'extra', 1, 1, NULL);
            """);

        // A table without a key: the row id identifies rows until the user names key columns.
        var loose = await u.OpenTable(h, "ed_links", "loose");
        loose.KeyText.ShouldBe(string.Format(T("Table.KeyRowId"), "ctid"));
        u.Button(T("Table.ChooseKey"));
        await u.AnswerPrompt(h, "nope");
        loose.Status.ShouldBe(string.Format(T("Table.KeyUnknown"), "nope"));
        u.Button(T("Table.ChooseKey"));
        await u.AnswerPrompt(h, "code");
        await loose.Loaded();
        loose.KeyText.ShouldBe(string.Format(T("Table.KeyVirtual"), "code"));
        u.EditCell(h.Grid(), 0, "label", "uno");
        loose.PreviewText.ShouldNotBeNull().ShouldContain("WHERE code = 'a'");
        u.Button(T("Table.RevertAll"));

        // Related rows: the parent through the foreign key, and back to the children.
        var pets = await u.OpenTable(h, "ed_links", "pets");
        pets.KeyText.ShouldBe(string.Format(T("Table.Key"), "id"));
        u.ClickCell(h.Grid(), 0, "owner_id");
        u.Toggle(T("Table.References"));
        var parent = pets.References.ShouldHaveSingleItem();
        parent.IsParent.ShouldBeTrue();
        h.Screenshot("69-table-editor-references");
        u.Button(parent.Label);
        var owners = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
        owners.Table.Name.ShouldBe("owners");
        await owners.Loaded();
        owners.Where.ShouldBe("id = 1");
        owners.Rows.ShouldHaveSingleItem();
        u.ClickCell(h.Grid(), 0, "name");
        u.Toggle(T("Table.References"));
        var children = owners.References.ShouldHaveSingleItem();
        children.IsParent.ShouldBeFalse();
        u.Button(children.Label);
        await Until(() => pets.Where == "owner_id = 1" && !pets.IsBusy && pets.Rows.Count == 2, "the children in the open pets tab");
        h.ViewModel.Factory.ActiveDocument.ShouldBe(pets);

        // The cell menu opens the referenced row; a cell that refers to nothing says so.
        u.ChooseFromCellMenu(h.Grid(), 1, "owner_id", T("Table.OpenReferenced"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(owners);
        u.ChooseFromCellMenu(h.Grid(), 0, "name", T("Table.OpenReferenced"));
        owners.Status.ShouldBe(T("Table.NoReference"));

        // Compare with another table: rows only on one side and changed rows, matched by the primary key.
        var parts = await u.OpenTable(h, "ed_links", "parts");
        u.Button(T("Table.Compare"));
        await u.AnswerPrompt(h, "ed_links.parts_copy");
        var compare = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<CompareDataViewModel>();
        compare.Right.ShouldBe("ed_links.parts_copy");
        u.Button(T("Compare.Run"));
        await Until(() => !compare.IsBusy && compare.Differences.Count == 3, "the comparison");
        compare.KeyColumns.ShouldBe("id");
        compare.Differences.Select(d => (d.Kind, d.Key)).ShouldBe([(T("Compare.Changed"), "3"), (T("Compare.Removed"), "7"), (T("Compare.Added"), "500")]);
        compare.Summary.ShouldBe(string.Format(T("Compare.Summary"), 118, 1, 1, 1));
        h.Screenshot("70-compare-data");
        var differences = u.Find<DataGrid>(T("Compare.Differences"));
        u.Click(differences.GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible));
        differences.SelectedIndex.ShouldBe(0);
        u.TypeInto(u.Find<TextBox>(T("Compare.Key")), "nope");
        u.Button(T("Compare.Run"));

        await Until(() => compare.SummaryIsError, "the bad key");
        u.TypeInto(u.Find<TextBox>(T("Compare.Right")), "ed_links.missing");
        u.Button(T("Compare.Run"));
        await Until(() => compare.SummaryIsError && compare.Summary!.Contains("missing", StringComparison.Ordinal), "the missing table");
        u.TypeInto(u.Find<TextBox>(T("Compare.Left")), "ed_links.parts");
        parts.Table.Name.ShouldBe("parts");
    }

    [AvaloniaFact]
    [Feature("DATA-0018")]
    public async Task Sensitive_columns_stay_hidden_until_revealed()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_mask", "CREATE TABLE ed_mask.users (id int PRIMARY KEY, name text, password text); INSERT INTO ed_mask.users VALUES (1, 'ada', 's3cret');");
        h.Services.DataSources.Save(source with { ConnectionType = "Production" });
        var editor = await u.OpenTable(h, "ed_mask", "users");
        editor.Watermark.ShouldNotBeNull();
        var grid = h.Grid();
        editor.Rows[0].Display[2].ShouldBe(Core.Connections.ColumnMasking.Mask);
        u.ChooseFromCellMenu(grid, 0, "password", T("Table.Copy"));
        await Until(() => h.ClipboardText().Result?.Contains(Core.Connections.ColumnMasking.Mask, StringComparison.Ordinal) == true, "the masked copy");
        u.Toggle(T("Table.ValuePanel"));
        editor.Value.Text.ShouldBe(Core.Connections.ColumnMasking.Mask);
        editor.Value.CanApply.ShouldBeFalse();
        h.Screenshot("76-table-editor-masked");
        u.ChooseFromCellMenu(grid, 0, "password", T("Console.RevealColumn"));
        editor.Rows[0].Display[2].ShouldBe("s3cret");
        editor.Value.Text.ShouldBe("s3cret");
    }

    [AvaloniaFact]
    [Feature("DATA-0018")]
    public async Task A_data_source_that_cannot_be_reached_is_reported_not_thrown()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        using (var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
        {
            probe.Start();
            source = h.Services.DataSources.Save(source with { Host = "127.0.0.1", Port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port });
            probe.Stop(); // nothing listens there any more
        }

        var editor = h.ViewModel.OpenTable(source, new Sdk.Editing.TableRef("sales", "items"));
        await Until(() => editor.StatusIsError && !editor.IsBusy, "the failed load");
        var before = h.Services.Notifications.History.Count;
        u.Button(T("Table.Reload"));
        await Until(() => !editor.IsBusy && h.Services.Notifications.History.Count > before, "the notification");
        editor.StatusIsError.ShouldBeTrue();
        u.Button(T("Table.Count"));
        await Until(() => h.Services.Notifications.History.Count > before + 1, "the failed count");
        h.Screenshot("77-table-editor-unreachable");
    }

    [AvaloniaFact]
    [Feature("DATA-0082", "DATA-0053", "DATA-0049", "DATA-0025", "DATA-0035", "DATA-0069", "DATA-0014", "DATA-0032", "IOEX-0051", "IOEX-0065", "IOEX-0054")]
    public async Task Typed_editors_referenced_values_and_files_fill_cells()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var source = await Setup(h, pg, "ed_typed", """
            CREATE TYPE ed_typed.mood AS ENUM ('happy', 'sad');
            CREATE TABLE ed_typed.owners (id int PRIMARY KEY, name text);
            INSERT INTO ed_typed.owners VALUES (1, 'Ada'), (2, 'Grace');
            CREATE TABLE ed_typed.t (id int PRIMARY KEY, kind ed_typed.mood, ok boolean, born date, qty int, owner_id int REFERENCES ed_typed.owners, data bytea);
            INSERT INTO ed_typed.t VALUES (1, 'happy', true, '2026-01-02', 5, 1, '\x0102');
            """);
        var editor = await u.OpenTable(h, "ed_typed", "t");
        var grid = h.Grid();

        // Drop-downs for enums and booleans, a date picker, a number box.
        void Edit<TEditor>(string column, Action<TEditor> type)
            where TEditor : Control
        {
            u.ClickCell(grid, 0, column);
            u.Press(PhysicalKey.F2);
            type(u.Find<TEditor>(column));
            u.Press(PhysicalKey.Enter);
        }

        Edit<ComboBox>("kind", c => u.Pick(c, "sad"));
        editor.Rows[0][1].ShouldBe("sad");
        Edit<ComboBox>("ok", c => u.Pick(c, "NULL"));
        editor.Rows[0][2].ShouldBeNull();
        Edit<CalendarDatePicker>("born", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "2026-05-06"));
        editor.Rows[0][3].ShouldBe("2026-05-06");
        Edit<NumericUpDown>("qty", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "42"));
        editor.Rows[0][4].ShouldBe("42");
        h.Screenshot("78-typed-editors");

        // A foreign key's values come from the referenced table, filtered by text.
        u.ClickCell(grid, 0, "owner_id");
        u.Toggle(T("Table.ValuePanel"));
        await Until(() => editor.Value.Lookup.Count == 2, "the referenced values");
        u.TypeInto(u.Find<TextBox>(T("Value.LookupFilter")), "Gra");
        await Until(() => editor.Value.Lookup.Count == 1, "the filtered values");
        u.Button(editor.Value.Lookup[0].UseLabel);
        editor.Rows[0][5].ShouldBe(2);

        // Binary values are saved to and loaded from files.
        var folder = Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", "lob-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        u.ClickCell(grid, 0, "data");
        dialogs.SaveAs.Enqueue(Path.Combine(folder, "out.bin"));
        u.Button(T("Value.SaveFile"));
        await Until(() => File.Exists(Path.Combine(folder, "out.bin")), "the saved file");
        (await File.ReadAllBytesAsync(Path.Combine(folder, "out.bin"))).ShouldBe(new byte[] { 1, 2 });
        await File.WriteAllBytesAsync(Path.Combine(folder, "in.bin"), [9, 8, 7]);
        dialogs.Files.Enqueue([Path.Combine(folder, "in.bin")]);
        u.Button(T("Value.LoadFile"));
        await Until(() => editor.Rows[0][6] is byte[] { Length: 3 }, "the loaded file");

        u.Button(T("Table.Submit"));
        await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
        editor.StatusIsError.ShouldBeFalse(editor.Status);
        (await Scalar(h, source, "SELECT kind || ' ' || coalesce(ok::text, 'null') || ' ' || born || ' ' || qty || ' ' || owner_id || ' ' || encode(data, 'hex') FROM ed_typed.t")).ShouldBe("sad null 2026-05-06 42 2 090807");
    }

    [AvaloniaFact]
    [Feature("DATA-0019")]
    public async Task A_joined_query_result_is_edited_table_by_table()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_join", """
            CREATE TABLE ed_join.owners (id int PRIMARY KEY, name text);
            CREATE TABLE ed_join.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_join.owners, pet text);
            INSERT INTO ed_join.owners VALUES (1, 'Ada');
            INSERT INTO ed_join.pets VALUES (10, 1, 'Rex');
            """);
        var console = h.ViewModel.OpenConsole(source, "SELECT p.id, p.pet, o.id AS owner, o.name FROM ed_join.pets p JOIN ed_join.owners o ON o.id = p.owner_id;", run: true);
        await Until(() => console.Results.Count == 1 && console.Results[0].Buffer is not null, "the joined result");
        console.Results[0].Buffer!.Sources.Count.ShouldBe(2);
        var grid = h.Window.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsEffectivelyVisible && g.ItemsSource == console.Results[0].GridRows);
        u.EditCell(grid, 0, "pet", "Max");
        u.EditCell(grid, 0, "name", "Ada L.");
        u.Click(h.Window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == T("Table.Submit")));
        await Until(() => console.Results[0].Buffer?.HasChanges == false, "the submit");
        (await Scalar(h, source, "SELECT pet || ' ' || name FROM ed_join.pets JOIN ed_join.owners ON owners.id = owner_id")).ShouldBe("Max Ada L.");
    }

    [AvaloniaFact]
    [Feature("GRID-0108", "GRID-0151", "GRID-0060", "GRID-0071", "GRID-0080", "GRID-0150", "GRID-0235", "GRID-0138")]
    public async Task Spatial_values_show_on_a_map_and_as_WKT_or_hex()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_geo", """
            CREATE DOMAIN ed_geo.geometry AS bytea;
            CREATE TABLE ed_geo.places (id int PRIMARY KEY, shape text, geom ed_geo.geometry);
            INSERT INTO ed_geo.places VALUES
              (1, 'POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0))', decode('0101000020E610000000000000000014400000000000001840', 'hex')),
              (2, 'LINESTRING (1 1, 9 9)', NULL),
              (3, '{"type":"Point","coordinates":[5,5]}', NULL),
              (4, 'not a shape', NULL),
              (5, 'CURVEPOLYGON (CIRCULARSTRING (0 0, 4 0, 4 4, 0 4, 0 0))', NULL);
            """);
        var editor = await u.OpenTable(h, "ed_geo", "places");
        var grid = h.Grid();
        u.ClickCell(grid, 0, "shape");
        u.Toggle(T("Table.Map"));
        editor.MapShapes.Count.ShouldBe(4);
        editor.MapShapes.Count(s => s.IsCurrent).ShouldBe(1);
        editor.MapText.ShouldBe(string.Format(T("Table.MapCount"), "shape", 4));
        editor.MapShapes[^1].Shape.Parts[0].Count.ShouldBe(65); // the curve polygon, drawn in short segments
        h.Screenshot("85-map");
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var mapFile = Path.Combine(h.Root, "map.png");
        dialogs.SaveAs.Enqueue(mapFile);
        u.Button(T("Table.SaveMap"));
        await Until(() => File.Exists(mapFile) && new FileInfo(mapFile).Length > 100, "the map picture");
        u.ClickCell(grid, 0, "id");
        editor.MapText.ShouldBe(T("Table.MapNone"));
        u.ClickCell(grid, 0, "geom");
        editor.MapShapes.ShouldHaveSingleItem();

        // Display options of a spatial column: raw, WKT, hex.
        u.Toggle(T("Table.Columns"));
        u.Pick(string.Format(T("Table.FormatColumn"), "geom"), "WKT");
        editor.Rows[0].Display[2].ShouldBe("POINT (5 6)");
        u.Pick(string.Format(T("Table.FormatColumn"), "geom"), "Hex");
        editor.Rows[0].Display[2].ShouldBe("0x0101000020E610000000000000000014400000000000001840");
        u.Toggle(T("Table.Map"));
        u.Button(T("Table.ClosePanel"));
        editor.MapText.ShouldBe(T("Table.MapNoColumn"));
    }

    [AvaloniaFact]
    [Feature("GRID-0236", "GRID-0092", "GRID-0162", "GRID-0201", "GRID-0110", "GRID-0066", "GRID-0115", "GRID-0034")]
    public async Task Views_are_saved_per_table_and_preferences_set_how_tables_open()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_views");

        // Preferences: rows per page, counting on open, long values.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.DataEditorPageSize"), 50);
        u.SetNumber(T("Settings.DataEditorMaxValue"), 5000);
        u.Check(T("Settings.DataEditorCount"));
        h.Services.Settings.Current.DataEditor.PageSize.ShouldBe(50);
        h.Services.Settings.Current.DataEditor.MaxValueLength.ShouldBe(5000);
        var editor = await u.OpenTable(h, "ed_views", "parts");
        editor.PageSize.ShouldBe(50);
        await Until(() => editor.TotalRows == 120, "the count on open");
        editor.Rows.Count.ShouldBe(50);

        // A view: filter, order and columns, saved under a name and applied again.
        u.TypeInto(T("Table.Where"), "qty = 2");
        u.Press(PhysicalKey.Enter);
        await editor.Loaded();
        u.ChooseFromCellMenu(h.Grid(), 0, "note", T("Table.HideColumn"));
        u.Button(T("Table.SaveView"));
        await u.AnswerPrompt(h, "twos");
        editor.SavedViews.ShouldBe(["twos"]);
        u.Button(T("Table.ClearFilter"));
        await editor.Loaded();
        u.Toggle(T("Table.Columns"));
        u.Button(T("Table.ShowAll"));
        editor.SavedView = null;
        u.Pick(T("Table.SavedViews"), "twos");
        await Until(() => editor.Where == "qty = 2" && !editor.IsBusy, "the saved view");
        editor.VisibleColumns.Select(c => c.Name).ShouldNotContain("note");
        h.Screenshot("86-saved-views");
        u.Button(T("Table.DeleteView"));
        editor.SavedViews.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("GRID-0128")]
    public async Task The_detail_grid_follows_the_selected_row_and_edits_the_child_rows()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_detail", """
            CREATE TABLE ed_detail.owners (id int PRIMARY KEY, name text);
            CREATE TABLE ed_detail.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_detail.owners, pet text);
            INSERT INTO ed_detail.owners VALUES (1, 'Ada'), (2, 'Grace'), (3, 'Linus');
            INSERT INTO ed_detail.pets VALUES (10, 1, 'Rex'), (11, 1, 'Tom'), (12, 2, 'Kit');
            """);
        var editor = await u.OpenTable(h, "ed_detail", "owners");
        u.ClickCell(h.Grid(), 0, "name");
        u.Toggle(T("Table.Detail"));
        editor.DetailLink.ShouldNotBeNull().Table.Name.ShouldBe("pets");
        u.Pick(T("Table.DetailTable"), editor.DetailLinks[0].Label);
        var detail = editor.Detail.ShouldNotBeNull();
        await Until(() => detail.Buffer is not null && !detail.IsBusy && detail.Rows.Count == 2, "Ada's pets");
        u.ClickCell(h.Grid(), 1, "name");
        await Until(() => !detail.IsBusy && detail.Rows.Count == 1 && detail.Rows[0][2] as string == "Kit", "Grace's pets");
        u.ClickCell(h.Grid(), 2, "name");
        await Until(() => !detail.IsBusy && detail.Rows.Count == 0, "Linus has none");
        h.Screenshot("87-master-detail");

        // The detail grid edits like the main one.
        u.ClickCell(h.Grid(), 0, "name");
        await Until(() => !detail.IsBusy && detail.Rows.Count == 2, "Ada's pets again");
        var view = h.Window.GetVisualDescendants().OfType<Views.TableEditorView>().First(v => v.DataContext == detail);
        var grid = view.FindControl<DataGrid>("Grid")!;
        u.EditCell(grid, 0, "pet", "Max");
        u.Press(PhysicalKey.Z, RawInputModifiers.Control); // the detail grid's own undo
        detail.Rows[0][2].ShouldBe("Rex");
        u.EditCell(grid, 0, "pet", "Max");
        u.Click(view.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == T("Table.Submit")));
        await Until(() => !detail.HasChanges && !detail.IsBusy, "the detail submit");
        (await Scalar(h, source, "SELECT pet FROM ed_detail.pets WHERE id = 10")).ShouldBe("Max");
        u.Toggle(T("Table.Detail"));
        editor.IsDetailOpen.ShouldBeFalse();
        await editor.CloseConnectionAsync();
    }

    [AvaloniaFact]
    [Feature("GRID-0038", "GRID-0085", "GRID-0249", "GRID-0248", "GRID-0112", "GRID-0198", "GRID-0122", "DATA-0041", "DATA-0040", "DATA-0027", "DATA-0017")]
    public async Task Text_view_jumps_statistics_occurrences_copies_and_batch_edits()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_more", """
            CREATE TABLE ed_more.ids (id int PRIMARY KEY, token uuid, tag text);
            INSERT INTO ed_more.ids VALUES (1, NULL, ' a '), (2, NULL, 'b'), (3, NULL, 'b');
            """);
        var editor = await u.OpenTable(h, "ed_more", "parts");
        var grid = h.Grid();

        // The rows as aligned text.
        u.Toggle(T("Table.TextView"));
        editor.TextView.ShouldContain("part 001");
        h.Screenshot("88-text-view");
        u.Press(PhysicalKey.X, RawInputModifiers.Control | RawInputModifiers.Alt);
        editor.TextView.ShouldBeEmpty();
        u.Press(PhysicalKey.X, RawInputModifiers.Control | RawInputModifiers.Alt);
        editor.IsTextView.ShouldBeTrue();
        u.Toggle(T("Table.TextView"));
        editor.TextView.ShouldBeEmpty();

        // Jump to a column of the current row.
        u.ClickCell(grid, 3, "id");
        u.Button(T("Table.JumpColumn"));
        await u.AnswerPrompt(h, "qty");
        editor.CurrentColumn.ShouldBe(3);

        // Statistics of a column; other cells with the current value are highlighted.
        u.ChooseFromCellMenu(grid, 0, "qty", T("Table.ColumnTools"), T("Table.ColumnStats"));
        editor.Status.ShouldNotBeNull().ShouldStartWith("qty: 120 values · 7 distinct · 0 NULL");
        editor.Rows[7].Backgrounds[3].ShouldBe(TableEditorViewModel.Occurrence); // qty 1 again
        editor.Rows[1].Backgrounds[3].ShouldBeNull();

        // Copies of the column names alone and with the rows.
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.CopyMore"), T("Table.CopyNames"));
        await Until(() => h.ClipboardText().Result == "id\tname\tprice\tqty\tnote", "the names");
        u.ChooseFromCellMenu(grid, 0, "name", T("Table.CopyMore"), T("Table.CopyWithNames"));
        await Until(() => h.ClipboardText().Result?.StartsWith("id\tname", StringComparison.Ordinal) == true && h.ClipboardText().Result!.Contains("part 001", StringComparison.Ordinal), "names and rows");

        // The WHERE box shows whether the filter worked.
        u.TypeInto(T("Table.Where"), "nonsense = 1");
        u.Press(PhysicalKey.Enter);
        await editor.Loaded();
        editor.WhereIsValid.ShouldBe(false);
        u.TypeInto(T("Table.Where"), "qty = 1");
        u.Press(PhysicalKey.Enter);
        await editor.Loaded();
        editor.WhereIsValid.ShouldBe(true);

        // Batch edits: one value for every selected cell, text transformations, new UUIDs; each change sent at once.
        var ids = await u.OpenTable(h, "ed_more", "ids");
        var idsGrid = h.Grid();
        u.ClickCell(idsGrid, 0, "tag");
        u.ClickCell(idsGrid, 2, "tag", RawInputModifiers.Shift);
        u.ChooseFromSubmenu(idsGrid.Cell(2, "tag"), T("Table.ChangeCells"), T("Table.Upper"));
        ids.Rows.Select(r => r[2]).ShouldBe([" A ", "B", "B"]);
        u.ChooseFromSubmenu(idsGrid.Cell(2, "tag"), T("Table.ChangeCells"), T("Table.Trim"));
        ids.Rows[0][2].ShouldBe("A");
        u.ChooseFromSubmenu(idsGrid.Cell(2, "tag"), T("Table.ChangeCells"), T("Table.Lower"));
        ids.Rows[0][2].ShouldBe("a");
        u.ChooseFromSubmenu(idsGrid.Cell(2, "tag"), T("Table.ChangeCells"), T("Table.SetValue"));
        await u.AnswerPrompt(h, "same");
        ids.Rows.Select(r => r[2]).ShouldBe(["same", "same", "same"]);
        u.ClickCell(idsGrid, 0, "token");
        u.ClickCell(idsGrid, 2, "token", RawInputModifiers.Shift);
        u.ChooseFromSubmenu(idsGrid.Cell(2, "token"), T("Table.ChangeCells"), T("Table.NewUuid"));
        ids.Rows.Select(r => r[1]).Distinct().Count().ShouldBe(3);
        u.Button(T("Table.Submit"));
        await Until(() => !ids.HasChanges && !ids.IsBusy, "the batch submit");
        (await Scalar(h, source, "SELECT count(DISTINCT token) || ' ' || min(tag) FROM ed_more.ids")).ShouldBe("3 same");

        u.Toggle(T("Table.SubmitAtOnce"));
        u.EditCell(h.Grid(), 0, "tag", "now");
        await Until(() => !ids.HasChanges && !ids.IsBusy, "the change sent at once");
        (await Scalar(h, source, "SELECT tag FROM ed_more.ids WHERE id = 1")).ShouldBe("now");
    }

    [AvaloniaFact]
    [Feature("GRID-0033", "GRID-0070", "GRID-0111", "GRID-0029", "GRID-0200", "GRID-0087", "GRID-0125", "GRID-0116", "GRID-0113", "GRID-0114", "GRID-0091", "GRID-0237", "GRID-0086")]
    public async Task Appearance_settings_hints_format_profile_stripes_and_highlights_change_how_grids_look()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_look", """
            CREATE TABLE ed_look.owners (id int PRIMARY KEY, name text);
            CREATE TABLE ed_look.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_look.owners, tags int[], photo bytea, born date);
            COMMENT ON COLUMN ed_look.pets.owner_id IS 'who feeds it';
            INSERT INTO ed_look.owners VALUES (1, 'Ada'), (2, 'Grace');
            INSERT INTO ed_look.pets VALUES (1, 1, '{1,2,3}', '\x0102', '2020-03-04'), (2, 2, '{}', NULL, NULL), (3, 1, NULL, NULL, NULL);
            """);

        // Preferences: grid font, stripes, type colours, aligned numbers, header types, hints, record layout,
        // the double-click action and a format profile (culture and patterns).
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.TypeInto(u.Find<TextBox>(T("Settings.GridFont")), "DejaVu Sans Mono");
        u.SetNumber(T("Settings.GridFontSize"), 13);
        u.Check(T("Settings.GridStriped"));
        u.Check(T("Settings.GridTypeColors"));
        u.Check(T("Settings.GridRightNumbers"));
        u.Check(T("Settings.GridHeaderTypes"));
        u.Check(T("Settings.GridHints"));
        u.Check(T("Settings.GridAutoRecord"));
        u.Pick(T("Settings.GridDoubleClick"), T("Enum.GridDoubleClick.Copy"));
        u.Pick(T("Settings.GridPager"), T("Enum.PagerPlace.BottomCenter"));
        u.TypeInto(T("Settings.GridDecimal"), ",");
        u.TypeInto(T("Settings.GridGroup"), ".");
        u.TypeInto(T("Settings.GridDateFormat"), "dd.MM.yyyy");
        u.TypeInto(T("Settings.GridNumberFormat"), "N1");
        h.Screenshot("89-grid-settings");
        var settings = h.Services.Settings.Current.DataEditor;
        (settings.FontFamily, settings.FontSize, settings.DoubleClick, settings.DecimalSeparator, settings.GroupSeparator, settings.DateFormat, settings.NumberFormat)
            .ShouldBe(("DejaVu Sans Mono", 13d, GridDoubleClick.Copy, ",", ".", "dd.MM.yyyy", "N1"));

        var pets = await u.OpenTable(h, "ed_look", "pets");
        var grid = h.Grid();
        grid.FontSize.ShouldBe(13);
        grid.FontFamily.Name.ShouldBe("DejaVu Sans Mono");
        grid.Header("owner_id").Content.ShouldBe("owner_id\ninteger · who feeds it");
        await Until(() => pets.Rows[0].Display[1] == "1,0 · Ada", "the relation hint");
        pets.Rows[1].Display[1].ShouldBe("2,0 · Grace");
        pets.Rows[0].Display[2].ShouldEndWith("[3]");
        pets.Rows[0].Display[3].ShouldBe("0x0102  (2 B)");
        pets.Rows[0].Display[4].ShouldBe("04.03.2020");
        pets.Rows.Select(r => r.Odd).ShouldBe([false, true, false]);
        var pager = u.Find<Button>(T("Table.NextPage")).FindAncestorOfType<ContentControl>()!;
        (pager.Name, pager.HorizontalAlignment).ShouldBe(("BottomPager", Avalonia.Layout.HorizontalAlignment.Center));
        var idText = grid.Cell(0, "id").GetVisualDescendants().OfType<TextBlock>().First();
        idText.TextAlignment.ShouldBe(TextAlignment.Right);
        idText.Foreground.ShouldBe(Brushes.SteelBlue);
        h.Screenshot("90-grid-look");

        // Double-click copies the cell's value.
        u.DoubleClick(grid.Cell(1, "id"));
        await Until(() => h.ClipboardText().Result == "2", "the copied cell");

        // One row opens as a record.
        u.TypeInto(T("Table.Where"), "id = 3");
        u.Press(PhysicalKey.Enter);
        await Until(() => pets.IsTransposed && !pets.IsBusy, "the record layout");
        u.Button(T("Table.ClearFilter"));
        await Until(() => !pets.IsTransposed && pets.Rows.Count == 3, "the grid again");

        // A pattern .NET does not understand leaves dates as read.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.TypeInto(T("Settings.GridDateFormat"), "Q");
        u.Pick(T("Settings.GridDoubleClick"), T("Enum.GridDoubleClick.ValuePanel"));
        u.Pick(T("Settings.GridPager"), T("Enum.PagerPlace.BottomLeft"));
        await u.OpenTable(h, "ed_look", "pets");
        u.Button(T("Table.Reload"));
        await Until(() => pets.Rows.Count == 3 && pets.Rows[0].Display[4] != "04.03.2020" && !pets.IsBusy, "the date as read");
        u.DoubleClick(h.Grid().Cell(2, "id"));
        pets.Panel.ShouldBe(EditorPanel.Value);

        // Rows striped by a column's value groups; highlight rules.
        var parts = await u.OpenTable(h, "ed_look", "parts");
        var partsGrid = h.Grid();
        u.Find<Button>(T("Table.NextPage")).FindAncestorOfType<ContentControl>()!.HorizontalAlignment.ShouldBe(Avalonia.Layout.HorizontalAlignment.Left);
        u.ChooseFromCellMenu(partsGrid, 0, "qty", T("Table.ColumnTools"), T("Table.StripeColumn"));
        await Until(() => parts.Sort.Count == 1 && !parts.IsBusy, "sorted by the striped column");
        parts.Rows.Select(r => r.Band).Distinct().Count().ShouldBe(2);
        parts.Rows.TakeWhile(r => Equals(r[3], parts.Rows[0][3])).ShouldAllBe(r => !r.Band);
        u.ChooseFromCellMenu(partsGrid, 0, "qty", T("Table.ColumnTools"), T("Table.StripeColumn"));
        parts.Rows.ShouldAllBe(r => !r.Band);
        u.ChooseFromCellMenu(partsGrid, 0, "price", T("Table.ColumnTools"), T("Table.Highlight"));
        await u.AnswerPrompt(h, ">230");
        parts.Rows.Count(r => r.Highlighted).ShouldBe(5);
        h.Screenshot("91-highlights");
        u.ChooseFromCellMenu(partsGrid, 0, "price", T("Table.ColumnTools"), T("Table.ClearHighlights"));
        parts.Rows.ShouldAllBe(r => !r.Highlighted);

        // The text view as JSON or XML.
        u.Toggle(T("Table.TextView"));
        u.Pick(T("Table.TextFormat"), "JSON");
        await Until(() => parts.TextView.StartsWith('['), "the JSON text");
        u.Pick(T("Table.TextFormat"), "XML");
        await Until(() => parts.TextView.StartsWith('<'), "the XML text");
    }

    [AvaloniaFact]
    [Feature("GRID-0072", "GRID-0100", "DATA-0068", "GRID-0079", "GRID-0199", "GRID-0155", "GRID-0123", "GRID-0082", "GRID-0083")]
    public async Task Cell_values_open_save_and_load_in_full_and_more_filters_and_selection_steps_apply()
    {
        using var h = new Harness();
        var u = new User(h);
        var note = Path.Combine(h.Root, "note.txt");
        await File.WriteAllTextAsync(note, "a note", TestContext.Current.CancellationToken);
        await Setup(h, pg, "ed_cells", $$"""
            CREATE TABLE ed_cells.docs (id int PRIMARY KEY, link text, page text, body text, pic bytea, n int);
            INSERT INTO ed_cells.docs VALUES
              (1, 'https://example.org/a', '<html><body>hi</body></html>', repeat('x', 500), '\x89504e470d0a1a0a', 5),
              (2, NULL, '{"a": 1}', 'short', '\x0102', 7),
              (3, 'mailto:a@example.org', '<r/>', 'plain', NULL, NULL),
              (4, '{{note}}', 'text', 'more', NULL, 9);
            """);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.DataEditorMaxValue"), 100);
        u.Pick(T("Settings.GridPager"), T("Enum.PagerPlace.BottomRight"));
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var docs = await u.OpenTable(h, "ed_cells", "docs");
        u.Find<Button>(T("Table.NextPage")).FindAncestorOfType<ContentControl>()!.HorizontalAlignment.ShouldBe(Avalonia.Layout.HorizontalAlignment.Right);
        var grid = h.Grid();

        // Open with the system: links as they are, paths to files as they are, other values written to a file of their kind.
        u.ChooseFromCellMenu(grid, 0, "link", T("Table.OpenSave"), T("Table.OpenValue")); // the system's launcher
        var opened = new List<string>();
        docs.Launch = target =>
        {
            opened.Add(target);
            return Task.FromResult(true);
        };
        u.ChooseFromCellMenu(grid, 0, "link", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 3, "link", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 0, "page", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 1, "page", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 2, "page", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 3, "page", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 0, "pic", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 1, "pic", T("Table.OpenSave"), T("Table.OpenValue"));
        u.ChooseFromCellMenu(grid, 2, "pic", T("Table.OpenSave"), T("Table.OpenValue")); // NULL: nothing to open
        await Until(() => opened.Count == 8, "the opened values");
        opened[0].ShouldBe("https://example.org/a");
        opened[1].ShouldBe(note);
        opened.Skip(2).Select(Path.GetExtension).ShouldBe([".html", ".json", ".xml", ".txt", ".png", ".bin"]);
        (await File.ReadAllTextAsync(opened[2], TestContext.Current.CancellationToken)).ShouldContain("<body>hi</body>");

        // A long value cut at the limit is read in full.
        docs.Rows[0][3].ShouldBeOfType<Dude.Sdk.Sessions.TruncatedValue>();
        u.ChooseFromCellMenu(grid, 0, "body", T("Table.OpenSave"), T("Table.LoadFull"));
        await Until(() => docs.Rows[0][3] is string { Length: 500 }, "the full value");
        docs.HasChanges.ShouldBeFalse();

        // Save a value, the rows as text and a picture of the grid; open the rows in a spreadsheet or browser.
        var picFile = Path.Combine(h.Root, "pic.png");
        dialogs.SaveAs.Enqueue(picFile);
        u.ChooseFromCellMenu(grid, 0, "pic", T("Table.OpenSave"), T("Table.SaveValue"));
        await Until(() => File.Exists(picFile), "the saved value");
        (await File.ReadAllBytesAsync(picFile, TestContext.Current.CancellationToken)).Length.ShouldBe(8);
        var textFile = Path.Combine(h.Root, "rows.txt");
        dialogs.SaveAs.Enqueue(textFile);
        u.ChooseFromCellMenu(grid, 1, "body", T("Table.OpenSave"), T("Table.SaveText"));
        await Until(() => File.Exists(textFile), "the saved rows");
        (await File.ReadAllTextAsync(textFile, TestContext.Current.CancellationToken)).ShouldContain("short");
        var gridFile = Path.Combine(h.Root, "grid.png");
        dialogs.SaveAs.Enqueue(gridFile);
        u.ChooseFromCellMenu(grid, 1, "body", T("Table.OpenSave"), T("Table.SavePng"));
        await Until(() => File.Exists(gridFile) && new FileInfo(gridFile).Length > 100, "the grid picture");
        u.ChooseFromCellMenu(grid, 1, "body", T("Table.OpenSave"), T("Table.OpenSpreadsheet"));
        u.ChooseFromCellMenu(grid, 1, "body", T("Table.OpenSave"), T("Table.OpenBrowser"));
        await Until(() => opened.Count == 10, "the rows opened elsewhere");
        (await File.ReadAllTextAsync(opened[8], TestContext.Current.CancellationToken)).ShouldStartWith("id,link");
        (await File.ReadAllTextAsync(opened[9], TestContext.Current.CancellationToken)).ShouldContain("<table");

        // More filters: NULL or not, greater or less than the value, the pasted values, a picked value.
        async Task Filter(int row, string column, string item, int expected)
        {
            u.ChooseFromCellMenu(h.Grid(), row, column, T("Table.MoreFilters"), T(item));
            await Until(() => !docs.IsBusy && docs.Rows.Count == expected, item);
            u.Button(T("Table.ClearFilter"));
            await Until(() => !docs.IsBusy && docs.Rows.Count == 4, "all rows again");
        }

        await Filter(0, "link", "Table.FilterNull", 1);
        await Filter(0, "link", "Table.FilterNotNull", 3);
        await Filter(1, "n", "Table.FilterGreater", 1);
        await Filter(1, "n", "Table.FilterLess", 1);
        await h.SetClipboardText("1\n3, 4");
        await Filter(0, "id", "Table.FilterPasted", 3);
        u.ChooseFromCellMenu(h.Grid(), 0, "n", T("Table.MoreFilters"), T("Table.FilterPick"));
        await u.AnswerPrompt(h, "9");
        await Until(() => !docs.IsBusy && docs.Rows.Count == 1, "the picked value");
        docs.Where.ShouldBe("n = '9'");
        u.Button(T("Table.ClearFilter"));
        await Until(() => !docs.IsBusy && docs.Rows.Count == 4, "all rows again");

        // Selection steps: the cell, its column, the whole grid, and back.
        grid = h.Grid();
        u.ClickCell(grid, 1, "n");
        u.ChooseFromSubmenu(grid.Cell(1, "n"), T("Table.ColumnTools"), T("Table.SelectColumn"));
        docs.SelectedCells.Count.ShouldBe(4);
        u.ChooseFromSubmenu(grid.Cell(1, "n"), T("Table.ColumnTools"), T("Table.ShrinkSelection"));
        docs.SelectedCells.Count.ShouldBe(1);
        u.ChooseFromSubmenu(grid.Cell(1, "n"), T("Table.ColumnTools"), T("Table.ExtendSelection"));
        docs.SelectedCells.Count.ShouldBe(4);
        u.ChooseFromSubmenu(grid.Cell(1, "n"), T("Table.ColumnTools"), T("Table.ExtendSelection"));
        docs.SelectedCells.Count.ShouldBe(24);
        u.ChooseFromSubmenu(grid.Cell(1, "n"), T("Table.ColumnTools"), T("Table.ShrinkSelection"));
        docs.SelectedCells.Count.ShouldBe(4);
    }

    [AvaloniaFact]
    [Feature("GRID-0064", "DATA-0064", "GRID-0106", "DATA-0013", "DATA-0010")]
    public async Task Columns_get_a_language_and_details_typing_suggests_values_and_rows_paste_across_tables()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = await Setup(h, pg, "ed_lang", """
            CREATE TABLE ed_lang.pages (id int PRIMARY KEY, body text, css text, n int NOT NULL DEFAULT 0);
            INSERT INTO ed_lang.pages VALUES (1, '<p class="x">hi</p>', '.a { color: red }', 1), (2, 'alpha', 'b { }', 2);
            CREATE TABLE ed_lang.copy (id bigint PRIMARY KEY, name varchar(20), price text, qty numeric, note text);
            """);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Check(T("Settings.GridSuggest"));
        var pages = await u.OpenTable(h, "ed_lang", "pages");

        // The columns panel lists what the server says about each column, and sets a language for text columns.
        u.Toggle(T("Table.Columns"));
        var details = pages.ColumnSettings[3].Details;
        details.ShouldBe($"integer · {T("Table.MetaNotNull")}");
        u.Find<TextBlock>(details).IsEffectivelyVisible.ShouldBeTrue();
        pages.ColumnSettings[0].Details.ShouldContain(T("Table.MetaKey"));
        u.Pick(string.Format(T("Table.LanguageColumn"), "css"), "CSS");
        h.Screenshot("92-column-details");
        u.Toggle(T("Table.Columns"));

        // The value panel colours a value as its column's language, or as the language it looks like.
        u.ClickCell(h.Grid(), 0, "css");
        u.Toggle(T("Table.ValuePanel"));
        await Until(() => pages.Value.View == ValueView.Highlighted, "the highlighted view");
        pages.Value.Language.ShouldBe(Tools.Values.CodeLanguage.Css);
        pages.Value.Tokens.ShouldContain(new Tools.Values.Token("color", Tools.Values.TokenKind.Attribute));
        u.Find<SelectableTextBlock>(T("Value.Highlighted")).Inlines!.Count.ShouldBeGreaterThan(3);
        u.ClickCell(h.Grid(), 0, "body");
        pages.Value.View.ShouldBe(ValueView.Xml);
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Highlighted"));
        pages.Value.Language.ShouldBe(Tools.Values.CodeLanguage.Xml);
        u.Pick(T("Value.Language"), "HTML");
        pages.Value.Tokens.ShouldContain(new Tools.Values.Token("class", Tools.Values.TokenKind.Attribute));
        h.Screenshot("93-highlighted-value");
        u.Toggle(T("Table.ValuePanel"));

        // Typing in a text cell offers the column's loaded values.
        var grid = h.Grid();
        u.ClickCell(grid, 1, "body");
        u.Press(PhysicalKey.F2);
        u.SelectAllAndType("al");
        var box = grid.GetVisualDescendants().OfType<AutoCompleteBox>().Single();
        box.ItemsSource!.Cast<string>().ShouldBe(["<p class=\"x\">hi</p>", "alpha"]);
        box.Text.ShouldBe("al");
        box.IsKeyboardFocusWithin.ShouldBeTrue();
        await Until(() => box.IsDropDownOpen, "the suggestions");
        u.Type("pha2");
        u.Press(PhysicalKey.Enter);
        await Until(() => pages.Rows[1][1] as string == "alpha2", "the typed value");
        u.Button(T("Table.RevertAll"));

        // Rows copied from one table paste into another, the server converting the types.
        var parts = await u.OpenTable(h, "ed_lang", "parts");
        u.ClickCell(h.Grid(), 0, "name");
        u.Press(PhysicalKey.C, RawInputModifiers.Control);
        await Until(() => h.ClipboardText().Result?.StartsWith("1\tpart 001", StringComparison.Ordinal) == true, "the copied row");
        var copy = await u.OpenTable(h, "ed_lang", "copy");
        u.Button(T("Table.AddRow"));
        u.ClickCell(h.Grid(), 0, "id");
        u.Press(PhysicalKey.V, RawInputModifiers.Control);
        await Until(() => copy.Rows[0][1] as string == "part 001", "the pasted row");
        u.Button(T("Table.Submit"));
        await Until(() => !copy.HasChanges && !copy.IsBusy, "the submit");
        (await Scalar(h, source, "SELECT id || ' ' || name || ' ' || price || ' ' || qty FROM ed_lang.copy")).ShouldBe("1 part 001 2.00 1");
        parts.Rows.Count.ShouldBe(120);
    }

    [AvaloniaFact]
    [Feature("GRID-0038", "GRID-0239")]
    public async Task Json_and_php_serialized_values_show_as_trees()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_tree", """
            CREATE TABLE ed_tree.docs (id int PRIMARY KEY, data text);
            INSERT INTO ed_tree.docs VALUES (1, '{"a": [1, 2], "b": {"c": "x"}}'), (2, 'a:1:{s:1:"k";i:5;}'), (3, 'plain');
            """);
        var docs = await u.OpenTable(h, "ed_tree", "docs");
        var grid = h.Grid();
        u.ClickCell(grid, 0, "data");
        u.Toggle(T("Table.ValuePanel"));
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
        docs.Value.Tree.ShouldHaveSingleItem().Label.ShouldBe("$ {2}");
        u.ToggleExpanded("$ {2}");
        u.ToggleExpanded("a [2]");
        u.TreeRow("1: 2").IsEffectivelyVisible.ShouldBeTrue();
        h.Screenshot("94-value-tree");

        u.ClickCell(grid, 1, "data");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
        u.ToggleExpanded("$ [1]");
        u.TreeRow("k: 5").IsEffectivelyVisible.ShouldBeTrue();

        u.ClickCell(grid, 2, "data");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Tree"));
        docs.Value.Tree.ShouldBeEmpty();
        docs.Value.Problem.ShouldBe(T("Value.NoTree"));
    }

    [AvaloniaFact]
    [Feature("GRID-0116")]
    public async Task Named_format_profiles_are_saved_in_settings_and_switched_in_the_toolbar()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_profiles");
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Button(T("Settings.GridDeleteProfile")); // nothing chosen: nothing to delete
        u.Button(T("Settings.GridSaveProfile")); // no name: nothing saved
        Core.Settings.DataEditorSettings Settings() => h.Services.Settings.Current.DataEditor;
        Settings().Profiles.ShouldBeEmpty();
        u.TypeInto(T("Settings.GridDecimal"), ",");
        u.TypeInto(T("Settings.GridNumberFormat"), "N1");
        u.TypeInto(T("Settings.GridProfileName"), "Comma");
        u.Button(T("Settings.GridSaveProfile"));
        u.TypeInto(T("Settings.GridDecimal"), ".");
        u.TypeInto(T("Settings.GridProfileName"), "Dot");
        u.Button(T("Settings.GridSaveProfile"));
        u.TypeInto(T("Settings.GridProfileName"), "Spare");
        u.Button(T("Settings.GridSaveProfile"));
        u.Button(T("Settings.GridDeleteProfile"));
        Settings().Profiles.Select(p => p.Name).ShouldBe(["Comma", "Dot"]);
        u.Pick(T("Settings.GridProfile"), "Comma");
        u.Find<TextBox>(T("Settings.GridDecimal")).Text.ShouldBe(",");
        h.Screenshot("95-format-profiles");

        var editor = await u.OpenTable(h, "ed_profiles", "parts");
        editor.Rows[0].Display[2].ShouldBe("2,0");
        u.Pick(T("Table.FormatProfile"), "Dot");
        editor.Rows[0].Display[2].ShouldBe("2.0");
        Settings().DecimalSeparator.ShouldBe(".");
        u.Pick(T("Table.FormatProfile"), "Comma");
        editor.Rows[0].Display[2].ShouldBe("2,0");
    }

    [AvaloniaFact]
    [Feature("GRID-0239")]
    public async Task Svg_pictures_in_text_and_binary_cells_preview_in_the_value_panel()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_svg", """
            CREATE TABLE ed_svg.pics (id int PRIMARY KEY, drawing text, raw bytea);
            INSERT INTO ed_svg.pics VALUES (1, '<svg viewBox="0 0 10 10"><circle cx="5" cy="5" r="4" fill="red"/></svg>',
              convert_to('<svg viewBox="0 0 10 10"><rect width="8" height="6" fill="teal"/></svg>', 'UTF8'));
            """);
        var pics = await u.OpenTable(h, "ed_svg", "pics");
        u.ClickCell(h.Grid(), 0, "drawing");
        u.Toggle(T("Table.ValuePanel"));
        pics.Value.View.ShouldBe(ValueView.Image);
        Avalonia.Controls.Image Picture() => h.Window.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Single(i => i.IsEffectivelyVisible && i.FindAncestorOfType<Views.ValuePanelView>() is not null);
        Picture().Source.ShouldBeOfType<DrawingImage>();
        h.Screenshot("96-svg-preview");
        u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Text"));
        pics.Value.Text.ShouldStartWith("<svg");
        u.ClickCell(h.Grid(), 0, "raw");
        pics.Value.View.ShouldBe(ValueView.Image);
        pics.Value.Views.ShouldBe([ValueView.Image, ValueView.Hex, ValueView.Encoded]);
        Picture().Source.ShouldBeOfType<DrawingImage>();
    }

    [AvaloniaFact]
    [Feature("GRID-0161")]
    public async Task Filter_rules_are_saved_in_groups_and_switched_one_by_one_or_together()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_rules");
        var editor = await u.OpenTable(h, "ed_rules", "parts");
        u.Toggle(T("Table.FilterGroups"));
        u.Button(T("Table.SaveRule")); // no WHERE: nothing to save
        editor.FilterGroups.ShouldBeEmpty();

        async Task SaveRule(string where, string group, int rows)
        {
            u.TypeInto(T("Table.Where"), where);
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            u.Button(T("Table.SaveRule"));
            await u.AnswerPrompt(h, group);
            await Until(() => !editor.IsBusy && editor.Where.Length == 0 && editor.Rows.Count == rows, "the rule " + where);
        }

        await SaveRule("qty = 1", "Stock", 18);
        await SaveRule("price > 100", "Price", 10);
        await SaveRule("price < 200", "Price", 7);
        editor.FilterGroups.Select(g => (g.Name, g.Rules.Count)).ShouldBe([("Stock", 1), ("Price", 2)]);
        editor.RulesText.ShouldBe(string.Format(T("Table.RulesOn"), 3, 3));
        h.Screenshot("97-filter-groups");

        // A whole group off and on, or its rules one by one.
        u.Check(string.Format(T("Table.GroupToggle"), "Price"), false);
        await Until(() => !editor.IsBusy && editor.Rows.Count == 18, "the price group off");
        editor.RulesText.ShouldBe(string.Format(T("Table.RulesOn"), 1, 3));
        u.Check(string.Format(T("Table.GroupToggle"), "Price"));
        await Until(() => !editor.IsBusy && editor.Rows.Count == 7, "the price group on again");
        u.Check(string.Format(T("Table.GroupToggle"), "Price"), false);
        await Until(() => !editor.IsBusy && editor.Rows.Count == 18, "the price group off again");
        u.Check(string.Format(T("Table.RuleToggle"), "price > 100"));
        await Until(() => !editor.IsBusy && editor.Rows.Count == 10, "one price rule on");
        editor.FilterGroups[1].IsEnabled.ShouldBeNull();
        u.Check(string.Format(T("Table.GroupToggle"), "Price"));
        await Until(() => !editor.IsBusy && editor.Rows.Count == 7, "the price group on");

        // A rule removed; an empty group answer saves nothing.
        u.Button(string.Format(T("Table.RuleRemove"), "qty = 1"));
        await Until(() => !editor.IsBusy && editor.Rows.Count == 49, "the stock rule removed");
        editor.FilterGroups.ShouldHaveSingleItem().Name.ShouldBe("Price");
        u.TypeInto(T("Table.Where"), "qty = 2");
        u.Button(T("Table.SaveRule"));
        await u.AnswerPrompt(h, " ");
        editor.FilterGroups.ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    [Feature("GRID-0089", "GRID-0126")]
    public async Task Nested_values_and_referenced_rows_expand_into_read_only_columns_that_filter_locally()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_expand", """
            CREATE TABLE ed_expand.owners (id int PRIMARY KEY, name text, city text);
            CREATE TABLE ed_expand.pets (id int PRIMARY KEY, owner_id int REFERENCES ed_expand.owners, tags int[], info jsonb, home text);
            INSERT INTO ed_expand.owners VALUES (1, 'Ada', 'Paris'), (2, 'Grace', 'Rome');
            INSERT INTO ed_expand.pets VALUES (1, 1, '{1,2}', '{"color": "red", "age": 3}', '(Paris,75000)'), (2, 2, '{5}', '{"color": "blue"}', NULL),
              (3, 1, NULL, NULL, '(Rome,100)'), (4, NULL, NULL, NULL, NULL);
            """);
        var pets = await u.OpenTable(h, "ed_expand", "pets");
        object? Value(int row, string column) => pets.Rows[row].Row.Values[pets.Columns.Single(c => c.Name == column).Ordinal];
        async Task Expand(string column, string item)
        {
            u.ChooseFromCellMenu(h.Grid(), 0, column, T("Table.ColumnTools"), T(item));
            await Until(() => !pets.IsBusy && pets.HasExpansions, "the expansion of " + column);
            await pets.Loaded();
        }

        // Array items, JSON members and composite (row) fields written as text become columns.
        await Expand("tags", "Table.ExpandColumn");
        (Value(0, "tags[1]"), Value(0, "tags[2]"), Value(1, "tags[2]")).ShouldBe(((object?)1, (object?)2, (object?)null));
        await Expand("info", "Table.ExpandColumn");
        (Value(0, "info.color"), Value(0, "info.age"), Value(1, "info.color")).ShouldBe(((object?)"red", (object?)"3", (object?)"blue"));
        await Expand("home", "Table.ExpandColumn");
        (Value(0, "home(1)"), Value(2, "home(2)")).ShouldBe(((object?)"Paris", (object?)"100"));

        // A foreign key shows the referenced row's columns.
        await Expand("owner_id", "Table.ExpandReference");
        (Value(0, "owner_id→name"), Value(1, "owner_id→city"), Value(2, "owner_id→name")).ShouldBe(((object?)"Ada", (object?)"Rome", (object?)"Ada"));
        h.Screenshot("98-expanded-columns");
        var ordinal = pets.Columns.Single(c => c.Name == "owner_id→name").Ordinal;
        pets.IsVirtual(ordinal).ShouldBeTrue();
        pets.Buffer!.IsReadOnly(ordinal).ShouldBeTrue();
        h.Grid().Columns.Single(c => (string?)c.Tag == "owner_id→name").CanUserSort.ShouldBeFalse();

        // Filters on expanded columns apply to the loaded rows.
        u.ChooseFromCellMenu(h.Grid(), 0, "owner_id→name", T("Table.FilterValue"));
        pets.Rows.Count.ShouldBe(2);
        pets.Status.ShouldBe(T("Table.FilteredLocally"));
        u.Button(T("Table.ClearLocalFilters"));
        u.ChooseFromCellMenu(h.Grid(), 1, "owner_id→city", T("Table.MoreFilters"), T("Table.FilterNull"));
        pets.Rows.ShouldHaveSingleItem()[0].ShouldBe(4); // the pet without an owner
        u.Button(T("Table.ClearLocalFilters"));
        u.ChooseFromCellMenu(h.Grid(), 0, "info.age", T("Table.MoreFilters"), T("Table.FilterGreater"));
        pets.Rows.ShouldBeEmpty();
        u.Button(T("Table.ClearLocalFilters"));
        pets.Where.ShouldBeEmpty();

        // INSERT copies leave expanded columns out; collapsing removes them.
        u.ChooseFromCellMenu(h.Grid(), 0, "id", T("Table.CopyInsert"));
        await Until(() => h.ClipboardText().Result?.StartsWith("INSERT", StringComparison.Ordinal) == true, "the INSERT");
        (await h.ClipboardText()).ShouldNotBeNull().ShouldNotContain("owner_id→name");
        u.ChooseFromCellMenu(h.Grid(), 0, "id", T("Table.ColumnTools"), T("Table.CollapseColumns"));
        await Until(() => !pets.IsBusy && pets.Columns.Count == 5, "the table's own columns");
    }

    [AvaloniaFact]
    [Feature("GRID-0119")]
    public async Task Dragging_a_column_header_reorders_the_columns_and_saved_views_keep_the_order()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_drag");
        var editor = await u.OpenTable(h, "ed_drag", "parts");
        u.DragHeader(h, h.Grid(), "price", "name");
        await Until(() => editor.VisibleColumns.Select(c => c.Name).SequenceEqual(["id", "price", "name", "qty", "note"]), "the dragged column");
        h.Grid().Columns.OrderBy(c => c.DisplayIndex).Select(c => (string)c.Tag!).ShouldBe(["id", "price", "name", "qty", "note"]);
        h.Screenshot("99-dragged-column");

        // A saved view keeps the order; moving the column back and applying the view puts it where it was dragged.
        u.Button(T("Table.SaveView"));
        await u.AnswerPrompt(h, "price second");
        u.Toggle(T("Table.Columns"));
        u.Button(string.Format(T("Table.MoveDown"), "price"));
        editor.VisibleColumns.Select(c => c.Name).ShouldBe(["id", "name", "price", "qty", "note"]);
        u.Toggle(T("Table.Columns"));
        editor.SavedView = null;
        u.Pick(T("Table.SavedViews"), "price second");
        await Until(() => !editor.IsBusy && editor.VisibleColumns.Select(c => c.Name).SequenceEqual(["id", "price", "name", "qty", "note"]), "the saved order");
    }

    [AvaloniaFact]
    [Feature("REPT-0011")]
    public async Task Selected_rows_open_on_a_map_tab_from_coordinates_or_shapes_with_popups_of_their_values()
    {
        using var h = new Harness();
        var u = new User(h);
        await Setup(h, pg, "ed_geomap", """
            CREATE TABLE ed_geomap.cities (id int PRIMARY KEY, name text, lat double precision, lng double precision, area text);
            INSERT INTO ed_geomap.cities VALUES (1, 'Paris', 48.85, 2.35, 'POLYGON ((2 48, 3 48, 3 49, 2 49, 2 48))'),
              (2, 'Rome', 41.9, 12.5, 'LINESTRING (12 41, 13 42)'), (3, 'Nowhere', NULL, NULL, NULL);
            """);
        await u.OpenTable(h, "ed_geomap", "cities");

        GeoMapViewModel ShowOnMap(int from, int to, string column)
        {
            var grid = h.Grid();
            u.ClickCell(grid, from, column);
            u.ClickCell(grid, to, column, RawInputModifiers.Shift);
            u.ChooseFromSubmenu(grid.Cell(to, column), T("Table.OpenSave"), T("Table.ShowOnMap"));
            return h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<GeoMapViewModel>();
        }

        ShapeMap Map() => h.Window.GetVisualDescendants().OfType<ShapeMap>().Single(m => m.IsEffectivelyVisible && m.FindAncestorOfType<Views.GeoMapView>() is not null);
        Avalonia.Point Where(GeoMapViewModel map, (double X, double Y) coordinate) => map.Project(coordinate); // longitudes and latitudes: on the map

        // Points from latitude and longitude: clicking one shows its row; pointing at another shows that one once nothing is clicked.
        var points = ShowOnMap(0, 2, "name");
        points.Features.Count.ShouldBe(2); // the row without coordinates is left out
        points.Description.ShouldBe(string.Format(T("Map.Description"), 2, 3, "lat, lng"));
        u.PointAt(h, Map(), Where(points, (2.35, 48.85)), click: true);
        points.Popup.ShouldNotBeNull().Lines.ShouldContain("name: Paris");
        u.Find<TextBlock>("name: Paris").IsEffectivelyVisible.ShouldBeTrue();
        points.Shapes.Count(s => s.IsCurrent).ShouldBe(1);
        h.Screenshot("101-map-tab-popup");
        u.PointAt(h, Map(), Where(points, (12.5, 41.9)));
        points.Popup!.Lines.ShouldContain("name: Paris"); // the clicked row stays
        u.PointAt(h, Map(), new Avalonia.Point(2, 2), click: true);
        points.HasPopup.ShouldBeFalse();
        u.PointAt(h, Map(), Where(points, (12.5, 41.9)));
        points.Popup!.Lines.ShouldContain("name: Rome");

        // Shapes from the current column: a polygon and a line.
        await u.OpenTable(h, "ed_geomap", "cities");
        var shapes = ShowOnMap(0, 1, "area");
        shapes.Description.ShouldBe(string.Format(T("Map.Description"), 2, 2, "area"));
        u.PointAt(h, Map(), Where(shapes, (2.5, 48.5)), click: true);
        shapes.Popup!.Lines.ShouldContain("name: Paris");
        u.PointAt(h, Map(), new Avalonia.Point(2, 2), click: true);
        u.PointAt(h, Map(), Where(shapes, (12.5, 41.5)));
        shapes.Popup!.Lines.ShouldContain("name: Rome");

        // A table without anything to map says so.
        var parts = await u.OpenTable(h, "ed_geomap", "parts");
        u.ChooseFromCellMenu(h.Grid(), 0, "name", T("Table.OpenSave"), T("Table.ShowOnMap"));
        parts.Status.ShouldBe(T("Table.MapNothing"));
    }
}
