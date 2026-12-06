using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;

namespace Dude.App.Tests;

/// <summary>
/// Edges of the SQL Server Agent tab on a scripted server: the job filter by name, category or status, starting at a
/// step or not, a category or credential made with or without a job or proxy to take it, the history cleared for one
/// job or all, an alert scripted with or without a console to open, and a credential and a proxy dropped.
/// </summary>
public sealed class SqlAgentScriptedTests
{
    [AvaloniaFact]
    public async Task Agent_commands_follow_the_filter_the_selection_and_what_listens()
    {
        var id = Guid.NewGuid();
        var driver = new ScriptedSqlServerDriver()
            .Answer("#dude_jobs", ["id", "name", "enabled", "category", "owner", "description", "running", "step", "outcome", "date", "time", "next"],
                [id, "nightly", 1, "Backups", "sa", string.Empty, 0, 0, 1, 20260101L, 10000L, null])
            .Answer("SELECT p.name, c.name, p.enabled, p.description", ["name", "credential", "enabled", "description"], ["runner", "cred", 1, string.Empty]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var agent = new SqlAgentViewModel(h.Services, driver.Source(h));
        await agent.RefreshAsync();
        agent.Jobs.ShouldHaveSingleItem();

        // The filter: by name, category or status, or nothing found.
        foreach (var (filter, found) in new[] { ("NIGHT", 1), ("backups", 1), (Loc.Instance["Agent.Idle"], 1), ("nothing", 0), (string.Empty, 1) })
        {
            agent.JobFilter = filter;
            agent.Jobs.Count.ShouldBe(found, filter);
        }

        // Started at the chosen step, at none chosen, or from the first.
        agent.SelectedJob = agent.Jobs[0];
        agent.SelectedStep = null;
        await agent.StartJob(true);
        agent.SelectedStep = new JobStep { Name = "two" };
        await agent.StartJob(true);
        await agent.StartJob(false);
        driver.Executed.Count(s => s.Contains("sp_start_job", StringComparison.Ordinal)).ShouldBe(3);
        driver.Executed.ShouldContain(s => s.Contains("@step_name=N'two'", StringComparison.Ordinal));

        // The history of the selected job, of all jobs, and of all when none is selected.
        agent.SelectedJob = agent.Jobs[0];
        agent.AllHistory = false;
        await agent.ClearHistory();
        agent.AllHistory = true;
        await agent.ClearHistory();
        agent.AllHistory = false;
        agent.SelectedJob = null;
        await agent.ClearHistory();
        driver.Executed.Count(s => s.Contains("sp_purge_jobhistory", StringComparison.Ordinal)).ShouldBe(3);

        // A category made with no job open, then with a new job that takes it.
        var answers = new Queue<string?>(["Nightly", "Weekly", "cred2", "DOMAIN\\svc", "secret", "cred3", "DOMAIN\\svc", "secret"]);
        agent.AskText = (_, _) => Task.FromResult(answers.Dequeue());
        await agent.NewCategory();
        agent.Categories.ShouldContain("Nightly");
        agent.NewJob();
        await agent.NewCategory();
        agent.Job!.Category.ShouldBe("Weekly");

        // An alert scripted with nobody to open the console, then into one.
        agent.SelectedAlert = new AgentAlert { Name = "severe" };
        agent.ScriptAlert();
        var scripts = new List<string>();
        agent.OpenConsole = scripts.Add;
        agent.ScriptAlert();
        scripts.ShouldHaveSingleItem().ShouldContain("severe");

        // A credential made with no proxy chosen, then given to the chosen proxy; one dropped.
        agent.SelectedProxy = null;
        await agent.NewCredential();
        agent.SelectedProxy = agent.Proxies.Single(p => p.Name == "runner");
        await agent.NewCredential();
        agent.SelectedProxy!.Credential.ShouldBe("cred3");
        agent.SelectedCredential = "cred2";
        await agent.DropCredential();
        driver.Executed.ShouldContain(s => s.Contains("DROP CREDENTIAL", StringComparison.Ordinal));
        agent.SelectedProxy = agent.Proxies.Single(p => p.Name == "runner"); // one the server has
        await agent.DeleteProxy();
        driver.Executed.ShouldContain(s => s.Contains("sp_delete_proxy", StringComparison.Ordinal));
        await h.Services.Connections.DisconnectAllAsync();
    }
}
