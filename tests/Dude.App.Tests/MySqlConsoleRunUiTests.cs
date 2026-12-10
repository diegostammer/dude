using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

[Collection(MySqlServerUiCollection.Name)]
public sealed class MySqlConsoleRunUiTests(MySqlServerUi my) : MySqlConsoleRunUiTestsBase(my, mariaDb: false);

[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbConsoleRunUiTests(MySqlServerUi my) : MySqlConsoleRunUiTestsBase(my, mariaDb: true);

/// <summary>
/// Running SQL on MySQL and MariaDB from a console as a user does: row limits and timeouts, the database at the
/// toolbar, a result tab per statement and per result set of a procedure, pins, copies, errors that stop or continue,
/// the log, transactions, history, parameters, text output and runs to a file.
/// </summary>
public abstract class MySqlConsoleRunUiTestsBase(MySqlServerUi my, bool mariaDb) : MySqlServerTests(my, mariaDb)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    [AvaloniaFact]
    [Feature("EXEC-0079", "EXEC-0127", "EXEC-0130", "GRID-0140", "GRID-0174", "GRID-0179", "EXEC-0124", "EXEC-0090")]
    public async Task Scripts_run_into_result_tabs_with_limits_pins_copies_and_a_log()
    {
        var db = await My.NewDatabaseAsync("run", """
            CREATE TABLE nums (n INT PRIMARY KEY, label VARCHAR(10));
            INSERT INTO nums VALUES (1, 'one'), (2, 'two'), (3, 'three'), (4, 'four'), (5, 'five');
            CREATE PROCEDURE two_sets() BEGIN SELECT n FROM nums WHERE n < 3; SELECT label FROM nums WHERE n > 3; END;
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            var console = h.ViewModel.OpenConsole(My.Add(h, database: db));

            // A tab per statement, and per result set of a procedure.
            u.Write(h, console, "-- Small\nSELECT n FROM nums WHERE n < 3;\nCALL two_sets();");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count == 3, "three results");
            console.Results[0].Title.ShouldBe("Small");
            console.Results[2].Rows.Select(r => r[0]).ShouldBe(["four", "five"]);
            h.Screenshot(MariaDb ? "mariadb-console-results" : "mysql-console-results");

            // Pinned results stay when the script runs again.
            u.ResultTab(h, console, "Small");
            u.Click(h.In<ToggleButton>(console, T("Console.Pin")));
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count == 4, "the pinned result and three new ones");
            console.Results[0].IsPinned.ShouldBeTrue();

            // Rows copy as TSV, CSV, JSON and INSERTs.
            u.ResultTab(h, console, "Small");
            var cell = h.In<DataGrid>(console, "Small").GetVisualDescendants().OfType<DataGridCell>().First();
            u.ChooseFromMenu(cell, T("Table.Copy"));
            (await h.ClipboardText()).ShouldBe("n\n1\n", "the selected row");
            u.ChooseFromMenu(cell, T("Console.CopyCsv"));
            (await h.ClipboardText()).ShouldBe("n\n1\n", "the selected row");
            u.ChooseFromMenu(cell, T("Table.CopyJson"));
            (await h.ClipboardText())!.ShouldContain("\"n\": 1");
            u.ChooseFromMenu(cell, T("Table.CopyInsert"));
            (await h.ClipboardText())!.ShouldContain("INSERT INTO");

            // The row limit reads only the first rows.
            u.SetNumber(T("Console.MaxRows"), 2);
            u.Write(h, console, "SELECT n FROM nums ORDER BY n");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Truncated), "the limited rows");
            console.Results.Single(r => r.Truncated).Rows.Count.ShouldBe(2);
            u.SetNumber(T("Console.MaxRows"), 500);

            // Errors stop the script, or are passed over; the log has every statement.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
            u.Write(h, console, "SELECT nope FROM nums;\nSELECT 7 AS seven;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "seven"), "the statement after the error");
            console.Output.ShouldContain(o => o.Contains("nope", StringComparison.Ordinal));
            u.ResultTab(h, console, T("Console.Log"));
            console.Log[^2].Status.ShouldBe(Dude.Core.History.RunStatus.Failed);
            console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Succeeded);
            u.Click(h.In<CheckBox>(console, T("Console.FailuresOnly")));
            console.VisibleLog.ShouldAllBe(l => l.Status == Dude.Core.History.RunStatus.Failed);
            u.Click(h.In<CheckBox>(console, T("Console.FailuresOnly")));

            // The mysql client's "source file" and "\\. file" lines run the file's statements (the options are still open).
            var folder = Path.Combine(h.Root, "sql");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.sql"), "SELECT 71 AS sourced;");
            File.WriteAllText(Path.Combine(folder, "two.sql"), "SELECT 72 AS dotted;");
            u.TypeInto(h.In<TextBox>(console, T("Console.BaseDirectory")), folder);
            u.Write(h, console, "source one.sql\n\\. two.sql");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "dotted"), "the sourced files");
            console.Results.Single(r => r.Columns[0].Name == "sourced").Rows[0][0].ShouldBe(71L);

            // Results as text, like the mysql client prints them (the options are still open).
            u.Check(T("Console.ResultsAsText"));
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Write(h, console, "SELECT label FROM nums WHERE n = 3");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("three", StringComparison.Ordinal)), "the text result");

            // All rows into a file.
            u.Write(h, console, "SELECT n, label FROM nums");
            var file = Path.Combine(h.Root, "nums.csv");
            dialogs.SaveAs.Enqueue(file);
            u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
            await Until(() => !console.IsRunning && console.Output.Any(o => o == Loc("Console.WrittenToFile", 5, file)), "the file");
            File.ReadAllLines(file).Length.ShouldBe(6);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXEC-0131", "EXEC-0135")]
    public async Task Transactions_parameters_the_database_and_the_history_of_a_mysql_console()
    {
        var db = await My.NewDatabaseAsync("tx", "CREATE TABLE notes (id INT PRIMARY KEY, body VARCHAR(20)) ENGINE=InnoDB;");
        var other = await My.NewDatabaseAsync("tx2", "CREATE TABLE here (x INT); INSERT INTO here VALUES (42);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(My.Add(h, database: db));

            // Manual transactions: pending until commit; rolled back away.
            u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Manual");
            u.Write(h, console, "INSERT INTO notes VALUES (1, 'kept');");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.InTransaction, "the pending insert");
            (await My.ScalarAsync("SELECT COUNT(*) FROM notes", db)).ShouldBe(0L, "not committed yet");
            u.Click(h.In<Button>(console, T("Console.Commit")));
            await Until(() => !console.InTransaction, "the commit");
            (await My.ScalarAsync("SELECT COUNT(*) FROM notes", db)).ShouldBe(1L);
            u.Write(h, console, "INSERT INTO notes VALUES (2, 'gone');");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.InTransaction, "the second insert");
            u.Click(h.In<Button>(console, T("Console.Rollback")));
            await Until(() => !console.InTransaction, "the roll back");
            (await My.ScalarAsync("SELECT COUNT(*) FROM notes", db)).ShouldBe(1L);

            // Smart: reads commit on their own, the first change opens a transaction.
            u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Smart");
            u.Write(h, console, "SELECT COUNT(*) FROM notes;");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name.StartsWith("COUNT", StringComparison.Ordinal)), "the read");
            console.InTransaction.ShouldBeFalse();
            u.Write(h, console, "UPDATE notes SET body = 'smart' WHERE id = 1;");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.InTransaction, "the change in a transaction");
            u.Click(h.In<Button>(console, T("Console.Rollback")));
            await Until(() => !console.InTransaction, "the roll back of the change");
            (await My.ScalarAsync("SELECT body FROM notes WHERE id = 1", db)).ShouldBe("kept");
            u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Auto");

            // A timeout cancels a statement that runs longer; the isolation level is set from the toolbar.
            u.SetNumber(T("Console.Timeout"), 1);
            u.Write(h, console, "SELECT SLEEP(5)");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => console.Question is { IsError: true } || (!console.IsRunning && console.Log.Count > 2), "the timeout", seconds: 20);
            if (console.Question is not null)
            {
                u.Click(h.In<Button>(console, T("Console.Stop")));
            }

            await Until(() => !console.IsRunning, "the stop");
            console.Log[^1].Status.ShouldNotBe(Dude.Core.History.RunStatus.Succeeded);
            u.SetNumber(T("Console.Timeout"), 0);
            u.Pick(h.In<ComboBox>(console, T("Console.Isolation")), nameof(System.Data.IsolationLevel.ReadCommitted));
            await Until(() => console.Output.Contains(Loc("Console.IsolationSet", "ReadCommitted")), "the isolation level");
            u.Write(h, console, MariaDb ? "SELECT @@tx_isolation" : "SELECT @@transaction_isolation");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name.Contains("isolation", StringComparison.Ordinal)), "the isolation level read back");
            console.Results.Last(r => r.Columns[0].Name.Contains("isolation", StringComparison.Ordinal)).Rows[0][0].ShouldBe("READ-COMMITTED");

            // Parameters: asked for before the statement runs.
            u.Write(h, console, "SELECT body FROM notes WHERE id = :id");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => console.Question is { HasFields: true }, "the parameter question");
            u.TypeInto(h.In<TextBox>(console, "id"), "1");
            u.Click(h.In<Button>(console, T("Common.Ok")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "body"), "the bound query");
            console.Results.Last(r => r.Columns[0].Name == "body").Rows[0][0].ShouldBe("kept");

            // The database at the toolbar: USE runs, unqualified names resolve there.
            u.PickSchema(h, console, other[..4], other);
            await Until(() => console.Output.Contains(Loc("Console.SchemaSet", other)), "the database");
            u.Write(h, console, "SELECT x FROM here");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "x"), "the unqualified query");
            console.Results.Single(r => r.Columns[0].Name == "x").Rows[0][0].ShouldBe(42);

            // History: the statements of this data source, kept on disk.
            u.Press(PhysicalKey.H, Ctrl | RawInputModifiers.Alt);
            var history = h.ViewModel.Factory.HistoryTool;
            var view = h.Window.GetVisualDescendants().OfType<HistoryToolView>().Single();
            Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
            u.TypeInto(Of(T("History.Search")), "FROM here");
            await Until(() => history.Entries.Count == 1, "the statement in the history");
            h.Services.History.Search(new Core.History.HistoryQuery { Text = "INSERT INTO notes" }).Count.ShouldBe(2);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
            await My.DropDatabaseAsync(other);
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0176", "GRID-0177", "GRID-0183", "GRID-0180", "GRID-0188", "EXEC-0132", "EXEC-0129")]
    public async Task Result_rows_filter_show_field_types_copy_values_and_cut_long_values()
    {
        var db = await My.NewDatabaseAsync("res", """
            CREATE TABLE parts (id INT UNSIGNED PRIMARY KEY, name VARCHAR(40) NOT NULL, price DECIMAL(8,2), note TEXT);
            INSERT INTO parts VALUES (1, 'Bolt', 1.50, NULL), (2, 'Nut', 0.25, 'it''s small'), (3, 'Washer', 0.10, REPEAT('x', 50)), (4, 'Bracket', 7.00, NULL);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = My.Add(h, database: db);

            // Settings: keep filters on re-runs, cut values after 10 characters, keep short statements only, two result tabs.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.Check(T("Settings.KeepResultFilter"));
            u.SetNumber(T("Settings.MaxShownValueLength"), 10);
            u.SetNumber(T("Settings.MaxHistoryLength"), 60);
            u.SetNumber(T("Settings.MaxResultTabs"), 2);
            var execution = h.Services.Settings.Current.Execution;
            (execution.KeepResultFilter, execution.MaxShownValueLength, execution.MaxHistoryLength, execution.MaxResultTabs).ShouldBe((true, 10, 60, 2));

            var console = h.ViewModel.OpenConsole(source);
            u.Write(h, console, "SELECT id, name, price, note FROM parts ORDER BY id");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Count == 1, "the parts");
            var result = console.Results[0];
            result.Title.ShouldBe("parts", "named after its table");

            // Long values are cut in the grid (the value itself stays whole).
            var grid = h.In<DataGrid>(console, "parts");
            grid.GetVisualDescendants().OfType<TextBlock>().ShouldContain(t => t.Text == "xxxxxxxxxx…");
            ((string)result.Rows[2][3]!).Length.ShouldBe(50);

            // The filter keeps rows with the text in any cell, case ignored.
            u.TypeInto(h.In<TextBox>(console, T("Console.FilterRows")), "br");
            await Until(() => grid.GetVisualDescendants().OfType<DataGridRow>().Count(r => r.IsVisible) == 1, "the filtered rows");
            grid.GetVisualDescendants().OfType<TextBlock>().ShouldContain(t => t.Text == "Bracket");
            grid.GetVisualDescendants().OfType<TextBlock>().ShouldNotContain(t => t.Text == "Bolt");
            h.Screenshot(MariaDb ? "mariadb-result-filter" : "mysql-result-filter");

            // Running the statement again keeps the filter.
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0] != result, "the re-run");
            result = console.Results[0];
            result.Filter.ShouldBe("br");
            u.TypeInto(h.In<TextBox>(console, T("Console.FilterRows")), string.Empty);

            // A value copied as shown, and as an SQL literal.
            grid = h.In<DataGrid>(console, "parts");
            var nut = grid.GetVisualDescendants().OfType<DataGridCell>().First(c => c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "it's small"));
            u.Click(nut);
            u.ChooseFromMenu(nut, T("Console.CopyValue"));
            (await h.ClipboardText()).ShouldBe("it's small");
            u.ChooseFromMenu(nut, T("Console.CopyValueQuoted"));
            (await h.ClipboardText()).ShouldBe(MySqlDialectLiteral("it's small"));

            // The field types view lists the columns.
            u.Click(h.In<ToggleButton>(console, T("Console.FieldTypes")));
            var types = h.In<DataGrid>(console, T("Console.FieldTypes"));
            var rows = types.ItemsSource.ShouldBeAssignableTo<IEnumerable<FieldTypeRow>>()!.ToList();
            rows.Select(f => f.Name).ShouldBe(["id", "name", "price", "note"]);
            rows[1].Type.ShouldContain("VARCHAR", Case.Insensitive);
            rows[2].Size.ShouldBe("8,2");
            rows[1].Source.ShouldEndWith("parts.name");
            h.Screenshot(MariaDb ? "mariadb-field-types" : "mysql-field-types");
            u.Click(h.In<ToggleButton>(console, T("Console.FieldTypes")));
            h.In<DataGrid>(console, "parts").ShouldNotBeNull();

            // At most two result tabs: the oldest closes, and the output says so.
            u.Write(h, console, "SELECT 1 AS a; SELECT 2 AS b; SELECT 3 AS c");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Results.Count == 2, "two of three results");
            console.Output.ShouldContain(Loc("Console.ResultsCapped", 1, 2));

            // Statements longer than the limit stay out of the history.
            var marker = Guid.NewGuid().ToString("N");
            u.Write(h, console, $"SELECT '{marker}' AS shortish");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning, "the short statement");
            u.Write(h, console, $"SELECT '{marker}', '{new string('y', 60)}' AS too_long");
            u.Click(h.In<Button>(console, T("Console.Run")));
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns.Count == 2), "the long statement");
            h.Services.History.Search(new Core.History.HistoryQuery { Text = marker }).ShouldHaveSingleItem().Sql.ShouldContain("shortish");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await My.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EXEC-0042", "EXEC-0043", "EXEC-0044", "EXEC-0045")]
    public async Task The_services_window_gives_a_mysql_console_a_new_session_and_moves_it()
    {
        using var h = new Harness();
        var u = new User(h);
        var alpha = My.Add(h, "Alpha");
        My.Add(h, "Beta");
        var console = h.ViewModel.OpenConsole(alpha);
        u.Write(h, console, "SELECT CONNECTION_ID()");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the first run");
        var id = console.Results[0].Rows[0][0];

        u.RunFromPalette(T("Services.Title"));
        var services = h.ViewModel.Factory.ServicesTool;
        var view = h.Window.GetVisualDescendants().OfType<ServicesToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        Control Row(int index) => ((ListBox)Of(T("Services.Title"))).ContainerFromIndex(index)!;
        services.Rows.Select(r => (r.Label, r.IsConnected)).ShouldBe([("Alpha", true), (console.Title!, true)]);

        // A new session: another connection id.
        u.Click(Row(1));
        u.Click(Of(T("Services.NewSession")));
        await Until(() => console.IsConnected && !console.IsRunning, "the new session");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && !Equals(console.Results[0].Rows[0][0], id), "a run on the new session");

        // Every session of Alpha closes; the console moves to Beta.
        u.Click(Row(0));
        u.Click(Of(T("Services.DisconnectAll")));
        await Until(() => services.Rows.Count == 2 && !services.Rows[0].IsConnected, "the closed sessions");
        u.Click(Row(1));
        u.Pick((ComboBox)Of(T("Services.Target")), "Beta");
        u.Click(Of(T("Services.Attach")));
        await Until(() => console.Source.Name == "Beta", "the move");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "a run on Beta");
        await h.Services.Connections.DisconnectAllAsync();
    }

    private static string MySqlDialectLiteral(string text) => Dude.Drivers.MySql.MySqlDialect.Instance.StringLiteral(text);
}
