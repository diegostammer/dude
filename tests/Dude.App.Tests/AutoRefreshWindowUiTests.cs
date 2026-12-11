using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Tabs that read their server on a timer stop when their window closes (also on exit): a table and its detail grid,
/// another table, and a server dashboard. The server counts the table reads (each takes a number from a sequence).
/// </summary>
[Collection(PostgresUiCollection.Name)]
public sealed class AutoRefreshWindowUiTests(PostgresUi pg) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => GridUserExtensions.DropTestSchemas(pg);

    [AvaloniaFact]
    [Feature("GRID-0213", "MONI-0028")]
    public async Task Tables_details_and_dashboards_stop_refreshing_when_their_window_closes()
    {
        using var h = new Harness();
        var source = pg.Add(h);
        await h.RunSql(source, """
            DROP SCHEMA IF EXISTS ed_window CASCADE;
            CREATE SCHEMA ed_window;
            CREATE SEQUENCE ed_window.reads;
            CREATE VIEW ed_window.ticks AS SELECT 1 AS owner_id, nextval('ed_window.reads') AS n;
            CREATE TABLE ed_window.plain (id int PRIMARY KEY);
            """);
        static async Task<long> Reads(PostgresUi pg) => Convert.ToInt64(await BackupUserExtensions.Scalar(pg, "SELECT last_value FROM ed_window.reads"), System.Globalization.CultureInfo.InvariantCulture);

        // Another window: a table with its detail grid, a table without one and a dashboard, all refreshing.
        var windows = h.ViewModel.Windows.ShouldNotBeNull();
        h.ViewModel.NewWindow(); // as File › New window does: the window is shown, its tabs build their views
        var second = windows.Windows[^1];
        var other = (MainWindowViewModel)second.DataContext!;
        var table = other.OpenTable(source, new TableRef("ed_window", "ticks"));
        other.Factory.OpenDocuments.ShouldContain(table);
        await table.Loaded(); // its view starts the first read
        table.DetailLink = new DetailLink(new TableRef("ed_window", "ticks"), ["owner_id"], ["owner_id"]);
        var detail = table.Detail.ShouldNotBeNull();
        detail.AutoRefreshSeconds = 1;
        table.AutoRefreshSeconds = 1;
        var plain = other.OpenTable(source, new TableRef("ed_window", "plain"));
        await plain.Loaded();
        plain.AutoRefreshSeconds = 1;
        var dashboard = new ServerDashboardViewModel(h.Services, source) { Interval = MonitorDocument.Intervals[0] };
        other.Factory.Show(dashboard);
        dashboard.AutoRefresh = true;
        var read = await Reads(pg);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!(await Reads(pg) > read + 2 && dashboard.Refreshes > 1))
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the tabs refreshing");
            var next = DateTime.UtcNow.AddMilliseconds(500);
            await Until(() => DateTime.UtcNow >= next, "half a second"); // the dispatcher runs the timers meanwhile
        }

        // The window closes: nothing reads the server any more.
        second.Close();
        windows.Windows.ShouldNotContain(second);
        (table.AutoRefreshSeconds, detail.AutoRefreshSeconds, plain.AutoRefreshSeconds, dashboard.AutoRefresh).ShouldBe((0, 0, 0, false));
        await Until(() => !table.IsBusy && !detail.IsBusy && !dashboard.IsBusy, "the last reads");
        (read, var refreshes) = (await Reads(pg), dashboard.Refreshes);
        var until = DateTime.UtcNow.AddSeconds(4); // four intervals, the dispatcher running
        await Until(() => DateTime.UtcNow >= until, "four seconds", 30);
        (await Reads(pg), dashboard.Refreshes).ShouldBe((read, refreshes));
    }
}
