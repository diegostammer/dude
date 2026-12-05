using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlTableDataUiTests(MySqlServerUi my) : MySqlTableDataUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbTableDataUiTests(MySqlServerUi my) : MySqlTableDataUiTestsBase(my, mariaDb: true);

/// <summary>
/// Table data on MySQL and MariaDB as a user handles it: exported in DUDE's own format, as INSERTs and zipped, and
/// imported back unchanged; long text wrapped in results and in the data editor; and what a console run cost, statement
/// by statement.
/// </summary>
public abstract class MySqlTableDataUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const string Long = "A long note that goes on and on, far wider than any column shows, so that it has to wrap onto further lines to be read whole.";

    private static string Folder(string name) =>
        Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", name + "-" + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static TextBox Box(User u, string key) => u.Find<TextBox>(T(key));

    /// <summary>Imports <paramref name="file"/> into the existing table <paramref name="table"/> from its explorer menu.</summary>
    private static async Task<ImportViewModel> Import(User u, Harness h, string table, string file)
    {
        u.ChooseFromMenu(u.TreeRow(table), T("Explorer.ImportData"));
        var import = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ImportViewModel>();
        u.TypeInto(Box(u, "Import.File"), file);
        u.Button(T("Import.Read"));
        if (import.StatusIsError)
        {
            return import;
        }

        u.Button(T("Import.Start"));
        await Until(() => !import.IsRunning, "the import of " + file);
        return import;
    }

    [AvaloniaFact]
    [Feature("IOEX-0007")]
    public async Task Table_data_exports_as_dude_data_inserts_and_zips_and_imports_back_unchanged()
    {
        const string Tables = "CREATE TABLE parts (id INT PRIMARY KEY, name VARCHAR(40), price DECIMAL(8,2), data VARBINARY(4), made DATETIME, ok BOOL)";
        var db = await My.NewDatabaseAsync("tdata", $"""
            {Tables};
            INSERT INTO parts VALUES (1, 'it''s a "bolt"\nsecond line', 2.50, x'00FF0A', '2026-01-02 10:30:00', TRUE), (2, NULL, NULL, NULL, NULL, NULL), (3, 'back\\slash', -1, x'', '2026-01-03 00:00:00', FALSE);
            CREATE TABLE from_dude LIKE parts; CREATE TABLE from_zip LIKE parts; CREATE TABLE from_sql LIKE parts; CREATE TABLE from_empty LIKE parts;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var folder = Folder("my-table-data");
            My.Add(h);
            await u.OpenTable(h, db, "parts");

            // DUDE table data: a header naming the columns and their types, then a typed row per line.
            u.Button(T("Table.Export"));
            var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
            u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "parts.dudedata"));
            u.Pick(T("Export.Format"), T("Enum.ExportFormat.Dude"));
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the DUDE data export");
            export.StatusIsError.ShouldBeFalse(export.Status);
            var dude = Path.Combine(folder, "parts.dudedata");
            var lines = await File.ReadAllLinesAsync(dude, TestContext.Current.CancellationToken);
            lines[0].ShouldStartWith("{\"format\":\"dude-table-data\",\"version\":1,\"columns\":[{\"name\":\"id\"");
            lines[1].ShouldContain("{\"base64\":\"AP8K\"}");
            lines.Length.ShouldBe(4);

            // The same, zipped; and as INSERT statements.
            u.Check(T("Export.Zip"));
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the zipped export");
            export.StatusIsError.ShouldBeFalse(export.Status);
            var zip = Path.Combine(folder, "parts.dudedata.zip");
            File.Exists(zip).ShouldBeTrue();
            u.Check(T("Export.Zip"), false);
            u.Pick(T("Export.Format"), "SQL INSERT");
            u.TypeInto(Box(u, "Export.File"), Path.Combine(folder, "parts.sql"));
            u.Button(T("Export.Start"));
            await Until(() => !export.IsRunning, "the INSERT export");
            export.StatusIsError.ShouldBeFalse(export.Status);
            var sql = Path.Combine(folder, "parts.sql");

            // Each file imports into a copy of the table with the very same values.
            u.Open(db);
            u.Open(T("Explorer.Tables"));
            foreach (var (table, file) in new[] { ("from_dude", dude), ("from_zip", zip), ("from_sql", sql) })
            {
                var import = await Import(u, h, table, file);
                import.StatusIsError.ShouldBeFalse(file + ": " + import.Status);
                (await My.ScalarAsync($"""
                    SELECT COUNT(*) FROM parts p JOIN {table} c ON c.id = p.id AND c.name <=> p.name AND c.price <=> p.price AND c.data <=> p.data AND c.made <=> p.made AND c.ok <=> p.ok
                    """, db)).ShouldBe(3L, file);
            }

            // An archive with nothing in it says so.
            var empty = Path.Combine(folder, "empty.zip");
            using (ZipFile.Open(empty, ZipArchiveMode.Create))
            {
            }

            var failed = await Import(u, h, "from_empty", empty);
            failed.StatusIsError.ShouldBeTrue();
            failed.Status!.ShouldContain(T("Import.EmptyArchive"));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0178")]
    public async Task Long_text_wraps_in_results_and_the_data_editor_and_rows_grow()
    {
        var db = await My.NewDatabaseAsync("wrap", $"CREATE TABLE notes (id INT PRIMARY KEY, note TEXT); INSERT INTO notes VALUES (1, '{Long}'), (2, 'short');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(My.Add(h, database: db));
            TextBlock LongText(Control grid) => grid.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Long);

            // An editable result: wrap every column with the bar's toggle, or one column from its cells' menu.
            u.Write(h, console, "SELECT id, note FROM notes ORDER BY id");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the notes");
            var result = console.Results[0];
            LongText(h.In<DataGrid>(console, result.Title)).TextWrapping.ShouldBe(TextWrapping.NoWrap);
            u.Click(h.In<ToggleButton>(console, T("Console.WrapText")));
            result.WrapText.ShouldBeTrue();
            var grid = h.In<DataGrid>(console, result.Title);
            LongText(grid).TextWrapping.ShouldBe(TextWrapping.Wrap);
            double.IsNaN(grid.RowHeight).ShouldBeTrue("rows grow to their text");
            h.Screenshot(MariaDb ? "mariadb-result-wrapped" : "mysql-result-wrapped");
            u.Click(h.In<ToggleButton>(console, T("Console.WrapText")));
            grid = h.In<DataGrid>(console, result.Title);
            grid.RowHeight.ShouldBe(24);
            var cell = grid.GetVisualDescendants().OfType<DataGridCell>().First(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Long));
            u.Click(cell);
            u.ChooseFromMenu(cell, T("Console.WrapColumn"));
            result.Wraps(1).ShouldBeTrue();
            result.Wraps(0).ShouldBeFalse();
            LongText(h.In<DataGrid>(console, result.Title)).TextWrapping.ShouldBe(TextWrapping.Wrap);

            // A read-only result wraps its column the same way.
            u.Write(h, console, $"SELECT CONCAT(note, '') AS text FROM notes ORDER BY id");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0] != result, "the read-only notes");
            result = console.Results[0];
            grid = h.In<DataGrid>(console, result.Title);
            cell = grid.GetVisualDescendants().OfType<DataGridCell>().First(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Long));
            u.Click(cell);
            u.ChooseFromMenu(cell, T("Console.WrapColumn"));
            grid = h.In<DataGrid>(console, result.Title);
            grid.Columns.ShouldHaveSingleItem().ShouldBeOfType<DataGridTemplateColumn>();
            LongText(grid).TextWrapping.ShouldBe(TextWrapping.Wrap);
            double.IsNaN(grid.RowHeight).ShouldBeTrue();
            u.Click(h.In<ToggleButton>(console, T("Console.WrapText")));
            u.Click(h.In<ToggleButton>(console, T("Console.WrapText")));
            result.WrapText.ShouldBeFalse();
            result.Wraps(0).ShouldBeTrue("the column keeps wrapping");

            // The data editor: the cells' menu and the column manager wrap one column.
            var editor = await u.OpenTable(h, db, "notes");
            var table = h.Grid();
            u.ChooseFromCellMenu(table, 0, "note", T("Table.ColumnTools"), T("Table.WrapToggle"));
            editor.Wraps(1).ShouldBeTrue();
            double.IsNaN(h.Grid().RowHeight).ShouldBeTrue();
            LongText(h.Grid()).TextWrapping.ShouldBe(TextWrapping.Wrap);
            h.Screenshot(MariaDb ? "mariadb-editor-wrapped" : "mysql-editor-wrapped");
            u.Toggle(T("Table.Columns"));
            u.Check(string.Format(T("Table.WrapColumn"), "note"), false);
            editor.WrapsAny.ShouldBeFalse();
            h.Grid().RowHeight.ShouldBe(24);
            u.Toggle(T("Table.Columns"));

            // The setting wraps every column of what opens next.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Check(T("Settings.GridWrap"));
            h.Services.Settings.Current.DataEditor.WrapCellText.ShouldBeTrue();
            u.Click(u.TabHeader(h, console));
            u.Write(h, console, "SELECT id, note FROM notes ORDER BY id");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0] != result, "the notes again");
            console.Results[0].WrapText.ShouldBeTrue();
            u.Click(u.TabHeader(h, editor));
            u.Press(Avalonia.Input.PhysicalKey.W, Avalonia.Input.RawInputModifiers.Control);
            await Until(() => !h.ViewModel.Factory.OpenDocuments.Contains(editor), "the data editor to close");
            editor = await u.OpenTable(h, db, "notes");
            editor.Wraps(0).ShouldBeTrue();
            editor.Wraps(1).ShouldBeTrue();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0184")]
    public async Task A_run_with_query_statistics_shows_rows_temporary_tables_joins_sorts_and_index_use()
    {
        var db = await My.NewDatabaseAsync("stats", """
            CREATE TABLE items (id INT PRIMARY KEY, kind VARCHAR(10), price INT);
            INSERT INTO items VALUES (1, 'a', 30), (2, 'b', 10), (3, 'a', 20), (4, 'c', 40);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(My.Add(h, database: db));
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Click(h.In<CheckBox>(console, T("Console.QueryStatisticsOption")));
            u.Write(h, console, """
                SELECT price FROM items ORDER BY price;
                SELECT kind, COUNT(*) FROM items GROUP BY kind ORDER BY COUNT(*) DESC, kind;
                SELECT a.id FROM items a JOIN items b ON a.kind = b.kind AND a.id < b.id;
                """);
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count >= 4, "the results and their statistics");
            if (MariaDb)
            {
                // MariaDB leaves performance_schema off unless it is started with it: no statement figures to show.
                console.Results.ShouldNotContain(r => r.Title == T("Console.QueryStatistics"));
                return;
            }

            u.ResultTab(h, console, T("Console.QueryStatistics"));
            var statistics = console.Results.Single(r => r.Title == T("Console.QueryStatistics"));
            statistics.Columns.Select(c => c.Name).ShouldBe(
            [
                "SQL", "ms", "time__format__progress", "lock ms", "rows sent", "rows examined", "rows affected", "tmp tables", "tmp disk tables", "full joins", "full range joins",
                "range selects", "range checks", "full scans", "sort merge passes", "range sorts", "sorted rows", "scan sorts", "no index", "no good index",
            ]);
            statistics.Rows.Count.ShouldBe(3, string.Join(" // ", statistics.Rows.Select(r => r[0])));
            var (sorted, grouped, joined) = (statistics.Rows[0], statistics.Rows[1], statistics.Rows[2]);
            ((double)sorted[4]!).ShouldBe(4, "rows sent");
            ((double)sorted[16]!).ShouldBe(4, "sorted rows");
            ((double)sorted[17]!).ShouldBe(1, "scan sorts");
            ((double)sorted[18]!).ShouldBe(1, "no index");
            ((double)grouped[7]!).ShouldBeGreaterThanOrEqualTo(1, "a temporary table for the groups");
            ((double)joined[13]!).ShouldBeGreaterThanOrEqualTo(1, "full scans");
            h.Screenshot("mysql-query-statistics");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
