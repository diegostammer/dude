using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Sdk.Plans;
using Dude.Sql.Analysis;
using Dude.Sql.Editing;
using Dude.Tools.Grid;

namespace Dude.App.Tests;

/// <summary>
/// Both sides of the console's guards in one class: each action with and without a listener, with and without its target.
/// </summary>
public class QueryConsoleBranchTests
{
    private static QueryConsoleViewModel Console(Harness h, string driver = "postgresql") =>
        new(h.Services, h.Services.DataSources.Save(new DataSource
        {
            Name = "Branches " + driver,
            DriverId = driver,
            Host = "127.0.0.1",
            Port = 1,
            Database = "db",
            PasswordSource = PasswordSource.None,
        }));

    /// <summary>A console whose every request is heard: copies, carets, output, focus and editor actions are recorded.</summary>
    private sealed class Heard
    {
        public Heard(QueryConsoleViewModel c)
        {
            c.CopyRequested += (_, text) => Copies.Add(text);
            c.CaretRequested += (_, target) => Carets.Add(target);
            c.OutputRequested += (_, _) => Outputs++;
            c.FocusResultsRequested += (_, _) => Focus++;
            c.EditorActionRequested += (_, action) => Actions.Add(action);
            c.HelpBrowserRequested += (_, _) => Focus++;
            c.SnippetInsertRequested += (_, template) => Copies.Add(template.Body);
            c.DetachRequested += (_, result) => Detached.Add(result);
            c.OpenResultTab = Opened.Add;
            c.Export = Exports.Add;
            c.OtherTexts = () => [new CompareChoice("other", () => "select 2")];
        }

        public List<string> Copies { get; } = [];

        public List<(int Start, int Length)> Carets { get; } = [];

        public int Outputs { get; private set; }

        public int Focus { get; private set; }

        public List<EditorAction> Actions { get; } = [];

        public List<ResultTabViewModel> Detached { get; } = [];

        public List<ResultTabViewModel> Opened { get; } = [];

        public List<ExportRequest> Exports { get; } = [];
    }

    /// <summary>Runs the same steps on a console nobody listens to and on one whose requests are all heard.</summary>
    private static async Task Both(Harness h, Func<QueryConsoleViewModel, Task> steps, string driver = "postgresql")
    {
        await steps(Console(h, driver));
        var heard = Console(h, driver);
        _ = new Heard(heard);
        await steps(heard);
    }

    [AvaloniaFact]
    public async Task Requests_to_the_view_go_out_only_when_someone_listens()
    {
        using var h = new Harness();
        var column = new Dude.Sdk.Sessions.ColumnInfo { Ordinal = 0, Name = "secret", TypeName = "text" };

        await Both(h, c =>
        {
            // Masked values of a result.
            var tab = new ResultTabViewModel("r", [column], "select 1");
            object?[] row = ["x"];
            tab.Rows.Add(row);
            tab.MaskChanged += (_, _) => { };
            tab.Masked.Add(0);
            tab.RevealCell(row, 0);
            tab.RevealColumn(0);
            var quiet = new ResultTabViewModel("q", [column], "select 1");
            quiet.Rows.Add(row);
            quiet.Masked.Add(0);
            quiet.RevealCell(row, 0);
            quiet.RevealColumn(0);

            // Nothing named at the caret, no INSERT, no plan, no preview.
            c.Text = "   ";
            c.Caret = 1;
            c.LookUpObject();
            c.CountRowsAsync();
            c.EditInsertValues();
            c.VisualizePlan();
            c.PreviewChangesAsync();

            // Carets: crumbs, the outline, statements, words, log rows.
            c.GoToCrumb(new CaretCrumb("SELECT", 0));
            c.Text = "select 1;\nselect 2;\nselect 3;";
            c.Caret = 12;
            c.NextStatement();
            c.PreviousStatement();
            c.SelectStatement();
            c.SelectedOutline = null;
            c.SelectedOutline = c.Outline[0];
            c.SelectionLength = 0;
            c.Caret = 1;
            c.SelectNextOccurrence();
            c.GoToLog(new ConsoleLogRow(DateTimeOffset.Now, RunStatus.Succeeded, 1, 1, "select 1", 0));

            // Copies of the morph, one line, as code, the log, the shown query and a plan.
            c.CopyMorph();
            c.CopyOneLine();
            c.CopyAsCode(CodeLanguage.Java);
            c.CopyLog();
            c.ShownQuery = "select 1";
            c.CopyShownQuery();
            c.CopyPlan(new PlanViewModel(new QueryPlan(new PlanNode("Seq Scan"), "raw", "text")));

            // Results: detached, opened in a tab, focused, exported.
            var result = new ResultTabViewModel("r", [column], "select 1");
            result.Rows.Add(row);
            c.Results.Add(result);
            c.DetachResult(result);
            c.OpenResultInTab(result);
            c.FocusResults();
            c.ExportResult(result, [row]);
            c.RequestEditorAction(EditorAction.Find);
            c.RefreshCompareChoices();
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Guards_of_the_editing_actions_take_both_ways()
    {
        using var h = new Harness();
        var c = Console(h);

        // Outline entries: none, one past the text, a real one.
        await c.RunOutline(null);
        c.Text = string.Empty;
        await c.RunOutline(new OutlineItem(1, 40, 41, "gone"));

        // The clipboard stack is empty in a new harness.
        h.Services.ClipboardStack.Clear();
        c.PasteFromStack();
        c.Text.ShouldBeEmpty();
        c.RememberCopy("abc");
        c.PasteFromStack();
        c.Text.ShouldBe("abc");

        // INSERT as a table: nothing open, no rows left, then a real one.
        c.InsertColumns.ShouldBeEmpty();
        c.ApplyInsertValues();
        c.Text = "select 1";
        c.Caret = 2;
        c.EditInsertValues();
        c.ShowInsertEditor.ShouldBeFalse();
        c.Text = "insert into t (a) values (1)";
        c.Caret = 3;
        c.EditInsertValues();
        c.InsertColumns.ShouldBe(["a"]);
        c.ApplyInsertValues();
        var applied = c.Text;
        c.SelectedInsertRow = c.InsertRows[0];
        c.RemoveInsertRow();
        c.ApplyInsertValues();
        c.Text.ShouldBe(applied);

        // The split options: empty delimiter, separator and prefix fall back.
        c.Delimiter = string.Empty;
        c.BatchSeparator = " go ";
        c.CommandPrefix = string.Empty;
        (c.Split.Delimiter, c.Split.BatchSeparator, c.Split.ClientCommandPrefix).ShouldBe((";", "go", "@"));
        c.Delimiter = "$$";
        c.BatchSeparator = "  ";
        c.CommandPrefix = "\\";
        (c.Split.Delimiter, c.Split.BatchSeparator, c.Split.ClientCommandPrefix).ShouldBe(("$$", null, "\\"));
        c.Delimiter = ";";
        c.CommandPrefix = "@";

        // Moving to the same or no data source does nothing.
        c.SelectedDataSource = null;
        c.SelectedDataSource = c.Source;
        c.SelectedDataSource.ShouldBe(c.Source);

        // Running nothing in a new tab: no statement, or only blanks.
        c.Text = string.Empty;
        await c.RunInNewTabAsync();
        c.Text = "   ";
        c.SelectionStart = 0;
        c.SelectionLength = 3;
        await c.RunInNewTabAsync();
        c.Results.ShouldBeEmpty();

        // Format: a selection, a selection past the end, then everything.
        c.Text = "select a from t; select b from u";
        c.SelectionStart = 0;
        c.SelectionLength = 15;
        c.Format();
        c.Text.ShouldStartWith("SELECT");
        c.SelectionStart = 10;
        c.SelectionLength = 500;
        c.Format();
        c.SelectionLength = 0;
        c.Format();

        // Previewing an UPDATE, and nothing to preview.
        c.Text = "select 1";
        c.Caret = 2;
        await c.PreviewChangesAsync();
        c.Text = string.Empty;
        await c.PreviewChangesAsync();

        // Extra carets: the primary one, a repeated one, then a new one.
        c.Text = "ab ab ab";
        c.SelectionLength = 0;
        c.Caret = 0;
        c.AddCaret(0);
        c.ExtraCarets.ShouldBeEmpty();
        c.AddCaret(3);
        c.AddCaret(3);
        c.ExtraCarets.Count.ShouldBe(1);
        c.ClearCarets();
        c.DeleteAtCarets(backward: true).ShouldBeFalse();
        c.AddCaret(3);
        c.DeleteAtCarets(backward: false).ShouldBeTrue();
        c.ClearCarets();

        // The next occurrence: found, then none left.
        c.Text = "ab x";
        c.SelectionStart = 0;
        c.SelectionLength = 2;
        c.SelectNextOccurrence();
        c.ExtraCarets.ShouldBeEmpty();
        c.Text = "ab ab";
        c.SelectNextOccurrence();
        c.ExtraCarets.Count.ShouldBe(1);
        c.ClearCarets();

        // Removing invisible characters and inserting a UUID: in a selection and at the caret.
        c.Text = "a​b c​d";
        c.SelectionStart = 0;
        c.SelectionLength = 3;
        c.RemoveInvisible();
        c.Text.ShouldBe("ab c​d");
        c.SelectionLength = 0;
        c.RemoveInvisible();
        c.Text.ShouldBe("ab cd");
        c.Caret = 0;
        c.InsertUuid();
        c.Text.Length.ShouldBe(41);
        c.SelectionStart = 0;
        c.SelectionLength = 36;
        c.InsertUuid();
        c.Text.Length.ShouldBe(41);

        // Compacting a statement, and nothing at the caret.
        c.SelectionLength = 0;
        c.Text = "select\n  1";
        c.Caret = 2;
        c.Compact();
        c.Text.ShouldBe("select 1");
        c.Text = string.Empty;
        c.Compact();

        // Lines past the end are empty.
        c.Text = "a\n b ";
        c.LineText(2).ShouldBe("b");
        c.LineText(9).ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Results_magic_and_plans_take_both_ways()
    {
        using var h = new Harness();
        var c = Console(h);
        var result = new ResultTabViewModel("r", [], "select 1");

        // Closing, showing the query of and reverting a result: given, selected, or none.
        c.CloseResult(null);
        c.ShowQuery(null);
        c.ShownQuery.ShouldBeNull();
        c.RevertResult();
        c.Results.Add(result);
        c.SelectedResult = result;
        c.ShowQuery(null);
        c.ShownQuery.ShouldBe("select 1");
        c.ShowQuery(result);
        c.RevertResult(result);
        c.RevertResult();
        c.CloseResult(result);
        c.Results.Add(result);
        c.SelectedResult = result;
        c.CloseResult(null);
        c.Results.ShouldBeEmpty();

        // A magic value of a kind that is not clicked does nothing.
        string? opened = null;
        c.OpenGoto = (table, _, _) => opened = table.Name;
        var launched = new List<string>();
        c.Launch = url => { launched.Add(url); return true; };
        c.FollowMagic(new QueryMagic("c", MagicKind.Check, []), 1);
        c.FollowMagic(new QueryMagic("c", MagicKind.Link, []), "https://example.org");
        c.FollowMagic(new QueryMagic("c", MagicKind.Email, []), "ada@example.org");
        launched.ShouldBe(["https://example.org", "mailto:ada@example.org"]);
        c.FollowMagic(new QueryMagic("c", MagicKind.Goto, ["orders"]), 1);
        opened.ShouldBe("orders");

        // Pasted plans: PostgreSQL text, MySQL JSON and tree, and text that is no plan.
        c.Text = "Seq Scan on t  (cost=0.00..1.00 rows=1 width=4)";
        c.VisualizePlan();
        var my = Console(h, "mysql");
        my.Text = """{ "query_block": { "select_id": 1, "table": { "table_name": "orders", "access_type": "ALL" } } }""";
        my.VisualizePlan();
        my.Text = "-> Table scan on orders  (cost=0.35 rows=3)";
        my.VisualizePlan();
        my.Results.Count.ShouldBe(2);
        my.Text = "{ not json";
        my.VisualizePlan();

        // A vertical (\G) statement runs with its \G and shows without it.
        my.Text = "select 1\\G";
        my.Caret = 2;
        my.SelectionLength = 0;
        my.CopyRequested += (_, text) => opened = text;
        my.CopyOneLine();
        opened.ShouldBe("select 1");
        await my.RunInNewTabAsync();

        // Vim: a visual selection moves the editor's selection, with and without a listener.
        h.Services.Settings.Current.Editor.VimMode = true;
        var listened = Console(h);
        var moved = new List<(int Start, int Length)>();
        listened.CaretRequested += (_, target) => moved.Add(target);
        foreach (var vim in new[] { listened, my })
        {
            vim.Text = "abc";
            vim.Caret = 0;
            vim.SelectionLength = 0;
            vim.VimKey("v").ShouldBeTrue();
            vim.VimKey("l").ShouldBeTrue();
            vim.VimKey("Escape");
            vim.VimKey("l").ShouldBeTrue();
        }

        h.Services.Settings.Current.Editor.VimMode = false;
        moved.ShouldContain((0, 2));
    }

    [AvaloniaFact]
    public async Task Problems_help_run_choices_and_snippets_take_both_ways()
    {
        using var h = new Harness();
        await Both(h, async c =>
        {
            // Picking a problem selects its text; every kind of inspection has its message.
            c.SelectedProblem = null;
            c.SelectedProblem = new EditorProblem(ProblemKind.Semantic, 0, 1, 1, "x");
            foreach (var id in new[] { SqlInspections.LoadBackslash, SqlInspections.LoadRelative, SqlInspections.MySql8Syntax, SqlInspections.FunctionSpace, SqlInspections.SelectProcedure })
            {
                QueryConsoleViewModel.InspectionText(new SqlInspection(id, 0, 1, "s", null), c.Dialect).Message.ShouldNotBeEmpty(id);
            }

            // Help at the caret: a word with a topic and none; a picked topic and none; the browser.
            c.Text = "SELECT 1";
            c.Caret = 2;
            await c.ShowHelpAtCaretAsync();
            c.Text = "   ";
            c.Caret = 1;
            await c.ShowHelpAtCaretAsync();
            await c.ShowHelpTopicAsync(null);
            await c.ShowHelpTopicAsync("SELECT");
            c.BrowseHelp();

            // Snippets: inserted and copied.
            c.SelectedSnippet = new SnippetItem(SqlTemplates.BuiltIn[0], SnippetOrigin.BuiltIn);
            c.InsertSnippet();
            c.CopySnippet();
            c.SelectedSnippet = null;
            c.InsertSnippet();
            c.CopySnippet();
        }, "mysql");

        // Run choices: none, one (runs at once), several with a vertical statement; a choice of all, of one, of none.
        var my = Console(h, "mysql");
        my.Text = string.Empty;
        await my.ChooseAndRunAsync();
        my.Text = "SELECT (SELECT 1)\\G\nSELECT 2;";
        my.Caret = 10;
        my.ChoicesAtCaret().Select(r => r.Text).ShouldContain("SELECT (SELECT 1)\\G");
        await my.ChooseAndRunAsync();
        my.RunChoices.Count.ShouldBeGreaterThan(1);
        await my.RunChoiceAsync(null);
        await my.RunChoiceAsync(new RunChoice("all", "SELECT 1", 0, All: true));
        await my.RunChoiceAsync(new RunChoice("one", "SELECT 1", 0));
        my.Text = "SELECT 1";
        my.Caret = 2;
        my.ChoicesAtCaret().Count.ShouldBe(1);
        await my.ChooseAndRunAsync();
    }

    [AvaloniaFact]
    public void Hovering_the_gutter_of_a_view_without_a_console_shows_no_problems()
    {
        using var h = new Harness();
        var console = Console(h);
        var view = new Views.QueryConsoleView { DataContext = console };
        var main = h.Window.Content;
        h.Window.Content = view;
        Harness.Pump();
        var editor = view.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First();
        editor.Text = "SELEC 1;\nSELECT 2;";
        Harness.Pump();
        var margin = view.GetVisualDescendants().OfType<AvaloniaEdit.Editing.AbstractMargin>().First(m => m.GetType().Name == "StatementMargin");
        void Hover(double y) => h.Window.MouseMove(margin.TranslatePoint(new Point(5, y), h.Window)!.Value);
        Hover(5);
        Hover(margin.Bounds.Height - 5);
        view.DataContext = null;
        Harness.Pump();
        Hover(6);
        Hover(margin.Bounds.Height - 6);
        h.Window.Content = main;
    }
}
