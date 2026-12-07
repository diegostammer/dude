using Avalonia.Headless.XUnit;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>A Central Management Server's groups and registrations read into data sources, and the T-SQL that registers one.</summary>
public sealed class SqlServerCentralServersUnitTests
{
    [Fact]
    [Feature("EXPL-0016")]
    public void Registrations_become_data_sources_in_their_groups_signing_in_as_the_central_server()
    {
        var groups = CentralServers.Groups([[1, "DatabaseEngineServerGroup", null], [5, "Team", 1], [6, "Reporting", 5], [9, "Orphan", 42]]);
        groups.Select(g => (g.Id, g.Path)).ShouldBe([(1, string.Empty), (9, string.Empty), (5, "Team"), (6, "Team/Reporting")]);

        var central = new DataSource { Name = "Central", DriverId = "sqlserver", User = "sa", PasswordSource = PasswordSource.Prompt };
        var found = CentralServers.Servers(central, groups, [[6, "Sales", "tcp:db1\\SQLEXPRESS,1433", "orders"], [1, "Top", "db2", string.Empty], [77, "Lost", "db3", null]], "pw");
        found.Select(f => (f.Source.Name, f.Source.Folder, f.Source.Host, f.Source.Port, f.Source.Comment, f.Origin, f.Password)).ShouldBe(
        [
            ("Sales", "Central/Team/Reporting", "db1\\SQLEXPRESS", (int?)1433, (string?)"orders", "Central/Team/Reporting", (string?)"pw"),
            ("Top", "Central", "db2", null, null, "Central", "pw"),
            ("Lost", "Central", "db3", null, null, "Central", "pw"),
        ]);
        found[0].Source.User.ShouldBe("sa");
        found[0].Source.PasswordSource.ShouldBe(PasswordSource.Prompt);
        CentralServers.Address("host,port").ShouldBe(("host,port", (int?)null));
        CentralServers.Address(",1433").ShouldBe((",1433", (int?)null));

        CentralServers.RegisterSql(6, new DataSource { Name = "O'Neil", Host = "db1", Port = 1433 }).ShouldContain("@name = N'O''Neil', @server_group_id = 6,\n  @server_name = N'db1,1433', @description = N''");
        CentralServers.RegisterSql(6, new DataSource { Name = "x", Host = "db1", Comment = "c" }).ShouldContain("@server_name = N'db1', @description = N'c'");
        Should.Throw<ArgumentNullException>(() => CentralServers.Groups(null!));
        Should.Throw<ArgumentNullException>(() => CentralServers.Servers(null!, groups, [], null));
        Should.Throw<ArgumentNullException>(() => CentralServers.Servers(central, null!, [], null));
        Should.Throw<ArgumentNullException>(() => CentralServers.Servers(central, groups, null!, null));
        Should.Throw<ArgumentNullException>(() => CentralServers.Address(null!));
        Should.Throw<ArgumentNullException>(() => CentralServers.RegisterSql(1, null!));
    }

    [AvaloniaFact]
    [Feature("EXPL-0011")]
    public async Task A_console_without_a_view_still_says_when_there_is_no_definition()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, new DataSource { Name = "x", DriverId = "sqlserver" }, () => null)
        {
            FindDefinition = (_, _, _, _) => Task.FromResult<string?>(null),
            Text = "orders",
            Caret = 6,
        };
        await console.GoToDefinitionAsync(peek: true);
        console.Output.ShouldBe([Localization.Loc.Instance["Console.NoDefinition"]]);
        console.PeekText.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("EXPL-0016")]
    public async Task Central_servers_are_listed_with_its_saved_password_or_without_and_shown_only_to_a_listener()
    {
        var driver = new ScriptedSqlServerDriver();
        using var h = new Harness(s => s.Drivers.Register(driver));
        var explorer = new ExplorerToolViewModel(h.Services); // not in a window: nobody listens yet
        var plain = driver.Source(h);
        var saved = h.Services.DataSources.Save(plain with { Id = Guid.NewGuid(), Name = "Saved", PasswordSource = PasswordSource.Saved });
        h.Services.Secrets.Set(saved.SecretKey, "pw");

        // Nobody listening, then a listener: what the central server holds (nothing here) is shown.
        explorer.Selected = new DataSourceNode(explorer, plain);
        await explorer.ShowCentralServers();
        var found = new List<string>();
        explorer.FoundRequested += (_, e) => found.Add(e.Item1);
        explorer.Selected = new DataSourceNode(explorer, saved);
        await explorer.ShowCentralServers();
        found.ShouldBe([Dude.App.Localization.Loc.Instance.Format("Cms.Where", "Saved")]);
    }
}
