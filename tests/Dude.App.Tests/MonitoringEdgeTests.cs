using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Monitoring;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>The monitoring tabs' quiet edges: nothing to reload, a refresh while one runs, no session, a signal that fails or finds nobody.</summary>
[Collection(PostgresUiCollection.Name)]
public class MonitoringEdgeTests(PostgresUi pg)
{
    private static DataSource Unreachable(Harness h) =>
        h.Services.DataSources.Save(new DataSource { Name = "Gone", Host = "127.0.0.1", Port = 1, Database = "db", PasswordSource = PasswordSource.None });

    [AvaloniaFact]
    public async Task A_definition_reloads_only_what_the_server_still_has()
    {
        using var h = new Harness();
        var ddl = new DefinitionDocumentViewModel(h.Services, Unreachable(h), "t", "CREATE TABLE t ();");
        await ddl.ReloadCommand.ExecuteAsync(null); // restored from an earlier session: nothing to read
        ddl.Status.ShouldBeNull();
        ddl.Fetch = () => Task.FromResult<string?>(null); // the object is gone
        await ddl.ReloadCommand.ExecuteAsync(null);
        ddl.Status.ShouldBeNull();
    }

    [AvaloniaFact]
    public async Task Signals_need_a_session_and_report_a_server_that_cannot_be_reached()
    {
        using var h = new Harness();
        var sessions = new SessionsDocumentViewModel(h.Services, Unreachable(h));

        // A refresh asked for while one runs is skipped.
        sessions.IsBusy = true;
        await sessions.RefreshCommand.ExecuteAsync(null);
        sessions.Refreshes.ShouldBe(0);
        sessions.IsBusy = false;

        // No session selected: nothing is asked or sent.
        var asked = 0;
        sessions.Confirm = (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        };
        await sessions.Terminate();
        asked.ShouldBe(0);

        // The server cannot be reached: the error is shown.
        sessions.SelectedSession = new SessionRow(new ServerSession("42"), 0, string.Empty, false);
        await sessions.CancelQuery();
        asked.ShouldBe(1);
        sessions.StatusIsError.ShouldBeTrue();
        sessions.Status.ShouldNotBeNullOrEmpty();
    }

    [AvaloniaFact]
    [Feature("MONI-0039")]
    public async Task Terminating_a_session_that_already_ended_says_so()
    {
        using var h = new Harness();
        var sessions = new SessionsDocumentViewModel(h.Services, pg.Add(h));
        await sessions.RefreshCommand.ExecuteAsync(null);
        sessions.SelectedSession = new SessionRow(new ServerSession("999999"), 0, string.Empty, false);
        await sessions.Terminate();
        sessions.Status.ShouldBe(Loc.Instance.Format("Monitor.NotSignalled", "999999"));
        sessions.StatusIsError.ShouldBeTrue();
        await Until(() => !sessions.IsBusy, "the refresh");
    }
}
