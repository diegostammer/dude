using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlGridMoreUiTests(MySqlServerUi my) : MySqlGridMoreUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbGridMoreUiTests(MySqlServerUi my) : MySqlGridMoreUiTestsBase(my, mariaDb: true);

/// <summary>
/// More of the data editor on MySQL and MariaDB, as a user drives it: text case changes, bulk updates by a condition,
/// CSV records loaded into the grid, the record form with its foreign keys opened in place, points in an online map.
/// </summary>
public abstract class MySqlGridMoreUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const string Shop = """
        CREATE TABLE customers (id INT PRIMARY KEY, name VARCHAR(40), city VARCHAR(40));
        CREATE TABLE orders (id INT AUTO_INCREMENT PRIMARY KEY, customer_id INT, note VARCHAR(40) NOT NULL DEFAULT 'none', total DECIMAL(8,2), place POINT,
          FOREIGN KEY (customer_id) REFERENCES customers (id));
        INSERT INTO customers VALUES (1, 'ada lovelace', 'london'), (2, 'GRACE HOPPER', 'new york'), (3, 'linus', 'helsinki');
        INSERT INTO orders (customer_id, note, total, place) VALUES (1, 'first', 10, ST_GeomFromText('POINT(-0.1276 51.5072)')), (2, 'second', 20, NULL), (2, 'third', 30, NULL);
        """;

    [AvaloniaFact]
    [Feature("DATA-0059", "DATA-0051")]
    public async Task Mysql_text_changes_case_and_a_column_is_updated_by_a_condition_after_a_count()
    {
        var db = await My.NewDatabaseAsync("case", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "customers");
            var grid = h.Grid();

            // Capitalize, upper and lower case from the cell menu, on the selected cells.
            u.ClickCell(grid, 0, "name");
            u.ClickCell(grid, 1, "name", RawInputModifiers.Shift);
            u.ChooseFromSubmenu(grid.Cell(1, "name"), T("Table.ChangeCells"), T("Table.Capitalize"));
            editor.Rows.Take(2).Select(r => r[1]).ShouldBe(["Ada Lovelace", "Grace Hopper"]);
            u.ClickCell(grid, 2, "city");
            u.ChooseFromSubmenu(grid.Cell(2, "city"), T("Table.ChangeCells"), T("Table.Upper"));
            editor.Rows[2][2].ShouldBe("HELSINKI");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            (await My.ScalarAsync("SELECT GROUP_CONCAT(name ORDER BY id SEPARATOR '|') FROM customers", db)).ShouldBe("Ada Lovelace|Grace Hopper|linus");

            // A bulk update: a column, a value and a condition; the rows it changes are counted first. Without a filter the condition starts empty.
            u.Toggle(T("Table.BulkUpdate"));
            editor.BulkWhere.ShouldBeEmpty();
            u.Toggle(T("Table.BulkUpdate"));
            u.TypeInto(T("Table.Where"), "id > 1");
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            u.Toggle(T("Table.BulkUpdate"));
            editor.BulkWhere.ShouldBe("id > 1", "the panel starts from the filter");
            u.Pick(T("Table.BulkColumn"), "city");
            u.Fill(T("Table.BulkValue"), "Paris");
            editor.BulkSql.ShouldBe($"UPDATE {db}.customers SET city = 'Paris' WHERE id > 1");
            u.Button(T("Table.BulkEstimateButton"));
            await Until(() => editor.BulkStatus is not null, "the count");
            editor.BulkStatus.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Table.BulkEstimate"), 2));
            h.Screenshot(MariaDb ? "mariadb-bulk-update" : "mysql-bulk-update");

            // Saying no leaves the rows; yes changes them and reads the table again.
            u.Button(T("Table.BulkRun"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            u.Click(u.Find<Button>(T("Common.No")));
            (await My.ScalarAsync("SELECT COUNT(*) FROM customers WHERE city = 'Paris'", db)).ShouldBe(0L);
            u.Check(T("Table.BulkExpression"));
            u.Fill(T("Table.BulkValue"), "UPPER(name)");
            u.Fill(T("Table.BulkWhere"), "id = 3");
            u.Button(T("Table.BulkRun"));
            await Until(() => h.ViewModel.Confirm.IsOpen, "the question");
            u.Click(u.Find<Button>(T("Common.Yes")));
            await Until(() => editor.BulkStatus == string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Table.BulkDone"), 1), "the update");
            (await My.ScalarAsync("SELECT city FROM customers WHERE id = 3", db)).ShouldBe("LINUS");

            // A condition the server rejects says why.
            u.Fill(T("Table.BulkWhere"), "nonsense = 1");
            u.Button(T("Table.BulkEstimateButton"));
            await Until(() => editor.BulkStatusIsError, "the error");
            editor.BulkStatus!.ShouldContain("nonsense");
            u.Button(T("Table.BulkRun"));
            editor.BulkStatusIsError.ShouldBeTrue();
            u.Toggle(T("Table.BulkUpdate"));
            editor.IsBulkUpdateOpen.ShouldBeFalse();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0182")]
    public async Task Mysql_records_of_a_csv_file_are_loaded_into_the_grid_and_submitted()
    {
        var db = await My.NewDatabaseAsync("csv", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            My.Add(h);
            var editor = await u.OpenTable(h, db, "orders");
            var grid = h.Grid();

            // A header naming the table's columns (in another case and order): the key and the note come from the server.
            var named = Path.Combine(h.Root, "orders.csv");
            await File.WriteAllTextAsync(named, "TOTAL,customer_id\n12.50,1\n7,3\n", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([named]);
            u.ChooseFromCellMenu(grid, 0, "note", T("Table.LoadCsv"));
            await Until(() => editor.Rows.Count == 5, "the loaded rows");
            editor.Status.ShouldBe(string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Table.CsvLoaded"), 2, "orders.csv"));
            editor.Rows.Count(r => r.State == RowState.Inserted).ShouldBe(2);

            // Without a header, the fields fill the columns in order; empty fields are NULL.
            var plain = Path.Combine(h.Root, "plain.csv");
            await File.WriteAllTextAsync(plain, "100;2;by csv;;\n", TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([plain]);
            u.ChooseFromCellMenu(grid, 0, "note", T("Table.LoadCsv"));
            await Until(() => editor.Rows.Count == 6, "the third row");
            dialogs.Files.Enqueue([]);
            u.ChooseFromCellMenu(grid, 0, "note", T("Table.LoadCsv"));
            editor.Rows.Count.ShouldBe(6, "a cancelled pick loads nothing");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            (await My.ScalarAsync("SELECT GROUP_CONCAT(CONCAT(customer_id, ':', IFNULL(total, '-'), ':', note) ORDER BY id SEPARATOR '|') FROM orders WHERE id > 3", db))
                .ShouldBe("1:12.50:none|3:7.00:none|2:-:by csv");
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0129", "GRID-0187", "UIUX-0089")]
    public async Task Mysql_a_row_shows_as_a_form_with_its_foreign_keys_opened_and_points_open_in_an_online_map()
    {
        var db = await My.NewDatabaseAsync("form", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "orders");
            var grid = h.Grid();

            // The record form of the current row: one field per column; a foreign key opens the row it refers to.
            u.ClickCell(grid, 0, "note");
            u.Toggle(T("Table.Record"));
            var expand = string.Format(System.Globalization.CultureInfo.CurrentCulture, T("Table.RecordExpand"), "customer_id");
            u.Click(u.Find<ToggleButton>(expand));
            var field = editor.Value.Fields.Single(f => f.Name == "customer_id");
            await Until(() => field.Referenced.Count == 3, "the referenced row");
            field.Referenced.Select(f => $"{f.Name}={f.Text}").ShouldBe(["id=1", "name=ada lovelace", "city=london"]);
            editor.Value.Fields.Single(f => f.Name == "note").IsReference.ShouldBeFalse();
            h.Screenshot(MariaDb ? "mariadb-record-form" : "mysql-record-form");
            u.Click(u.Find<ToggleButton>(expand));
            field.Referenced.ShouldBeEmpty();

            // Editing in the form stages the change like the grid.
            u.TypeInto(u.Find<TextBox>("note"), "changed");
            u.Press(PhysicalKey.Tab);
            await Until(() => editor.Rows[0][2] as string == "changed", "the edit");
            u.Toggle(T("Table.Record"));

            // A point opens in the online map; the address comes from the settings.
            var opened = new List<string>();
            Task<bool> Launch(string target)
            {
                opened.Add(target);
                return Task.FromResult(true);
            }

            editor.Launch = Launch;
            u.ChooseFromCellMenu(grid, 0, "place", T("Table.OpenSave"), T("Table.OpenOnlineMap"));
            await Until(() => opened.Count == 1, "the map");
            opened[0].ShouldBe("https://www.openstreetmap.org/?mlat=51.5072&mlon=-0.1276#map=15/51.5072/-0.1276");
            u.ChooseFromCellMenu(grid, 1, "place", T("Table.OpenSave"), T("Table.OpenOnlineMap"));
            await Until(() => editor.Status == T("Table.MapNothing"), "nothing to show");
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Fill(T("Settings.MapUrl"), "https://maps.example/{lat},{lon}?z={zoom}");
            h.Services.Settings.Current.DataEditor.MapUrl.ShouldBe("https://maps.example/{lat},{lon}?z={zoom}");
            h.ViewModel.Factory.OpenDocument(editor);
            Harness.Pump();
            editor.Launch = Launch; // the editor's view gives it the system's launcher again
            u.ChooseFromCellMenu(h.Grid(), 0, "place", T("Table.OpenSave"), T("Table.OpenOnlineMap"));
            await Until(() => opened.Count == 2, "the configured map");
            opened[1].ShouldBe("https://maps.example/51.5072,-0.1276?z=15");
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
