using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Sdk.Plans;
using Microsoft.Data.SqlClient;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Finding one's way in a SQL Server showplan as a user does: a node found by a property's name or value, the diagram
/// zoomed with buttons and Ctrl with the wheel, fitted to the window and panned, the showplan XML opened in an editor,
/// and the plan opened in a document tab of its own.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerPlanNavigationUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Setup = """
        CREATE TABLE dbo.big (id int IDENTITY PRIMARY KEY, code varchar(20) NOT NULL, n int NOT NULL, pad char(200) NOT NULL DEFAULT '');
        INSERT dbo.big (code, n) SELECT TOP (5000) CONVERT(varchar(20), ROW_NUMBER() OVER (ORDER BY (SELECT 1))), ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 500
        FROM sys.all_objects a CROSS JOIN sys.all_objects b;
        CREATE INDEX ix_code ON dbo.big (code);
        """;

    private const string Batch = """
        SELECT b.n, COUNT(*) FROM dbo.big b JOIN dbo.big c ON c.n = b.n WHERE b.n < 50 GROUP BY b.n ORDER BY COUNT(*) DESC;
        SELECT id FROM dbo.big WHERE code = '7';
        """;

    [AvaloniaFact]
    [Feature("MONI-0076", "MONI-0077", "MONI-0078", "MONI-0079")]
    public async Task Plans_are_searched_zoomed_panned_shown_as_xml_and_opened_in_a_tab()
    {
        var db = await Server.NewDatabaseAsync("nav", Setup);
        try
        {
            var (h, u, _) = Open(db);
            using (h)
            {
                var console = h.ViewModel.OpenConsole(h.Services.DataSources.All.Single(s => s.Name == "Ms"));
                u.Write(h, console, Batch);
                u.Click(h.In<Button>(console, T("Console.Explain")));
                await Until(() => !console.IsRunning && console.Results.Any(r => r.Plan is not null), "the estimated plan");
                var result = console.Results.Single(r => r.Plan is not null);
                var plan = result.Plan!;

                // A node found by a property's value (the index sought), with Enter.
                u.TypeInto(h.In<TextBox>(console, T("Plan.Find")), "ix_code");
                u.Press(PhysicalKey.Enter);
                plan.SelectedRow!.Node.Details.Values.Concat([plan.SelectedRow.Operation]).ShouldContain(v => v.Contains("ix_code", StringComparison.OrdinalIgnoreCase));
                plan.FindStatus.ShouldBeEmpty();

                // By a property's name: each Find next goes on to the next node that has it.
                u.TypeInto(h.In<TextBox>(console, T("Plan.Find")), "Estimated I/O cost");
                u.Click(h.In<Button>(console, T("Plan.FindNext")));
                var first = plan.SelectedRow!;
                first.Node.Details.ShouldContainKey("Estimated I/O cost");
                u.Click(h.In<Button>(console, T("Plan.FindNext")));
                plan.SelectedRow.ShouldNotBe(first);
                plan.SelectedRow!.Node.Details.ShouldContainKey("Estimated I/O cost");
                plan.Details.ShouldContain(d => d.Name == "Estimated I/O cost");

                // Nothing holds the text: the selection stays and the plan says so.
                var selected = plan.SelectedRow;
                u.TypeInto(h.In<TextBox>(console, T("Plan.Find")), "no such thing");
                u.Click(h.In<Button>(console, T("Plan.FindNext")));
                plan.SelectedRow.ShouldBe(selected);
                plan.FindStatus.ShouldBe(Format("Plan.NotFound", "no such thing"));
                h.ViewOf(console).GetVisualDescendants().OfType<TextBlock>().ShouldContain(t => t.Text == plan.FindStatus && t.IsEffectivelyVisible);

                // The plan in a tab of its own.
                u.Click(h.In<Button>(console, T("Console.OpenInTab")));
                var document = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ResultDocumentViewModel>();
                document.Result.ShouldBe(result);
                Harness.Pump();
                var view = h.Window.GetVisualDescendants().OfType<ResultDocumentView>().Single().GetVisualDescendants().OfType<PlanView>().Single();
                view.DataContext.ShouldBe(plan);
                T In<T>(string name)
                    where T : Control
                {
                    Harness.Pump();
                    return view.GetVisualDescendants().OfType<T>().First(c => c.IsEffectivelyVisible && (Avalonia.Automation.AutomationProperties.GetName(c) == name || c is HeaderedContentControl { Header: string header } && header == name));
                }

                // The diagram zoomed in and out with the buttons and with Ctrl and the wheel.
                u.Click(In<TabItem>(T("Plan.Diagram")));
                u.Click(In<Button>(T("Plan.ZoomIn")));
                plan.Zoom.ShouldBe(1.1);
                u.Click(In<Button>(T("Plan.ZoomOut")));
                u.Click(In<Button>(T("Plan.ZoomOut")));
                plan.Zoom.ShouldBe(0.9);
                var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "DiagramScroll");
                u.Wheel(scroll, new Vector(0, 1), RawInputModifiers.Control);
                plan.Zoom.ShouldBe(1);
                u.Wheel(scroll, new Vector(0, -1), RawInputModifiers.Control);
                plan.Zoom.ShouldBe(0.9);

                // Fitted to the window: the whole diagram shows.
                var diagram = scroll.GetVisualDescendants().OfType<PlanDiagram>().Single();
                u.Click(In<Button>(T("Plan.Fit")));
                Harness.Pump();
                plan.Zoom.ShouldNotBe(0.9);
                (diagram.Bounds.Width <= scroll.Viewport.Width + 1 && diagram.Bounds.Height <= scroll.Viewport.Height + 1).ShouldBeTrue($"{diagram.Bounds} in {scroll.Viewport}");
                h.Screenshot("mssql-plan-fit");

                // Zoomed all the way in, the diagram is larger than its space and the wheel pans it.
                while (plan.Zoom < PlanViewModel.MaxZoom)
                {
                    u.Click(In<Button>(T("Plan.ZoomIn")));
                }

                Harness.Pump();
                scroll.Extent.Height.ShouldBeGreaterThan(scroll.Viewport.Height);
                u.Wheel(scroll, new Vector(0, -1));
                scroll.Offset.Y.ShouldBeGreaterThan(0);

                // The showplan XML in an editor.
                u.Click(In<Button>(T("Plan.OpenRaw")));
                var xml = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
                xml.Text.ShouldContain("<ShowPlanXML");
                xml.Text.ShouldContain("ix_code");
                u.Click(u.TabHeader(h, document));
                h.Screenshot("mssql-plan-tab");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await Server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    public void Zoom_stays_in_range_and_find_wraps_round()
    {
        var root = new PlanNode("Sort") { TotalCost = 8 };
        root.Children.Add(new PlanNode("Scan") { Relation = "dbo.a", TotalCost = 4 });
        root.Children.Add(new PlanNode("Seek") { TotalCost = 2 });
        root.Children[1].Details["Object"] = "dbo.b";
        var plan = new PlanViewModel(new QueryPlan(root, "<x/>", "xml"));

        plan.Zoom = PlanViewModel.MaxZoom;
        plan.ZoomIn();
        plan.Zoom.ShouldBe(PlanViewModel.MaxZoom);
        plan.Zoom = PlanViewModel.MinZoom;
        plan.ZoomOut();
        plan.Zoom.ShouldBe(PlanViewModel.MinZoom);
        plan.Fit(0, 100, 100, 100);
        plan.Fit(100, 0, 100, 100);
        plan.Fit(100, 100, 0, 100);
        plan.Fit(100, 100, 100, 0);
        plan.Zoom.ShouldBe(PlanViewModel.MinZoom);
        plan.Fit(500, 100, 100, 100);
        plan.Zoom.ShouldBe(1);
        plan.Fit(10000, 10000, 100, 100);
        plan.Zoom.ShouldBe(PlanViewModel.MaxZoom);

        plan.Find = "  ";
        plan.FindNext();
        plan.SelectedRow.ShouldBe(plan.Roots[0]);
        plan.Find = "dbo.";
        plan.FindNext();
        plan.SelectedRow!.Node.Operation.ShouldBe("Scan"); // by its table
        plan.FindNext();
        plan.SelectedRow!.Node.Operation.ShouldBe("Seek"); // by a property's value
        plan.Find = "object";
        plan.FindNext();
        plan.SelectedRow!.Node.Operation.ShouldBe("Seek"); // round again, by a property's name
        plan.Find = "sort";
        plan.FindNext();
        plan.SelectedRow.ShouldBe(plan.Roots[0]);
    }
}
