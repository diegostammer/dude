using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>Console commands that need a data source: offered from the explorer's selection or the active tab, and not without one.</summary>
public class QueryCommandsEdgeTests
{
    [AvaloniaFact]
    [Feature("CODE-0153")]
    public void Server_help_and_the_last_script_need_a_data_source()
    {
        using var h = new Harness();
        var help = h.Services.Commands.Find(ConsoleCommandIds.ServerHelp)!;
        var recent = h.Services.Commands.Find(ConsoleCommandIds.OpenRecentScript)!;
        var explorer = h.ViewModel.Factory.Explorer;

        // Nothing selected in the explorer, a tab of something else.
        explorer.Selected = null;
        h.ViewModel.OpenSettings();
        help.CanExecute().ShouldBeFalse();
        recent.CanExecute().ShouldBeFalse();

        // A console's data source: PostgreSQL has no server help; its last script is offered once there is one.
        var source = h.Services.DataSources.Save(new DataSource { Name = "Pg", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        h.ViewModel.OpenConsole(source);
        help.CanExecute().ShouldBeFalse();
        recent.CanExecute().ShouldBeFalse();
        h.Services.RecentScripts.Remember(source.Id, "SELECT 1");
        recent.CanExecute().ShouldBeTrue();

        // The explorer's selection comes first: a MySQL data source has server help.
        var mysql = h.Services.DataSources.Save(new DataSource { Name = "My", DriverId = "mysql", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        explorer.Selected = new DataSourceNode(explorer, mysql);
        help.CanExecute().ShouldBeTrue();
        recent.CanExecute().ShouldBeFalse();
        explorer.Selected = null;
    }
}
