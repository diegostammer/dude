using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// What a dialog would run sent to a new Agent job instead: a form of the administration tab and a backup become jobs
/// in the Agent tab, ready to be saved and run.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerScriptToJobUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("AUTO-0075")]
    public async Task A_form_and_a_backup_are_scripted_to_agent_jobs()
    {
        var db = await Server.NewDatabaseAsync("tojob");
        var job = $"DUDE shrink {db}";
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "databases");
                u.Select(admin, db);
                await u.Act(admin, "Ms.A.Shrink");
                var script = admin.Task!.Script;
                script.ShouldContain("DBCC SHRINKDATABASE");
                u.Click(u.Find<Button>(T("Ms.ScriptToJob")));

                // The Agent tab opens with a new job of one step running the form's statements.
                var agent = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<SqlAgentViewModel>();
                await Until(() => !agent.IsBusy && agent.Job is not null, "the Agent tab");
                agent.SelectedJob.ShouldBeNull();
                agent.Job!.Name.ShouldBe(admin.Task.Title);
                var step = agent.Job.Steps.ShouldHaveSingleItem();
                step.Command.ShouldBe(script);
                step.Database.ShouldNotBeNullOrEmpty();
                h.Screenshot("mssql-script-to-job");
                u.Fill(T("Agent.JobName"), job);
                u.Click(u.Find<Button>(T("Agent.SaveJob")));
                await Until(() => !agent.IsBusy && agent.Jobs.Any(j => j.Name == job), "the saved job");
                agent.StatusIsError.ShouldBeFalse(agent.Status);
                (await Server.ScalarAsync($"SELECT s.command FROM msdb.dbo.sysjobs j JOIN msdb.dbo.sysjobsteps s ON s.job_id = j.job_id WHERE j.name = N'{job}'")).ShouldBe(script);

                // A backup of the database becomes a job too, in the same Agent tab.
                u.Click(u.TabHeader(h, admin));
                u.Select(admin, db);
                await u.Act(admin, "Explorer.BackUp");
                var backup = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsBackupViewModel>();
                await Until(() => backup.Databases.Count > 0 && !backup.IsBusy, "the backup tab");
                u.Click(u.Find<Button>(T("Ms.ScriptToJob")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(agent);
                agent.Job!.Name.ShouldBe(backup.Title);
                agent.Job.Steps.ShouldHaveSingleItem().Command.ShouldBe(backup.Script);
                agent.Job.Steps[0].Command.ShouldContain($"BACKUP DATABASE [{db}]");
                agent.Job.Steps[0].Database.ShouldBe("master");

                // And a restore.
                u.Click(u.TabHeader(h, admin));
                u.Select(admin, db);
                await u.Act(admin, "Explorer.Restore");
                var restore = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<MsRestoreViewModel>();
                await Until(() => !restore.IsBusy, "the restore tab");
                u.Click(u.Find<Button>(T("Ms.ScriptToJob")));
                h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(agent);
                agent.Job!.Name.ShouldBe(restore.Title);
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = N'{job}') EXEC msdb.dbo.sp_delete_job @job_name = N'{job}';");
            await Server.DropDatabaseAsync(db);
        }
    }
}
