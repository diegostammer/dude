using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.Tests;

/// <summary>The tSQLt tab before it is installed, with nothing selected, questions unanswered and nobody listening.</summary>
public class TSqltEdgeTests
{
    [AvaloniaFact]
    public async Task Nothing_installed_or_selected_runs_or_writes_nothing()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 1, PasswordSource = PasswordSource.None });
        var tool = new TSqltViewModel(h.Services, source);
        tool.IsInstalled.ShouldBeFalse();
        await tool.RunAllCommand.ExecuteAsync(null);
        await tool.RunClassCommand.ExecuteAsync(null);
        await tool.RunTestCommand.ExecuteAsync(null);
        await tool.EditTestCommand.ExecuteAsync(null);
        await tool.NewTestClassCommand.ExecuteAsync(null);
        await tool.UninstallCommand.ExecuteAsync(null);
        tool.Status.ShouldBeNull();

        // A new test needs a class, an answer, and a console host to open in.
        await tool.NewTestCommand.ExecuteAsync(null);
        tool.SelectedClass = "pricing";
        await tool.NewTestCommand.ExecuteAsync(null); // nobody to ask
        tool.AskText = (_, _) => Task.FromResult<string?>(string.Empty);
        await tool.NewTestCommand.ExecuteAsync(null);
        tool.AskText = (_, _) => Task.FromResult<string?>("test it");
        tool.Database = "db";
        await tool.NewTestCommand.ExecuteAsync(null);
        var opened = new List<string>();
        tool.OpenConsole = opened.Add;
        await tool.NewTestCommand.ExecuteAsync(null);
        opened.ShouldHaveSingleItem().ShouldContain("[test it]");

        ViewAttach.Cycle(h, () => new TSqltView(), "not a document");
    }
}
