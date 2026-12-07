using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>Backups at their edges: an engine without a built-in dump (and while a run is going, no other starts), saved tasks, flags.</summary>
public class BackupEdgeTests
{
    [AvaloniaFact]
    [Feature("BKUP-0016")]
    public async Task A_built_in_backup_of_an_engine_without_one_fails_and_a_second_run_does_not_start()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var backup = new BackupDocumentViewModel(h.Services, source)
        {
            FilePath = Path.Combine(h.Root, "plain.sql"),
        };
        backup.Method = backup.Methods.Single(m => m.Value == BackupMethod.BuiltIn);

        // While a run is going, another does not start.
        backup.IsRunning = true;
        await backup.Run();
        backup.Status.ShouldBeEmpty();
        backup.IsRunning = false;

        await backup.Run();
        (backup.Status, backup.StatusIsError).ShouldBe((Dude.App.Localization.Loc.Instance.Format("Backup.Failed", T("Backup.NoBuiltIn")), true));
    }

    [AvaloniaFact]
    [Feature("BKUP-0016")]
    public async Task A_task_is_saved_only_under_a_name_and_an_engine_without_tools_shows_no_flags()
    {
        var driver = new ScriptedDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = h.Services.DataSources.Save(new DataSource { Name = "Plain", DriverId = "scripted", Host = "localhost", PasswordSource = PasswordSource.None });
        var backup = new BackupDocumentViewModel(h.Services, source);

        // No tools: every option without a flag (asked twice: the second time from what the first built).
        backup.Flags.Values.ShouldAllBe(f => f.Length == 0);
        backup.Flags.Values.ShouldAllBe(f => f.Length == 0);

        // Nobody to ask, no answer, a blank one: nothing saved; then a name.
        await backup.SaveTask();
        var answers = new Queue<string?>([null, "  ", "nightly"]);
        backup.AskText = (_, _) => Task.FromResult(answers.Dequeue());
        await backup.SaveTask();
        await backup.SaveTask();
        backup.SavedTasks.ShouldBeEmpty();
        await backup.SaveTask();
        backup.SavedTasks.ShouldHaveSingleItem().Name.ShouldBe("nightly");

        // With a task picked, its name is offered.
        backup.SelectedTask = backup.SavedTasks[0];
        string? offered = null;
        backup.AskText = (_, suggested) =>
        {
            offered = suggested;
            return Task.FromResult<string?>(null);
        };
        await backup.SaveTask();
        offered.ShouldBe("nightly");
    }
}
