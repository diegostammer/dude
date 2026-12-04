using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
        u.Pick(h.In<ComboBox>(console, T("Console.Schema")), "sales");
        await Until(() => console.Output.Contains(Loc("Console.SchemaSet", "sales")), "the schema");
        u.Write(h, console, "SELECT count(*) FROM customers");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the unqualified query");
        console.Results[0].Rows[0][0].ShouldBe(3L);
        h.Screenshot("62-console-toolbar");
    }

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);
}
