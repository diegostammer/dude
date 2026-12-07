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

    [AvaloniaFact]
    public async Task A_server_without_user_databases_has_none_chosen_and_one_with_them_starts_on_the_first()
    {
        var driver = new ScriptedSqlServerDriver().Answer("sys.databases", ["name"]);
        using var h = new Harness(s => s.Drivers.Register(driver));
        var source = driver.Source(h);

        // No user database: none chosen, no version to read.
        var empty = new TSqltViewModel(h.Services, source);
        empty.EnsureStarted();
        await ConnectionUserExtensions.Until(() => !empty.IsBusy && empty.Status is not null, "the empty server");
        (empty.Database, empty.Version).ShouldBe((null, null));

        // Databases, the data source's not among them: the first; its tests, a test's code and results, one without a duration.
        driver.Instead("sys.databases", ["name"], ["a"], ["b"])
            .Answer("tSQLt.Info", ["version"], ["1.0.8083"])
            .Answer("tSQLt.TestClasses", ["Name"], ["pricing"])
            .Answer("tSQLt.Tests", ["TestClassName", "Name"], ["pricing", "test it"])
            .Answer("OBJECT_DEFINITION", ["code"], ["CREATE PROCEDURE pricing.[test it] AS SELECT 1"])
            .Answer("tSQLt.TestResult", ["Class", "TestCase", "Result", "Msg", "ms"], ["pricing", "test it", "Success", "", null], ["pricing", "test slow", "Failure", "no", 1200L]);
        var tool = new TSqltViewModel(h.Services, source, "sqlserver-tsqlt:scripted");
        tool.EnsureStarted();
        await ConnectionUserExtensions.Until(() => !tool.IsBusy && tool.Tests.Count == 1, "the tests");
        (tool.Database, tool.Version).ShouldBe(("a", "1.0.8083"));
        tool.SelectedTest = tool.Tests.Single();
        await tool.EditTestCommand.ExecuteAsync(null); // nobody to open a console
        var opened = new List<string>();
        tool.OpenConsole = opened.Add;
        await tool.EditTestCommand.ExecuteAsync(null);
        opened.ShouldHaveSingleItem().ShouldContain("CREATE OR ALTER PROCEDURE");
        await tool.RunAllCommand.ExecuteAsync(null);
        tool.Results.Rows.Select(r => r[4]).ShouldBe([(1200L).ToString("#,0", System.Globalization.CultureInfo.CurrentCulture), string.Empty], ignoreOrder: true);
    }
}
