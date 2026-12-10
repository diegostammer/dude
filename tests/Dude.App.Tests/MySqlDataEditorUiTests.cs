using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Tools.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlDataEditorUiTests(MySqlServerUi my) : MySqlDataEditorUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbDataEditorUiTests(MySqlServerUi my) : MySqlDataEditorUiTestsBase(my, mariaDb: true);

/// <summary>
/// The data editor on MySQL and MariaDB tables, as a user drives it: paging, sorting and filtering on the server; staged
/// edits with their preview; transactions; editors for MySQL's types (unsigned numbers, BIT, ENUM and SET, JSON, binary,
/// dates and zero dates); auto-increment keys; tables without keys.
/// </summary>
public abstract class MySqlDataEditorUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private static readonly string Parts = """
        CREATE TABLE parts (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20) NOT NULL, price DECIMAL(8,2), qty INT, note VARCHAR(40) DEFAULT 'none');
        INSERT INTO parts (name, price, qty, note)
          WITH RECURSIVE n (i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 120)
          SELECT CONCAT('part ', LPAD(i, 3, '0')), i * 2, i % 7, NULL FROM n;
        """;

    /// <summary>MySQL 5.7 has no WITH RECURSIVE: the rows come from a cross join of digits there.</summary>
    private string PartsSql => My.Version.Major < 8 && !MariaDb
        ? """
          CREATE TABLE parts (id INT AUTO_INCREMENT PRIMARY KEY, name VARCHAR(20) NOT NULL, price DECIMAL(8,2), qty INT, note VARCHAR(40) DEFAULT 'none');
          INSERT INTO parts (name, price, qty, note)
            SELECT CONCAT('part ', LPAD(i, 3, '0')), i * 2, i % 7, NULL FROM
            (SELECT a.d + b.d * 10 + c.d * 100 AS i FROM (SELECT 0 d UNION SELECT 1 UNION SELECT 2 UNION SELECT 3 UNION SELECT 4 UNION SELECT 5 UNION SELECT 6 UNION SELECT 7 UNION SELECT 8 UNION SELECT 9) a,
             (SELECT 0 d UNION SELECT 1 UNION SELECT 2 UNION SELECT 3 UNION SELECT 4 UNION SELECT 5 UNION SELECT 6 UNION SELECT 7 UNION SELECT 8 UNION SELECT 9) b,
             (SELECT 0 d UNION SELECT 1) c) n WHERE i BETWEEN 1 AND 120 ORDER BY i;
          """
        : Parts;

    [AvaloniaFact]
    [Feature("GRID-0117", "GRID-0031", "GRID-0097", "GRID-0175", "GRID-0022")]
    public async Task Mysql_rows_page_sort_and_filter_on_the_server()
    {
        var db = await My.NewDatabaseAsync("pg", PartsSql);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "parts");
            editor.Rows.Count.ShouldBe(120);

            // Rows per page and the paging buttons (LIMIT … OFFSET on the server); the exact count.
            u.Pick(T("Table.PageSize"), "100");
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(100);
            u.Button(T("Table.NextPage"));
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(20);
            u.Button(T("Table.FirstPage"));
            await Until(() => editor.Offset == 0 && !editor.IsBusy, "the first page");
            u.Button(T("Table.Count"));
            await Until(() => editor.TotalRows == 120, "the count");

            // Header clicks sort on the server; WHERE and ORDER BY in MySQL's SQL.
            var grid = h.Grid();
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            u.ClickHeader(grid, "price");
            await editor.Loaded();
            editor.Rows[0][1].ShouldBe("part 120");
            u.TypeInto(T("Table.Where"), "qty = 3 AND name LIKE 'part%'");
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(17);
            u.TypeInto(T("Table.OrderBy"), "`id` DESC");
            u.Press(PhysicalKey.Enter);
            await editor.Loaded();
            Convert.ToInt64(editor.Rows[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(115);
            u.Button(T("Table.ClearFilter"));
            await editor.Loaded();
            editor.Rows.Count.ShouldBe(100);
            h.Screenshot(MariaDb ? "mariadb-table-editor" : "mysql-table-editor");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DATA-0002", "DATA-0004", "DATA-0054", "DATA-0055", "DATA-0056", "DATA-0057", "DATA-0058")]
    public async Task Mysql_cells_are_edited_rows_added_and_deleted_and_submitted_after_a_preview()
    {
        var db = await My.NewDatabaseAsync("ed", PartsSql);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "parts");
            var grid = h.Grid();

            // Typed edits, NULL, DEFAULT and a SQL expression.
            u.EditCell(grid, 0, "note", "hello");
            await Until(() => editor.Rows[0][4] as string == "hello", "the edit");
            u.ClickCell(grid, 1, "price");
            u.Press(PhysicalKey.N, RawInputModifiers.Control | RawInputModifiers.Alt);
            editor.Rows[1][2].ShouldBeNull();
            u.ChooseFromCellMenu(grid, 2, "note", T("Table.SetDefault"));
            editor.Rows[2].Pending[4].ShouldBe("DEFAULT");
            u.ChooseFromCellMenu(grid, 3, "note", T("Table.SetExpression"));
            await u.AnswerPrompt(h, "CONCAT('x', CHAR_LENGTH(name))");

            // Copy a row (DATA-0058) and paste text into a cell.
            u.ClickCell(grid, 30, "name");
            u.Press(PhysicalKey.C, RawInputModifiers.Control);
            await Until(() => h.ClipboardText().Result?.StartsWith("31\tpart 031", StringComparison.Ordinal) == true, "the copied row");
            await h.SetClipboardText("pasted");
            u.ClickCell(grid, 31, "note");
            u.Press(PhysicalKey.V, RawInputModifiers.Control);
            await Until(() => editor.Rows[31][4] as string == "pasted", "the paste");

            // New rows (the key comes from AUTO_INCREMENT), a duplicate, a deleted row.
            u.ClickCell(grid, 5, "name");
            u.Button(T("Table.AddRow"));
            var added = editor.Rows.ToList().FindIndex(r => r.State == RowState.Inserted);
            u.EditCell(grid, added, "name", "brand new");
            u.ClickCell(grid, 10, "name");
            u.Button(T("Table.Duplicate"));
            var gone = editor.Rows[20][0];
            u.ClickCell(grid, 20, "name");
            u.Press(PhysicalKey.Delete);
            editor.Rows.Count(r => r.State == RowState.Inserted).ShouldBe(2);

            // Then look at the preview and submit.
            var preview = u.Find<Expander>(T("Table.Preview"));
            u.Click(preview.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            editor.PreviewText.ShouldNotBeNull().ShouldContain($"DELETE FROM {db}.parts WHERE id = {gone}");
            editor.PreviewText.ShouldContain($"UPDATE {db}.parts SET note = CONCAT('x', CHAR_LENGTH(name)) WHERE id = 4");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            editor.HasChanges.ShouldBeFalse();
            (await My.ScalarAsync("SELECT CONCAT_WS('|', (SELECT note FROM parts WHERE id = 1), (SELECT COALESCE(price, 'null') FROM parts WHERE id = 2), " +
                "(SELECT note FROM parts WHERE id = 3), (SELECT note FROM parts WHERE id = 4), (SELECT COUNT(*) FROM parts), (SELECT COUNT(*) FROM parts WHERE id > 120), (SELECT note FROM parts WHERE id = 32))", db))
                .ShouldBe("hello|null|none|x8|121|2|pasted", "the new rows got keys after the existing ones");

            // After the reload the new row shows the key the server gave it.
            await editor.Loaded();
            editor.Rows.Any(r => r[1] as string == "brand new" && r[0] is not null).ShouldBeTrue();

            // Ctrl+Enter submits; the statements are in the query history.
            u.EditCell(grid, 0, "note", "by key");
            u.ClickCell(grid, 0, "id");
            u.Press(PhysicalKey.Enter, RawInputModifiers.Control);
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the Ctrl+Enter submit");
            (await My.ScalarAsync("SELECT note FROM parts WHERE id = 1", db)).ShouldBe("by key");
            h.Services.History.Search(new Core.History.HistoryQuery { Text = $"{db}.parts" }).Select(e => e.Origin).ShouldContain("data editor");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DATA-0016", "DATA-0055")]
    public async Task Mysql_manual_transactions_are_committed_or_rolled_back()
    {
        var db = await My.NewDatabaseAsync("tx", PartsSql);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = My.Add(h);
            h.Services.DataSources.Save(source with { TransactionMode = Sdk.Sessions.TransactionMode.Manual });
            var editor = await u.OpenTable(h, db, "parts");
            var grid = h.Grid();
            u.EditCell(grid, 0, "note", "one");
            u.Button(T("Table.Submit"));
            await Until(() => editor.InTransaction && !editor.IsBusy, "the open transaction");
            (await My.ScalarAsync("SELECT note FROM parts WHERE id = 1", db)).ShouldBeNull("not committed yet");
            u.Button(T("Console.Commit"));
            await Until(() => !editor.InTransaction, "the commit");
            (await My.ScalarAsync("SELECT note FROM parts WHERE id = 1", db)).ShouldBe("one");
            u.EditCell(grid, 1, "note", "two");
            u.Button(T("Table.Submit"));
            await Until(() => editor.InTransaction && !editor.IsBusy, "the second transaction");
            u.Button(T("Console.Rollback"));
            await Until(() => !editor.InTransaction && !editor.IsBusy, "the rollback");
            editor.Rows[1][4].ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0185", "GRID-0186", "GRID-0189")]
    public async Task Mysql_types_have_their_own_editors()
    {
        var db = await My.NewDatabaseAsync("types", """
            SET SESSION sql_mode = '';
            CREATE TABLE typed (id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY, small TINYINT UNSIGNED, big BIGINT UNSIGNED, flags BIT(8),
              kind ENUM('small', 'big'), tags SET('red', 'green', 'blue'), doc JSON, data BLOB, code VARBINARY(8), born DATE, zero DATE, made YEAR);
            INSERT INTO typed VALUES (1, 7, 18446744073709551615, b'00000101', 'small', 'red,green', '{"a": 1}', x'0102', 'AB', '2026-01-02', '0000-00-00', 2024);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            My.Add(h);
            var editor = await u.OpenTable(h, db, "typed");
            var grid = h.Grid();

            // What MySQL holds, shown as it is: the largest unsigned number, BIT as a number, a zero date.
            editor.Rows[0][2]!.ToString().ShouldBe("18446744073709551615");
            editor.Rows[0][10].ShouldBe("0000-00-00");
            h.Screenshot(MariaDb ? "mariadb-typed-values" : "mysql-typed-values");

            void Edit<TEditor>(string column, Action<TEditor> type)
                where TEditor : Control
            {
                u.ClickCell(grid, 0, column);
                u.Press(PhysicalKey.F2);
                type(u.Find<TEditor>(column));
                u.Press(PhysicalKey.Enter);
            }

            // Numbers in a number box, ENUM from a drop-down, a date picker.
            Edit<NumericUpDown>("small", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "200"));
            Edit<NumericUpDown>("flags", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "9"));
            Edit<ComboBox>("kind", c => u.Pick(c, "big"));
            editor.Rows[0][4].ShouldBe("big");
            Edit<CalendarDatePicker>("born", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "2026-05-06"));
            Edit<CalendarDatePicker>("zero", c => u.TypeInto(c.GetVisualDescendants().OfType<TextBox>().First(), "2025-12-31"));

            // SET members are ticked in the value panel.
            u.ClickCell(grid, 0, "tags");
            u.Toggle(T("Table.ValuePanel"));
            await Until(() => editor.Value.SetMembers.Count == 3, "the SET members");
            editor.Value.SetMembers.Where(m => m.IsChecked).Select(m => m.Name).ShouldBe(["red", "green"]);
            u.Check("blue");
            u.Check("green", false);
            editor.Rows[0][5].ShouldBe("red,blue");

            // Binary shown as text in an encoding.
            u.ClickCell(grid, 0, "code");
            u.Pick(T("Value.ViewAs"), T("Enum.ValueView.Encoded"));
            editor.Value.Text.ShouldBe("AB");

            // JSON as text; a binary value saved to and loaded from a file.
            u.EditCell(grid, 0, "doc", """{"a": 2}""");
            var folder = Directory.CreateDirectory(Path.Combine(Harness.RepoRoot, "artifacts", "e2e-files", "my-lob-" + Guid.NewGuid().ToString("N")[..8])).FullName;
            u.ClickCell(grid, 0, "data");
            dialogs.SaveAs.Enqueue(Path.Combine(folder, "out.bin"));
            u.Button(T("Value.SaveFile"));
            await Until(() => File.Exists(Path.Combine(folder, "out.bin")), "the saved file");
            (await File.ReadAllBytesAsync(Path.Combine(folder, "out.bin"), TestContext.Current.CancellationToken)).ShouldBe(new byte[] { 1, 2 });
            await File.WriteAllBytesAsync(Path.Combine(folder, "in.bin"), [9, 8, 7], TestContext.Current.CancellationToken);
            dialogs.Files.Enqueue([Path.Combine(folder, "in.bin")]);
            u.Button(T("Value.LoadFile"));
            await Until(() => editor.Rows[0][7] is byte[] { Length: 3 }, "the loaded file");

            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await My.ScalarAsync("SELECT CONCAT_WS(' ', small, flags + 0, kind, tags, JSON_EXTRACT(doc, '$.a'), HEX(data), born, zero) FROM typed", db))
                .ShouldBe("200 9 big red,blue 2 090807 2026-05-06 2025-12-31");

            // A new row: AUTO_INCREMENT gives the key.
            u.Button(T("Table.AddRow"));
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the new row");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await My.ScalarAsync("SELECT MAX(id) FROM typed", db)).ShouldBe(2u);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0190", "DATA-0087", "GRID-0101")]
    public async Task A_table_without_a_key_is_edited_one_row_at_a_time()
    {
        var db = await My.NewDatabaseAsync("nokey", "CREATE TABLE logbook (at DATE, line VARCHAR(20)); INSERT INTO logbook VALUES ('2026-01-01', 'same'), ('2026-01-01', 'same'), ('2026-01-02', 'other');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            My.Add(h);
            var editor = await u.OpenTable(h, db, "logbook");
            editor.KeyText.ShouldBe(T("Table.NoKey"), "the toolbar says rows are found by all their values");
            var grid = h.Grid();
            u.EditCell(grid, 0, "line", "changed");
            var preview = u.Find<Expander>(T("Table.Preview"));
            u.Click(preview.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First());
            editor.PreviewText.ShouldNotBeNull().ShouldContain("LIMIT 1");
            u.Button(T("Table.Submit"));
            await Until(() => !editor.HasChanges && !editor.IsBusy, "the submit");
            editor.StatusIsError.ShouldBeFalse(editor.Status);
            (await My.ScalarAsync("SELECT COUNT(*) FROM logbook WHERE line = 'same'", db)).ShouldBe(1L, "only one of the two equal rows changed");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }
}
