using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Dude.App.Controls;
using Dude.App.ViewModels;
using Dude.Tools.Grid;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server result drawn as a chart, as a user sets it up: the type suggested from the data, the other types,
/// series from columns or rows, the label and value columns, axis labels and the legend; then the chart copied and saved
/// as a picture and kept as an insight.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerResultChartUiTests(SqlServerUi ms)
{
    private const string Sales = """
        SELECT region, sales, cost FROM (VALUES (N'North', 120.5, 80), (N'South', 98.0, 60), (N'East', 143.25, 90), (N'West', 60.0, 70)) AS s (region, sales, cost)
        """;

    private static async Task Run(User u, Harness h, QueryConsoleViewModel console, string sql)
    {
        var before = console.Log.Count;
        u.Write(h, console, sql);
        u.Click(h.In<Button>(console, T("Console.Run")));
        await Until(() => !console.IsRunning && console.Log.Count > before, "the statement to run");
    }

    [AvaloniaFact]
    [Feature("GRID-0008", "GRID-0009", "GRID-0010", "GRID-0014")]
    public async Task A_result_becomes_a_chart_that_is_copied_saved_and_kept_as_an_insight()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var copied = new List<byte[]>();
        h.ViewModel.ImageClipboardRequested += (_, png) => copied.Add(png);
        var console = h.ViewModel.OpenConsole(ms.Add(h, database: "master"));
        await Run(u, h, console, Sales);
        var result = console.Results.ShouldHaveSingleItem();

        // The chart: two numeric columns over four regions suggest bars, labelled by region.
        u.Click(h.In<ToggleButton>(console, T("Console.Chart")));
        var chart = result.Chart.ShouldNotBeNull();
        var drawn = h.ViewOf(console).GetVisualDescendants().OfType<ResultChart>().Single();
        chart.Kind.ShouldBe(ChartKind.Bar);
        chart.Label!.Name.ShouldBe("region");
        drawn.Data!.Categories.ShouldBe(["North", "South", "East", "West"]);
        drawn.Data.Series.Select(s => s.Name).ShouldBe(["sales", "cost"]);

        // Axis labels and the legend.
        u.TypeInto(T("Chart.XAxis"), "Region");
        u.TypeInto(T("Chart.YAxis"), "Amount");
        u.Pick(T("Chart.Legend"), T("Enum.ChartLegend.Right"));
        (drawn.XAxisLabel, drawn.YAxisLabel, drawn.Legend).ShouldBe(("Region", "Amount", ChartLegend.Right));
        h.Screenshot("mssql-result-chart");

        // Every type draws.
        foreach (var kind in Enum.GetValues<ChartKind>())
        {
            u.Pick(T("Chart.Type"), T("Enum.ChartKind." + kind));
            drawn.Kind.ShouldBe(kind);
            Harness.Pump();
        }

        // Series from rows: each region is a series over the two columns.
        u.Pick(T("Chart.Type"), T("Enum.ChartKind.Bar"));
        u.Pick(T("Chart.Direction"), T("Enum.ChartDirection.Horizontal"));
        drawn.Data.Categories.ShouldBe(["sales", "cost"]);
        drawn.Data.Series.Select(s => s.Name).ShouldBe(["North", "South", "East", "West"]);
        u.Pick(T("Chart.Direction"), T("Enum.ChartDirection.Vertical"));

        // One value column of a few parts: the suggestion is a pie; no label numbers the rows; none to draw says so.
        u.Check("cost", false);
        u.Button(T("Chart.Suggest"));
        chart.Kind.ShouldBe(ChartKind.Pie);
        u.Pick(T("Chart.LabelColumn"), T("Chart.RowNumber"));
        drawn.Data.Categories.ShouldBe(["1", "2", "3", "4"]);
        u.Check("sales", false);
        chart.Status.ShouldBe(T("Chart.NothingToDraw"));
        drawn.Data.Series.ShouldBeEmpty();
        Harness.Pump();
        u.Check("sales");
        u.Pick(T("Chart.LabelColumn"), "region");
        u.Pick(T("Chart.Legend"), T("Enum.ChartLegend.Bottom"));
        Harness.Pump();
        u.Pick(T("Chart.Legend"), T("Enum.ChartLegend.None"));
        u.Pick(T("Chart.Type"), T("Enum.ChartKind.Doughnut"));
        Harness.Pump();

        // The picture: copied and saved as PNG.
        u.Button(T("Chart.CopyImage"));
        await Until(() => copied.Count == 1, "the copied picture");
        copied[0].Take(4).ShouldBe(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' });
        chart.Status.ShouldBe(T("Chart.Copied"));
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "chart")).FullName;
        var png = Path.Combine(folder, "sales.png");
        dialogs.SaveAs.Enqueue(png);
        u.Button(T("Chart.SaveImage"));
        await Until(() => File.Exists(png) && new FileInfo(png).Length > 0, "the saved picture");
        chart.Status.ShouldBe(string.Format(T("Chart.Saved"), png));
        dialogs.SaveAs.Enqueue(null);
        u.Button(T("Chart.SaveImage"));
        chart.Status.ShouldBe(string.Format(T("Chart.Saved"), png));

        // The insight: query and settings for a dashboard widget.
        var insight = Path.Combine(folder, "sales.insight.json");
        dialogs.SaveAs.Enqueue(insight);
        u.Button(T("Chart.CreateInsight"));
        await Until(() => File.Exists(insight), "the insight");
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(insight, TestContext.Current.CancellationToken));
        json.RootElement.GetProperty("query").GetString().ShouldBe(Sales);
        json.RootElement.GetProperty("chart").GetProperty("type").GetString().ShouldBe("doughnut");
        json.RootElement.GetProperty("chart").GetProperty("labelColumn").GetString().ShouldBe("region");
        chart.Status.ShouldBe(string.Format(T("Chart.InsightSaved"), insight));
        dialogs.SaveAs.Enqueue(null);
        u.Button(T("Chart.CreateInsight"));

        // Back to the grid, and to the same chart.
        u.Click(h.In<ToggleButton>(console, T("Console.Chart")));
        result.ShowChart.ShouldBeFalse();
        u.Click(h.In<ToggleButton>(console, T("Console.Chart")));
        console.ChartOf(result).ShouldBeSameAs(chart);
        await h.Services.Connections.DisconnectAllAsync();
    }
}
