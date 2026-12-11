using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The insights dashboard as a user works with it on a real server: the built-in server and database tabs (sessions,
/// Query Store's slowest queries, space per table) with their details panels, the toolbar's new query, backup and
/// restore, and the dashboards edited as JSON settings with custom widgets, hex colours and a query that fails.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerInsightsUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Custom = """
        [
          {
            "name": "Custom",
            "widgets": [
              { "name": "Orders", "type": "count", "query": "SELECT COUNT(*) FROM dbo.big;", "database": true, "colors": ["#ABCDEF"] },
              { "name": "Regions", "type": "bar", "query": "SELECT N'north' AS region, 3 AS n, N'#00FF00' AS color UNION ALL SELECT N'south', 6, N'none'", "colors": ["#123"] },
              { "name": "Broken", "type": "table", "query": "SELECT * FROM dbo.nothing_here" }
            ]
          }
        ]
        """;

    private static async Task Ran(InsightsViewModel tool, string tab, int widgets) =>
        await Done(tool, Format("Insights.Ran", tab, widgets));

    private static Color ColorOf(IBrush? brush) => ((ISolidColorBrush)brush!).Color;

    /// <summary>The big number a count widget shows.</summary>
    private static TextBlock CountOf(User u, string widget) => u.Find<Border>(widget).GetVisualDescendants().OfType<TextBlock>().Single(t => t.FontSize == 40);

    [AvaloniaFact]
    [Feature("MONI-0009", "MONI-0010", "MONI-0011", "MONI-0012", "MONI-0013", "MONI-0014", "MONI-0015")]
    public async Task Dashboards_show_widgets_details_actions_and_follow_their_json_settings()
    {
        var db = await Server.NewDatabaseAsync("ins", """
            CREATE TABLE dbo.big (id int IDENTITY PRIMARY KEY, pad char(500) NOT NULL DEFAULT 'x', k int NOT NULL INDEX ix_k);
            INSERT dbo.big (k) SELECT TOP (3000) ABS(CHECKSUM(NEWID())) % 100 FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            CREATE TABLE dbo.small (id int PRIMARY KEY);
            INSERT dbo.small VALUES (1);
            ALTER DATABASE CURRENT SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);
            """);
        await Server.ExecuteAsync("SELECT COUNT(*) FROM dbo.big b1 JOIN dbo.big b2 ON b1.k = b2.k WHERE b1.id < 500; EXEC sys.sp_query_store_flush_db;", db);
        try
        {
            var (h, u, _) = Open(db);
            using (h)
            {
                var tool = await OpenTool<InsightsViewModel>(h, u, "Insights.Menu");
                tool.Title.ShouldStartWith(Format("Insights.Title", "Ms"));
                File.Exists(tool.SettingsFile).ShouldBeFalse();
                tool.Tabs.Select(t => t.Name).ShouldBe([T("Insights.BuiltIn.server"), T("Insights.BuiltIn.database")]);
                tool.Status.ShouldBe(Format("Insights.Ran", T("Insights.BuiltIn.server"), 1));

                // The server tab: the user sessions counted, in the widget's hex colour, and listed in the details panel.
                var sessions = tool.Widgets.ShouldHaveSingleItem();
                int.Parse(sessions.Count, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
                var count = CountOf(u, T("Insights.BuiltIn.sessions"));
                count.Text.ShouldBe(sessions.Count);
                ColorOf(count.Foreground).ShouldBe(Color.Parse("#2E7D32"));
                u.Click(u.Find<Button>(Format("Insights.DetailsOf", T("Insights.BuiltIn.sessions"))));
                await Until(() => tool.HasDetails && !tool.IsBusy, "the details panel");
                tool.Details.Columns.ShouldContain("login_name");
                tool.Details.Rows.ShouldContain(r => r[tool.Details.Columns.ToList().IndexOf("login_name")] == "sa");
                h.Screenshot("mssql-insights-server");
                u.Click(u.Find<Button>(T("Common.Close")));
                tool.HasDetails.ShouldBeFalse();

                // The database tab: the slowest queries from Query Store, and the space per table as bars.
                ClickItem(u, T("Insights.Tabs"), T("Insights.BuiltIn.database"));
                await Ran(tool, T("Insights.BuiltIn.database"), 2);
                tool.Database.ShouldBe(db);
                var slow = tool.Widgets[0];
                slow.IsTable.ShouldBeTrue();
                slow.HasError.ShouldBeFalse(slow.Error);
                slow.Table.Rows.ShouldContain(r => r[slow.Table.Columns.ToList().IndexOf("query")].Contains("b2", StringComparison.Ordinal));
                var space = tool.Widgets[1];
                space.IsBar.ShouldBeTrue();
                space.Bars.Select(b => b.Label).Take(2).ShouldBe(["dbo.big", "dbo.small"]);
                space.Bars[0].Width.ShouldBe(InsightBarView.Longest);
                space.Bars[1].Width.ShouldBeLessThan(InsightBarView.Longest);
                ColorOf(space.Bars[0].Brush).ShouldBe(Color.Parse("#E8743B"));
                ColorOf(space.Bars[1].Brush).ShouldBe(Color.Parse("#3B82F6"));
                h.Screenshot("mssql-insights-database");
                // Another database picked: the database tab runs again there, and again when refreshed.
                u.Pick(T("Agent.Database"), "master");
                await Ran(tool, T("Insights.BuiltIn.database"), 2);
                tool.Widgets[1].Bars.ShouldNotContain(b => b.Label == "dbo.big");
                u.Pick(T("Agent.Database"), db);
                await Ran(tool, T("Insights.BuiltIn.database"), 2);
                u.Click(u.Find<Button>(T("Monitor.Refresh")));
                await Ran(tool, T("Insights.BuiltIn.database"), 2);
                u.Click(u.Find<Button>(Format("Insights.DetailsOf", T("Insights.BuiltIn.table-space"))));
                await Until(() => tool.HasDetails && !tool.IsBusy, "the details panel");
                tool.Details.Rows.ShouldContain(r => r[tool.Details.Columns.ToList().IndexOf("index")] == "ix_k");
                u.Click(u.Find<Button>(T("Common.Close")));

                // The toolbar: a new query in the database, its backup and its restore.
                u.Click(u.Find<Button>(T("Insights.NewQuery")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>().Text.ShouldBe($"USE [{db}];\n");
                u.Click(u.TabHeader(h, tool));
                u.Click(u.Find<Button>(T("Explorer.BackUp")));
                var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsBackupViewModel>();
                await Until(() => backup.Databases.Count > 0 && !backup.IsBusy, "the backup tab");
                backup.Database.ShouldBe(db);
                u.Click(u.TabHeader(h, tool));
                u.Click(u.Find<Button>(T("Explorer.Restore")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
                u.Click(u.TabHeader(h, tool));

                // The settings as JSON: left without a change, then a colour that is not hex is refused, then custom widgets
                // replace the built-in ones.
                u.Click(u.Find<Button>(T("Insights.EditSettings")));
                u.Click(u.Find<Button>(T("Common.Cancel")));
                tool.IsEditingSettings.ShouldBeFalse();
                u.Click(u.Find<Button>(T("Insights.EditSettings")));
                tool.SettingsJson.ShouldContain("sys.query_store_runtime_stats");
                u.Fill(T("Insights.SettingsJson"), Custom.Replace("#ABCDEF", "teal", StringComparison.Ordinal));
                u.Click(u.Find<Button>(T("Insights.ApplySettings")));
                await Until(() => !tool.IsBusy && tool.StatusIsError, "the settings to be refused");
                tool.Status.ShouldStartWith(Format("Insights.BadSettings", string.Empty));
                tool.Status.ShouldContain("\"teal\"");
                File.Exists(tool.SettingsFile).ShouldBeFalse();
                u.Fill(T("Insights.SettingsJson"), Custom);
                u.Click(u.Find<Button>(T("Insights.ApplySettings")));
                await Ran(tool, "Custom", 3);
                tool.IsEditingSettings.ShouldBeFalse();
                File.ReadAllText(tool.SettingsFile).ShouldContain("\"name\": \"Regions\"");
                tool.Tabs.Select(t => t.Name).ShouldBe(["Custom"]);
                tool.Widgets[0].Count.ShouldBe("3000");
                ColorOf(CountOf(u, "Orders").Foreground).ShouldBe(Color.Parse("#ABCDEF"));
                var regions = tool.Widgets[1];
                regions.Bars.Select(b => (b.Label, b.Value)).ShouldBe([("north", "3"), ("south", "6")]);
                ColorOf(regions.Bars[0].Brush).ShouldBe(Color.Parse("#00FF00")); // the hex in the row
                ColorOf(regions.Bars[1].Brush).ShouldBe(Color.Parse("#112233")); // the widget's colour
                regions.HasDetails.ShouldBeFalse();
                tool.Widgets[2].HasError.ShouldBeTrue();
                tool.Widgets[2].Error!.ShouldContain("nothing_here");
                h.Screenshot("mssql-insights-custom");

                // Back to the built-in dashboards.
                u.Click(u.Find<Button>(T("Insights.EditSettings")));
                u.Click(u.Find<Button>(T("Insights.ResetSettings")));
                u.Click(u.Find<Button>(T("Insights.ApplySettings")));
                await Ran(tool, T("Insights.BuiltIn.server"), 1);
                tool.Tabs.Count.ShouldBe(2);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
