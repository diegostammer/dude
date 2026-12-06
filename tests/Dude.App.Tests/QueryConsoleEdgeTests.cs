using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the query console that its end-to-end tests do not reach: runs of every kind refused by the administrator
/// or with nothing to run, a connection that starts at an isolation level and whose startup script fails, and a
/// session that refuses a new isolation level or schema.
/// </summary>
public sealed class QueryConsoleEdgeTests
{
    [AvaloniaFact]
    public async Task Runs_of_every_kind_are_refused_by_policy_or_skipped_with_nothing_to_run()
    {
        using var h = AdminSecurityUiTests.WithPolicy("""{ "restrictions": ["scriptExecution"] }""");
        var source = h.Services.DataSources.Save(new DataSource { Name = "Kept", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1 });
        var console = h.ViewModel.OpenConsole(source, "select 1;\nselect 2;");
        var blocked = Loc.Instance.Format("Policy.Blocked", T("Policy.Restriction.ScriptExecution"));

        await console.ExecuteAsync(console.Text);
        await console.RunParallelAsync();
        await console.RunWithClientAsync();
        (console.SelectionStart, console.SelectionLength) = (0, 9); // the selection alone is refused too
        await console.RunParallelAsync();
        await console.RunWithClientAsync();
        console.Output.Count(o => o == blocked).ShouldBe(5);
        h.Services.Connections.Open.ShouldBeEmpty();

        // Nothing to run: nothing said.
        (console.SelectionStart, console.SelectionLength) = (0, 0);
        console.Text = "   ";
        var said = console.Output.Count;
        await console.RunParallelAsync();
        await console.RunWithClientAsync();
        console.Output.Count.ShouldBe(said);
    }

    [AvaloniaFact]
    public async Task A_session_starts_at_its_isolation_level_and_says_what_it_refuses()
    {
        var driver = new ScriptedSqlServerDriver().Refuse("-- startup", "The startup script failed.");
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource
        {
            Name = "Scripted",
            DriverId = "sqlserver",
            Host = "127.0.0.1",
            Port = 1433,
            Database = "master",
            User = "sa",
            PasswordSource = PasswordSource.None,
            StartupScript = "-- startup",
        });
        var console = h.ViewModel.OpenConsole(source, "select 1;");
        console.Isolation = IsolationLevel.Serializable; // not connected yet: taken when it connects
        await console.ExecuteAsync(console.Text);
        await Until(() => !console.IsRunning, "the run");
        console.Output.ShouldContain("The startup script failed.");
        console.Output.ShouldNotContain(o => o.Contains("cannot change", StringComparison.Ordinal));

        // While it runs, another run of any kind waits for nothing: it does not start.
        var runs = console.Log.Count;
        var running = console.ExecuteAsync(console.Text);
        console.IsRunning.ShouldBeTrue();
        await console.ExecuteAsync(console.Text);
        await console.RunParallelAsync();
        await console.RunWithClientAsync();
        await running;
        await Until(() => !console.IsRunning, "the run");
        console.Log.Count.ShouldBe(runs + 1);

        // Connected: a level or schema the session refuses is said in the output.
        driver.RefuseSettings = true;
        console.Isolation = IsolationLevel.ReadCommitted;
        await Until(() => console.Output.Contains("The isolation level cannot change."), "the refused level");
        console.CurrentSchema = "sales";
        await Until(() => console.Output.Contains("The schema cannot change."), "the refused schema");
        await h.Services.Connections.DisconnectAllAsync();
    }
}
