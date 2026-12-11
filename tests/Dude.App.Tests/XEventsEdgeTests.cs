using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.Tests;

/// <summary>Extended events tabs with nothing selected or nobody listening, and their views with another document.</summary>
public class XEventsEdgeTests
{
    [AvaloniaFact]
    public async Task Nothing_selected_or_nobody_listening_does_nothing()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var sessions = new XEventSessionsViewModel(h.Services, source);
        await sessions.StartSessionCommand.ExecuteAsync(null);
        await sessions.WatchCommand.ExecuteAsync(null);
        sessions.Status.ShouldBeNull();

        // A ring buffer session watched with no tab host; a script with no console to open it in.
        sessions.SelectedSession = new XeSessionRow("s", false, false, 0, "ring_buffer");
        await sessions.WatchCommand.ExecuteAsync(null);
        sessions.ScriptSession();
        await Until(() => !sessions.IsBusy, "the script");

        // A viewer of files stops no session.
        var viewer = new XEventViewerViewModel(h.Services, source, null, "/x/*.xel", trace: false);
        await viewer.StopSessionCommand.ExecuteAsync(null);
        viewer.Status.ShouldBeNull();

        // Replaying with nobody to ask runs nothing; asked, master is offered when the data source names no database.
        await viewer.ReplayCommand.ExecuteAsync(null);
        string? offered = null;
        viewer.AskText = (_, text) =>
        {
            offered = text;
            return Task.FromResult<string?>(null);
        };
        await viewer.ReplayCommand.ExecuteAsync(null);
        offered.ShouldBe("master");
        viewer.Status.ShouldBeNull();

        ViewAttach.Cycle(h, () => new XEventSessionsView(), "not a document");
        ViewAttach.Cycle(h, () => new XEventViewerView(), "not a document");
    }

    [AvaloniaFact]
    [Feature("DBUG-0034")]
    public async Task A_counter_the_server_does_not_report_shows_no_rate()
    {
        // The server reports one of the counters only (one a server without the others would leave).
        var driver = new ScriptedSqlServerDriver()
            .Answer("dm_os_performance_counters", ["counter", "value", "type"], ["Batch Requests/sec", 10L, 272696576L]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var viewer = new XEventViewerViewModel(h.Services, driver.Source(h), "live", null, trace: false);
        await viewer.RefreshAsync();
        await viewer.RefreshAsync();
        viewer.StatusIsError.ShouldBeFalse(viewer.Status);
        var sample = viewer.CountersTable.Rows.ShouldHaveSingleItem();
        sample[1].ShouldNotBeEmpty();
        sample.Skip(2).ShouldAllBe(v => v.Length == 0);
    }

    private static Task Until(Func<bool> done, string what) => ExplorerUserExtensions.Until(done, what);
}
