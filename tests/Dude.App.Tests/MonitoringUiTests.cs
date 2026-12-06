using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using Npgsql;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Server monitors end to end: other connections run and lock things on the test server, and the user watches,
/// cancels and ends them from the sessions tab, reads the locks, and follows the dashboard.
/// </summary>
[Collection(PostgresUiCollection.Name)]
public class MonitoringUiTests(PostgresUi pg)
{
    /// <summary>Another client of the server, outside DUDE.</summary>
    private async Task<NpgsqlConnection> ClientAsync()
    {
        var connection = new NpgsqlConnection(ExplorerUiTests.Connection(pg));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private static Task<int> Run(NpgsqlConnection connection, string sql) =>
        Task.Run(async () =>
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteNonQueryAsync();
        });

    private static string Pid(NpgsqlConnection connection) => connection.ProcessID.ToString(CultureInfo.InvariantCulture);

    /// <summary>Clicks "Refresh now" until the condition holds.</summary>
    private static async Task RefreshUntil(User u, MonitorDocument monitor, Func<bool> done, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            if (DateTime.UtcNow > end)
            {
                throw new TimeoutException("Timed out waiting for " + what);
            }

            var count = monitor.Refreshes;
            u.Click(u.Find<Button>(T("Monitor.Refresh")));
            await Until(() => monitor.Refreshes > count || monitor.StatusIsError, "a refresh");
        }
    }

    private static async Task<SessionsDocumentViewModel> OpenSessions(Harness h, User u)
    {
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.Sessions"));
        var sessions = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SessionsDocumentViewModel>();
        await Until(() => sessions.Refreshes > 0 || sessions.StatusIsError, "the sessions");
        sessions.StatusIsError.ShouldBeFalse(sessions.Status);
        return sessions;
    }

    [AvaloniaFact]
    [Feature("MONI-0025", "MONI-0008", "MONI-0028", "MONI-0037", "MONI-0039")]
    public async Task Sessions_tab_cancels_a_running_query_and_terminates_a_session_after_asking()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        var sessions = await OpenSessions(h, u);
        sessions.Sessions.ShouldContain(s => s.Session.IsCurrent, "DUDE's own monitoring session is listed");

        await using var sleeper = await ClientAsync();
        var pid = Pid(sleeper);
        var sleeping = Run(sleeper, "SELECT pg_sleep(120)");
        await RefreshUntil(u, sessions, () => sessions.Sessions.Any(s => s.Id == pid && s.State == "active"), "the sleeping query");
        h.Screenshot("monitor-sessions");

        // Cancel query: No keeps it running, Yes cancels it.
        u.Click(u.Find<TextBlock>(pid));
        sessions.SelectedSession!.Id.ShouldBe(pid);
        sessions.SelectedSession.Query.ShouldContain("pg_sleep");
        u.Click(u.Find<Button>(T("Monitor.CancelQuery")));
        h.ViewModel.Confirm.Message.ShouldContain(pid);
        u.Click(u.Find<Button>("ConfirmNo"));
        sleeping.IsCompleted.ShouldBeFalse();
        u.Click(u.Find<Button>(T("Monitor.CancelQuery")));
        u.Click(u.Find<Button>("ConfirmYes"));
        (await Should.ThrowAsync<PostgresException>(sleeping)).SqlState.ShouldBe(PostgresErrorCodes.QueryCanceled);
        await Until(() => sessions.Status == string.Format(CultureInfo.InvariantCulture, T("Monitor.Signalled"), pid), "the cancel message");

        // Terminate ends the whole session.
        sleeping = Run(sleeper, "SELECT pg_sleep(120)");
        await RefreshUntil(u, sessions, () => sessions.Sessions.Any(s => s.Id == pid && s.State == "active"), "the second sleeping query");
        u.Click(u.Find<TextBlock>(pid));
        u.Click(u.Find<Button>(T("Monitor.Terminate")));
        u.Press(PhysicalKey.Escape);
        sleeping.IsCompleted.ShouldBeFalse();
        u.Click(u.Find<Button>(T("Monitor.Terminate")));
        u.Click(u.Find<Button>("ConfirmYes"));
        await Should.ThrowAsync<Exception>(sleeping);
        await RefreshUntil(u, sessions, () => sessions.Sessions.All(s => s.Id != pid), "the ended session to go");

        // Auto refresh at the chosen interval, until switched off.
        u.Pick(T("Monitor.Interval"), "1 s");
        u.Check(T("Monitor.AutoRefresh"));
        var count = sessions.Refreshes;
        await Until(() => sessions.Refreshes >= count + 2, "two automatic refreshes", 20);
        u.Check(T("Monitor.AutoRefresh"), false);
        sessions.AutoRefresh.ShouldBeFalse();

        // The tab comes back with the session (interval included), and closing it gives its connection back.
        h.ViewModel.Windows!.SaveSession();
        var restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<SessionsDocumentViewModel>().ShouldHaveSingleItem().Interval.Seconds.ShouldBe(1);
        restored.Close();
        var open = h.Services.Connections.Open.Count;
        h.ViewModel.Factory.CloseDockable(sessions);
        await Until(() => h.Services.Connections.Open.Count == open - 1, "the monitor connection to close");
    }

    [AvaloniaFact]
    [Feature("MONI-0026", "MONI-0025")]
    public async Task Locks_tab_and_blocking_chains_show_who_waits_for_whom()
    {
        var schema = $"locks_{Guid.NewGuid():N}"[..14];
        await ExplorerUiTests.Sql(pg, $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.vault (id int);");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            pg.Add(h);
            await using var holder = await ClientAsync();
            await using var waiter = await ClientAsync();
            await Run(holder, $"BEGIN; LOCK TABLE {schema}.vault IN ACCESS EXCLUSIVE MODE;");
            var waiting = Run(waiter, $"SELECT count(*) FROM {schema}.vault");
            var (holderPid, waiterPid) = (Pid(holder), Pid(waiter));

            var sessions = await OpenSessions(h, u);
            await RefreshUntil(u, sessions, () => sessions.Sessions.Any(s => s.Id == waiterPid && s.IsBlocked), "the blocked session");
            var rows = sessions.Sessions.ToList();
            var blocked = rows.Single(s => s.Id == waiterPid);
            blocked.Chain.ShouldBe($"{waiterPid} → {holderPid}");
            blocked.Level.ShouldBe(1);
            rows.IndexOf(blocked).ShouldBe(rows.FindIndex(s => s.Id == holderPid) + 1, "a waiting session shows under the one it waits for");
            rows.Single(s => s.Id == holderPid).IsBlocking.ShouldBeTrue();

            u.Click(u.Find<TabItem>(T("Monitor.LocksTab")));
            var waits = sessions.Locks.Where(l => l.SessionId == waiterPid && l.Relation == $"{schema}.vault").ToList();
            waits.ShouldNotBeEmpty();
            waits.ShouldAllBe(l => l.Granted == T("Common.No"));
            sessions.Locks.ShouldContain(l => l.SessionId == holderPid && l.Mode == "AccessExclusiveLock" && l.Granted == T("Common.Yes"));
            u.Click(u.Find<TextBlock>("AccessExclusiveLock"));
            h.Screenshot("monitor-locks");

            // Ending the blocker lets the waiting query finish.
            u.Click(u.Find<TabItem>(T("Monitor.SessionsTab")));
            u.Click(u.Find<TextBlock>(holderPid));
            u.Click(u.Find<Button>(T("Monitor.Terminate")));
            u.Click(u.Find<Button>("ConfirmYes"));
            (await waiting).ShouldBe(-1);
        }
        finally
        {
            await ExplorerUiTests.Sql(pg, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    [AvaloniaFact]
    [Feature("MONI-0024", "MONI-0060", "MONI-0028", "MONI-0029", "MONI-0030")]
    public async Task Dashboard_shows_the_servers_numbers_with_charts_and_refreshes_itself()
    {
        using var h = new Harness();
        var u = new User(h);
        pg.Add(h);
        u.ChooseFromSubmenu(u.TreeRow("Shop"), T("Explorer.AdminMenu"), T("Explorer.Dashboard"));
        var dashboard = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ServerDashboardViewModel>();
        await Until(() => dashboard.Refreshes > 0 || dashboard.StatusIsError, "the dashboard");
        dashboard.StatusIsError.ShouldBeFalse(dashboard.Status);
        dashboard.Title.ShouldBe(string.Format(CultureInfo.InvariantCulture, T("Monitor.DashboardTitle"), "Shop"));

        string Tile(string key) => dashboard.Tiles.Single(t => t.Title == T(key)).Value;
        Tile("Monitor.Connections").ShouldMatch(@"^\d+ / 100$");
        Tile("Monitor.CacheHit").ShouldEndWith(" %");
        Tile("Monitor.Deadlocks").ShouldBe("0");
        Tile("Monitor.DatabaseSize").ShouldEndWith("MB");
        Tile("Monitor.LongestTransaction").ShouldEndWith(" s");
        Tile("Monitor.Uptime").ShouldNotBe("–");
        u.Find<TextBlock>(T("Monitor.Uptime")).ShouldNotBeNull();
        dashboard.Metrics.ShouldContain(m => m.Name == "Commits");

        // Refreshing adds a point to each chart; auto refresh keeps adding.
        u.Click(u.Find<Button>(T("Monitor.Refresh")));
        await Until(() => dashboard.Refreshes == 2, "the refresh");
        dashboard.Tiles[0].History.Count.ShouldBe(2);
        u.Pick(T("Monitor.Interval"), "1 s");
        u.Check(T("Monitor.AutoRefresh"));
        await Until(() => dashboard.Refreshes >= 4, "automatic refreshes", 20);
        u.Check(T("Monitor.AutoRefresh"), false);
        h.Screenshot("monitor-dashboard");
        u.Click(u.Find<TextBlock>("Connections to this database"));

        // It reopens with the session; with auto refresh on, it starts refreshing by itself.
        h.ViewModel.Windows!.SaveSession();
        var restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<ServerDashboardViewModel>().ShouldHaveSingleItem().Interval.Seconds.ShouldBe(1);
        restored.Close();
        u.Check(T("Monitor.AutoRefresh"));
        h.ViewModel.Windows.SaveSession();
        restored = h.ViewModel.Windows.Open(h.Services.Session.Load().Windows.Single(), show: true);
        var started = ((MainWindowViewModel)restored.DataContext!).Factory.OpenDocuments.OfType<ServerDashboardViewModel>().Single();
        started.AutoRefresh.ShouldBeTrue();
        await Until(() => started.Refreshes >= 2, "the restored dashboard to refresh by itself", 20);
        await started.CloseConnectionAsync();
        restored.Close();
        u.Check(T("Monitor.AutoRefresh"), false);
    }

    [AvaloniaFact]
    public void Monitors_asked_for_from_an_explorer_nobody_listens_to_open_nothing()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.Selected = new DataSourceNode(explorer, new Dude.Core.Connections.DataSource { Name = "Quiet" });
        explorer.OpenSessions();
        explorer.OpenDashboard();
        h.ViewModel.Factory.OpenDocuments.OfType<MonitorDocument>().ShouldBeEmpty();
    }
}
