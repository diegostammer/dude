using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// MariaDB's tool tabs where they differ from MySQL's: the variables browser persists no variables (SET PERSIST is
/// MySQL's) and the reports offer no error log table; adding a variable to a group with no variable picked or nobody
/// to ask for the group's name.
/// </summary>
[Collection(MySqlServerUiCollection.Name)]
public sealed class MariaDbToolsEdgeTests(MySqlServerUi my) : MySqlServerTests(my, mariaDb: true)
{
    [AvaloniaFact]
    [Feature("ADMN-0063", "ADMN-0064")]
    public async Task MariaDB_variables_cannot_be_persisted_and_groups_need_a_variable_and_a_name()
    {
        using var h = new Harness();
        var variables = new ServerVariablesViewModel(h.Services, My.Add(h));
        variables.EnsureStarted();
        await Until(() => !variables.IsBusy && variables.Variables.Count > 100, "the variables");
        variables.StatusIsError.ShouldBeFalse(variables.Status);
        variables.CanPersist.ShouldBeFalse();

        // No variable picked; then one picked with nobody to ask for the group's name: no group is made.
        await variables.AddToGroupCommand.ExecuteAsync(null);
        variables.Selected = variables.Variables[0];
        await variables.AddToGroupCommand.ExecuteAsync(null);
        h.Services.SavedTasks.Defaults(ServerVariablesViewModel.GroupsKey).ShouldBeEmpty();

        // A name left empty makes no group; a new one does, and is offered again while that group is shown.
        var offered = new List<string>();
        var answers = new Queue<string?>([string.Empty, "mine", null]);
        variables.AskName = (_, suggested) =>
        {
            offered.Add(suggested);
            return Task.FromResult(answers.Dequeue());
        };
        await variables.AddToGroupCommand.ExecuteAsync(null);
        variables.Groups.ShouldNotContain("mine");
        await variables.AddToGroupCommand.ExecuteAsync(null);
        await Until(() => variables.Groups.Contains("mine"), "the new group");
        variables.Group = "mine";
        variables.IsCustomGroup.ShouldBeTrue();
        variables.Selected = variables.Variables[0];
        await variables.AddToGroupCommand.ExecuteAsync(null);
        offered.ShouldBe([string.Empty, string.Empty, "mine"]);
    }

    [AvaloniaFact]
    [Feature("MONI-0040")]
    public async Task MariaDB_reports_offer_no_error_log_table()
    {
        using var h = new Harness();
        var reports = new MySqlReportsViewModel(h.Services, My.Add(h));
        reports.EnsureStarted();
        await Until(() => !reports.IsBusy && reports.Reports.Count > 0, "the reports");
        reports.Reports.ShouldNotContain(r => r.Title == T("Reports.ErrorLog"));
    }
}
