using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Sdk.Plans;
using Dude.Sql.Editing;

namespace Dude.App.Tests;

/// <summary>The console's view model without a view or a server: editing fallbacks, guards and edge cases.</summary>
public class QueryConsoleUnitTests
{
    private static QueryConsoleViewModel Console(Harness h, DataSource? source = null) =>
        new(h.Services, source ?? h.Services.DataSources.Save(new DataSource { Name = "Unit", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None }));

    [AvaloniaFact]
    public void Editor_operations_change_the_text_without_a_view()
    {
        using var h = new Harness();
        var c = Console(h);
        string? copied = null;
        c.CopyRequested += (_, text) => copied = text;
        (int Start, int Length)? caret = null;
        c.CaretRequested += (_, target) => caret = target;

        c.Text = "select a\nfrom t";
        c.Caret = 3;
        c.ToggleComment();
        c.Text.ShouldBe("-- select a\nfrom t");
        h.Services.Settings.Current.Editor.BlockComments = true;
        c.SelectionStart = 0;
        c.SelectionLength = 0;
        c.Caret = 0;
        c.ToggleComment();
        c.Text.ShouldStartWith("/* -- select a */");
        c.Text = "abc def";
        c.SelectionStart = 0;
        c.SelectionLength = 3;
        c.ToggleComment();
        c.Text.ShouldBe("/* abc */ def");
        h.Services.Settings.Current.Editor.BlockComments = false;

        c.Text = "x\ny\n";
        c.SelectionStart = 0;
        c.SelectionLength = 4;
        c.ToggleComment();
        c.Text.ShouldBe("-- x\n-- y\n");

        c.Text = "word";
        c.SelectionLength = 0;
        c.Caret = 2;
        c.ChangeCase(upper: true);
        c.Text.ShouldBe("WORD");
        c.ChangeCase(upper: true);
        c.Text.ShouldBe("word");

        c.Text = "a, b";
        c.SelectionLength = 0;
        c.ToInList();
        c.Text.ShouldBe("a, b");
        c.Text = "-- x\nSELECT 1";
        c.SelectionLength = 0;
        c.RemoveComments();
        c.Text.ShouldBe("SELECT 1");
        c.Text = string.Empty;
        c.Compact();
        c.CopyAsCode(CodeLanguage.Java);
        copied.ShouldBeNull();
        c.Text = "SELECT 1";
        c.SelectionStart = 0;
        c.SelectionLength = 6;
        c.InsertUuid();
        c.Text.Length.ShouldBe(38);

        c.Text = "a + b";
        c.Caret = 2;
        c.SelectionLength = 0;
        c.GoToOccurrence(forward: true);
        caret.ShouldBeNull();
        c.Text = "id x";
        c.Caret = 3;
        c.GoToOccurrence(forward: true);
        caret.ShouldBe((3, 1));

        c.Text = "a\nb\nc";
        c.Caret = 0;
        c.GoToNextBookmark();
        c.ToggleBookmarkAtCaret();
        c.Caret = 4;
        c.ToggleBookmarkAtCaret();
        c.NextBookmark(3).ShouldBe(1);
        c.Caret = 0;
        c.GoToNextBookmark();
        caret.ShouldBe((4, 0));
        c.Bookmarks.Add(9);
        c.Caret = 4;
        c.GoToNextBookmark();
        caret.ShouldBe((5, 0));
        c.MoveByWordPart(forward: true);

        // Reformat a selection only.
        c.Text = "select 1; select   2";
        c.SelectionStart = 10;
        c.SelectionLength = 10;
        c.Format();
        c.Text.ShouldStartWith("select 1; SELECT 2");
    }

    [AvaloniaFact]
    public void A_console_view_without_a_console_ignores_input()
    {
        var view = new Dude.App.Views.QueryConsoleView();
        var window = new Avalonia.Controls.Window { Content = view, Width = 700, Height = 500 };
        window.Show();
        Harness.Pump();
        view.ShowCompletion();
        var editor = view.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First();
        editor.TextArea.Focus();
        window.KeyTextInput("(");
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.V, Avalonia.Input.RawInputModifiers.Control);
        var margin = editor.TextArea.LeftMargins.OfType<Avalonia.Controls.Control>().First();
        var point = margin.TranslatePoint(new Avalonia.Point(5, 5), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        Harness.Pump();
        editor.Text.ShouldBe("(");
        window.Close();
    }

    [AvaloniaFact]
    public void Guards_and_panels_handle_nothing_selected()
    {
        using var h = new Harness();
        var c = Console(h);
        string? copied = null;
        c.CopyRequested += (_, text) => copied = text;
        var moved = 0;
        c.CaretRequested += (_, _) => moved++;

        // Nothing to run, explain or navigate in an empty console.
        c.RunCommand.Execute(null);
        c.RunInNewTabCommand.Execute(null);
        c.RunScriptCommand.Execute(null);
        c.ExplainCommand.Execute(null);
        c.EvaluateCommand.Execute(null);
        c.CopyOneLine();
        c.NextStatement();
        c.PreviousStatement();
        c.SelectStatement();
        c.GoToLog(null);
        c.GoToLog(new ConsoleLogRow(DateTimeOffset.Now, RunStatus.Failed, 1, 0, "x", 99));
        c.CloseResult(null);
        c.ShowQuery(null);
        c.ShownQuery.ShouldBeNull();
        c.CopyShownQuery();
        c.CopyPlan(null);
        c.RemoveVariable(null);
        c.RevertResult();
        c.SubmitResultCommand.Execute(null);
        moved.ShouldBe(0);
        copied.ShouldBeNull();

        // History navigation stops at both ends.
        c.HistoryNext();
        c.Text.ShouldBeEmpty();
        h.Services.History.Add(new HistoryEntry { Sql = "SELECT 7", DataSourceId = c.Source.Id });
        c.HistoryPrevious();
        c.Text.ShouldBe("SELECT 7");
        c.HistoryPrevious();
        c.Text.ShouldBe("SELECT 7");

        // Options with blank values fall back to the defaults.
        c.Delimiter = string.Empty;
        c.CommandPrefix = string.Empty;
        c.BatchSeparator = "  ";
        (c.Split.Delimiter, c.Split.ClientCommandPrefix, c.Split.BatchSeparator).ShouldBe((";", "@", null));
        c.ClearOutput();
        c.FailuresOnly = true;
        c.VisibleLog.ShouldBeEmpty();
        c.LogText.ShouldBeEmpty();
        c.SaveLogCommand.Execute(null);
        c.IsReadOnly.ShouldBeFalse();
        c.Watermark.ShouldBeNull();
        c.RestoreState(new Dictionary<string, string>());
        c.RequestEditorAction(EditorAction.Find);
    }

    [AvaloniaFact]
    public async Task Saving_the_log_reports_a_failure_and_titles_follow_the_template()
    {
        using var h = new Harness();
        var c = Console(h);
        c.SaveFile = (_, _) => Task.FromResult<string?>(Path.Combine(h.Root, "missing", "dir", "log.txt"));
        await c.SaveLogCommand.ExecuteAsync(null);
        c.Output.ShouldHaveSingleItem();
        c.SaveFile = (_, _) => Task.FromResult<string?>(null);
        await c.SaveLogCommand.ExecuteAsync(null);
        c.Output.Count.ShouldBe(1);

        h.Services.Settings.Current.Editor.ConsoleTitle = "  ";
        Console(h).Title.ShouldBe("Unit");
        h.Services.Settings.Current.Editor.ConsoleTitle = "{database}/{datasource}";
        Console(h).Title.ShouldBe("db/Unit");
        var production = h.Services.DataSources.Save(new DataSource { Name = "P", ConnectionType = ConnectionTypes.Production, ReadOnly = true });
        var p = Console(h, production);
        p.Watermark.ShouldBe("Production");
        p.IsReadOnly.ShouldBeTrue();
    }

    [AvaloniaFact]
    public async Task A_console_without_a_reachable_server_reports_the_connection_error()
    {
        using var h = new Harness();
        var c = Console(h);
        c.Text = "SELECT 1";
        await c.RunScriptAsync();
        c.Output.ShouldNotBeEmpty();
        c.Output.Clear();
        c.Caret = 2;
        await c.ExplainAsync();
        c.Output.ShouldNotBeEmpty();
        c.Output.Clear();
        await c.EvaluateAsync();
        c.Output.ShouldNotBeEmpty();
        await c.CommitAsync();
        await c.RollbackAsync();
        await c.CancelAsync();
        await c.CloseConnectionAsync();
    }

    [Fact]
    public void Plan_rows_describe_estimates_and_measurements()
    {
        var leaf = new PlanNode("Seq Scan") { Relation = "t", TotalCost = 4, StartupCost = 0, EstimatedRows = 1, ActualRows = 100, ActualTotalMs = 1, Loops = 1 };
        var root = new PlanNode("Index Scan") { Relation = "t", Index = "t_pkey", TotalCost = 8, EstimatedRows = 2 };
        root.Children.Add(leaf);
        var plan = new PlanViewModel(new QueryPlan(root, "not json", "json"));
        plan.RawText.ShouldBe("not json");
        var top = plan.Roots[0];
        top.Operation.ShouldBe("Index Scan · t · t_pkey");
        top.Rows.ShouldBe("2");
        top.Time.ShouldBeEmpty();
        top.Children[0].IsExpensive.ShouldBeTrue();
        top.Descendants().Count().ShouldBe(2);
        new PlanViewModel(new QueryPlan(new PlanNode("Result"), "[{\"Plan\":{}}]", "json") { Analyzed = true }).Roots[0].Cost.ShouldBeEmpty();
        plan.SelectedRow = null;
        plan.SelectedRow.ShouldBe(top);
        var bare = new PlanRowViewModel(new PlanNode("Result") { ActualRows = 1 }, 0, byTime: true);
        (bare.Share, bare.Rows).ShouldBe((0, "0 / 1"));
        var fetches = new PlanNode("Index Only Scan") { ActualRows = 1 };
        fetches.Details["Heap Fetches"] = "5";
        new PlanRowViewModel(fetches, 0, byTime: false).Issues.ShouldContain(Dude.App.Localization.Loc.Instance.Format("Plan.Issue.HeapFetches", 5d));
        ChangeStateIs.Bad.Convert(ChangeState.RolledBack, typeof(bool), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(true);
        new TransactionLogRow(DateTimeOffset.Now, new string('x', 200), ChangeState.Pending).Sql.Length.ShouldBe(121);
        new OutlineItem(3, 0, 1, "SELECT").Text.ShouldBe("   3  SELECT");
        new FilterChoice<int?>("All", null).ToString().ShouldBe("All");
    }

    [AvaloniaFact]
    public void The_plan_diagram_follows_its_plan_and_selects_the_clicked_node()
    {
        var child = new PlanNode("Seq Scan") { Relation = "t", TotalCost = 4 };
        var root = new PlanNode("Sort") { TotalCost = 8 };
        root.Children.Add(child);
        var plan = new PlanViewModel(new QueryPlan(root, "[]", "text"));
        var other = new PlanViewModel(new QueryPlan(new PlanNode("Result"), "[]", "text"));
        var diagram = new Dude.App.Controls.PlanDiagram();
        diagram.Measure(Size.Infinity);
        diagram.DesiredSize.ShouldBe(default);
        var window = new Avalonia.Controls.Window { Content = diagram, Width = 600, Height = 400 };
        window.Show();
        Harness.Pump();
        diagram.Plan = other;
        diagram.Plan = plan;
        plan.Threshold = 10;
        Harness.Pump();
        diagram.DesiredSize.Height.ShouldBeGreaterThan(100);

        // The child's box is below the root's, at the left edge.
        var point = diagram.TranslatePoint(new Point(40, 140), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        plan.SelectedRow!.Node.ShouldBe(child);
        var blank = diagram.TranslatePoint(new Point(2, 2), window)!.Value;
        window.MouseDown(blank, Avalonia.Input.MouseButton.Left);
        window.MouseUp(blank, Avalonia.Input.MouseButton.Left);
        plan.SelectedRow!.Node.ShouldBe(child);
        window.Close();
    }

    [AvaloniaFact]
    public void Looking_up_takes_the_whole_qualified_name_at_the_caret()
    {
        using var h = new Harness();
        var c = Console(h);
        (string? Schema, string Name)? asked = null;
        c.RevealObject = (_, schema, name) =>
        {
            asked = (schema, name);
            return name == "orders";
        };
        c.Text = "SELECT * FROM sales.\"orders\" o";
        c.Caret = 17;
        c.LookUpObject();
        asked.ShouldBe(("sales", "orders"));
        c.Output.ShouldBeEmpty();
        c.Caret = 30;
        c.LookUpObject();
        asked.ShouldBe(((string?)null, "o"));
        c.Output.ShouldHaveSingleItem();
        c.Text = "   ";
        c.Caret = 1;
        c.LookUpObject();
        c.Output.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    public async Task Round_two_actions_work_without_listeners_and_handle_edge_cases()
    {
        using var h = new Harness();
        var c = Console(h);

        // Result tabs: masking without listeners, no buffer, exporting and printing nothing.
        var column = new Dude.Sdk.Sessions.ColumnInfo { Ordinal = 0, Name = "secret", TypeName = "text" };
        var tab = new ResultTabViewModel("r", [column], "select 1");
        object?[] row = ["x"];
        tab.Rows.Add(row);
        tab.Masked.Add(0);
        tab.RevealCell(row, 0);
        tab.RevealCell(row, 0);
        tab.RevealCell(row, 1);
        tab.RevealColumn(0);
        tab.RevealColumn(0);
        tab.HasChanges.ShouldBeFalse();
        c.ExportResult(tab, [row]);
        ExportRequest? request = null;
        c.Export = r => request = r;
        c.ExportResult(tab, [row]);
        (await request.ShouldNotBeNull().Rows(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken)).ShouldHaveSingleItem();
        c.Export = null;
        var plan = new ResultTabViewModel("p", new PlanViewModel(new QueryPlan(new PlanNode("Seq Scan"), "raw", "text")), string.Empty);
        c.Results.Add(plan);
        c.SelectedResult = plan;
        c.ExportResultTab(null);
        await c.PrintResultAsync(null);
        c.CopyPlan(null);
        c.RevertResult();
        c.Results.Clear();
        c.CopyPlan(null);
        c.RevertResult();
        new ConsoleQuestion("q", []).Accept(null);

        // Editing helpers with nobody listening.
        c.Text = "select a from t; select b from t;";
        c.Caret = 12;
        c.LookUpObject();
        c.Output[^1].ShouldBe(Dude.App.Localization.Loc.Instance.Format("Console.NotInExplorer", "from"));
        c.CopyOneLine();
        await c.PreviewChangesAsync();
        c.NextStatement();
        c.PreviousStatement();
        c.SelectStatement();
        c.Caret = 20;
        c.PreviousStatement();
        c.SelectedOutline = c.Outline[0];
        c.CopyAsCode(CodeLanguage.CSharp);
        c.Caret = 7;
        c.GoToOccurrence(forward: true);
        c.MoveByWordPart(forward: true);
        c.ToggleBookmarkAtCaret();
        c.Caret = 0;
        c.GoToNextBookmark();
        c.CopyLog();
        c.GoToLog(new ConsoleLogRow(DateTimeOffset.Now, RunStatus.Succeeded, 1, 1, "x", 3));
        c.ShownQuery = "select 1";
        c.CopyShownQuery();
        c.SelectionStart = 0;
        c.SelectionLength = 6;
        c.VisualizePlan();
        c.RemoveComments();
        c.SelectionLength = 0;

        c.Text = "select";
        c.Caret = 3;
        c.LookUpObject();
        c.Text = "DELETE FROM";
        c.Caret = 0;
        await c.PreviewChangesAsync();
        c.Text = string.Empty;
        c.VisualizePlan();
        await c.PreviewChangesAsync();
        c.ExportResultTab(null);
        h.Services.History.Add(new Dude.Core.History.HistoryEntry { Sql = "select 7", DataSourceId = c.Source.Id, DataSourceName = c.Source.Name });
        c.HistoryPrevious();

        // Carets: the editor's own is not added twice; no word, no further occurrence, nothing to delete.
        c.Text = "a  b";
        c.Caret = 2;
        c.AddCaret(2);
        c.ExtraCarets.ShouldBeEmpty();
        c.SelectNextOccurrence();
        c.Caret = 0;
        c.SelectNextOccurrence();
        c.DeleteAtCarets(backward: true).ShouldBeFalse();
        c.SelectionStart = 3;
        c.SelectionLength = 1;
        c.SelectNextOccurrence();
        c.ExtraCarets.ShouldBeEmpty();
        c.SelectionLength = 0;

        // Vim off, then on: insert mode leaves keys to the editor, visual mode selects.
        c.VimKey("x").ShouldBeFalse();
        h.Services.Settings.Current.Editor.VimMode = true;
        c.Text = "abc";
        c.Caret = 0;
        c.VimKey("i").ShouldBeTrue();
        c.VimKey("x").ShouldBeFalse();
        c.VimKey("Escape").ShouldBeTrue();
        c.VimKey("v").ShouldBeTrue();
        c.VimKey("l").ShouldBeTrue();
        c.VimKey("Escape");
        c.VimKey("x").ShouldBeTrue();
        c.Text.ShouldBe("bc");
        h.Services.Settings.Current.Editor.VimMode = false;

        // Local history: blank text is not kept; restoring state takes the saved versions.
        c.Text = "   ";
        c.Snapshot();
        c.Versions.ShouldBeEmpty();
        c.Text = "select 42";
        c.Snapshot();
        c.Versions.Clear();
        c.RestoreState(new Dictionary<string, string>());
        c.Versions.Count.ShouldBe(1);

        // Run configurations and services without a window.
        var runs = new RunConfigurationsViewModel(h.Services);
        await runs.RunSelectedAsync();
        runs.Add();
        runs.Selected!.Source.ShouldNotBeNull();
        runs.Selected.Members = null!;
        runs.Selected.Members.ShouldBeEmpty();
        await runs.RunSelectedAsync();
        runs.Remove();
        runs.Remove();
        using var empty = new Harness();
        var none = new RunConfigurationsViewModel(empty.Services);
        none.Add();
        none.Selected!.Source.ShouldBeNull();
        var services = new ServicesToolViewModel(h.Services);
        services.Refresh();
        services.Rows.ShouldBeEmpty();
        var settings = new ConsoleSettingsViewModel(h.Services) { EditorSpellingWords = null! };
        settings.EditorSpellingWords.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public async Task Round_three_actions_work_without_listeners_and_handle_edge_cases()
    {
        using var h = new Harness();
        var c = Console(h);
        await c.RunOutline(null);
        c.RememberCopy(string.Empty);
        c.ClipboardStack.ShouldBeEmpty();
        c.PasteFromStack();
        for (var i = 0; i < 12; i++)
        {
            c.RememberCopy($"copy {i}");
        }

        c.ClipboardStack.Count.ShouldBe(10);
        c.ClipboardStack[0].ShouldBe("copy 11");
        c.Text = "  ";
        await c.CountRowsAsync();
        c.Output[^1].ShouldBe(Dude.App.Localization.Loc.Instance["Console.NoNameAtCaret"]);
        c.GoToCrumb(new CaretCrumb("SELECT", 0));
        c.GoToCrumb(null);
        c.RefreshCompareChoices();
        c.CompareChoices.ShouldBeEmpty();
        c.CompareWith = null;
        c.Text = "a\nb";
        c.MorphSelection();
        c.MorphQuote = null!;
        c.MorphPrefix = null!;
        c.MorphSuffix = null!;
        c.MorphDelimiter = null!;
        c.MorphPreview.ShouldBe("ab");
        c.CopyMorph();
        var result = new ResultTabViewModel("r", [], "select 1");
        c.Results.Add(result);
        c.DetachResult(result);
        c.Results.ShouldBeEmpty();
        c.OpenResultInTab(result);
        c.LineText(9).ShouldBeEmpty();
        c.GoToLine(9);
        await c.RunToFileAsync();
        await c.RunFileAsync();
        await c.SaveAsScriptAsync();
        c.Text = string.Empty;
        await c.RunParallelAsync();

        // Cell texts, completion details, flame graphs, the TODO and services windows without a window around them.
        Dude.App.Views.QueryConsoleView.CellText.Text(new byte[] { 1, 255 }).ShouldBe("0x01FF");
        Should.Throw<NotSupportedException>(() => Dude.App.Views.QueryConsoleView.CellText.Instance.ConvertBack("x", typeof(object), null, System.Globalization.CultureInfo.InvariantCulture));
        new Dude.App.Views.QueryConsoleView.CompletionData(new Dude.Sql.Completion.CompletionItem("x", Dude.Sql.Completion.CompletionKind.Keyword)).Description.ShouldBe("Keyword");
        var root = new PlanNode("Sort") { TotalCost = 10, StartupCost = 0 };
        root.Children.Add(new PlanNode("Scan") { TotalCost = 4 });
        root.Children.Add(new PlanNode("Scan") { TotalCost = 0 });
        root.Children.Add(new PlanNode("Other"));
        var frames = Dude.App.Controls.FlameGraph.Layout(root, byStartup: false);
        frames.Select(f => f.Width).ShouldBe([1, 1, 0, 0]);
        Dude.App.Controls.FlameGraph.Layout(root, byStartup: true).Skip(1).ShouldAllBe(f => f.Width == 0);
        var lone = new PlanNode("Append");
        lone.Children.Add(new PlanNode("Scan") { TotalCost = 3 });
        Dude.App.Controls.FlameGraph.Layout(lone, byStartup: false)[1].Width.ShouldBe(1);
        Should.Throw<ArgumentNullException>(() => Dude.App.Controls.FlameGraph.Layout(null!, false));
        var flame = new Dude.App.Controls.FlameGraph();
        flame.Frames.ShouldBeEmpty();
        flame.Measure(Avalonia.Size.Infinity);
        flame.DesiredSize.Height.ShouldBe(0);
        flame.Plan = new QueryPlan(root, "raw", "text");
        flame.Measure(Avalonia.Size.Infinity);
        flame.DesiredSize.Width.ShouldBe(600);
        var window = new Avalonia.Controls.Window { Content = flame, Width = 300, Height = 200 };
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.Close();
        var todo = new TodoToolViewModel(h.Services);
        todo.Refresh();
        todo.Rows.ShouldBeEmpty();
        var services = new ServicesToolViewModel(h.Services) { Clients = () => [c] };
        c.Title = null!;
        services.Refresh();
        services.Rows[1].Label.ShouldBe(c.Source.Name);
        new ConsoleSettingsViewModel(h.Services) { EditorTodoPatterns = null! }.EditorTodoPatterns.ShouldBeEmpty();
        Dude.App.Views.QueryConsoleView.CellText.Text(new NoText()).ShouldBeEmpty();
        var plan = new ResultTabViewModel("p", new PlanViewModel(new QueryPlan(new PlanNode("Result"), "raw", "text")), string.Empty);
        c.ExportResultTab(plan);

        // A console restored with a session template takes it again.
        var templated = Console(h, h.Services.DataSources.Save(new DataSource
        {
            Name = "Templated",
            Host = "127.0.0.1",
            Port = 1,
            Database = "db",
            PasswordSource = PasswordSource.None,
            SessionTemplates = [new SessionTemplate { Name = "reader", User = "reader" }],
        }));
        templated.RestoreState(new Dictionary<string, string> { ["template"] = "reader" });
        templated.Source.User.ShouldBe("reader");
        templated.RestoreState(new Dictionary<string, string> { ["template"] = "missing" });
    }

    [AvaloniaFact]
    public void Round_four_actions_work_without_listeners_and_handle_edge_cases()
    {
        using var h = new Harness();
        var c = Console(h);

        // The database output window with no console, then following one.
        var output = new DatabaseOutputToolViewModel();
        output.Messages.ShouldBeEmpty();
        output.Log.ShouldBeEmpty();
        output.Results.ShouldBeEmpty();
        output.Following.ShouldBe(Dude.App.Localization.Loc.Instance["DbOutput.NoConsole"]);
        output.Clear();
        output.OpenResult(null);
        output.OpenResult(new ResultTabViewModel("r", [], "select 1"));
        output.Follow("not a console");
        output.Console.ShouldBeNull();
        output.Follow(c);
        c.Title = null!;
        output.Following.ShouldBe(Dude.App.Localization.Loc.Instance.Format("DbOutput.Following", c.Id));
        output.OpenResult(new ResultTabViewModel("r", [], "select 1"));

        // INSERT values without an INSERT, without listeners; nothing to write back.
        c.InsertColumns.ShouldBeEmpty();
        c.Text = string.Empty;
        c.EditInsertValues();
        c.ApplyInsertValues();
        c.ShowInsertEditor.ShouldBeFalse();
        var row = new InsertRowEdit(2, ["1"]);
        row[1].ShouldBe("NULL");
        row[0] = null!;
        row.Values.ShouldBe([string.Empty, "NULL"]);

        // Commander, schemas, resolution and layout without a window.
        c.SelectedDataSource = null;
        c.SelectedDataSource = c.SelectedDataSource;
        c.CurrentDatabase = c.Source.Database;
        c.CurrentDatabase = string.Empty;
        c.Schemas.Add("public");
        c.ShowSchemaCounts = true;
        c.SchemaChoices.Single().Label.ShouldBe("public");
        c.PickSchema(null);
        c.ResolveMode = Dude.Sql.Editing.ResolveMode.Script;
        c.CurrentSchema = "public";
        c.Text = "select 1";
        c.EffectiveSchema.ShouldBe("public");
        c.SchemaLabel.ShouldBe("public");
        c.FocusResults();
        c.ResultsVisible.ShouldBeTrue();

        // A restored console takes its text and the session template it was opened with.
        c.RestoreState(new Dictionary<string, string> { ["text"] = "select 9" });
        c.Text.ShouldBe("select 9");
        var templated = Console(h, h.Services.DataSources.Save(new DataSource
        {
            Name = "Templated",
            Host = "127.0.0.1",
            Port = 1,
            Database = "db",
            PasswordSource = PasswordSource.None,
            SessionTemplates = [new SessionTemplate { Name = "reader", User = "reader" }],
        }));
        templated.RestoreState(new Dictionary<string, string> { ["template"] = "reader" });
        templated.CaptureState()["template"].ShouldBe("reader");

        // Generated-name settings take empty text for nothing.
        var settings = new ConsoleSettingsViewModel(h.Services) { PrimaryKeyName = null!, ForeignKeyName = null!, IndexName = null!, UniqueName = null! };
        (settings.PrimaryKeyName, settings.ForeignKeyName, settings.IndexName, settings.UniqueName).ShouldBe((string.Empty, string.Empty, string.Empty, string.Empty));

        // The view's extras outside a window: no lens without a scrollbar, no caret glide without a target.
        var view = new Dude.App.Views.QueryConsoleView { DataContext = c };
        view.CaretAnimating.ShouldBeFalse();
        view.ShowLens(10);
        view.StepCaret();
        view.AnimatedCaret.ShouldBeNull();
        view.UpdateStickyLines();
    }

    [AvaloniaFact]
    public async Task Round_five_actions_work_without_listeners_and_handle_edge_cases()
    {
        using var h = new Harness();
        var c = Console(h);

        // Result tab actions with nothing selected or nobody listening.
        c.CloseOtherResults(null);
        c.TogglePin(null);
        await c.RenameResultAsync(null);
        await c.MergeResultsAsync();
        var tab = new ResultTabViewModel("r", [], "select 1");
        c.Results.Add(tab);
        c.Results.Add(new ResultTabViewModel("plan", new PlanViewModel(new QueryPlan(new PlanNode("Result"), "{}", "json")), "explain") { IsPinned = true });
        c.SelectedResult = tab;
        await c.RenameResultAsync(null);
        c.AskText = (_, _) => Task.FromResult<string?>("  ");
        await c.RenameResultAsync(null);
        tab.Title.ShouldBe("r");
        c.TogglePin(null);
        tab.IsPinned.ShouldBeTrue();
        c.CloseOtherResults(null);
        c.Results.Count.ShouldBe(2, "a pinned result stays when the others close");

        // Magics: no value, a kind without an action, a goto nobody opens or without a schema.
        var check = Dude.Tools.Grid.QueryMagic.Parse("a__format__check")!;
        c.FollowMagic(check, null);
        c.FollowMagic(check, 1);
        var gotoMagic = Dude.Tools.Grid.QueryMagic.Parse("a__goto__items")!;
        c.FollowMagic(gotoMagic, 1);
        Dude.Sdk.Editing.TableRef? opened = null;
        c.OpenGoto = (table, _, _) => opened = table;
        c.FollowMagic(gotoMagic, 1);
        opened.ShouldBe(new Dude.Sdk.Editing.TableRef(c.EffectiveSchema, "items"));
        Should.Throw<ArgumentNullException>(() => c.FollowMagic(null!, 1));

        // The log: nothing to reopen, or nobody to open it.
        c.ReopenStatement(null);
        var row = new ConsoleLogRow(DateTimeOffset.Now, Dude.Core.History.RunStatus.Succeeded, 1, 1, "SELECT 1", 0);
        c.ReopenStatement(row);
        string? reopened = null;
        c.OpenNewQuery = sql =>
        {
            reopened = sql;
            return c;
        };
        c.SelectedLogRow = row;
        c.ReopenStatement(null);
        reopened.ShouldBe("SELECT 1");
    }

    [AvaloniaFact]
    public void Plans_flame_graphs_history_and_file_targets_handle_their_edges()
    {
        using var h = new Harness();

        // A plan with a heavy branch, a light one, rows estimated too high, too low and right, and nothing selected.
        var root = new PlanNode("Sort") { TotalCost = 100 };
        var heavy = new PlanNode("Seq Scan") { TotalCost = 90, ActualRows = 100, EstimatedRows = 1 };
        var light = new PlanNode("Index Scan") { TotalCost = 1, ActualRows = 1, EstimatedRows = 100 };
        var exact = new PlanNode("Result") { TotalCost = 0, ActualRows = 5, EstimatedRows = 5 };
        root.Children.Add(heavy);
        root.Children.Add(light);
        root.Children.Add(exact);
        var plan = new PlanViewModel(new QueryPlan(root, "[]", "text")) { Threshold = 50 };
        plan.Details[0].Value.ShouldBe("Sort");
        plan.All.Select(r => r.IsExpensive).ShouldBe([false, true, true, false]);
        plan.SelectedRow = plan.All[2];

        // The diagram draws it zoomed; a click on a diagram without a plan does nothing.
        var diagram = new Dude.App.Controls.PlanDiagram { Zoom = 1.5, Plan = plan };
        var empty = new Dude.App.Controls.PlanDiagram();
        var flame = new Dude.App.Controls.FlameGraph { ByStartup = true, Plan = new QueryPlan(new PlanNode("Result"), "{}", "json") };
        var window = new Avalonia.Controls.Window { Width = 900, Height = 700, Content = new Avalonia.Controls.StackPanel { Children = { empty, flame, diagram } } };
        empty.Height = 50;
        window.Show();
        Harness.Pump();
        diagram.Zoom.ShouldBe(1.5);
        flame.ByStartup.ShouldBeTrue();
        var point = empty.TranslatePoint(new Point(5, 5), window)!.Value;
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        empty.Plan.ShouldBeNull();
        window.Close();

        // The query history: rows without a data source, filters cleared, and actions with nothing to act on.
        new HistoryRow(new Dude.Core.History.HistoryEntry { Sql = "SELECT 1" }).Info.ShouldContain(" · ? · ");
        var source = h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var history = new HistoryToolViewModel(h.Services);
        history.Status = null!;
        history.Status = history.Statuses[0];
        history.Rerun();
        history.Selected = new HistoryRow(new Dude.Core.History.HistoryEntry { Sql = "SELECT 1" });
        history.OpenInConsole();
        history.Selected = new HistoryRow(new Dude.Core.History.HistoryEntry { Sql = "SELECT 1", DataSourceId = Guid.NewGuid() });
        history.Rerun();
        history.Selected = new HistoryRow(new Dude.Core.History.HistoryEntry { Sql = "SELECT 1", DataSourceId = source.Id });
        history.Rerun();
        history.OpenAudit();
        history.Source = history.Sources.Single(s => s.Value == source.Id);
        h.Services.DataSources.Remove(source.Id).ShouldBeTrue();
        Harness.Pump();
        history.Source.ShouldBe(history.Sources[0], "the chosen data source is gone");

        // A SQL file's data source: before it is attached, one that is not listed, no file, nobody to open it.
        var target = new SqlFileTarget();
        target.Refresh();
        target.Choices.ShouldHaveSingleItem();
        target.Select(Guid.NewGuid());
        target.Selected.ShouldBe(target.Choices[0]);
        target.Run();
        var other = h.Services.DataSources.Save(new DataSource { Name = "Files", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var opened = new List<(string Text, bool Run, string? Folder)>();
        target.Attach(() => [other], (_, text, run, folder) => opened.Add((text, run, folder)), () => ("SELECT 1", null));
        target.Select(other.Id);
        target.Run();
        opened.ShouldBe([("SELECT 1", true, (string?)null)]);
        target.File = null;
        target.OpenInConsole();
        target.File = () => ("SELECT 2", Path.Combine(h.Root, "a.sql"));
        target.OpenConsole = null;
        target.Run();
        opened.Count.ShouldBe(1);

        // A data source that disappears from the list leaves the file detached; a choice with no list behind it opens nothing.
        target.Attach(() => [], (_, text, run, folder) => opened.Add((text, run, folder)), () => ("SELECT 3", null));
        target.Selected.ShouldBe(target.Choices[0]);
        new SqlFileTarget().Run();
        new SqlFileTarget { Selected = new FilterChoice<Guid?>("x", Guid.NewGuid()) }.Run();
    }

    [AvaloniaFact]
    public void Console_edges_of_schema_counts_occurrences_and_exports()
    {
        using var h = new Harness();
        var model = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Database, "db");
        model.Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "a"));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Unit", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });
        var c = new QueryConsoleViewModel(h.Services, source, () => model);
        c.Schemas.Add("a");
        c.Schemas.Add("b");
        c.ShowSchemaCounts = true;
        c.SchemaChoices.Select(s => s.Objects).ShouldBe([0, (int?)null]);
        var bare = new QueryConsoleViewModel(h.Services, source);
        bare.Schemas.Add("a");
        bare.ShowSchemaCounts = true;
        bare.SchemaChoices.Single().Objects.ShouldBeNull();

        // Occurrences: part of a word has none; a whole word is found with nobody listening.
        bare.Text = "abc abc";
        bare.SelectionStart = 0;
        bare.SelectionLength = 2;
        bare.GoToOccurrence(true);
        bare.SelectionLength = 0;
        bare.Caret = 1;
        bare.GoToOccurrence(true);

        // Exports: nothing selected, a plan, and nobody to export to.
        bare.ExportResultTab(null);
        bare.ExportResultTab(new ResultTabViewModel("plan", new PlanViewModel(new QueryPlan(new PlanNode("Result"), "{}", "json")), "explain"));
        bare.ExportResultTab(new ResultTabViewModel("r", [], "select 1"));
        var editable = new ResultTabViewModel("t", [new Dude.Sdk.Sessions.ColumnInfo { Ordinal = 0, Name = "id", TypeName = "integer", IsKey = true, Source = new Dude.Sdk.Sessions.ColumnSource("s", "t", "id") }], "select id from s.t");
        editable.Rows.Add([1]);
        editable.MakeEditable().ShouldBeTrue();
        ExportRequest? request = null;
        bare.Export = r => request = r;
        bare.ExportResultTab(editable);
        request!.Table.ShouldNotBeNull();
    }
}

/// <summary>A value whose text is null.</summary>
internal sealed class NoText
{
    public override string? ToString() => null;
}

