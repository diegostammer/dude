using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The query console end to end on a real server, operated as a user does: toolbar, editor, result tabs, plans and panels.</summary>
[Collection(PostgresUiCollection.Name)]
public class QueryConsoleUiTests(PostgresUi pg)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    [AvaloniaFact]
    [Feature("GRID-0188")]
    public async Task Long_values_are_cut_in_the_results_after_the_length_set_in_settings()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.MaxShownValueLength"), 10);
        h.Services.Settings.Current.Execution.MaxShownValueLength.ShouldBe(10);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT repeat('x', 50) AS long_text");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the long value");
        h.In<DataGrid>(console, console.Results[0].Title).GetVisualDescendants().OfType<TextBlock>().ShouldContain(t => t.Text == "xxxxxxxxxx…");
        ((string)console.Results[0].Rows[0][0]!).Length.ShouldBe(50, "the value itself stays whole");
    }

    [AvaloniaFact]
    [Feature("EXEC-0059", "EXEC-0060", "EXEC-0061", "EXEC-0070", "EXEC-0040", "EDIT-0026", "GRID-0142")]
    public async Task Toolbar_explains_plans_limits_rows_and_sets_isolation_and_schema()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT c.name, count(o.id) FROM sales.customers c JOIN sales.orders o ON o.customer_id = c.id GROUP BY c.name");

        // Explain: the estimated plan as a tree with costs, the selected node's details and the raw JSON.
        u.Click(h.In<Button>(console, T("Console.Explain")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan");
        var plan = console.Results.Single(r => r.Plan is not null).Plan!;
        plan.Plan.Analyzed.ShouldBeFalse();
        var tree = h.In<TreeView>(console, T("Plan.Tree"));
        var rows = tree.GetVisualDescendants().OfType<TreeViewItem>().Where(i => i.IsEffectivelyVisible).ToList();
        rows.Count.ShouldBeGreaterThan(1);
        u.Click(rows[^1]);
        plan.SelectedRow.ShouldNotBe(plan.Roots[0]);
        plan.Details.ShouldContain(d => d.Name == T("Plan.Cost"));
        h.Screenshot("60-console-plan");
        u.Click(h.In<TabItem>(console, T("Plan.Raw")));
        h.In<TextBox>(console, T("Plan.Raw")).Text!.ShouldContain("\"Node Type\"");
        u.Click(h.In<Button>(console, T("Plan.CopyRaw")));
        (await h.ClipboardText())!.ShouldContain("\"Plan\"");
        u.Click(h.In<TabItem>(console, T("Plan.Tree")));

        // Explain analyze with buffers: measured times, and the statement's changes are rolled back.
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<CheckBox>(console, T("Console.ExplainBuffers")));
        u.Click(h.In<CheckBox>(console, T("Console.ExplainVerbose")));
        u.Click(h.In<CheckBox>(console, T("Console.ExplainSettings")));
        (console.ExplainBuffers, console.ExplainVerbose, console.ExplainSettings).ShouldBe((true, true, true));
        u.Click(h.In<Button>(console, T("Console.ExplainAnalyze")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: true }), "the analyzed plan");
        var analyzed = console.Results.Single(r => r.Plan is not null).Plan!;
        analyzed.Roots[0].Time.ShouldNotBeEmpty();
        analyzed.RawText.ShouldContain("Shared Hit Blocks");
        console.Output.Last().ShouldStartWith("Cost");
        h.Screenshot("61-console-plan-analyzed");

        // Max rows: only the first rows are read.
        u.SetNumber(T("Console.MaxRows"), 3);
        console.MaxRows.ShouldBe(3);
        u.Write(h, console, "SELECT g FROM generate_series(1, 10) g");
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is null), "the rows");
        var limited = console.Results.Single(r => r.Plan is null);
        limited.Rows.Count.ShouldBe(3);
        limited.Truncated.ShouldBeTrue();

        // Timeout: a statement running longer is cancelled by the server.
        u.SetNumber(T("Console.Timeout"), 1);
        u.Write(h, console, "SELECT pg_sleep(5)");
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => console.Question is not null, "the error question", seconds: 20);
        console.Question!.IsError.ShouldBeTrue();
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the stop");
        console.Log[^1].Status.ShouldNotBe(Dude.Core.History.RunStatus.Succeeded);

        // Isolation level and current schema from the toolbar.
        u.SetNumber(T("Console.Timeout"), 0);
        u.Pick(h.In<ComboBox>(console, T("Console.Isolation")), nameof(IsolationLevel.Serializable));
        await Until(() => console.Output.Contains(Loc("Console.IsolationSet", "Serializable")), "the isolation level");
        u.PickSchema(h, console, "sal", "sales");
        await Until(() => console.Output.Contains(Loc("Console.SchemaSet", "sales")), "the schema");
        u.Write(h, console, "SELECT count(*) FROM customers");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the unqualified query");
        console.Results[0].Rows[0][0].ShouldBe(3L);
        h.Screenshot("62-console-toolbar");
    }

    [AvaloniaFact]
    [Feature("EXEC-0051", "EXEC-0052", "EXEC-0055", "EXEC-0074", "EXEC-0104", "EXEC-0106", "EXEC-0073", "EXEC-0082", "EXEC-0084", "GRID-0157", "GRID-0027")]
    public async Task Results_pin_copy_and_show_their_query_and_the_panels_log_every_run()
    {
        var table = Unique("pins");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int PRIMARY KEY, note text NOT NULL)");
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(pg.Add(h));

        // Run all: one tab per result; the summary and the SQL actually sent go to the output.
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<CheckBox>(console, T("Console.ShowSentSql")));
        u.Write(h, console, "@set who = 'Ada'\n-- Firsts\nSELECT 1 AS a, '${who}' AS who;\nSELECT 2 AS b;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "both results");
        console.Results[0].Title.ShouldBe("Firsts");
        console.Results[0].Rows[0][1].ShouldBe("Ada");
        console.Output.ShouldContain("> SELECT 1 AS a, 'Ada' AS who");
        console.Output.ShouldContain(o => o.StartsWith("2 statements, 0 failed, 0 blocked", StringComparison.Ordinal));

        // Pin the first result: the next run keeps it and replaces the rest.
        u.ResultTab(h, console, "Firsts");
        u.Click(h.In<ToggleButton>(console, T("Console.Pin")));
        console.Results[0].IsPinned.ShouldBeTrue();
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => !console.IsRunning && console.Results.Count == 2 && console.Results[1].Columns[0].Name == "b", "the statement at the caret");
        console.Results[0].Title.ShouldBe("Firsts");

        // Run in a new tab keeps every earlier result.
        u.Click(h.In<Button>(console, T("Console.RunNewTab")));
        await Until(() => !console.IsRunning && console.Results.Count == 3, "a new result tab");

        // The query behind a result, shown and copied; a result tab closes.
        u.ResultTab(h, console, "Firsts");
        u.Click(h.In<Button>(console, T("Console.ShowQuery")));
        console.ShownQuery.ShouldBe("SELECT 1 AS a, '${who}' AS who");
        h.Screenshot("63-console-result-query");
        u.Click(h.In<Button>(console, T("Console.CopyQuery")));
        (await h.ClipboardText()).ShouldBe(console.ShownQuery);
        u.Click(h.In<Button>(console, T("Console.CloseQuery")));
        console.ShownQuery.ShouldBeNull();
        u.ResultTab(h, console, "Result 3");
        u.Click(h.In<Button>(console, T("Console.CloseResult")));
        console.Results.Count.ShouldBe(2);

        // Copy a read-only result as TSV, CSV, JSON and INSERT statements.
        u.ResultTab(h, console, "Firsts");
        var grid = h.In<DataGrid>(console, "Firsts").GetVisualDescendants().OfType<DataGridCell>().First();
        u.ChooseFromMenu(grid, T("Table.Copy"));
        (await h.ClipboardText()).ShouldBe("a\twho\n1\tAda\n");
        u.ChooseFromMenu(grid, T("Console.CopyCsv"));
        (await h.ClipboardText()).ShouldBe("a,who\n1,Ada\n");
        u.ChooseFromMenu(grid, T("Table.CopyJson"));
        (await h.ClipboardText())!.ShouldContain("\"who\": \"Ada\"");
        u.ChooseFromMenu(grid, T("Table.CopyInsert"));
        (await h.ClipboardText())!.ShouldContain("INSERT INTO");

        // Script variables: from @set, typed in the Variables tab, and removed there.
        u.ResultTab(h, console, T("Console.Variables"));
        console.Variables.ShouldContain(new VariableRow("who", "Ada"));
        u.TypeInto(h.In<TextBox>(console, T("Console.NewVariable")), "limit = 2");
        u.Click(h.In<Button>(console, T("Console.SetVariable")));
        await Until(() => console.Variables.Any(v => v.Name == "limit"), "the new variable");
        u.TypeInto(h.In<TextBox>(console, T("Console.NewVariable")), "no equals sign");
        u.Click(h.In<Button>(console, T("Console.SetVariable")));
        console.Output[^1].ShouldContain("@set name = value");
        u.ResultTab(h, console, T("Console.Variables"));
        u.Click(h.In<Button>(console, T("Console.RemoveVariable")));
        await Until(() => console.Variables.Count == 1, "the removed variable");
        h.Screenshot("64-console-variables");

        // Errors: Detail and Hint go to the output and the caret moves to the error.
        u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
        u.Write(h, console, $"SELECT nam FROM sales.customers;\nINSERT INTO public.{table} VALUES (1, NULL);");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning, "the failing script");
        console.Output.ShouldContain(o => o.StartsWith(Loc("Console.Hint", string.Empty), StringComparison.Ordinal));
        console.Output.ShouldContain(o => o.StartsWith(Loc("Console.Detail", string.Empty), StringComparison.Ordinal));
        console.Caret.ShouldBe("SELECT ".Length, "the caret moves to the unknown column");

        // The log: every statement with its status; failures only; copy and save; a row leads to its statement.
        u.ResultTab(h, console, T("Console.Log"));
        console.Log.Count.ShouldBe(6);
        u.Click(h.In<CheckBox>(console, T("Console.FailuresOnly")));
        console.VisibleLog.Count().ShouldBe(2);
        h.Screenshot("65-console-log");
        u.Click(h.In<Button>(console, T("Console.CopyLog")));
        (await h.ClipboardText())!.Split('\n').Length.ShouldBe(2);
        var logFile = Path.Combine(h.Root, "log.txt");
        dialogs.SaveAs.Enqueue(logFile);
        u.Click(h.In<Button>(console, T("Console.SaveLog")));
        await Until(() => File.Exists(logFile), "the saved log");
        File.ReadAllText(logFile).ShouldContain("Failed");
        var list = h.In<ListBox>(console, T("Console.Log"));
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        console.Caret.ShouldBe(0);

        // The output can be cleared.
        u.ResultTab(h, console, T("Console.Output"));
        u.Click(h.In<Button>(console, T("Console.ClearOutput")));
        console.Output.ShouldBeEmpty();

        // The transaction log: pending until commit or roll back; failures marked.
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Manual");
        u.Write(h, console, $"INSERT INTO public.{table} VALUES (2, 'kept');");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.InTransaction, "the pending insert");
        console.TransactionLog[^1].State.ShouldBe(ChangeState.Pending);
        u.Click(h.In<Button>(console, T("Console.Commit")));
        await Until(() => console.TransactionLog[^1].State == ChangeState.Committed, "the commit");
        u.Write(h, console, $"INSERT INTO public.{table} VALUES (3, 'gone');");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.InTransaction, "the second insert");
        u.Click(h.In<Button>(console, T("Console.Rollback")));
        await Until(() => console.TransactionLog[^1].State == ChangeState.RolledBack, "the roll back");
        console.TransactionLog.ShouldContain(r => r.State == ChangeState.Failed);
        u.ResultTab(h, console, T("Console.Changes"));
        h.Screenshot("66-console-changes");

        // LISTEN/NOTIFY: a notification that arrives between requests is shown.
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Auto");
        u.Write(h, console, "LISTEN dude_console;");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the listen");
        await ExplorerUiTests.Sql(pg, "NOTIFY dude_console, 'hello'");
        u.Write(h, console, "SELECT 1;");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.Output.Contains(Loc("Console.Notification", "dude_console", "hello")), "the notification");
    }

    [AvaloniaFact]
    [Feature("EDIT-0155", "EDIT-0094", "EDIT-0244", "EDIT-0131", "EDIT-0103", "EDIT-0158", "EDIT-0061", "EDIT-0086", "EDIT-0240", "EXEC-0078", "EXEC-0115",
        "EXEC-0107", "EXEC-0020", "EDIT-0087", "EDIT-0047", "EDIT-0048", "EDIT-0089", "EDIT-0076", "EDIT-0085", "EDIT-0157", "EDIT-0084", "EDIT-0055")]
    public async Task The_sql_editor_transforms_text_navigates_statements_and_helps_while_typing()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h, "Edits");
        await u.ExpandSource(h, "Edits");
        var console = h.ViewModel.OpenConsole(source);
        var editor = h.EditorOf(console);
        var view = h.ViewOf(console);

        // Case, comments and whitespace from the editor's menu and shortcuts.
        u.Write(h, console, "select id from t");
        u.SelectAll();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.UpperCase"));
        console.Text.ShouldBe("SELECT ID FROM T");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.LowerCase"));
        console.Text.ShouldBe("select id from t");
        u.Press(PhysicalKey.U, Ctrl | Shift);
        console.Text.ShouldBe("SELECT ID FROM T");
        u.Press(PhysicalKey.Slash, Ctrl);
        console.Text.ShouldBe("-- SELECT ID FROM T");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.ToggleComment"));
        console.Text.ShouldBe("SELECT ID FROM T");
        u.Write(h, console, "  a  \n  b  ");
        u.SelectAll();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.TrimLines"));
        console.Text.ShouldBe("a\nb");
        u.Write(h, console, "1\n2\nAda");
        u.SelectAll();
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.InList"));
        console.Text.ShouldBe("(1, 2, 'Ada')");
        u.Write(h, console, "SELECT 1 -- one\n/* two */ + 1");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.RemoveComments"));
        console.Text.ShouldBe("SELECT 1\n + 1");
        u.Write(h, console, "SELECT a,\n    b\nFROM t");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.Compact"));
        console.Text.ShouldBe("SELECT a,b FROM t");
        u.Click(h.In<Button>(console, T("Console.CopyOneLine")));
        (await h.ClipboardText()).ShouldBe("SELECT a,b FROM t");
        u.Write(h, console, "SELECT ");
        u.Press(PhysicalKey.U, Ctrl | Alt);
        console.Text.ShouldMatch("^SELECT [0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$");
        u.ChooseFromSubmenu(editor, T("Console.MenuEdit"), T("Console.InsertUuid"));
        console.Text.Length.ShouldBe("SELECT ".Length + 72);

        // Copy as a string literal of a programming language.
        u.Write(h, console, "SELECT \"a\"\nFROM t");
        u.ChooseFromSubmenu(editor, T("Console.MenuCopyAs"), T("Console.CopyJava"));
        (await h.ClipboardText()).ShouldBe("\"SELECT \\\"a\\\"\\n\" +\n\"FROM t\";");
        u.ChooseFromSubmenu(editor, T("Console.MenuCopyAs"), T("Console.CopyCSharp"));
        (await h.ClipboardText())!.ShouldStartWith("\"SELECT");
        u.ChooseFromSubmenu(editor, T("Console.MenuCopyAs"), T("Console.CopyJavaScript"));
        (await h.ClipboardText())!.ShouldEndWith("\";");
        u.ChooseFromSubmenu(editor, T("Console.MenuCopyAs"), T("Console.CopyPython"));
        (await h.ClipboardText())!.ShouldStartWith("(\"SELECT");

        // Pasting code strings keeps only the SQL.
        await h.SetClipboardText("\"SELECT name \" +\n    \"FROM sales.customers\";");
        u.Write(h, console, string.Empty);
        u.Press(PhysicalKey.V, Ctrl);
        await Until(() => console.Text == "SELECT name FROM sales.customers", "the stripped paste");

        // Occurrences of the word at the caret: highlighted, and the next and previous one selected.
        u.Write(h, console, "SELECT id, name FROM sales.customers WHERE id > 0");
        u.CaretTo(8);
        h.Screenshot("67-console-occurrences");
        u.Press(PhysicalKey.F3, Ctrl);
        (console.SelectionStart, console.SelectionLength).ShouldBe((43, 2));
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.PreviousOccurrence"));
        (console.SelectionStart, console.SelectionLength).ShouldBe((7, 2));
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.NextOccurrence"));
        console.SelectionStart.ShouldBe(43);
        u.Press(PhysicalKey.F3, Ctrl | Shift);
        console.SelectionStart.ShouldBe(7);

        // Identifier parts.
        u.Write(h, console, "order_lineTotal");
        u.CaretTo(0);
        u.Press(PhysicalKey.ArrowRight, Alt);
        console.Caret.ShouldBe(6);
        u.Press(PhysicalKey.ArrowRight, Alt);
        console.Caret.ShouldBe(10);
        u.Press(PhysicalKey.ArrowLeft, Alt);
        console.Caret.ShouldBe(6);
        u.Press(PhysicalKey.ArrowLeft, Alt);
        console.Caret.ShouldBe(0);

        // Statements: next, previous, select, run and advance; the outline follows and jumps.
        u.Write(h, console, "SELECT 1 AS one;\nSELECT 2 AS two;\nSELECT 3 AS three;");
        u.CaretTo(0);
        u.Press(PhysicalKey.ArrowDown, Alt);
        console.Caret.ShouldBe(17);
        u.ChooseFromMenu(editor, T("Console.NextStatement"));
        console.Caret.ShouldBe(34);
        u.Press(PhysicalKey.ArrowUp, Alt);
        console.Caret.ShouldBe(17);
        u.ChooseFromMenu(editor, T("Console.PreviousStatement"));
        console.Caret.ShouldBe(0);
        u.Press(PhysicalKey.ArrowUp, Ctrl | Shift);
        (console.SelectionStart, console.SelectionLength).ShouldBe((0, 15));
        u.ChooseFromMenu(editor, T("Console.SelectStatement"));
        console.SelectionLength.ShouldBe(15);
        u.CaretTo(0);
        u.Press(PhysicalKey.ArrowDown, Ctrl | Shift);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "run and advance");
        console.Results[0].Columns[0].Name.ShouldBe("one");
        console.Caret.ShouldBe(17);
        u.ChooseFromMenu(editor, T("Console.RunAndAdvance"));
        await Until(() => !console.IsRunning && console.Results[0].Columns[0].Name == "two", "run and advance from the menu");
        console.Timings.ShouldContainKey(17);
        h.Screenshot("68-console-timings");
        u.ResultTab(h, console, T("Console.Outline"));
        console.SelectedOutline!.Line.ShouldBe(3);
        var outline = h.In<ListBox>(console, T("Console.Outline"));
        u.Click(outline.GetVisualDescendants().OfType<ListBoxItem>().First());
        console.Caret.ShouldBe(0);

        // Bookmarks.
        u.Click(editor);
        u.CaretTo(0);
        u.Press(PhysicalKey.F2, Ctrl);
        console.Bookmarks.ShouldBe([1]);
        u.Press(PhysicalKey.ArrowDown);
        u.Press(PhysicalKey.ArrowDown);
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.ToggleBookmark"));
        console.Bookmarks.Count.ShouldBe(2);
        u.Press(PhysicalKey.F2);
        console.Caret.ShouldBe(0);
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.NextBookmark"));
        console.Caret.ShouldBeGreaterThan(30);

        // Evaluate an expression; preview the rows a change would touch.
        u.Write(h, console, "6 * 7");
        u.SelectAll();
        u.Press(PhysicalKey.E, Ctrl | Alt);
        await Until(() => console.Output.Contains("6 * 7 = 42"), "the value");
        u.SelectAll();
        u.ChooseFromMenu(editor, T("Console.Evaluate"));
        await Until(() => console.Output.Count(o => o == "6 * 7 = 42") == 2, "the value again");
        u.Write(h, console, "UPDATE sales.orders SET total = total WHERE total > 100");
        u.ChooseFromMenu(editor, T("Console.PreviewChanges"));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Sql.StartsWith("SELECT * FROM sales.orders", StringComparison.Ordinal)), "the preview");
        console.Results.Last().Rows.Count.ShouldBe(2);
        u.Write(h, console, "SELECT 1");
        u.ChooseFromMenu(editor, T("Console.PreviewChanges"));
        console.Output[^1].ShouldBe(T("Console.NoPreview"));

        // History: earlier statements of this data source come back into the editor.
        u.Write(h, console, string.Empty);
        u.Press(PhysicalKey.PageUp, Alt);
        console.Text.ShouldStartWith("SELECT * FROM sales.orders");
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.HistoryPrevious"));
        console.Text.ShouldBe("SELECT 2 AS two");
        u.Press(PhysicalKey.PageDown, Alt);
        console.Text.ShouldStartWith("SELECT * FROM sales.orders");
        u.ChooseFromSubmenu(editor, T("Console.MenuGoTo"), T("Console.HistoryNext"));
        console.Text.ShouldBeEmpty();

        // Find and replace; completion.
        u.Write(h, console, "SELECT * FROM sales.custo");
        u.Press(PhysicalKey.F, Ctrl);
        view.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single().IsClosed.ShouldBeFalse();
        u.Press(PhysicalKey.Escape);
        u.ChooseFromMenu(editor, T("Console.Find"));
        view.GetVisualDescendants().OfType<AvaloniaEdit.Search.SearchPanel>().Single().IsClosed.ShouldBeFalse();
        u.Press(PhysicalKey.Escape);
        u.Click(editor);
        u.Press(PhysicalKey.End, Ctrl);
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT * FROM sales.customers");

        // Typing: brackets and quotes close themselves, Enter splits a string and closes a block.
        u.Write(h, console, "SELECT count");
        u.Type("(");
        console.Text.ShouldBe("SELECT count()");
        u.Type("*");
        u.Type(")");
        console.Text.ShouldBe("SELECT count(*)");
        u.Write(h, console, "SELECT ");
        u.Type("'");
        u.Type("hello world");
        u.Type("'");
        console.Text.ShouldBe("SELECT 'hello world'");
        for (var i = 0; i < 7; i++)
        {
            u.Press(PhysicalKey.ArrowLeft);
        }

        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT 'hello' ||\n' world'");
        u.Write(h, console, "DO $$ BEGIN");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("DO $$ BEGIN\n\nEND;");

        // Matching brackets and dangerous statements are marked; the reason shows under the editor.
        u.Write(h, console, "SELECT (1 + 2)");
        h.Screenshot("69-console-brackets");
        u.Write(h, console, "DELETE FROM sales.notes");
        console.Dangers.ShouldHaveSingleItem();
        h.In<TextBlock>(console, "DangerText").Text.ShouldBe(Loc("Console.Danger.NoWhere", "sales.notes"));
        h.Screenshot("70-console-danger");

        // A click on a statement's marker in the gutter runs it.
        u.Write(h, console, string.Join("\n", Enumerable.Range(1, 30).Select(i => $"SELECT {i} AS n{i};")));
        u.Press(PhysicalKey.Home, Ctrl);
        var margin = editor.TextArea.LeftMargins.OfType<Avalonia.Controls.Control>().First();
        u.Click(margin);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name.StartsWith('n'), "the statement of the gutter marker");

        // The run time of the first statement is drawn on its line, which scrolls away at the end.
        u.Click(editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Timings.ContainsKey(0), "the first statement");
        u.Press(PhysicalKey.End, Ctrl);
        h.Screenshot("79-console-end-of-script");
    }

    [AvaloniaFact]
    [Feature("ADMN-0043", "ADMN-0145", "ADMN-0042", "EXEC-0007", "EXEC-0084", "DATA-0047")]
    public async Task Safe_mode_watermark_questions_and_editable_results_work_from_the_console()
    {
        var table = Unique("safe");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int PRIMARY KEY, note text); INSERT INTO public.{table} VALUES (1, 'one'), (2, 'two'), (3, 'three');");
        using var h = new Harness();
        var u = new User(h);
        var prod = h.Services.DataSources.Save(pg.Add(h, "Prod") with { ConnectionType = ConnectionTypes.Production });
        var console = h.ViewModel.OpenConsole(prod);

        // Production: the type's name is watermarked behind the editor and the results; changes need confirming.
        h.In<TextBlock>(console, "EditorWatermark").Text.ShouldBe("Production");
        h.In<TextBlock>(console, "ResultsWatermark").IsEffectivelyVisible.ShouldBeTrue();
        console.TransactionMode.ShouldBe(TransactionMode.Manual);
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Auto");
        u.Write(h, console, $"UPDATE public.{table} SET note = 'uno' WHERE id = 1");
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => console.Question is not null, "the confirmation");
        console.Question!.Detail!.ShouldContain("UPDATE public.");
        h.Screenshot("71-console-safe-mode");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !console.IsRunning, "the confirmed update");
        console.Output.ShouldContain("UPDATE 1");
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => console.Question is not null, "the second confirmation");
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the declined update");
        console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Blocked);

        // Parameters are asked for, then bound.
        u.Write(h, console, "SELECT CAST(:n AS int) + 1 AS v");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.Question is { HasFields: true }, "the parameter question");
        u.TypeInto(h.In<TextBox>(console, "n"), "41");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the bound query");
        console.Results[0].Rows[0][0].ShouldBe(42);

        // Errors: retry, continue or stop.
        u.Write(h, console, "SELECT 1/0;\nSELECT 2 AS two;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Question is { IsError: true }, "the error question");
        u.Click(h.In<Button>(console, T("Console.Retry")));
        await Until(() => console.Question is { IsError: true } && console.Log.Count(l => l.Sql == "SELECT 1/0") == 2, "the retried statement");
        u.Click(h.In<Button>(console, T("Console.Continue")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the next statement");
        console.Results[0].Columns[0].Name.ShouldBe("two");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Question is { IsError: true }, "the error question again");
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the stopped script");
        console.Results.ShouldBeEmpty();

        // An editable result: change a cell, revert, delete and undo, then submit after confirming.
        u.Write(h, console, $"SELECT id, note FROM public.{table} ORDER BY id");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Buffer is not null, "the editable rows");
        var result = console.Results[0];
        DataGridCell Cell(int row, int column) => h.ViewOf(console).GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible).ElementAt(row)
            .GetVisualDescendants().OfType<DataGridCell>().ElementAt(column);
        u.DoubleClick(Cell(1, 1));
        u.SelectAllAndType("dos");
        u.Press(PhysicalKey.Enter);
        result.HasChanges.ShouldBeTrue();
        u.Click(h.In<Button>(console, T("Table.RevertAll")));
        result.HasChanges.ShouldBeFalse();
        u.Click(Cell(2, 0));
        u.Press(PhysicalKey.Delete);
        result.HasChanges.ShouldBeTrue();
        u.Press(PhysicalKey.Z, Ctrl);
        result.HasChanges.ShouldBeFalse();
        u.Click(Cell(2, 0));
        u.Press(PhysicalKey.Delete);
        u.Click(h.In<Button>(console, T("Table.Submit")));
        await Until(() => console.Question is not null, "the submit confirmation");
        console.Question!.Detail.ShouldBe(Loc("Console.SubmitDetail", 1, 1));
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => console.Output[^1] == T("Console.NotSubmitted"), "the declined submit");
        u.Click(h.In<Button>(console, T("Table.Submit")));
        await Until(() => console.Question is not null, "the submit confirmation again");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !result.HasChanges, "the deleted row");

        // A read-only data source refuses changes and its results cannot be edited.
        var readOnly = h.Services.DataSources.Save(pg.Add(h, "Reader") with { ReadOnly = true });
        var reader = h.ViewModel.OpenConsole(readOnly);
        u.Write(h, reader, $"DELETE FROM public.{table} WHERE id = 1;\nSELECT id FROM public.{table};");
        u.Pick(h.In<ComboBox>(reader, T("Console.TransactionMode")), "Auto");
        u.Click(h.In<ToggleButton>(reader, T("Console.Options")));
        u.Pick(h.In<ComboBox>(reader, T("Console.OnError")), "Continue");
        u.Click(h.In<Button>(reader, T("Console.RunScript")));
        await Until(() => !reader.IsRunning && reader.Results.Count == 1, "the read-only run");
        reader.Log[0].Status.ShouldBe(Dude.Core.History.RunStatus.Blocked);
        reader.Results[0].Buffer.ShouldBeNull();
        reader.Results[0].Rows.Count.ShouldBe(2);

        // Closing the console's tab closes its connection.
        var open = h.Services.Connections.Open.Count;
        u.Press(PhysicalKey.W, Ctrl);
        await Until(() => h.Services.Connections.Open.Count == open - 1, "the console's connection to close");
    }

    [AvaloniaFact]
    [Feature("EXEC-0093", "EXEC-0094", "ADMN-0034")]
    public async Task Query_history_finds_reruns_and_clears_statements_and_the_audit_log_detects_tampering()
    {
        var marker = Unique("hist");
        using var h = new Harness();
        var u = new User(h);
        var alpha = pg.Add(h, "Alpha");
        pg.Add(h, "Beta");
        var console = h.ViewModel.OpenConsole(alpha);
        u.Write(h, console, $"SELECT '{marker}' AS m;\nSELECT 1/0;\nCREATE TEMP TABLE {marker} (id int);");
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning, "the script");

        // The history tool window: search by text, data source, status and time.
        u.Press(PhysicalKey.H, Ctrl | Alt);
        var history = h.ViewModel.Factory.HistoryTool;
        h.ViewModel.Factory.IsToolVisible(history).ShouldBeTrue();
        var view = h.Window.GetVisualDescendants().OfType<HistoryToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        u.TypeInto(Of(T("History.Search")), marker);
        await Until(() => history.Entries.Count == 2, "the matching statements");
        u.Pick((ComboBox)Of(T("History.DataSource")), "Beta");
        history.Entries.ShouldBeEmpty();
        u.Pick((ComboBox)Of(T("History.DataSource")), "Alpha");
        u.Pick((ComboBox)Of(T("History.Status")), "Succeeded");
        u.Pick((ComboBox)Of(T("History.Period")), T("History.Today"));
        history.Entries.Count.ShouldBe(2);
        u.TypeInto(Of(T("History.Search")), string.Empty);
        u.Pick((ComboBox)Of(T("History.Status")), "Failed");
        history.Entries.ShouldHaveSingleItem().Entry.Sql.ShouldBe("SELECT 1/0");
        u.Pick((ComboBox)Of(T("History.Status")), T("History.AnyStatus"));
        u.Pick((ComboBox)Of(T("History.Period")), T("History.Week"));
        u.Pick((ComboBox)Of(T("History.Period")), T("History.Month"));
        u.Pick((ComboBox)Of(T("History.Period")), T("History.AnyTime"));
        h.Screenshot("72-query-history");

        // Run an entry again, or open it in a console.
        u.TypeInto(Of(T("History.Search")), $"SELECT '{marker}'");
        var list = (ListBox)Of(T("History.Title"));
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("History.Rerun")));
        var rerun = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        rerun.ShouldNotBe(console);
        await Until(() => !rerun.IsRunning && rerun.Results.Count == 1, "the re-run");
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(Of(T("History.OpenInConsole")));
        var opened = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        opened.Text.ShouldBe($"SELECT '{marker}' AS m");
        opened.Results.ShouldBeEmpty();
        u.DoubleClick(list.GetVisualDescendants().OfType<ListBoxItem>().First());
        h.ViewModel.Factory.ActiveDocument.ShouldNotBe(opened);

        // The audit log: connections and changes, chained by hashes; tampering is found.
        u.Click(Of(T("Audit.Title")));
        var audit = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<AuditLogViewModel>();
        audit.Entries.ShouldContain(e => e.Action == "connect" && e.Target == "Alpha");
        audit.Entries.ShouldContain(e => e.Action == "ddl" && e.Details!.Contains(marker));
        u.Click(u.Find<Button>(T("Audit.Verify")));
        audit.IsIntact.ShouldBeTrue();
        audit.Verdict.ShouldBe(Loc("Audit.Intact", audit.Entries.Count));
        h.Screenshot("73-audit-log");
        await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(h.Services.Paths.Data, "history.db")};Pooling=false"))
        {
            await db.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = db.CreateCommand();
            command.CommandText = "UPDATE audit SET details = 'nothing to see' WHERE action = 'ddl'";
            (await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        }

        u.Click(h.Window.GetVisualDescendants().OfType<AuditLogView>().Single().GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == T("Audit.Refresh")));
        audit.Entries.ShouldContain(e => e.Details == "nothing to see");
        u.Click(u.Find<Button>(T("Audit.Verify")));
        audit.IsIntact.ShouldBeFalse();
        audit.Verdict!.ShouldStartWith(Loc("Audit.Broken", string.Empty)[..20]);
        u.RunFromPalette(T("Audit.Title"));
        h.ViewModel.Factory.ActiveDocument.ShouldBe(audit);

        // Clearing the history asks first; the audit log stays.
        u.Click(Of(T("History.Clear")));
        u.Click(u.Find<Button>("ConfirmNo"));
        history.Entries.ShouldNotBeEmpty();
        u.Click(Of(T("History.Clear")));
        u.Click(u.Find<Button>("ConfirmYes"));
        history.Entries.ShouldBeEmpty();
        h.Services.History.AuditLog().ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0027", "EDIT-0120", "EDIT-0121", "EDIT-0088", "EXEC-0056", "EXEC-0086", "EXEC-0087", "EXEC-0119", "EDIT-0036", "EDIT-0154")]
    public async Task Settings_pages_set_the_editor_execution_and_code_style_of_consoles()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        var settings = h.Services.Settings;

        // SQL editor page.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        foreach (var (key, value) in new[]
        {
            ("Settings.DangerWarnings", false), ("Settings.AutoCloseBrackets", false), ("Settings.HighlightOccurrences", false),
            ("Settings.SplitStrings", false), ("Settings.CloseBlocks", false), ("Settings.KeywordCaseOnEnter", true),
            ("Settings.StripCodeOnPaste", false), ("Settings.ShowWhitespace", true), ("Settings.TabSpaces", false), ("Settings.BlockComments", true),
        })
        {
            u.Check(T(key), value);
        }

        u.SetNumber(T("Settings.TabSize"), 2);
        u.SetNumber(T("Settings.ColumnGuide"), 80);
        u.SetNumber(T("Settings.LocalHistoryVersions"), 20);
        u.Check(T("Settings.VimMode"));
        settings.Current.Editor.VimMode.ShouldBeTrue();
        u.Check(T("Settings.VimMode"), false);
        settings.Current.Editor.LocalHistoryVersions.ShouldBe(20);
        u.TypeInto(u.Find<TextBox>(T("Settings.ConsoleTitle")), "{datasource} #{n}");
        h.Screenshot("74-settings-editor");
        var editor = settings.Current.Editor;
        (editor.DangerWarnings, editor.AutoCloseBrackets, editor.HighlightOccurrences, editor.SplitStringsOnEnter, editor.CloseBlocksOnEnter).ShouldBe((false, false, false, false, false));
        (editor.KeywordCaseOnEnter, editor.StripCodeOnPaste, editor.ShowWhitespace, editor.TabInsertsSpaces, editor.BlockComments).ShouldBe((true, false, true, false, true));
        (editor.TabSize, editor.ColumnGuide, editor.ConsoleTitle).ShouldBe((2, 80, "{datasource} #{n}"));

        // Execution page.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Console.MaxRows"), 7);
        u.SetNumber(T("Console.Timeout"), 30);
        u.Pick(T("Console.OnError"), "Continue");
        u.Pick(T("Console.CommitMode"), "CommitAtEnd");
        u.Pick(T("Console.CaretStatement"), "BlankLines");
        u.Pick(T("Settings.ActivateOutput"), "Always");
        u.TypeInto(u.Find<TextBox>(T("Console.Delimiter")), "$");
        u.TypeInto(u.Find<TextBox>(T("Console.BatchSeparator")), "GO");
        u.TypeInto(u.Find<TextBox>(T("Console.CommandPrefix")), "#");
        foreach (var (key, value) in new[]
        {
            ("Console.PsqlCommands", false), ("Console.StripComments", true), ("Console.SingleBatch", true), ("Console.ShowSentSql", true),
            ("Settings.ClearOutput", true), ("Settings.NewResultTab", true), ("Console.QuestionMarks", false), ("Console.DollarMarks", false),
            ("Console.ColonMarks", false), ("Console.AtMarks", true), ("Console.InStrings", true),
        })
        {
            u.Check(T(key), value);
        }

        u.Check(T("Settings.MaskSensitive"), false);
        u.TypeInto(u.Find<TextBox>(T("Settings.SensitiveColumns")), "pin, secret");
        (settings.Current.Execution.MaskSensitiveColumns, settings.Current.Execution.SensitiveColumns).ShouldBe((false, "pin, secret"));
        h.Screenshot("75-settings-execution");
        var execution = settings.Current.Execution;
        (execution.MaxRows, execution.TimeoutSeconds, execution.Delimiter, execution.BatchSeparator, execution.CommandPrefix).ShouldBe((7L, 30, "$", "GO", "#"));
        (execution.OnError, execution.CommitMode, execution.CaretStatement, execution.ActivateOutput).ShouldBe(
            (Dude.Core.Execution.ErrorPolicy.Continue, Dude.Core.Execution.ScriptCommitMode.CommitAtEnd, Dude.Sql.Scripts.CaretStatementMode.BlankLines, Dude.Core.Settings.OutputActivation.Always));
        (execution.PsqlCommands, execution.StripComments, execution.SingleBatch, execution.ShowSentSql, execution.ClearOutput, execution.NewResultTab).ShouldBe((false, true, true, true, true, true));
        (execution.QuestionMarkParameters, execution.DollarParameters, execution.ColonParameters, execution.AtParameters, execution.ParametersInStrings).ShouldBe((false, false, false, true, true));

        // Code style page, with a live preview.
        u.OpenSettingsPage(T("Settings.Page.CodeStyle"));
        u.Pick(T("Settings.KeywordCase"), "Lower");
        u.Pick(T("Settings.IdentifierCase"), "Upper");
        u.SetNumber(T("Settings.IndentSize"), 2);
        foreach (var (key, value) in new[]
        {
            ("Settings.UseTabs", true), ("Settings.OneItemPerLine", false), ("Settings.LeadingCommas", true),
            ("Settings.BreakBeforeAndOr", false), ("Settings.BlankLines", false),
        })
        {
            u.Check(T(key), value);
        }

        u.Find<SelectableTextBlock>("StylePreview").Text!.ShouldStartWith("select O.ID");
        h.Screenshot("76-settings-code-style");
        u.Check(T("Settings.UseTabs"), false);

        // A new console takes the defaults: title, limits, splitting and parameters.
        var console = h.ViewModel.OpenConsole(source);
        console.Title.ShouldStartWith("Shop #");
        (console.MaxRows, console.TimeoutSeconds, console.Delimiter, console.SingleBatch, console.AtParameters).ShouldBe((7L, 30, "$", true, true));
        var view = h.EditorOf(console);
        (view.Options.ShowSpaces, view.Options.ShowColumnRulers, view.Options.ConvertTabsToSpaces, view.Options.IndentationSize).ShouldBe((true, true, false, 2));

        // Reformat follows the code style; comments are block comments; keywords are re-cased on Enter; nothing closes itself.
        u.Write(h, console, "SELECT a, b FROM t WHERE x = 1 AND y = 2");
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.ShouldStartWith("select A, B\nfrom T");
        u.Write(h, console, "a");
        u.SelectAll();
        u.Press(PhysicalKey.Slash, Ctrl);
        console.Text.ShouldBe("/* a */");
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("select 1\n");
        u.Write(h, console, "SELECT f");
        u.Type("(");
        console.Text.ShouldBe("SELECT f(");
        u.Write(h, console, "DELETE FROM t");
        console.Dangers.ShouldBeEmpty();

        // One batch, sent SQL echoed, output cleared and shown, results kept in new tabs.
        u.Write(h, console, "SELECT 1 AS a; SELECT 2 AS b");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the batch");
        console.Log.ShouldHaveSingleItem();
        console.Output[0].ShouldBe("> SELECT 1 AS a; SELECT 2 AS b");
        h.ViewOf(console).GetVisualDescendants().OfType<TabControl>().First(t => t.Name == "ResultTabs").SelectedItem.ShouldBeOfType<TabItem>().Name.ShouldBe("OutputTab");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 4, "the second batch in new tabs");
        console.Output[0].ShouldBe("> SELECT 1 AS a; SELECT 2 AS b");
    }

    [AvaloniaFact]
    [Feature("EDIT-0025", "EDIT-0082", "EXEC-0030", "EXEC-0103")]
    public async Task A_sql_file_attaches_to_a_data_source_and_runs_there()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h, "Shop");
        pg.Add(h, "Other");
        var folder = Path.Combine(h.Root, "scripts");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "part.sql"), "SELECT 'included' AS part;");
        var file = Path.Combine(folder, "report.sql");
        File.WriteAllText(file, "@include part.sql\nSELECT 2 AS b;");
        h.ViewModel.OpenFiles([file]);
        var tab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        Harness.Pump();
        var view = h.Window.GetVisualDescendants().OfType<FileDocumentView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);

        // Not attached: nothing to run on.
        Of(T("File.Run")).IsEnabled.ShouldBeFalse();
        u.Pick((ComboBox)Of(T("File.DataSource")), "Other");
        u.Pick((ComboBox)Of(T("File.DataSource")), "Shop");
        tab.CaptureState()["dataSource"].ShouldBe(h.Services.DataSources.All.Single(s => s.Name == "Shop").Id.ToString("N"));
        h.Screenshot("77-sql-file-attached");

        // Run the file on its data source: a console runs it from the file's folder.
        u.Click(Of(T("File.Run")));
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Source.Name.ShouldBe("Shop");
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the file's statements");
        console.Results[0].Rows[0][0].ShouldBe("included");
        console.BaseDirectory.ShouldBe(folder);

        // Open it in a console without running; detach again.
        h.ViewModel.Factory.Show(tab);
        u.Click(Of(T("File.OpenInConsole")));
        var opened = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        opened.Text.ShouldBe("@include part.sql\nSELECT 2 AS b;");
        opened.Results.ShouldBeEmpty();
        h.ViewModel.Factory.Show(tab);
        u.Pick((ComboBox)Of(T("File.DataSource")), T("File.NoDataSource"));
        tab.CaptureState().ShouldNotContainKey("dataSource");

        // The attachment comes back with the session.
        var restored = new FileDocumentViewModel("again", file);
        restored.Target.Attach(() => h.Services.DataSources.All, (_, _, _, _) => { }, () => (restored.Text, restored.Path));
        restored.RestoreState(new Dictionary<string, string> { ["dataSource"] = h.Services.DataSources.All[0].Id.ToString("N") });
        restored.Target.IsAttached.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("EXEC-0087", "EXEC-0083", "EXEC-0024", "EXEC-0113", "EXEC-0161", "EXEC-0098", "EXEC-0074")]
    public async Task Run_options_change_how_a_console_splits_binds_and_commits_scripts()
    {
        var table = Unique("opts");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int PRIMARY KEY)");
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        var folder = Path.Combine(h.Root, "inc");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "one.sql"), "SELECT 'one' AS file;");
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        h.Screenshot("78-console-run-options");

        // Delimiter, batch separator, command prefix and the folder of @include.
        u.TypeInto(h.In<TextBox>(console, T("Console.Delimiter")), "/");
        u.Write(h, console, "SELECT 1 AS a /\nSELECT 2 AS b /");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "statements split at /");
        u.TypeInto(h.In<TextBox>(console, T("Console.Delimiter")), ";");
        u.TypeInto(h.In<TextBox>(console, T("Console.BatchSeparator")), "GO");
        u.Write(h, console, "SELECT 1 AS a\nGO\nSELECT 2 AS b\nGO");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2 && console.Results[1].Columns[0].Name == "b", "batches split at GO");
        u.TypeInto(h.In<TextBox>(console, T("Console.BatchSeparator")), string.Empty);
        u.TypeInto(h.In<TextBox>(console, T("Console.CommandPrefix")), "#");
        u.TypeInto(h.In<TextBox>(console, T("Console.BaseDirectory")), folder);
        u.Write(h, console, "#set n = 5\n#include one.sql\nSELECT ${n} AS n;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the client commands");
        console.Results[0].Rows[0][0].ShouldBe("one");
        console.Results[1].Rows[0][0].ShouldBe(5);
        u.TypeInto(h.In<TextBox>(console, T("Console.CommandPrefix")), "@");

        // psql commands, comment stripping, one batch and parameter markers.
        u.Click(h.In<CheckBox>(console, T("Console.PsqlCommands")));
        console.Split.PsqlCommands.ShouldBeFalse();
        u.Click(h.In<CheckBox>(console, T("Console.StripComments")));
        u.Click(h.In<CheckBox>(console, T("Console.ShowSentSql")));
        u.Write(h, console, "SELECT 1 /* note */ AS a;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the stripped statement");
        console.Output.ShouldContain("> SELECT 1   AS a");
        u.Click(h.In<CheckBox>(console, T("Console.SingleBatch")));
        u.Write(h, console, "SELECT 1 AS a; SELECT 2 AS b;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the single batch");
        console.Log[^1].Sql.ShouldBe("SELECT 1 AS a; SELECT 2 AS b;");
        u.Click(h.In<CheckBox>(console, T("Console.SingleBatch")));
        foreach (var marks in new[] { "Console.QuestionMarks", "Console.DollarMarks", "Console.ColonMarks", "Console.AtMarks", "Console.InStrings" })
        {
            u.Click(h.In<CheckBox>(console, T(marks)));
        }

        console.Parameters.ShouldBe(new Dude.Sql.Scripts.ParameterStyle { QuestionMark = false, Dollar = false, Colon = false, At = true, InsideStrings = true });
        u.Write(h, console, "SELECT ':not_a_parameter' AS t, @x::int AS x;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Question is { HasFields: true }, "the @ parameter");
        console.Question!.Fields.Select(f => f.Name).ShouldBe(["x"]);
        u.TypeInto(h.In<TextBox>(console, "x"), "3");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the bound @ parameter");

        // Commit at the end of a script in a manual transaction.
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Manual");
        u.Pick(h.In<ComboBox>(console, T("Console.CommitMode")), "CommitAtEnd");
        u.Write(h, console, $"INSERT INTO public.{table} VALUES (1);\nINSERT INTO public.{table} VALUES (2);");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning, "the committed script");
        console.InTransaction.ShouldBeFalse();
        console.TransactionLog.Count(r => r.State == ChangeState.Committed).ShouldBe(2);
        u.ResultTab(h, console, T("Console.Changes"));
        u.Click(h.In<ListBox>(console, T("Console.Changes")).GetVisualDescendants().OfType<ListBoxItem>().First());

        // The statement at the caret: by delimiters, or by blank lines in scripts without them.
        u.Pick(h.In<ComboBox>(console, T("Console.CaretStatement")), "BlankLines");
        u.Write(h, console, "SELECT 1 AS first\n\nSELECT 2 AS second");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "second", "the block at the caret");

        // Shortcuts of the console's commands: explain, analyze, run in a new tab, copy as one line.
        u.Press(PhysicalKey.E, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan from its shortcut");
        u.Press(PhysicalKey.E, Ctrl | Shift);
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: true }), "the analyzed plan from its shortcut");
        u.Click(h.In<ListBox>(console, T("Plan.Details")).GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(h.In<TabItem>(console, T("Plan.Raw")));
        u.Click(h.In<TextBox>(console, T("Plan.Raw")));
        var before = console.Results.Count;
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.Enter, Ctrl | Alt);
        await Until(() => !console.IsRunning && console.Results.Count == before + 1, "the run in a new tab");
        u.RunFromPalette(T("Console.CopyOneLine"));
        (await h.ClipboardText()).ShouldBe("SELECT 2 AS second");

        // Output and variables lists; cancelling a long statement.
        u.Write(h, console, "@set who = 'me'\nSELECT pg_sleep(8);");
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Auto");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.IsRunning && console.Log.Count > 0, "the sleep to start");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        u.Click(h.In<Button>(console, T("Console.Cancel")));
        await Until(() => !console.IsRunning, "the cancel", seconds: 20);
        u.ResultTab(h, console, T("Console.Output"));
        u.Click(h.In<ListBox>(console, T("Console.Output")).GetVisualDescendants().OfType<ListBoxItem>().First());
        u.ResultTab(h, console, T("Console.Variables"));
        u.Click(h.In<ListBox>(console, T("Console.Variables")).GetVisualDescendants().OfType<ListBoxItem>().First());

        // The audit log's entries.
        u.RunFromPalette(T("Audit.Title"));
        var audit = h.Window.GetVisualDescendants().OfType<AuditLogView>().Single();
        u.Click(audit.GetVisualDescendants().OfType<ListBoxItem>().First());
    }

    [AvaloniaFact]
    [Feature("MONI-0019", "MONI-0020", "MONI-0021", "MONI-0031", "MONI-0032", "MONI-0057", "MONI-0058", "MONI-0059", "MONI-0119", "MONI-0122", "MONI-0123", "EXEC-0062")]
    public async Task Plans_show_as_tree_diagram_table_text_statistics_and_issues()
    {
        var table = Unique("big");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int, v text); INSERT INTO public.{table} SELECT i, md5(i::text) FROM generate_series(1, 30000) i; ANALYZE public.{table};");
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SET work_mem = '64kB';");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the setting");

        // Explain only the selected part: the query, not the comment after it.
        var query = $"SELECT * FROM public.{table} WHERE v LIKE '%7a%' ORDER BY v";
        u.Write(h, console, query + " -- and nothing else");
        u.Press(PhysicalKey.Home, Ctrl);
        for (var i = 0; i < query.Length; i++)
        {
            u.Press(PhysicalKey.ArrowRight, Shift);
        }

        u.Press(PhysicalKey.E, Ctrl | Shift);
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is { Plan.Analyzed: true }), "the analyzed plan");
        var plan = console.Results.Single(r => r.Plan is not null).Plan!;
        plan.All.Select(r => r.Node.Operation).ShouldContain("Seq Scan");

        // Issues: large scan, rows thrown away by the filter, a sort on disk; one leads to its node.
        u.Click(h.In<TabItem>(console, T("Plan.Issues")));
        plan.Issues.Select(i => i.Message).ShouldContain(T("Plan.Issue.LargeScan"));
        plan.Issues.ShouldContain(i => i.Message.EndsWith("an index may help.", StringComparison.Ordinal) && i.Message != T("Plan.Issue.LargeScan"));
        plan.Issues.ShouldContain(i => i.Message == T("Plan.Issue.DiskSort"));
        var issues = h.In<ListBox>(console, T("Plan.Issues"));
        u.Click(issues.GetVisualDescendants().OfType<ListBoxItem>().Last());
        plan.SelectedRow!.Issues.ShouldNotBeEmpty();
        h.Screenshot("80-plan-issues");

        // The threshold marks expensive nodes; the search finds nodes and filters the table.
        u.SetNumber(T("Plan.Threshold"), 95);
        plan.All.Count(r => r.IsExpensive).ShouldBeLessThan(plan.All.Count);
        u.SetNumber(T("Plan.Threshold"), 1);
        plan.All.Where(r => r.Share >= 0.01).ShouldAllBe(r => r.IsExpensive);
        u.TypeInto(h.In<TextBox>(console, T("Plan.Search")), "seq");
        plan.Visible.ShouldHaveSingleItem().Node.Operation.ShouldBe("Seq Scan");
        plan.SelectedRow!.Node.Operation.ShouldBe("Seq Scan");
        u.Click(h.In<TabItem>(console, T("Plan.Table")));
        u.Click(h.In<DataGrid>(console, T("Plan.Table")).GetVisualDescendants().OfType<DataGridCell>().First());
        u.TypeInto(h.In<TextBox>(console, T("Plan.Search")), string.Empty);
        plan.Visible.Count().ShouldBe(plan.All.Count);

        // The diagram, zoomed; the text form; statistics per operation and table.
        u.Click(h.In<TabItem>(console, T("Plan.Diagram")));
        // Clicked towards its right end: the slider reaches down to 10 % now, so its middle is about where 100 % sits.
        var zoom = h.In<Slider>(console, T("Plan.Zoom"));
        u.ClickAt(zoom, new Point(zoom.Bounds.Width - 4, zoom.Bounds.Height / 2));
        plan.Zoom.ShouldBeGreaterThan(1);
        u.Click(h.ViewOf(console).GetVisualDescendants().OfType<Dude.App.Controls.PlanDiagram>().Single());
        h.Screenshot("81-plan-diagram");
        u.Click(h.In<TabItem>(console, T("Plan.Text")));
        h.In<TextBox>(console, T("Plan.Text")).Text!.ShouldContain("-> Seq Scan");
        u.Click(h.In<TextBox>(console, T("Plan.Text")));
        u.Click(h.In<TabItem>(console, T("Plan.Statistics")));
        plan.ByOperation.ShouldContain(s => s.Name == "Seq Scan");
        plan.ByRelation.ShouldHaveSingleItem().Name.ShouldBe(table);
        u.Click(h.In<ListBox>(console, T("Plan.ByOperation")).GetVisualDescendants().OfType<ListBoxItem>().First());
        u.Click(h.In<ListBox>(console, T("Plan.ByRelation")).GetVisualDescendants().OfType<ListBoxItem>().First());
        h.Screenshot("82-plan-statistics");

        // The diagram as a picture.
        var png = Path.Combine(h.Root, "plan.png");
        dialogs.SaveAs.Enqueue(png);
        u.Click(h.In<Button>(console, T("Plan.SavePng")));
        await Until(() => File.Exists(png), "the plan picture");
        console.Output[^1].ShouldBe(Loc("Plan.Saved", png));

        // A pasted plan (EXPLAIN … FORMAT JSON output) shows the same way; other text is refused.
        u.Write(h, console, plan.RawText);
        u.SelectAll();
        u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
        console.Results[^1].Title.ShouldBe(T("Plan.Pasted"));
        console.Results[^1].Plan!.Plan.Analyzed.ShouldBeTrue();
        u.Write(h, console, "SELECT 1");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.VisualizePlan"));
        console.Output[^1].ShouldBe(T("Plan.NotAPlan"));
    }

    [AvaloniaFact]
    [Feature("ADMN-0040", "ADMN-0153", "ADMN-0150", "ADMN-0017", "EXPL-0056", "EXPL-0123", "EXPL-0102")]
    public async Task Read_only_unlocks_sensitive_columns_colours_object_lookup_and_recent_scripts()
    {
        var table = Unique("secrets");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int PRIMARY KEY, login text, password_hash text); INSERT INTO public.{table} VALUES (1, 'ada', 'xyz');");
        using var h = new Harness();
        var u = new User(h);
        var locked = h.Services.DataSources.Save(pg.Add(h, "Locked") with { ReadOnly = true });
        var console = h.ViewModel.OpenConsole(locked);

        // Read-only: the change is refused, then allowed for a while after confirming, then refused again.
        u.Pick(h.In<ComboBox>(console, T("Console.TransactionMode")), "Auto");
        u.Write(h, console, $"UPDATE public.{table} SET login = 'ada2' WHERE id = 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the refused update");
        console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Blocked);
        u.Click(h.In<Button>(console, T("Console.Unlock5")));
        await Until(() => console.Question is not null, "the unlock question");
        u.Click(h.In<Button>(console, T("Console.Stop")));
        console.IsReadOnly.ShouldBeTrue();
        u.Click(h.In<Button>(console, T("Console.Unlock1")));
        await Until(() => console.Question is not null, "the unlock question again");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !console.IsReadOnly, "the unlock");
        h.In<TextBlock>(console, "UnlockedChip").Text!.ShouldStartWith(Loc("Console.UnlockedUntil", DateTimeOffset.Now)[..10]);
        h.Screenshot("83-console-unlocked");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.Question is not null, "the confirmation of the change");
        u.Click(h.In<Button>(console, T("Common.Ok")));
        await Until(() => !console.IsRunning, "the allowed update");
        console.Output.ShouldContain("UPDATE 1");
        u.Click(h.In<Button>(console, T("Console.Lock")));
        console.IsReadOnly.ShouldBeTrue();
        h.Services.History.AuditLog().ShouldContain(a => a.Action == "unlock" && a.Target == "Locked");

        // Sensitive columns are masked (also when copied) until the column is revealed.
        u.Write(h, console, $"SELECT login, password_hash FROM public.{table}");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the masked result");
        var result = console.Results[0];
        result.Masked.ShouldBe([1]);
        DataGridCell Cell(int column) => h.ViewOf(console).GetVisualDescendants().OfType<DataGridRow>().First(r => r.IsEffectivelyVisible).GetVisualDescendants().OfType<DataGridCell>().ElementAt(column);
        Cell(1).GetVisualDescendants().OfType<TextBlock>().First().Text.ShouldBe(Dude.Core.Connections.ColumnMasking.Mask);
        u.ChooseFromMenu(Cell(0), T("Table.Copy"));
        (await h.ClipboardText()).ShouldBe($"login\tpassword_hash\nada2\t{Dude.Core.Connections.ColumnMasking.Mask}\n");
        u.Click(Cell(1));
        u.ChooseFromMenu(Cell(1), T("Console.RevealColumn"));
        result.Masked.ShouldBeEmpty();
        Cell(1).GetVisualDescendants().OfType<TextBlock>().First().Text.ShouldBe("xyz");

        // The data source's colour: only where Settings > SQL editor asks for it.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ColorBorder"), false);
        u.Check(T("Settings.ColorBackground"), true);
        u.Check(T("Settings.ColorToolbar"), true);
        u.Check(T("Settings.ColorResults"), true);
        u.Check(T("Settings.ColorTabs"), false);
        h.ViewModel.Factory.Show(console);
        Harness.Pump();
        (console.ShowColorBorder, console.TabColor).ShouldBe((false, (string?)null));
        console.EditorTint.ShouldBe("#18" + console.Color.TrimStart('#'));
        h.Screenshot("84-console-colours");
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.ColorTabs"), true);
        u.Check(T("Settings.ColorBorder"), true);
        h.ViewModel.Factory.Show(console);

        // Look up the object at the caret in the explorer: a table opens; an unknown name is reported.
        await u.ExpandSource(h, "Locked");
        u.Write(h, console, "SELECT * FROM sales.customers");
        u.Press(PhysicalKey.F12);
        var tableTab = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>();
        tableTab.Table.Name.ShouldBe("customers");
        h.ViewModel.Factory.Show(console);
        u.Write(h, console, "SELECT * FROM nowhere_at_all");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.LookUp"));
        console.Output[^1].ShouldBe(Loc("Console.NotInExplorer", "nowhere_at_all"));

        // The last script of a data source comes back from the explorer's selection.
        u.Click(u.TreeRow("Locked"));
        u.RunFromPalette(T("Console.OpenRecentScript"));
        var recent = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        recent.ShouldNotBe(console);
        recent.Text.ShouldBe($"SELECT login, password_hash FROM public.{table}");
    }

    [AvaloniaFact]
    [Feature("ADMN-0020", "MONI-0034", "ADMN-0043", "ADMN-0153")]
    public async Task Restrictions_explain_defaults_custom_watermarks_and_masked_editable_results()
    {
        var table = Unique("restrict");
        await ExplorerUiTests.Sql(pg, $"CREATE TABLE public.{table} (id int PRIMARY KEY, api_token text); INSERT INTO public.{table} VALUES (1, 'tok-1'), (2, 'tok-2');");
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h, "Guarded");

        // The data source editor: restrictions and explain defaults on the Options tab.
        u.ChooseFromMenu(u.TreeRow("Guarded"), T("Explorer.Edit"));
        u.Click(u.Find<TabItem>(T("DataSource.TabOptions")));
        foreach (var key in new[] { "DataSource.NoStructure", "DataSource.NoScripts", "DataSource.NoImport", "DataSource.ExplainBuffers", "DataSource.ExplainVerbose", "DataSource.ExplainSettings" })
        {
            u.Check(T(key));
        }

        h.Screenshot("85-data-source-restrictions");
        u.Click(u.Find<Button>(T("DataSource.Save")));
        source = h.Services.DataSources.Find(source.Id)!;
        (source.Restrictions.NoStructureChanges, source.Restrictions.NoScripts, source.Restrictions.NoImport, source.Restrictions.NoDataEdits).ShouldBe((true, true, true, false));
        source.Explain.ShouldBe(new Dude.Core.Connections.ExplainDefaults { Buffers = true, Verbose = true, Settings = true });

        // The console honours them: explain options preset, structure changes and scripts refused.
        var console = h.ViewModel.OpenConsole(source);
        (console.ExplainBuffers, console.ExplainVerbose, console.ExplainSettings).ShouldBe((true, true, true));
        u.Write(h, console, $"ALTER TABLE public.{table} ADD COLUMN extra int");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the refused change");
        console.Log[^1].Status.ShouldBe(Dude.Core.History.RunStatus.Blocked);
        u.Write(h, console, "SELECT 1; SELECT 2;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning, "the refused script");
        console.Results.ShouldBeEmpty();

        // A sensitive column of an editable result: masked, one value revealed, then the column; editing still works.
        u.Write(h, console, $"SELECT id, api_token FROM public.{table} ORDER BY id");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Buffer is not null, "the editable masked rows");
        var result = console.Results[0];
        DataGridRow Row(int i) => h.ViewOf(console).GetVisualDescendants().OfType<DataGridRow>().Where(r => r.IsEffectivelyVisible).ElementAt(i);
        string Shown(int row) => Row(row).GetVisualDescendants().OfType<DataGridCell>().ElementAt(1).GetVisualDescendants().OfType<TextBlock>().First().Text!;
        Shown(0).ShouldBe(Dude.Core.Connections.ColumnMasking.Mask);
        var cell = Row(0).GetVisualDescendants().OfType<DataGridCell>().ElementAt(1);
        u.Click(cell);
        u.ChooseFromMenu(cell, T("Console.RevealValue"));
        Shown(0).ShouldBe("tok-1");
        Shown(1).ShouldBe(Dude.Core.Connections.ColumnMasking.Mask);
        u.ChooseFromMenu(Row(1).GetVisualDescendants().OfType<DataGridCell>().ElementAt(1), T("Console.RevealColumn"));
        Shown(1).ShouldBe("tok-2");
        result.Masked.ShouldBeEmpty();

        // A read-only result: one value revealed.
        u.Write(h, console, $"SELECT api_token FROM public.{table} ORDER BY id");
        h.ViewModel.Settings.Console.MaskSensitiveColumns.ShouldBeTrue();
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Buffer is null, "the read-only masked rows");
        var plain = h.ViewOf(console).GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible);
        u.Click(plain);
        u.ChooseFromMenu(plain, T("Console.RevealValue"));
        console.Results[0].Revealed.ShouldHaveSingleItem();

        // No data edits (ticked in the data source editor): results stay read-only, and so does the table editor.
        var table0 = await u.OpenTable(h, "public", table, "Guarded");
        table0.CanEdit.ShouldBeTrue();
        h.ViewModel.Factory.CloseTab(table0);
        u.ChooseFromMenu(u.TreeRow("Guarded"), T("Explorer.Edit"));
        u.Click(u.Find<TabItem>(T("DataSource.TabOptions")));
        u.Check(T("DataSource.NoDataEdits"));
        u.Click(u.Find<Button>(T("DataSource.Save")));
        h.Services.DataSources.Find(source.Id)!.Restrictions.NoDataEdits.ShouldBeTrue();
        var locked = await u.OpenTable(h, "public", table, "Guarded");
        locked.CanEdit.ShouldBeFalse();
        var reader = h.ViewModel.OpenConsole(h.Services.DataSources.Find(source.Id)!);
        u.Write(h, reader, $"SELECT id FROM public.{table}");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !reader.IsRunning && reader.Results.Count == 1, "the rows");
        reader.Results[0].Buffer.ShouldBeNull();

        // The connection type's watermark: own text, size and colour.
        h.ViewModel.OpenConnectionTypes();
        var types = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ConnectionTypesViewModel>();
        types.Selected = types.Types.First(t => t.Name == "Production");
        Harness.Pump();
        u.TypeInto(u.Find<TextBox>(T("Types.WatermarkText")), "LIVE DATA");
        u.SetNumber(T("Types.WatermarkSize"), 60);
        u.TypeInto(u.Find<TextBox>(T("Types.WatermarkColor")), "#aa0000");
        u.Click(u.Find<Button>(T("Types.Save")));
        var production = h.Services.DataSources.AllConnectionTypes.Single(t => t.Name == "Production");
        (production.WatermarkText, production.WatermarkSize, production.WatermarkColor).ShouldBe(("LIVE DATA", 60d, "#AA0000"));
        var live = h.ViewModel.OpenConsole(h.Services.DataSources.Save(pg.Add(h, "Live") with { ConnectionType = Dude.Core.Connections.ConnectionTypes.Production }));
        var mark = h.In<TextBlock>(live, "EditorWatermark");
        (mark.Text, mark.FontSize).ShouldBe(("LIVE DATA", 60d));
        h.Screenshot("86-console-custom-watermark");
    }

    [AvaloniaFact]
    [Feature("EXEC-0031", "EXEC-0102", "EDIT-0080")]
    public async Task Reconnects_after_a_dropped_connection_runs_on_several_data_sources_and_takes_dropped_objects()
    {
        using var h = new Harness();
        var u = new User(h);
        var shop = pg.Add(h, "Shop");
        pg.Add(h, "Mirror");
        var console = h.ViewModel.OpenConsole(shop);

        // The server ends the console's session; the next run connects again and runs.
        u.Write(h, console, "SELECT pg_backend_pid()");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the session id");
        var pid = console.Results[0].Rows[0][0];
        await ExplorerUiTests.Sql(pg, $"SELECT pg_terminate_backend({pid})");
        u.Write(h, console, "SELECT 42 AS answer");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "answer", "the re-run");
        console.Output.ShouldContain(T("Console.Reconnecting"));

        // The script on several data sources, one after the other.
        u.Write(h, console, "SELECT current_database();");
        u.Click(h.In<ToggleButton>(console, T("Console.SeveralTargets")));
        u.Click(h.In<CheckBox>(console, "Shop"));
        u.Click(h.In<CheckBox>(console, "Mirror"));
        h.Screenshot("87-console-several-targets");
        u.Click(h.In<Button>(console, T("Console.RunOnTargets")));
        await Until(() => !console.IsRunning && console.Output.Count(o => o.Contains(": 1 statements", StringComparison.Ordinal)) == 2, "both data sources");
        console.Output.ShouldContain(Loc("Console.RunningOn", "Mirror"));

        // An explorer object dropped on the editor: its name, or a SELECT of it with Ctrl.
        u.Write(h, console, string.Empty);
        var editor = h.EditorOf(console);
        u.Drag(h.In<ToggleButton>(console, T("Console.SeveralTargets")), QueryConsoleUserExtensions.ObjectDrag(shop.Id, "sales.orders"), editor);
        console.Text.ShouldBe("sales.orders");
        u.Write(h, console, string.Empty);
        h.DropOn(editor, QueryConsoleUserExtensions.ObjectDrag(shop.Id, "sales.customers"), Avalonia.Input.RawInputModifiers.Control);
        console.Text.ShouldBe("SELECT * FROM sales.customers;");

        // Other explorer nodes (a folder) are not taken.
        var folder = new Avalonia.Input.DataTransferItem();
        folder.Set(ExplorerToolView.NodeFormat, "folder:Shop");
        var other = new Avalonia.Input.DataTransfer();
        other.Add(folder);
        h.DropOn(editor, other, Avalonia.Input.RawInputModifiers.None);
        console.Text.ShouldBe("SELECT * FROM sales.customers;");
    }

    [AvaloniaFact]
    [Feature("EDIT-0090", "EDIT-0132", "EDIT-0159")]
    public async Task Live_templates_expand_with_tab_from_a_list_are_saved_from_a_selection_and_managed_in_settings()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(pg.Add(h));

        // A template's name and Tab: its fields are filled in one after the other.
        u.Write(h, console, "sel");
        u.Press(PhysicalKey.Tab);
        console.Text.ShouldBe("SELECT * FROM table;");
        u.Type("sales.orders");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT * FROM sales.orders;");

        // From the list (shortcut and menu), filtered by typing.
        u.Write(h, console, string.Empty);
        u.Press(PhysicalKey.J, Ctrl | Alt);
        u.Type("cnt");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldBe("SELECT count(*) FROM table;");
        u.Write(h, console, string.Empty);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuTemplates"), T("Console.InsertTemplate"));
        u.Type("hdr");
        u.Press(PhysicalKey.Enter);
        console.Text.ShouldContain("-- title");
        console.Text.ShouldContain(Environment.UserName);

        // A field used twice is typed once; the selection field of a template expanded by Tab is empty.
        u.Write(h, console, "join");
        u.Press(PhysicalKey.Tab);
        u.Type("orders");
        u.Press(PhysicalKey.Escape);
        console.Text.ShouldContain("FROM orders a");
        u.Write(h, console, "cte");
        u.Press(PhysicalKey.Tab);
        u.Press(PhysicalKey.Escape);
        console.Text.ShouldStartWith("WITH name AS (");

        // The selection becomes a template of its own.
        u.Write(h, console, "SELECT 42 AS answer");
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuTemplates"), T("Console.SaveTemplate"));
        u.Answer("answer");
        await Until(() => h.Services.Settings.Current.Templates.Any(t => t.Name == "answer"), "the saved template");
        u.Write(h, console, "answer");
        u.Press(PhysicalKey.Tab);
        console.Text.ShouldBe("SELECT 42 AS answer");

        // The templates page: edit, add, remove, export and import.
        u.OpenSettingsPage(T("Settings.Page.Templates"));
        var mine = u.Find<ListBox>(T("Settings.MyTemplates"));
        u.Click(mine.GetVisualDescendants().OfType<ListBoxItem>().First());
        u.TypeInto(u.Find<TextBox>(T("Settings.TemplateName")), "ans");
        u.TypeInto(u.Find<TextBox>(T("Settings.TemplateDescription")), "The answer");
        u.TypeInto(u.Find<TextBox>(T("Settings.TemplateBody")), "SELECT $n$ * 2$END$;");
        h.Services.Settings.Current.Templates.Single().ShouldBe(new Dude.Sql.Editing.SqlTemplate("ans", "The answer", "SELECT $n$ * 2$END$;") { Dialect = "PostgreSQL" });
        u.Click(u.Find<Button>(T("Settings.AddTemplate")));
        h.Services.Settings.Current.Templates.Count.ShouldBe(2);
        u.Click(u.Find<Button>(T("Settings.RemoveTemplate")));
        h.Services.Settings.Current.Templates.Count.ShouldBe(1);
        var file = Path.Combine(h.Root, "templates.json");
        dialogs.SaveAs.Enqueue(file);
        u.Click(u.Find<Button>(T("Settings.ExportTemplates")));
        await Until(() => File.Exists(file), "the exported templates");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"ans\"", "\"twice\"", StringComparison.Ordinal));
        dialogs.Files.Enqueue([file]);
        u.Click(u.Find<Button>(T("Settings.ImportTemplates")));
        await Until(() => h.Services.Settings.Current.Templates.Count == 2, "the imported template");
        dialogs.Files.Enqueue([file]);
        u.Click(u.Find<Button>(T("Settings.ImportTemplates")));
        await Until(() => h.ViewModel.Settings.Console.Templates.Count == 2, "the re-imported template replacing its namesake");
        u.Click(u.Find<ListBox>(T("Settings.BuiltInTemplates")).GetVisualDescendants().OfType<ListBoxItem>().First());
        h.Screenshot("88-settings-templates");
    }

    [AvaloniaFact]
    [Feature("IOEX-0006", "CONN-0121")]
    public async Task Results_open_the_export_and_an_unreachable_server_only_reports_in_the_output()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT 1 AS a, 'secret' AS password UNION ALL SELECT 2, 'other'");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the rows");

        // Export… from the result's bar: every row; from the grid's menu: the selected rows offered as a selection.
        u.Click(h.In<Button>(console, T("Console.Export")));
        var export = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        export.HasSelection.ShouldBeFalse();
        h.ViewModel.Factory.Show(console);
        var cell = h.ViewOf(console).GetVisualDescendants().OfType<DataGridCell>().First(c => c.IsEffectivelyVisible);
        u.Click(cell);
        u.ChooseFromMenu(cell, T("Console.Export"));
        var selected = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ExportViewModel>();
        selected.HasSelection.ShouldBeTrue();
        selected.SelectionOnly.ShouldBeTrue();

        // A data source on a dead port: every action reports in the output, nothing escapes.
        var dead = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource
        {
            Name = "Dead",
            Host = "127.0.0.1",
            Port = 1,
            Database = "x",
            User = "x",
            PasswordSource = Dude.Core.Connections.PasswordSource.None,
        });
        var lost = h.ViewModel.OpenConsole(dead);
        u.Write(h, lost, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !lost.IsRunning && lost.Output.Count > 0, "the failed run");
        u.Press(PhysicalKey.E, Ctrl);
        await Until(() => !lost.IsRunning && lost.Output.Count > 1, "the failed explain");
        u.Click(h.In<Button>(lost, T("Console.Commit")).IsEnabled ? h.In<Button>(lost, T("Console.Commit")) : h.In<Button>(lost, T("Console.Run")));
        await Until(() => !lost.IsRunning && lost.Output.Count > 2, "another failed run");
        h.ViewModel.Factory.ActiveDocument.ShouldBe(lost);
    }

    [AvaloniaFact]
    [Feature("EDIT-0005", "EDIT-0058", "EDIT-0241")]
    public void Several_carets_type_and_delete_together()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));

        // Carets on the lines below: typing and deleting happen at each.
        u.Write(h, console, "a\nb\nc");
        u.CaretTo(0);
        u.Press(PhysicalKey.ArrowDown, Ctrl | Alt);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuCarets"), T("Console.AddCaretBelow"));
        console.ExtraCarets.Count.ShouldBe(2);
        h.Screenshot("89-console-carets");
        u.Type("x");
        console.Text.ShouldBe("xa\nxb\nxc");
        u.Press(PhysicalKey.Backspace);
        console.Text.ShouldBe("a\nb\nc");
        u.Press(PhysicalKey.Delete);
        console.Text.ShouldBe("\n\n");
        u.Press(PhysicalKey.Escape);
        console.ExtraCarets.ShouldBeEmpty();

        // Upward too, from the last line.
        u.Write(h, console, "a\nb");
        u.Press(PhysicalKey.ArrowUp, Ctrl | Alt);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuCarets"), T("Console.AddCaretAbove"));
        console.ExtraCarets.ShouldHaveSingleItem();
        u.Type("!");
        console.Text.ShouldBe("a!\nb!");

        // Select the word, then its next occurrences: renaming them all at once.
        u.Write(h, console, "SELECT id FROM t WHERE id > 0 ORDER BY id");
        u.Click(h.EditorOf(console));
        u.CaretTo(8);
        u.Press(PhysicalKey.J, Alt);
        console.SelectionLength.ShouldBe(2);
        u.Press(PhysicalKey.J, Alt);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuCarets"), T("Console.SelectNextOccurrence"));
        console.ExtraCarets.Count.ShouldBe(2);
        u.Type("key");
        console.Text.ShouldBe("SELECT key FROM t WHERE key > 0 ORDER BY key");

        // Alt+click adds a caret where it lands; a plain click leaves one caret.
        u.Write(h, console, string.Join("\n", Enumerable.Repeat("line", 40)));
        var editor = h.EditorOf(console);
        u.Click(editor, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.Alt);
        console.ExtraCarets.ShouldHaveSingleItem();
        u.Click(editor);
        console.ExtraCarets.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0064", "EDIT-0242")]
    public async Task Local_history_keeps_compares_labels_and_restores_versions_of_the_console()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT 1 AS first");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the first run");
        u.Write(h, console, "SELECT 2 AS second");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the second run");
        u.Write(h, console, "SELECT 3 AS third");

        u.ResultTab(h, console, T("Console.LocalHistory"));
        console.Versions.Select(v => v.Text).ShouldBe(["SELECT 2 AS second", "SELECT 1 AS first"]);
        var list = h.In<ListBox>(console, T("Console.LocalHistory"));
        u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().Last());
        console.Comparison.ShouldBe("+ SELECT 3 AS third\n- SELECT 1 AS first");
        u.Click(h.In<TextBox>(console, T("Console.Comparison")));
        h.Screenshot("90-console-local-history");
        u.Click(h.In<Button>(console, T("Console.RestoreVersion")));
        console.Text.ShouldBe("SELECT 1 AS first");
        console.Versions[0].Text.ShouldBe("SELECT 3 AS third");
        u.Click(h.In<Button>(console, T("Console.LabelVersion")));
        u.Answer("baseline");
        await Until(() => console.Versions.Any(v => v.Label == "baseline"), "the labelled version");

        // The versions outlive the console.
        h.Services.LocalHistory.Versions(console.Id).Count.ShouldBe(4);

        // A ROLLBACK typed in the console settles the transaction's changes too.
        u.Write(h, console, "BEGIN");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning, "the transaction");
        u.Write(h, console, "ROLLBACK");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Output.Count > 0, "the rollback");
    }

    [AvaloniaFact]
    [Feature("EDIT-0018", "EDIT-0019", "EDIT-0122", "EDIT-0130")]
    public void Vim_keys_move_edit_and_select_in_the_sql_editor()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "select a\nfrom t");
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Check(T("Settings.VimMode"));
        h.ViewModel.Factory.Show(console);
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.Escape);
        h.In<TextBlock>(console, "VimStatus").Text.ShouldBe("NORMAL");

        // Motions, deleting a line and putting it back, undo.
        u.Press(PhysicalKey.G, Shift);
        console.Caret.ShouldBe(console.Text.Length);
        u.Press(PhysicalKey.G);
        u.Press(PhysicalKey.G);
        console.Caret.ShouldBe(0);
        u.Press(PhysicalKey.W);
        console.Caret.ShouldBe(7);
        u.Press(PhysicalKey.Digit4, Shift);
        u.Press(PhysicalKey.Digit0);
        u.Press(PhysicalKey.D);
        u.Press(PhysicalKey.D);
        console.Text.ShouldBe("from t");
        u.Press(PhysicalKey.P);
        console.Text.ShouldBe("from t\nselect a");
        u.Press(PhysicalKey.U);
        console.Text.ShouldBe("from t");
        u.Type("zzz");
        console.Text.ShouldBe("from t");

        // Insert mode types; Esc returns to normal mode; visual mode selects and deletes.
        u.Press(PhysicalKey.A, Shift);
        h.In<TextBlock>(console, "VimStatus").Text.ShouldBe("-- INSERT --");
        u.Type(" x");
        console.Text.ShouldBe("from t x");
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.Digit0);
        u.Press(PhysicalKey.V);
        h.In<TextBlock>(console, "VimStatus").Text.ShouldBe("-- VISUAL --");
        u.Press(PhysicalKey.L);
        u.Press(PhysicalKey.L);
        u.Press(PhysicalKey.L);
        console.SelectionLength.ShouldBe(4);
        u.Press(PhysicalKey.X);
        console.Text.ShouldBe(" t x");
        u.Press(PhysicalKey.ArrowRight);
        console.Caret.ShouldBe(1);
        h.Screenshot("91-console-vim");

        // Keys with Ctrl, digits other than 0 and shifted 0 are not Vim's: Ctrl+A selects all as usual.
        u.Press(PhysicalKey.Digit4);
        u.Press(PhysicalKey.Digit0, Shift);
        console.Text.ShouldBe(" t x");
        u.Press(PhysicalKey.A, Ctrl);
        console.SelectionLength.ShouldBe(4);
    }

    [AvaloniaFact]
    [Feature("EDIT-0071")]
    public async Task The_script_and_a_result_print_to_pdf()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, string.Join("\n", Enumerable.Range(1, 120).Select(i => $"SELECT {i} AS n, '{new string('x', 120)}' AS long_text;")));
        var script = Path.Combine(h.Root, "script.pdf");
        dialogs.SaveAs.Enqueue(script);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.PrintScript"));
        await Until(() => File.Exists(script), "the printed script");
        File.ReadAllBytes(script).AsSpan(0, 5).ToArray().ShouldBe("%PDF-"u8.ToArray());
        console.Output[^1].ShouldBe(Loc("Console.Printed", 5, script));

        u.Write(h, console, "SELECT g AS n FROM generate_series(1, 30) g");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the rows");
        var result = Path.Combine(h.Root, "result.pdf");
        dialogs.SaveAs.Enqueue(result);
        u.Click(h.In<Button>(console, T("Console.PrintResult")));
        await Until(() => File.Exists(result), "the printed result");
        dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "missing", "x.pdf"));
        u.Click(h.In<Button>(console, T("Console.PrintResult")));
        await Until(() => console.Output[^1].Contains("missing", StringComparison.Ordinal), "the failure");
    }


    [AvaloniaFact]
    [Feature("EXEC-0042", "EXEC-0043", "EXEC-0044", "EXEC-0045")]
    public async Task The_services_window_shows_sessions_and_moves_consoles_between_data_sources()
    {
        using var h = new Harness();
        var u = new User(h);
        var alpha = pg.Add(h, "Alpha");
        pg.Add(h, "Beta");
        var console = h.ViewModel.OpenConsole(alpha);
        u.Write(h, console, "SELECT pg_backend_pid()");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the first run");
        var pid = console.Results[0].Rows[0][0];

        u.RunFromPalette(T("Services.Title"));
        var services = h.ViewModel.Factory.ServicesTool;
        h.ViewModel.Factory.IsToolVisible(services).ShouldBeTrue();
        var view = h.Window.GetVisualDescendants().OfType<ServicesToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        Control Row(int index) => ((ListBox)Of(T("Services.Title"))).ContainerFromIndex(index)!;
        services.Rows.Select(r => (r.Label, r.IsConnected)).ShouldBe([("Alpha", true), (console.Title!, true)]);
        h.Screenshot("92-console-services");

        // A new session for the console.
        u.Click(Row(1));
        u.Click(Of(T("Services.NewSession")));
        await Until(() => console.IsConnected && !console.IsRunning, "the new session");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && !Equals(console.Results[0].Rows[0][0], pid), "a run on the new session");

        // Close every session of Alpha.
        u.Click(Row(0));
        u.Click(Of(T("Services.DisconnectAll")));
        await Until(() => services.Rows.Count == 2 && !services.Rows[0].IsConnected, "the closed sessions");
        services.Rows[1].Detail.ShouldBe(T("Services.NotConnected"));

        // Move the console to Beta.
        u.Click(Row(1));
        u.Pick((ComboBox)Of(T("Services.Target")), "Beta");
        u.Click(Of(T("Services.Attach")));
        await Until(() => console.Source.Name == "Beta", "the move");
        console.Text.ShouldBe("SELECT pg_backend_pid()");
        console.Output[^1].ShouldBe(Loc("Console.MovedTo", "Beta"));
        u.Click(Of(T("Services.Refresh")));
        services.Rows.Select(r => r.Label).ShouldContain("Beta");
    }


    [AvaloniaFact]
    [Feature("EDIT-0072", "EDIT-0095")]
    public void Misspelled_words_in_comments_and_strings_are_underlined_with_fixes()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "-- Retrun the custmers\nSELECT custmer_id, 'Helo' FROM custmers;");
        console.Misspellings.Select(m => m.Word).ShouldBe(["Retrun", "custmers", "Helo"]);
        h.Screenshot("93-console-spelling");

        // Replace with a suggestion, add a word to the dictionary, ignore one.
        u.CaretTo(5);
        u.ChooseFromMenu(h.EditorOf(console), "Return");
        console.Text.ShouldStartWith("-- Return the custmers");
        u.CaretTo(console.Text.IndexOf("custmers", StringComparison.Ordinal) + 2);
        u.ChooseFromMenu(h.EditorOf(console), Loc("Console.AddToDictionary", "custmers"));
        h.Services.Settings.Current.Editor.SpellingWords.ShouldContain("custmers");
        u.CaretTo(console.Text.IndexOf("Helo", StringComparison.Ordinal) + 1);
        u.ChooseFromMenu(h.EditorOf(console), Loc("Console.IgnoreWord", "Helo"));
        console.Misspellings.ShouldBeEmpty();
        // Right-clicking a misspelled word offers its fixes wherever the caret is.
        u.Write(h, console, string.Join("\n", Enumerable.Repeat("-- qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq qwzxq", 60)));
        u.CaretTo(0);
        u.ChooseFromMenu(h.EditorOf(console), Loc("Console.IgnoreWord", "qwzxq"));
        console.Misspellings.ShouldBeEmpty();
        u.Write(h, console, "-- qxqxqxqx");
        u.CaretTo(4);
        u.Click(h.EditorOf(console), Avalonia.Input.MouseButton.Right);
        u.Find<MenuItem>(T("Console.NoSuggestions")).IsEnabled.ShouldBeFalse();
        u.Press(PhysicalKey.Escape);

        // The settings: the user's dictionary and turning spell checking off.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.TypeInto(u.Find<TextBox>(T("Settings.SpellingWords")), "custmers\nQxqxqxqx");
        h.Services.Settings.Current.Editor.SpellingWords.ShouldBe(["custmers", "qxqxqxqx"]);
        u.Check(T("Settings.SpellCheck"), false);
        h.Services.Settings.Current.Editor.SpellCheck.ShouldBeFalse();
        console.RefreshLook();
        console.Misspellings.ShouldBeEmpty();
    }


    [AvaloniaFact]
    [Feature("EXEC-0033", "EXEC-0034", "EXEC-0035", "EXEC-0036", "EXEC-0037")]
    public async Task Run_configurations_run_scripts_with_before_launch_tasks_and_save_their_output()
    {
        using var h = new Harness();
        var u = new User(h);
        var alpha = pg.Add(h, "Alpha");
        var beta = pg.Add(h, "Beta");
        var table = "run_" + Guid.NewGuid().ToString("N")[..8];
        var before = Path.Combine(h.Root, "before.txt");
        var output = Path.Combine(h.Root, "out.txt");
        u.OpenSettingsPage(T("Settings.Page.RunConfigurations"));
        void Add(string name, Action fill)
        {
            u.Click(u.Find<Button>(T("Run.Add")));
            u.TypeInto(u.Find<TextBox>(T("Run.Name")), name);
            fill();
        }

        Add("seed", () =>
        {
            u.TypeInto(u.Find<TextBox>(T("Run.Sql")), $"CREATE TABLE IF NOT EXISTS {table} (x int); INSERT INTO {table} VALUES (1), (2);");
            u.TypeInto(u.Find<TextBox>(T("Run.Schema")), "public");
        });
        Add("check", () =>
        {
            u.TypeInto(u.Find<TextBox>(T("Run.Sql")), $"SELECT count(*) AS n FROM {table}");
            u.TypeInto(u.Find<TextBox>(T("Run.Before")), "seed");
            u.TypeInto(u.Find<TextBox>(T("Run.BeforeCommand")), $"echo ready > '{before}'");
            u.Check(T("Run.DisconnectFirst"));
            u.TypeInto(u.Find<TextBox>(T("Run.OutputFile")), output);
        });
        Add("both", () => u.TypeInto(u.Find<TextBox>(T("Run.Members")), "seed, check"));
        var saved = h.Services.Settings.Current.RunConfigurations;
        saved.Select(c => c.Name).ShouldBe(["seed", "check", "both"]);
        saved[1].Before.ShouldBe(["seed"]);
        saved[1].DisconnectFirst.ShouldBeTrue();
        saved[1].DataSourceId.ShouldBe(alpha.Id);
        h.Screenshot("94-run-configurations");

        // Run Anything: the palette runs a configuration by name; "check" runs "seed" first.
        u.RunFromPalette(Loc("Run.Command", "check"));
        await Until(() => File.Exists(output), "the saved output");
        File.ReadAllText(before).Trim().ShouldBe("ready");
        var consoles = h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().ToList();
        consoles.Count.ShouldBe(2);
        consoles[0].Output.ShouldContain(Loc("Run.Started", "seed"));
        File.ReadAllText(output).ShouldContain(Loc("Run.Started", "check"));
        consoles[1].Results[0].Rows[0][0].ShouldBe(2L);
        consoles[0].CurrentSchema.ShouldBe("public");

        // The compound configuration from the settings page runs both.
        u.OpenSettingsPage(T("Settings.Page.RunConfigurations"));
        u.Click(((ListBox)u.Find<ListBox>(T("Settings.Page.RunConfigurations"))).ContainerFromIndex(2)!);
        u.Click(u.Find<Button>(T("Run.Run")));
        await Until(() => h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Count() == 4 && h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().All(c => !c.IsRunning), "the compound run");
        h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Last().Results[0].Rows[0][0].ShouldBe(4L);

        // Failures: a failing command, a missing script file, a missing data source, an output file that cannot be written.
        var notifications = h.Services.Notifications.History.Count;
        u.OpenSettingsPage(T("Settings.Page.RunConfigurations"));
        u.Click(((ListBox)u.Find<ListBox>(T("Settings.Page.RunConfigurations"))).ContainerFromIndex(1)!);
        u.TypeInto(u.Find<TextBox>(T("Run.Before")), string.Empty);
        u.TypeInto(u.Find<TextBox>(T("Run.BeforeCommand")), "exit 3");
        u.Click(u.Find<Button>(T("Run.Run")));
        await Until(() => h.Services.Notifications.History.Count == notifications + 1, "the failed command");
        h.Services.Notifications.History[0].Message.ShouldBe(Loc("Run.CommandFailed", "exit 3", 3));
        u.TypeInto(u.Find<TextBox>(T("Run.BeforeCommand")), string.Empty);
        u.TypeInto(u.Find<TextBox>(T("Run.ScriptFile")), Path.Combine(h.Root, "missing.sql"));
        u.Click(u.Find<Button>(T("Run.Run")));
        await Until(() => h.Services.Notifications.History.Count == notifications + 2, "the missing file");
        u.TypeInto(u.Find<TextBox>(T("Run.ScriptFile")), string.Empty);
        u.TypeInto(u.Find<TextBox>(T("Run.OutputFile")), Path.Combine(h.Root, "no", "out.txt"));
        u.Pick(u.Find<ComboBox>(T("Run.DataSource")), "Beta");
        u.Click(u.Find<Button>(T("Run.Run")));
        await Until(() => h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Any(c => c.Source.Id == beta.Id && c.Output.Any(o => o.Contains("out.txt", StringComparison.Ordinal))), "the unwritable output");
        h.Services.DataSources.Remove(beta.Id);
        u.OpenSettingsPage(T("Settings.Page.RunConfigurations"));
        u.Click(u.Find<Button>(T("Run.Run")));
        await Until(() => h.Services.Notifications.History.Count == notifications + 3, "the missing data source");
        h.Services.Notifications.History[0].Message.ShouldBe(T("Run.NoDataSource"));

        u.Click(u.Find<Button>(T("Run.Remove")));
        h.Services.Settings.Current.RunConfigurations.Select(c => c.Name).ShouldBe(["seed", "both"]);
        h.Services.Commands.Find("run.config.check").ShouldBeNull();
        await ExplorerUiTests.Sql(pg, $"DROP TABLE {table}");
    }


    [AvaloniaFact]
    [Feature("EXEC-0054", "EXEC-0049", "GRID-0078", "GRID-0132", "GRID-0141", "GRID-0242")]
    public async Task Results_stack_side_by_side_open_in_a_tab_and_detach_into_a_window()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Pick(u.Find<ComboBox>(T("Settings.ResultLayout")), T("Enum.ResultLayout.Stacked"));
        h.Services.Settings.Current.Execution.ResultLayout.ShouldBe(Dude.Core.Settings.ResultLayout.Stacked);
        var console = h.ViewModel.OpenConsole(source);
        console.ResultLayout.ShouldBe(Dude.Core.Settings.ResultLayout.Stacked);
        u.Write(h, console, "SELECT 1 AS first, decode('0aff', 'hex') AS bin;\nSELECT 'two' AS second, 2 AS n;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the two results");

        // Stacked: one tab with both grids; side by side; back to a tab each.
        u.ResultTab(h, console, T("Console.AllResults"));
        var grids = h.ViewOf(console).GetVisualDescendants().OfType<DataGrid>().Where(g => g.IsEffectivelyVisible).ToList();
        grids.Count.ShouldBe(2);
        Avalonia.VisualExtensions.TranslatePoint(grids[1], default, grids[0])!.Value.Y.ShouldBeGreaterThan(0);
        h.Screenshot("95-console-results-stacked");
        h.ViewOf(console).GetVisualDescendants().OfType<TextBlock>().ShouldContain(t => t.Text == "0x0AFF");
        h.ViewOf(console).GetVisualDescendants().OfType<TextBlock>().Count(t => t.IsEffectivelyVisible && t.Text == Loc("Console.ColumnCount", 2)).ShouldBe(2);
        u.Click(h.ViewOf(console).GetVisualDescendants().OfType<ToggleButton>().First(b => b.IsEffectivelyVisible && Equals(b.Content, T("Console.Pin"))));
        console.Results[0].IsPinned.ShouldBeTrue();
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Pick(h.In<ComboBox>(console, T("Console.ResultLayout")), T("Enum.ResultLayout.SideBySide"));
        u.ResultTab(h, console, T("Console.AllResults"));
        grids = [.. h.ViewOf(console).GetVisualDescendants().OfType<DataGrid>().Where(g => g.IsEffectivelyVisible)];
        Avalonia.VisualExtensions.TranslatePoint(grids[1], default, grids[0])!.Value.X.ShouldBeGreaterThan(0);
        h.Screenshot("96-console-results-side-by-side");
        u.Pick(h.In<ComboBox>(console, T("Console.ResultLayout")), T("Enum.ResultLayout.Tabs"));
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.ResultTab(h, console, console.Results[1].Title);

        // Its own tab: the rows stay in the console too.
        u.Click(h.In<Button>(console, T("Console.OpenInTab")));
        var document = h.ViewModel.Factory.OpenDocuments.OfType<ResultDocumentViewModel>().Single();
        document.Result.ShouldBe(console.Results[1]);
        document.Title.ShouldEndWith(console.Results[1].Title);
        Harness.Pump();
        h.Window.GetVisualDescendants().OfType<ResultDocumentView>().Single().GetVisualDescendants().OfType<DataGrid>().Single().ItemsSource.ShouldBe(console.Results[1].Rows);
        console.Results.Count.ShouldBe(2);
        h.ViewModel.Factory.Show(console);

        // Detached: the result leaves the console for a window.
        u.ResultTab(h, console, console.Results[0].Title);
        u.Click(h.In<Button>(console, T("Console.Detach")));
        console.Results.Count.ShouldBe(1);
        var window = h.ViewOf(console).DetachedWindows.Single();
        window.Content.ShouldBeOfType<DataGrid>();
        window.Close();
        h.ViewOf(console).DetachedWindows.ShouldBeEmpty();

        // A plan opens in a tab of its own too.
        u.Write(h, console, "SELECT 1");
        u.Click(h.In<Button>(console, T("Console.Explain")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan");
        u.ResultTab(h, console, console.Results.Single(r => r.Plan is not null).Title);
        u.Click(h.ViewOf(console).GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Equals(b.Content, T("Console.OpenInTab"))));
        Harness.Pump();
        h.Window.GetVisualDescendants().OfType<ResultDocumentView>().Single(v => v.IsEffectivelyVisible).Content.ShouldBeOfType<PlanView>();
    }


    [AvaloniaFact]
    [Feature("EDIT-0052", "EDIT-0156", "EDIT-0133", "EXEC-0028", "EXEC-0099", "EXEC-0092", "EXEC-0027", "EXEC-0009")]
    public async Task Breadcrumbs_clipboard_history_quick_actions_outline_runs_block_markers_text_results_and_runs_to_a_file()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var console = h.ViewModel.OpenConsole(pg.Add(h));

        // Breadcrumbs follow the caret; a crumb moves the caret to it.
        u.Write(h, console, "SELECT a FROM t WHERE x = 1");
        console.Crumbs.Select(c => c.Label).ShouldBe(["SELECT", "WHERE"]);
        u.Click(h.In<Button>(console, "SELECT"));
        console.Caret.ShouldBe(0);

        // Copies and cuts go on a stack; Ctrl+Shift+V pastes the newest, pressed again the one before.
        u.Write(h, console, "one");
        u.SelectAll();
        u.Press(PhysicalKey.C, Ctrl);
        u.Write(h, console, "two");
        u.SelectAll();
        u.Press(PhysicalKey.X, Ctrl);
        console.Text.ShouldBeEmpty();
        u.Press(PhysicalKey.V, Ctrl | Shift);
        console.Text.ShouldBe("two");
        u.Press(PhysicalKey.V, Ctrl | Shift);
        console.Text.ShouldBe("one");
        u.Press(PhysicalKey.V, Ctrl | Shift);
        console.Text.ShouldBe("two");
        u.Press(PhysicalKey.ArrowRight);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.PasteFromStack"));
        console.Text.ShouldBe("twotwo");

        // Quick actions on the name at the caret.
        u.Write(h, console, "sales.orders");
        u.CaretTo(3);
        u.Press(PhysicalKey.Digit1, Ctrl | Alt);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the first rows");
        console.Results[0].Columns.Select(c => c.Name).ShouldContain("total");
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuQuickActions"), T("Console.CountRows"));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the count");
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuQuickActions"), T("Console.SelectFirstRows"));
        await Until(() => !console.IsRunning && console.Results.Count == 3, "the first rows from the menu");
        console.Results[1].Columns.Single().Name.ShouldBe("count");
        u.CaretTo(3);
        u.Write(h, console, "  ");
        u.Press(PhysicalKey.Digit2, Ctrl | Alt);
        console.Output[^1].ShouldBe(T("Console.NoNameAtCaret"));

        // A statement of the outline runs from its menu.
        u.Write(h, console, "SELECT 1 AS one;\nSELECT 2 AS two;");
        u.ResultTab(h, console, T("Console.Outline"));
        var outline = h.In<ListBox>(console, T("Console.Outline"));
        u.Click(outline.ContainerFromIndex(1)!);
        u.ChooseFromMenu(outline, T("Console.RunOutline"));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns[0].Name == "two"), "the outline run");

        // Block markers send their lines as one statement; results also print as text.
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Check(T("Console.ResultsAsText"));
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Write(h, console, "-- @block\nSELECT 41 + 1 AS answer;\n-- @endblock");
        console.Outline.Count.ShouldBe(1);
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning, "the block");
        console.Output.ShouldContain(line => line.Contains("answer", StringComparison.Ordinal) && line.Contains("42", StringComparison.Ordinal));

        // Run to file: all rows (not just the grid's 500) stream into the file; its extension picks the format.
        u.Write(h, console, "SELECT g FROM generate_series(1, 1200) g");
        var file = Path.Combine(h.Root, "series.csv");
        dialogs.SaveAs.Enqueue(file);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
        await Until(() => !console.IsRunning && console.Output.Any(o => o == Loc("Console.WrittenToFile", 1200, file)), "the file");
        File.ReadAllLines(file).Length.ShouldBe(1201);
        u.Write(h, console, "SELECT 1 AS a; SELECT 2 AS b");
        u.SelectAll();
        dialogs.SaveAs.Enqueue(Path.Combine(h.Root, "two.json"));
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
        await Until(() => !console.IsRunning && File.Exists(Path.Combine(h.Root, "two-2.json")), "the second result's file");
        File.ReadAllText(Path.Combine(h.Root, "two.json")).ShouldContain("\"a\"");
    }


    [AvaloniaFact]
    [Feature("EXEC-0069")]
    public async Task The_running_statements_gutter_marker_cancels_it()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        var editor = h.EditorOf(console);
        var textView = editor.TextArea.TextView;
        var margin = editor.TextArea.LeftMargins.OfType<AvaloniaEdit.Editing.AbstractMargin>().Single(m => m.GetType().Name == "StatementMargin");
        var middle = (int)(margin.Bounds.Height / 2 / textView.DefaultLineHeight) + 1;

        // A click beside the running statement's line does not stop it.
        u.Write(h, console, "SELECT pg_sleep(1);");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.RunningLine == 1, "the first statement");
        u.Click(margin);
        await Until(() => !console.IsRunning, "the first statement's end");
        console.Output.ShouldNotContain(o => o.Contains("cancel", StringComparison.OrdinalIgnoreCase));

        // The statement sits on the gutter's middle line, where the click lands.
        u.Write(h, console, new string('\n', middle - 1) + "SELECT pg_sleep(8);");
        u.CaretTo(middle - 1);
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.RunningLine == middle, $"the running statement (line {middle}, running {console.RunningLine})", 15);
        h.Screenshot("97-console-running-gutter");
        u.Click(margin);
        await Until(() => !console.IsRunning, "the cancelled statement", 20);
        console.Output.ShouldContain(o => o.Contains("cancel", StringComparison.OrdinalIgnoreCase), string.Join(" | ", console.Output));
        console.RunningLine.ShouldBeNull();
    }


    [AvaloniaFact]
    [Feature("EDIT-0098", "EDIT-0065", "EDIT-0119", "EDIT-0125", "EDIT-0129", "EXEC-0122", "EXEC-0076", "EXEC-0063")]
    public async Task Scripts_scratch_files_morphing_comparing_bookmarks_parallel_runs_file_runs_and_flame_graphs()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);

        // The throw-away console becomes a script file.
        u.Write(h, console, "SELECT 1 AS saved;");
        var script = Path.Combine(h.Root, "kept.sql");
        dialogs.SaveAs.Enqueue(script);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.SaveAsScript"));
        await Until(() => File.Exists(script), "the script file");
        File.ReadAllText(script).ShouldBe("SELECT 1 AS saved;");
        var file = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single();
        file.Path.ShouldBe(script);

        // A scratch file opens from the palette.
        u.RunFromPalette(T("Console.NewScratch"));
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(2);
        Path.GetFileName(h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Last().Path).ShouldBe("scratch_1.sql");

        // Compare the console with another tab.
        h.ViewModel.Factory.Show(console);
        u.Write(h, console, "SELECT 2 AS changed;");
        u.ResultTab(h, console, T("Console.LocalHistory"));
        u.Pick(h.In<ComboBox>(console, T("Console.CompareWith")), file.Title!);
        console.Comparison.ShouldBe("+ SELECT 2 AS changed;\n- SELECT 1 AS saved;");

        // Morph a list into an IN list.
        u.Write(h, console, "anna\nbob\no'neil");
        u.SelectAll();
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.Morph"));
        u.Click(u.Find<CheckBox>(T("Console.MorphParentheses")));
        h.In<SelectableTextBlock>(console, T("Console.MorphPreview")).Text.ShouldBe("('anna', 'bob', 'o''neil')");
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphPrefix")), "x");
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphSuffix")), "y");
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphQuote")), "\"");
        h.In<SelectableTextBlock>(console, T("Console.MorphPreview")).Text.ShouldBe("(x\"anna\"y, x\"bob\"y, x\"o'neil\"y)");
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphQuote")), "'");
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphSuffix")), string.Empty);
        u.TypeInto(h.In<TextBox>(console, T("Console.MorphPrefix")), string.Empty);
        u.Click(h.In<Button>(console, T("Console.MorphApply")));
        console.Text.ShouldBe("('anna', 'bob', 'o''neil')");
        u.Write(h, console, "anna, bob, o'neil");
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.Morph"));
        u.Click(u.Find<CheckBox>(T("Console.MorphParentheses")));
        u.Click(u.Find<CheckBox>(T("Console.MorphOnePerLine")));
        u.Click(h.In<Button>(console, T("Console.MorphCopy")));
        (await h.ClipboardText()).ShouldBe("'anna',\n'bob',\n'o''neil'");
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.Morph"));
        u.Click(h.In<Button>(console, T("Console.MorphClose")));
        console.ShowMorph.ShouldBeFalse();

        // Bookmarks of every console are found by Search everywhere.
        u.Write(h, console, "SELECT 'first';\nSELECT 'marked';");
        u.CaretTo(17);
        u.Press(PhysicalKey.F2, Ctrl);
        u.CaretTo(0);
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("bookmark line 2");
        h.ViewModel.Palette.Results[0].Title.ShouldBe(Loc("Console.BookmarkAt", 2, console.Title!));
        u.Press(PhysicalKey.Enter);
        console.Caret.ShouldBe(16);

        // Statements in parallel, each on its own session.
        u.Write(h, console, "SELECT pg_backend_pid() AS a, pg_sleep(1);\nSELECT pg_backend_pid() AS b, pg_sleep(1);\nSELECT * FROM missing_table;");
        var started = DateTime.UtcNow;
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunParallel"));
        await Until(() => !console.IsRunning && console.Output.Count(o => o.StartsWith("Statement", StringComparison.Ordinal)) == 3, "the parallel statements");
        (DateTime.UtcNow - started).TotalSeconds.ShouldBeLessThan(1.9);
        console.Results.Select(r => r.Columns[0].Name).ShouldBe(["a", "b"]);
        console.Results[0].Rows[0][0].ShouldNotBe(console.Results[1].Rows[0][0]);
        console.Output.ShouldContain(o => o.StartsWith(Loc("Console.ParallelFailed", 3, string.Empty), StringComparison.Ordinal));

        // A script file runs from disk without being opened.
        var big = Path.Combine(h.Root, "big.sql");
        File.WriteAllText(big, string.Concat(Enumerable.Range(1, 200).Select(i => $"SELECT {i} AS n;\n")));
        dialogs.Files.Enqueue([big]);
        u.Write(h, console, "-- nothing here");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunFile"));
        await Until(() => !console.IsRunning && console.Output.Any(o => o.Contains("200 statements", StringComparison.Ordinal)), "the file run");
        console.Text.ShouldBe("-- nothing here");

        // The flame graph of a plan.
        console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT * FROM generate_series(1, 10) a JOIN generate_series(1, 10) b ON a = b ORDER BY 1");
        u.Click(h.In<Button>(console, T("Console.Explain")));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the plan");
        u.Click(h.In<TabItem>(console, T("Plan.FlameGraph")));
        var flame = h.ViewOf(console).GetVisualDescendants().OfType<Dude.App.Controls.FlameGraph>().Single();
        flame.Frames.Count.ShouldBeGreaterThan(2);
        flame.Frames[0].Width.ShouldBe(1);
        u.Click(h.In<CheckBox>(console, T("Plan.ByStartupCost")));
        flame.ByStartup.ShouldBeTrue();
        h.Screenshot("98-console-flame-graph");
    }


    [AvaloniaFact]
    [Feature("EDIT-0062")]
    public void The_todo_window_lists_todo_comments_of_open_tabs()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT 1; -- TODO: add an index\n/* NOTE: later\n   FIXME: check the totals */");
        var file = h.ViewModel.NewFile();
        file.Text = "-- TODO: a file task";

        u.RunFromPalette(T("Todo.Title"));
        var todo = h.ViewModel.Factory.TodoTool;
        todo.Rows.Select(r => r.Text).ShouldBe(["TODO: add an index", "FIXME: check the totals", "TODO: a file task"]);
        var view = h.Window.GetVisualDescendants().OfType<TodoToolView>().Single();
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        u.TypeInto(Of(T("Todo.Filter")), "totals");
        todo.Rows.Single().Where.ShouldEndWith(":3");
        u.Click(((ListBox)Of(T("Todo.Title"))).ContainerFromIndex(0)!);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(console);
        u.TypeInto(Of(T("Todo.Filter")), "file");
        u.Click(((ListBox)Of(T("Todo.Title"))).ContainerFromIndex(0)!);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(file);

        // Own words from Settings.
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.TypeInto(u.Find<TextBox>(T("Settings.TodoPatterns")), "NOTE");
        h.Services.Settings.Current.Editor.TodoPatterns.ShouldBe("NOTE");
        u.TypeInto(Of(T("Todo.Filter")), string.Empty);
        u.Click(Of(T("Todo.Refresh")));
        todo.Rows.Single().Text.ShouldBe("NOTE: later");
        h.Screenshot("99-todo-window");
    }


    [AvaloniaFact]
    [Feature("EDIT-0039", "EDIT-0042", "EDIT-0075")]
    public async Task Code_style_aligns_inserts_lays_out_procedures_and_names_generated_keys()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        u.OpenSettingsPage(T("Settings.Page.CodeStyle"));
        foreach (var key in new[] { "Settings.AlignInsertValues", "Settings.FormatProceduralBodies", "Settings.ParametersOnePerLine" })
        {
            u.Check(T(key));
        }

        u.Check(T("Settings.AlignDeclarations"), false);
        u.Check(T("Settings.AlignAssignments"), false);
        u.Check(T("Settings.AlignDeclarations"));
        u.Check(T("Settings.AlignAssignments"));
        u.SetNumber(T("Settings.AlignedValueMaxWidth"), 20);
        u.TypeInto(u.Find<TextBox>(T("Settings.IndexName")), "idx_{table}_{columns}");
        u.TypeInto(u.Find<TextBox>(T("Settings.PrimaryKeyName")), "{table}_pk");
        u.TypeInto(u.Find<TextBox>(T("Settings.ForeignKeyName")), "{table}_to_{referenced}");
        u.TypeInto(u.Find<TextBox>(T("Settings.UniqueName")), "{table}_{columns}_uq");
        var style = h.Services.Settings.Current.CodeStyle;
        (style.AlignInsertValues, style.FormatProceduralBodies, style.ParametersOnePerLine, style.AlignedValueMaxWidth).ShouldBe((true, true, true, 20));
        h.Screenshot("100-settings-code-generation");

        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "insert into t (a, b) values (1, 'x'), (200, 'yy');");
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.TrimEnd().ShouldBe("INSERT INTO t (a, b)\nVALUES (1,   'x'),\n       (200, 'yy');");
        u.Write(h, console, "do $$\nbegin\nif true then\nperform 1;\nend if;\nend\n$$;");
        u.Click(h.In<Button>(console, T("Console.Format")));
        console.Text.TrimEnd().ShouldBe("DO $$\nBEGIN\n    IF TRUE THEN\n        PERFORM 1;\n    END IF;\nEND\n$$;");

        // SQL templates of the explorer name their keys and indexes from the templates.
        var schema = "cs" + Guid.NewGuid().ToString("N")[..8];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.orders (id serial PRIMARY KEY, total numeric)");
        await u.ExpandSource(h, source.Name);
        u.Open(schema);
        u.Open(T("Explorer.Tables"));
        u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.Templates"), T("Design.Template.index"));
        var opened = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
        opened.Text.ShouldContain("CREATE INDEX CONCURRENTLY idx_orders_column_name");
        foreach (var (template, name) in new[] { ("primary-key", "orders_pk"), ("foreign-key", "orders_to_referenced_table"), ("unique", "orders_column_name_uq") })
        {
            u.ChooseFromSubmenu(u.TreeRow("orders"), T("Explorer.Templates"), T("Design.Template." + template));
            ((QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!).Text.ShouldContain("ADD CONSTRAINT " + name);
        }

        await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
    }


    [AvaloniaFact]
    [Feature("EDIT-0083", "EDIT-0112", "EDIT-0029", "EDIT-0046", "UIUX-0055", "GRID-0194")]
    public async Task The_console_moves_between_data_sources_databases_and_schemas_resolves_scripts_and_arranges_its_panes()
    {
        using var h = new Harness();
        var u = new User(h);
        var schema = "cmd" + Guid.NewGuid().ToString("N")[..8];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.cmd_orders (id serial PRIMARY KEY); CREATE TABLE {schema}.cmd_order_items (id int)");
        var shop = pg.Add(h);
        var other = pg.Add(h, "Other");
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Pick(u.Find<ComboBox>(T("Settings.ResolveMode")), T("Enum.ResolveMode.Script"));
        u.Check(T("Settings.ResultsBeside"));
        h.Services.Settings.Current.Execution.ResolveMode.ShouldBe(Dude.Sql.Editing.ResolveMode.Script);
        var console = h.ViewModel.OpenConsole(shop);
        console.ResolveMode.ShouldBe(Dude.Sql.Editing.ResolveMode.Script);
        console.ResultsBeside.ShouldBeTrue();
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Databases.Count > 0, "the connection");

        // The schema selector searches and shows object counts.
        u.Click(h.In<Button>(console, "SchemaButton"));
        Harness.Pump();
        u.Check(T("Console.SchemaCounts"));
        u.TypeInto(u.Find<TextBox>(T("Console.SchemaSearch")), schema[..6]);
        console.SchemaChoices.Select(c => c.Label).ShouldContain($"{schema}  (2)");
        u.TypeInto(u.Find<TextBox>(T("Console.SchemaSearch")), schema);
        h.Screenshot("101-console-schema-search");
        u.Click(u.Find<ListBox>(T("Console.SchemaList")).GetVisualDescendants().OfType<ListBoxItem>().Single());
        await Until(() => console.CurrentSchema == schema, "the schema");

        // Script mode: a SET search_path earlier in the script decides how names resolve.
        u.Write(h, console, $"SET search_path TO public;\nSET search_path TO {schema};\nSELECT * FROM cmd_order");
        console.EffectiveSchema.ShouldBe(schema);
        console.Complete().Items.Select(i => i.Label).ShouldContain("cmd_order_items");
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Pick(h.In<ComboBox>(console, T("Console.ResolveMode")), T("Enum.ResolveMode.Playground"));
        u.Write(h, console, "SET search_path TO public;\nSELECT 1");
        console.EffectiveSchema.ShouldBe(schema);

        // Layout: results beside the script, hidden, maximized, focused, below again.
        var results = h.ViewOf(console).GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "ResultsPanel");
        var editorArea = h.ViewOf(console).GetVisualDescendants().OfType<Border>().Single(b => b.Name == "EditorArea");
        Avalonia.VisualExtensions.TranslatePoint(results, default, editorArea)!.Value.X.ShouldBeGreaterThan(0);
        u.Click(h.In<CheckBox>(console, T("Console.ResultsBeside")));
        Avalonia.VisualExtensions.TranslatePoint(results, default, editorArea)!.Value.Y.ShouldBeGreaterThan(0);
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<Button>(console, T("Console.ToggleResults")));
        results.IsVisible.ShouldBeFalse();
        u.Press(PhysicalKey.R, Ctrl | Alt);
        results.IsVisible.ShouldBeTrue();
        u.Click(h.In<Button>(console, T("Console.MaximizeResults")));
        editorArea.IsVisible.ShouldBeFalse();
        h.Screenshot("102-console-results-maximized");
        u.Press(PhysicalKey.M, Ctrl | Shift);
        editorArea.IsVisible.ShouldBeTrue();
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.F12, Alt | Shift);
        h.ViewOf(console).GetVisualDescendants().OfType<TabControl>().First().IsKeyboardFocusWithin.ShouldBeTrue();

        // The commander: another database of the server, then another data source.
        u.Pick(h.In<ComboBox>(console, T("Console.Database")), "postgres");
        await Until(() => console.Source.Database == "postgres" && !console.IsBusy, "the other database");
        console.Output.ShouldContain(Loc("Console.MovedTo", console.Source.Name));
        u.Pick(h.In<ComboBox>(console, T("Console.DataSource")), "Other");
        await Until(() => console.Source.Id == other.Id && !console.IsBusy, "the other data source");
        console.SelectedDataSource.ShouldBe(other);
        await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
    }


    [AvaloniaFact]
    [Feature("EXEC-0046", "EXEC-0091")]
    public async Task Database_output_follows_the_console_and_scripts_run_through_psql()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "DO $$ BEGIN RAISE NOTICE 'hello %', 42; END $$;\nSELECT 1 AS one;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the script");

        // The window shows the active console's server messages, log and results.
        u.RunFromPalette(T("DbOutput.Title"));
        var output = h.ViewModel.Factory.DatabaseOutputTool;
        output.Console.ShouldBe(console);
        output.Messages.ShouldContain(m => m.Text == "hello 42" && m.Severity == "Notice");
        output.Log.Count.ShouldBe(2);
        var view = h.Window.GetVisualDescendants().OfType<DatabaseOutputToolView>().Single();
        view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "Following").Text.ShouldBe(Loc("DbOutput.Following", console.Title!));
        h.Screenshot("103-database-output");
        Control Of(string name) => view.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(c) == name);
        u.Click(view.GetVisualDescendants().OfType<TabItem>().First(t => Equals(t.Header, T("DbOutput.Log"))));
        Of(T("DbOutput.Log")).ShouldBeOfType<ListBox>().ItemCount.ShouldBe(2);
        u.Click(((ListBox)Of(T("DbOutput.Log"))).ContainerFromIndex(0)!);
        u.Click(view.GetVisualDescendants().OfType<TabItem>().First(t => Equals(t.Header, T("DbOutput.Results"))));
        var results = (ListBox)Of(T("DbOutput.Results"));
        u.DoubleClick(results.ContainerFromIndex(0)!);
        h.ViewModel.Factory.OpenDocuments.OfType<ResultDocumentViewModel>().Single().Result.ShouldBe(console.Results[0]);
        u.Click(view.GetVisualDescendants().OfType<TabItem>().First(t => Equals(t.Header, T("DbOutput.Messages"))));
        u.Click(((ListBox)Of(T("DbOutput.Messages"))).ContainerFromIndex(0)!);
        u.Click(Of(T("DbOutput.Clear")));
        output.Messages.ShouldBeEmpty();
        var second = h.ViewModel.OpenConsole(source);
        output.Console.ShouldBe(second);
        h.ViewModel.Factory.Show(console);

        // psql (from Settings › Explorer) runs the script and prints into Output; it stops at the first error.
        h.Services.Settings.Current.Explorer.PsqlPath = Path.Combine(BackupUserExtensions.ToolsFolder(pg), "psql");
        u.Write(h, console, "SELECT 7 AS seven;\n\\echo finished");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunWithClient"));
        await Until(() => !console.IsRunning && console.Output.Contains(Loc("Console.ClientExited", 0)), "the psql run", 90);
        console.Output.ShouldContain("finished");
        console.Output.ShouldContain(o => o.Trim() == "7");
        u.Write(h, console, "SELECT missing_column;\n\\echo never");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunWithClient"));
        await Until(() => !console.IsRunning && console.Output.Contains(Loc("Console.ClientExited", 3)), "the failed psql run", 90);
        console.Output.ShouldNotContain("never");
        h.Services.Settings.Current.Explorer.PsqlPath = Path.Combine(h.Root, "no-psql-here");
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunWithClient"));
        await Until(() => !console.IsRunning && console.Output[^1].StartsWith(Loc("Console.ClientFailed", h.Services.Settings.Current.Explorer.PsqlPath, string.Empty), StringComparison.Ordinal), "the missing program");
    }


    [AvaloniaFact]
    [Feature("EDIT-0031")]
    public void The_values_of_an_insert_are_edited_as_a_table()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(pg.Add(h));
        u.Write(h, console, "SELECT 1;\nINSERT INTO t (id, name) VALUES (1, 'anna'), (2, 'bob');");
        u.CaretTo(15);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.EditInsertValues"));
        console.ShowInsertEditor.ShouldBeTrue();
        var grid = h.In<DataGrid>(console, T("Console.InsertValues"));
        grid.Columns.Select(c => c.Header).ShouldBe(["id", "name"]);
        u.EditCell(grid, 1, "name", "'robert'");
        u.Click(h.In<Button>(console, T("Console.InsertAddRow")));
        u.EditCell(grid, 2, "id", "3");
        h.Screenshot("104-console-insert-values");
        u.ClickCell(grid, 0, "id");
        u.Click(h.In<Button>(console, T("Console.InsertRemoveRow")));
        u.Click(h.In<Button>(console, T("Console.InsertApply")));
        console.Text.ShouldBe("SELECT 1;\nINSERT INTO t (id, name) VALUES\n    (2, 'robert'),\n    (3, NULL);");
        console.ShowInsertEditor.ShouldBeFalse();

        u.Click(h.EditorOf(console));
        u.CaretTo(15);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.EditInsertValues"));
        u.Click(h.In<Button>(console, T("Console.InsertClose")));
        console.ShowInsertEditor.ShouldBeFalse();
        u.Click(h.EditorOf(console));
        u.CaretTo(2);
        u.ChooseFromSubmenu(h.EditorOf(console), T("Console.MenuEdit"), T("Console.EditInsertValues"));
        console.Output[^1].ShouldBe(T("Console.NoInsert"));
    }


    [AvaloniaFact]
    [Feature("EDIT-0057", "EDIT-0054", "EDIT-0077", "EXEC-0050")]
    public async Task Sticky_lines_the_scrollbar_lens_the_gliding_caret_and_results_inside_the_text()
    {
        using var h = new Harness();
        var u = new User(h);
        var source = pg.Add(h);
        var console = h.ViewModel.OpenConsole(source);
        var view = h.ViewOf(console);
        var editor = h.EditorOf(console);
        u.OpenSettingsPage(T("Settings.Page.Editor"));
        u.Pick(u.Find<ComboBox>(T("Settings.CaretAnimation")), T("Enum.CaretAnimation.Gliding"));
        u.Check(T("Settings.StickyLines"), false);
        u.Check(T("Settings.StickyLines"));
        u.Check(T("Settings.ScrollbarLens"), false);
        u.Check(T("Settings.ScrollbarLens"));
        u.Check(T("Settings.InlineResults"));
        h.Services.Settings.Current.Editor.InlineResults.ShouldBeTrue();
        h.ViewModel.Factory.Show(console);

        // Sticky lines: scrolled into a long block, its statement and block headers stay on top.
        var body = string.Concat(Enumerable.Range(1, 60).Select(i => $"        PERFORM {i};\n"));
        u.Write(h, console, $"SELECT 1;\nDO $$\nBEGIN\n    IF true THEN\n{body}    END IF;\nEND $$;");
        var point = editor.TranslatePoint(new Point(editor.Bounds.Width / 2, editor.Bounds.Height / 2), h.Window)!.Value;
        var sticky = view.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "StickyHeader");
        for (var i = 0; i < 40 && editor.TextArea.TextView.VisualLines[0].FirstDocumentLine.LineNumber < 10; i++)
        {
            h.Window.MouseWheel(point, new Vector(0, -1));
            Harness.Pump();
        }

        await Until(() => sticky.IsVisible && sticky.GetVisualDescendants().OfType<Button>().Count() == 3, "the sticky lines");
        var headers = sticky.GetVisualDescendants().OfType<Button>().ToList();
        headers.Select(b => b.Content).ShouldBe(["DO $$", "BEGIN", "    IF true THEN"]);
        h.Screenshot("105-console-sticky-lines");
        Harness.Pump();
        u.Click(sticky.GetVisualDescendants().OfType<Button>().Last());
        console.Caret.ShouldBe(console.Text.IndexOf("    IF", StringComparison.Ordinal));

        // The lens: hovering the scrollbar shows the lines there.
        var bar = editor.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().First(b => b.Orientation == Avalonia.Layout.Orientation.Vertical && b.IsEffectivelyVisible);
        h.Window.MouseMove(bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height * 0.9), h.Window)!.Value);
        Harness.Pump();
        var lens = view.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(p => p.Name == "Lens");
        lens.IsOpen.ShouldBeTrue();
        ((TextBlock)((Border)lens.Child!).Child!).Text!.ShouldContain("PERFORM 5");
        h.Window.MouseMove(new Point(1, 1));
        Harness.Pump();
        lens.IsOpen.ShouldBeFalse();

        // The caret glides to where it goes.
        u.Click(editor);
        u.Press(PhysicalKey.Home, Ctrl);
        u.Press(PhysicalKey.ArrowDown);
        editor.TextArea.Caret.CaretBrush.ShouldBe(Avalonia.Media.Brushes.Transparent);
        view.CaretTarget.ShouldNotBeNull();
        await Until(() => !view.CaretAnimating && view.AnimatedCaret == view.CaretTarget, "the caret's glide");

        // Results under their statements, inside the text (new consoles have them on from Settings).
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<CheckBox>(console, T("Console.InlineResults")));
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Write(h, console, "SELECT 1 AS one;\n\nSELECT 2 AS two;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Output.Count > 0, "the run", 30);
        console.Results.Count.ShouldBe(2, string.Join(" | ", console.Output));
        List<string?> names = [.. console.Results.Select(r => Loc("Console.InlineResult", r.Title))];
        List<Border> blocks = [];
        await Until(() => (blocks = [.. view.GetVisualDescendants().OfType<Border>().Where(b => names.Contains(Avalonia.Automation.AutomationProperties.GetName(b)))]).Count == 2, "the inline results");
        h.Screenshot("106-console-inline-results");
        var firstLine = editor.TextArea.TextView.GetVisualLine(1)!;
        blocks[0].TranslatePoint(default, editor.TextArea.TextView)!.Value.Y.ShouldBeGreaterThan(firstLine.VisualTop + (editor.TextArea.TextView.DefaultLineHeight / 2));
        h.Screenshot("106-console-inline-results");
        u.Click(blocks[0].GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "×")));
        await Until(() => view.GetVisualDescendants().OfType<Border>().Count(b => names.Contains(Avalonia.Automation.AutomationProperties.GetName(b))) == 1, "one inline result left");
        u.Write(h, console, "SELECT 1 AS one;\n\nSELECT 2 AS two;");
        await Until(() => !view.GetVisualDescendants().OfType<Border>().Any(b => names.Contains(Avalonia.Automation.AutomationProperties.GetName(b))), "no inline results once the text changes");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && view.GetVisualDescendants().OfType<Border>().Count(b => names.Contains(Avalonia.Automation.AutomationProperties.GetName(b))) == 2, "the inline results again");
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.In<CheckBox>(console, T("Console.InlineResults")));
        h.ViewModel.OpenConsole(source).InlineResults.ShouldBeTrue();
        h.ViewModel.Factory.Show(console);
        await Until(() => !view.GetVisualDescendants().OfType<Border>().Any(b => names.Contains(Avalonia.Automation.AutomationProperties.GetName(b))), "no inline results");
    }

    [AvaloniaFact]
    [Feature("GRID-0084", "GRID-0191", "GRID-0139", "GRID-0202")]
    public async Task Result_tabs_are_named_renamed_pinned_capped_merged_and_closed_and_the_log_counts_and_reopens_statements()
    {
        var schema = "rt" + Guid.NewGuid().ToString("N")[..8];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.rt_items (id int PRIMARY KEY, name text); INSERT INTO {schema}.rt_items VALUES (1, 'one'), (2, 'two');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h);

            // Settings: keep three result tabs, merge the results after each run.
            u.OpenSettingsPage(T("Settings.Page.Execution"));
            u.SetNumber(T("Settings.MaxResultTabs"), 3);
            u.Check(T("Settings.MergeResults"));
            (h.Services.Settings.Current.Execution.MaxResultTabs, h.Services.Settings.Current.Execution.MergeResults).ShouldBe((3, true));

            // Four results: tabs are named after their table, the oldest closes past three, all are merged into the output.
            var console = h.ViewModel.OpenConsole(source);
            u.Write(h, console, $"SELECT id, name FROM {schema}.rt_items ORDER BY id;\nSELECT 1 AS a;\nSELECT 2 AS b;\nSELECT name FROM {schema}.rt_items WHERE id = 2;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Output.Any(o => o.StartsWith(Loc("Console.Merged", 3), StringComparison.Ordinal)), "the merged results");
            console.Results.Select(r => r.Title).ShouldBe(["Result 2", "Result 3", "rt_items (2)"]);
            console.Output.ShouldContain(o => o.Contains("== rt_items (2) (", StringComparison.Ordinal) && o.Contains("two", StringComparison.Ordinal));
            h.Screenshot("110-console-results-merged");

            // The tab menu: rename, pin, close the others, merge, close the unpinned ones, unpin and close.
            TabItem Tab(string header) => h.ViewOf(console).GetVisualDescendants().OfType<TabItem>().First(t => t.IsEffectivelyVisible && Equals(t.Header, header));
            u.ChooseFromMenu(Tab("Result 2"), T("Console.RenameResult"));
            u.AnswerPrompt("Ones");
            console.Results[0].Title.ShouldBe("Ones");
            u.ChooseFromMenu(Tab("Ones"), T("Console.Pin"));
            console.Results[0].IsPinned.ShouldBeTrue();
            Tab("• Ones").ShouldNotBeNull();
            u.ChooseFromMenu(Tab("Result 3"), T("Console.CloseOtherResults"));
            console.Results.Select(r => r.Title).ShouldBe(["Ones", "Result 3"]);
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Click(h.In<Button>(console, T("Console.MergeResults")));
            console.Output[^1].ShouldStartWith(Loc("Console.Merged", 2));
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.ChooseFromMenu(Tab("• Ones"), T("Console.MergeResults"));
            u.ChooseFromMenu(Tab("• Ones"), T("Console.CloseUnpinnedResults"));
            console.Results.ShouldHaveSingleItem().Title.ShouldBe("Ones");
            u.ChooseFromMenu(Tab("• Ones"), T("Console.Detach"));
            console.Results.ShouldBeEmpty();
            h.ViewOf(console).DetachedWindows.Single().Title.ShouldBe("Ones");
            h.ViewOf(console).DetachedWindows.Single().Close();

            // Run again (columns of two tables: a numbered name): the menu unpins and closes a tab.
            u.Write(h, console, $"SELECT a.id, n.nspname FROM {schema}.rt_items a CROSS JOIN pg_namespace n LIMIT 1");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Count == 1, "a result");
            u.ChooseFromMenu(Tab("Result 1"), T("Console.Pin"));
            u.ChooseFromMenu(Tab("• Result 1"), T("Console.Unpin"));
            console.Results[0].IsPinned.ShouldBeFalse();
            u.ChooseFromMenu(Tab("Result 1"), T("Console.CloseResult"));
            console.Results.ShouldBeEmpty();

            // The session's operation history: counts by kind and errors, and a statement reopened in a new query.
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Write(h, console, $"INSERT INTO {schema}.rt_items VALUES (3, 'three');\nUPDATE {schema}.rt_items SET name = 'tres' WHERE id = 3;\nDELETE FROM {schema}.rt_items WHERE id = 3;\nSELECT nope FROM {schema}.rt_items;");
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Log.Count > 5, "the four statements");
            console.Log.Count.ShouldBe(9, string.Join(Environment.NewLine, console.Log.Select(l => l.Text).Concat(console.Output)));
            u.ResultTab(h, console, T("Console.Log"));
            h.In<TextBlock>(console, "LogCounts").Text.ShouldBe(Loc("Console.LogCounts", 5, 1, 1, 1, 1));
            h.Screenshot("111-console-session-history");
            var insert = h.ViewOf(console).GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ConsoleLogRow row && row.Sql.StartsWith("INSERT", StringComparison.Ordinal));
            u.Click(insert);
            u.Click(h.In<Button>(console, T("Console.ReopenStatement")));
            var reopened = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
            reopened.ShouldNotBe(console);
            reopened.Text.ShouldBe($"INSERT INTO {schema}.rt_items VALUES (3, 'three')");
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("GRID-0020", "GRID-0021")]
    public async Task Query_magics_format_columns_and_link_them_to_other_tables()
    {
        var schema = "mg" + Guid.NewGuid().ToString("N")[..8];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.mg_items (id int PRIMARY KEY, name text); INSERT INTO {schema}.mg_items VALUES (1, 'one'), (2, 'two'), (3, 'two');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h);
            File.WriteAllText(Path.Combine(h.Services.Paths.Config, "enums.json"), """[{ "name": "state", "variants": [{ "id": "1", "value": "Open" }, { "id": "2", "value": "Closed" }] }]""");
            var console = h.ViewModel.OpenConsole(source);
            var launched = new List<string>();
            console.Launch = target =>
            {
                launched.Add(target);
                return true;
            };
            u.Write(h, console, $"""
                SELECT 'https://example.org' AS site__format__link, 'ada@example.org' AS mail__format__email,
                       2 AS item__goto__{schema}__mg_items, 'two' AS named__goto__{schema}__mg_items__name, 1 AS ok__format__check,
                       12.5 AS price__format__money__eur, 42 AS done__format__progress, 4 AS rating__format__stars,
                       0 AS at__format__unixtime__utc__iso, 2 AS state__format__enum__state,
                       decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=', 'base64') AS pic__format__image__20__20,
                       NULL AS gone__format__link
                """);
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Schemas.Contains(schema), "the result");
            console.Results[0].Buffer.ShouldBeNull();
            var grid = h.In<DataGrid>(console, console.Results[0].Title);
            grid.Columns.Select(c => c.Header).ShouldBe(["site", "mail", "item", "named", "ok", "price", "done", "rating", "at", "state", "pic", "gone"]);
            var texts = grid.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            texts.ShouldContain("✓");
            texts.ShouldContain(t => t != null && t.Contains('€', StringComparison.Ordinal) && t.Contains("12", StringComparison.Ordinal));
            texts.ShouldContain("★★★★☆");
            texts.ShouldContain("1970-01-01T00:00:00.000Z");
            texts.ShouldContain("Closed");
            texts.ShouldContain("NULL");
            grid.GetVisualDescendants().OfType<ProgressBar>().Single().Value.ShouldBe(0.42);
            grid.GetVisualDescendants().OfType<Image>().Single(i => Avalonia.Automation.AutomationProperties.GetName(i) == "pic").Width.ShouldBe(20);
            h.Screenshot("112-console-query-magics");

            // Links open outside; gotos open the other table at the key, or filtered by a column.
            Button Link(string text)
            {
                Harness.Pump();
                return h.In<DataGrid>(console, console.Results[0].Title).GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == text);
            }

            u.Click(Link("https://example.org"));
            u.Click(Link("ada@example.org"));
            launched.ShouldBe(["https://example.org", "mailto:ada@example.org"]);
            u.Click(Link("2"));
            Harness.Pump();
            h.ViewModel.Factory.OpenDocuments.OfType<TableEditorViewModel>().ShouldNotBeEmpty(string.Join(Environment.NewLine, h.ViewModel.Factory.OpenDocuments.Select(d => d.GetType().Name + " " + d.Title).Concat(console.Output).Concat(h.ViewModel.Toasts.Select(t => t.Title + ": " + t.Message))));
            var atKey = h.ViewModel.Factory.OpenDocuments.OfType<TableEditorViewModel>().Single();
            await atKey.Loaded();
            atKey.Table.ShouldBe(new Dude.Sdk.Editing.TableRef(schema, "mg_items"));
            atKey.Where.ShouldBe("id = 2");
            atKey.Buffer!.Rows.Count.ShouldBe(1);
            h.ViewModel.Factory.Show(console);

            // The table is open already: the goto by column filters it there, and so does the one to its key.
            u.Click(Link("two"));
            var filtered = atKey;
            await Until(() => filtered.Where == "name = 'two'" && filtered.Buffer is { Rows.Count: 2 } && !filtered.IsBusy, "the rows named two");
            h.ViewModel.Factory.OpenDocuments.OfType<TableEditorViewModel>().ShouldHaveSingleItem();

            h.ViewModel.Factory.Show(console);
            u.Click(Link("2"));
            await Until(() => filtered.Where == "id = 2" && filtered.Buffer is { Rows.Count: 1 } && !filtered.IsBusy, "the row with key 2");

            // An unreadable enums file is reported, and the values show as they are.
            File.WriteAllText(Path.Combine(h.Services.Paths.Config, "enums.json"), "{ not json");
            h.ViewModel.Factory.Show(console);
            // Values a magic cannot show stay text: no number for a bar, no picture in the bytes; a picture file shows.
            var png = Path.Combine(h.Root, "pixel.png");
            File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII="));
            u.Write(h, console, $"SELECT 2 AS state__format__enum__state, 'lots' AS done__format__progress, decode('00', 'hex') AS bad__format__image, 'nowhere' AS none__format__image, '{png}' AS file__format__image, 7 AS number__format__image");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns.Count == 6, "the plain values");
            var plain = h.In<DataGrid>(console, console.Results[0].Title);
            plain.GetVisualDescendants().OfType<ProgressBar>().ShouldBeEmpty();
            var picture = plain.GetVisualDescendants().OfType<Image>().ShouldHaveSingleItem();
            (picture.Width, picture.Height).ShouldBe((double.NaN, 22));
            plain.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ShouldContain("lots");
            console.Output.ShouldContain(o => o.StartsWith(Loc("Console.EnumsUnreadable", Path.Combine(h.Services.Paths.Config, "enums.json"), string.Empty).TrimEnd(), StringComparison.Ordinal));
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("IOEX-0031", "IOEX-0057", "IOEX-0058", "IOEX-0059", "IOEX-0056")]
    public async Task Scripts_export_import_and_copy_tables_with_client_commands()
    {
        var schema = "ex" + Guid.NewGuid().ToString("N")[..8];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.ex_items (id int PRIMARY KEY, name text, note text); INSERT INTO {schema}.ex_items VALUES (1, 'one', 'a'), (2, 'two', 'b');");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var source = pg.Add(h);
            pg.Add(h, "Other");
            var dir = Path.Combine(h.Root, "exchange");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "in.csv"), "code;label\n10;ten\n20;twenty\n");
            File.WriteAllText(Path.Combine(dir, "in.txt"), "code  label\n30    thirty\n");
            File.WriteAllText(Path.Combine(dir, "in.xml"), "<rows><row><code>40</code><label>forty</label></row></rows>");
            File.WriteAllText(Path.Combine(dir, "in.json"), "[{\"code\": 50, \"label\": \"fifty\"}]");
            var console = h.ViewModel.OpenConsole(source);
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.TypeInto(h.In<TextBox>(console, T("Console.BaseDirectory")), dir);
            u.Write(h, console, $$$"""
                @export {"type":"csv","consumer":{"outputFolder":"out","outputFilePattern":"${table}_export"},"processor":{"delimiter":";","nullString":"-","header":"top"}}
                SELECT id, name, NULL AS nothing FROM {{{schema}}}.ex_items ORDER BY id;
                SELECT 'shown' AS visible;
                @export on
                @export set Filename="all.json" Format=json
                SELECT id FROM {{{schema}}}.ex_items ORDER BY id;
                SELECT name FROM {{{schema}}}.ex_items ORDER BY id;
                @export off
                @import on
                @import set ImportSource="in.csv" CsvColumnDelimiter=";"
                @import parse
                @import target Schema="{{{schema}}}" Table="ex_in" CreateTable=true
                @import execute
                @import set ImportSource="in.txt" TxtColumns="0,6"
                @import parse
                @import target Schema="{{{schema}}}" Table="ex_in" ColumnMapping="0=code,label=label"
                @import execute
                @import set ImportSource="in.xml"
                @import parse
                @import target Schema="{{{schema}}}" Table="ex_in"
                @import execute BatchSize=10
                @import set ImportSource="in.json"
                @import parse
                @import target Schema="{{{schema}}}" Table="ex_in"
                @import execute
                @import off
                @copy table SourceSchema="{{{schema}}}" SourceTable="ex_items" TargetTable="ex_copy" ExcludeColumns="note"
                @copy table SourceSchema="{{{schema}}}" SourceTable="ex_items" TargetConnection="Other" TargetSchema="{{{schema}}}" TargetTable="ex_other"
                SELECT (SELECT count(*) FROM {{{schema}}}.ex_in) AS imported, (SELECT string_agg(label, ',' ORDER BY code) FROM {{{schema}}}.ex_in) AS labels,
                       (SELECT count(*) FROM {{{schema}}}.ex_copy) AS copied, (SELECT count(*) FROM {{{schema}}}.ex_other) AS other,
                       (SELECT count(*) FROM information_schema.columns WHERE table_schema = '{{{schema}}}' AND table_name = 'ex_copy') AS copy_columns;
                """);
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Output.Any(o => o.StartsWith("29 statements", StringComparison.Ordinal) || o.Contains("statements,", StringComparison.Ordinal)), "the script");
            console.Results.Select(r => r.Columns[0].Name).ShouldBe(["visible", "imported"], string.Join(Environment.NewLine, console.Output));
            var counts = console.Results[1].Rows.Single();
            counts.ShouldBe([5L, "ten,twenty,thirty,forty,fifty", 2L, 2L, 2L]);
            File.ReadAllText(Path.Combine(dir, "out", "ex_items_export.csv")).ShouldBe("id;name;nothing\n1;one;-\n2;two;-\n");
            File.ReadAllText(Path.Combine(dir, "all.json")).ShouldContain("\"id\": 1");
            File.ReadAllText(Path.Combine(dir, "all-2.json")).ShouldContain("\"name\": \"two\"");
            console.Output.ShouldContain(Loc("Script.ImportParsed", 2, 2, Path.Combine(dir, "in.csv"), "code, label"));
            console.Output.ShouldContain(o => o.StartsWith(Loc("Script.Copied", 2, $"{schema}.ex_items", "Other: " + schema + ".ex_other"), StringComparison.Ordinal));
            h.Screenshot("113-console-script-commands");

            // Mistakes are reported (and errors continue here so each is seen).
            u.Pick(h.In<ComboBox>(console, T("Console.OnError")), "Continue");
            u.Click(h.In<ToggleButton>(console, T("Console.Options")));
            u.Write(h, console, $$"""
                @export set Filename="x.csv"
                @export sideways
                @export {"type":"nope"}
                @export {broken
                @export on
                SELECT 'not exported' AS still_shown;
                @export set Format=tsv
                @export set Filename="many.txt" AppendFile=true CsvIncludeColumnHeader=false NullText=- Encoding=utf-16 CsvColumnDelimiter=\t
                SELECT 1 AS a;
                SELECT 2 AS a;
                @export off
                @import parse
                @import on
                @import set Format=csv
                @import parse
                @import target Table="t"
                @import execute
                @import set ImportSource="in.csv" CsvColumnDelimiter=";"
                @import target Table="t"
                @import parse
                @import target Schema="{{schema}}"
                @import target Schema="{{schema}}" Table="ex_in" CleanData=Clear
                @import set HeaderStartRow=1
                @import parse
                @import target Schema="{{schema}}" Table="ex_in" CleanData=Clear
                @import execute FailOnInsertFailure=false
                @import set ImportSource="missing.csv"
                @import parse
                @import set ImportSource="in.csv" Format=xlsx
                @import parse
                @import set ImportSource="in.csv" Format=csv CsvColumnDelimiter=";"
                @import parse
                @import target Schema="{{schema}}" Table="ex_drop" CleanData=Drop
                @import execute
                @import target Schema="{{schema}}" Table="ex_in" ColumnMapping="code=id"
                @import execute
                @import off
                @import sideways
                @copy view x
                @copy table SourceTable="nope_{{schema}}"
                @copy table
                @copy table SourceSchema="{{schema}}" SourceTable="ex_items" TargetConnection="Nowhere"
                @copy table SourceSchema="{{schema}}" SourceTable="ex_items" TargetTable="ex_copy"
                SELECT (SELECT string_agg(label, ',' ORDER BY code) FROM {{schema}}.ex_in) AS labels, (SELECT count(*) FROM {{schema}}.ex_drop) AS dropped;
                """);
            u.Click(h.In<Button>(console, T("Console.RunScript")));
            await Until(() => !console.IsRunning && console.Output.Count(o => o.Contains("statements,", StringComparison.Ordinal)) == 2, "the second script");
            console.Results.Select(r => r.Columns[0].Name).ShouldBe(["still_shown", "labels"], string.Join(Environment.NewLine, console.Output));
            console.Results[1].Rows.Single().ShouldBe(["ten,twenty", 2L]);
            var output = string.Join(Environment.NewLine, console.Output);
            foreach (var expected in new[]
            {
                Loc("Script.CommandNeeds", "@export set", "@export on"),
                Loc("Script.CommandUnknown", "export", "sideways"),
                Loc("Script.CommandFailed", "export", Loc("Script.UnknownFormat", "nope")),
                Loc("Script.ExportOn"),
                Loc("Script.ExportSet", Path.Combine(dir, "many.txt"), "Tsv"),
                Loc("Script.ExportOff"),
                Loc("Script.CommandNeeds", "@import parse", "@import on"),
                Loc("Script.CommandMissing", "@import set", "ImportSource"),
                Loc("Script.CommandNeeds", "@import parse", "@import set"),
                Loc("Script.CommandNeeds", "@import target", "@import parse"),
                Loc("Script.CommandMissing", "@import target", "Table"),
                Loc("Script.CommandNeeds", "@import execute", "@import target"),
                Loc("Script.Imported", 2, $"{schema}.ex_in", 0),
                Loc("Script.Imported", 2, $"{schema}.ex_drop", 0),
                Loc("Script.CommandUnknown", "import", "sideways"),
                Loc("Script.CommandUnknown", "copy", "view x"),
                Loc("Script.CommandMissing", "@copy table", "SourceTable"),
                Loc("Script.NoDataSource", "Nowhere"),
            })
            {
                output.ShouldContain(expected);
            }

            output.ShouldContain(Loc("Script.CommandFailed", "copy", string.Empty));
            output.ShouldContain("@import: ");
            var many = File.ReadAllText(Path.Combine(dir, "many.txt"), System.Text.Encoding.Unicode);
            many.ShouldContain("1");
            many.ShouldContain("2");

            // A data source that forbids imports refuses @import and @copy; an administrator's export folders refuse other files.
            h.Services.DataSources.Save(h.Services.DataSources.Find(source.Id)! with { Restrictions = new Dude.Core.Connections.ConnectionRestrictions { NoImport = true } });
            var guarded = h.ViewModel.OpenConsole(h.Services.DataSources.Find(source.Id)!);
            foreach (var (command, count) in new[] { ("@import on", 1), ("@copy table SourceTable=\"x\"", 2) })
            {
                u.Write(h, guarded, command);
                u.Click(h.In<Button>(guarded, T("Console.RunScript")));
                await Until(() => !guarded.IsRunning && guarded.Output.Count(o => o.Contains(T("Policy.Restriction.Import"), StringComparison.Ordinal)) == count, "the refusal");
            }
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    public async Task A_console_without_a_view_reports_an_error_at_its_position()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, pg.Add(h)) { OnError = Dude.Core.Execution.ErrorPolicy.Stop };
        await console.ExecuteAsync("SELECT nope_column");
        console.Log.ShouldHaveSingleItem().Status.ShouldBe(Dude.Core.History.RunStatus.Failed);
        console.Output.ShouldContain(o => o.Contains("nope_column", StringComparison.Ordinal));
    }

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);
}
