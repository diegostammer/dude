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
}
