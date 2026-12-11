using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Sdk.Connections;

namespace Dude.App.Tests;

/// <summary>The policy health a data source shows: a failure on the server itself is named after the data source, one on an object after the object.</summary>
public sealed class SqlServerPolicyEdgeTests
{
    [AvaloniaFact]
    [Feature("EXPL-0016")]
    public async Task Failures_on_the_server_and_on_a_database_are_named_in_the_health_text()
    {
        var driver = new ScriptedSqlServerDriver().Answer("syspolicy_system_health_state", ["policy", "target", "path"],
            ["Server rule", "Server", "SQLSERVER:\\SQL\\x"],
            ["Database rule", "Server/Database[@Name='shop']", "SQLSERVER:\\SQL\\x\\Databases\\shop"],
            ["Scheduled rule", "Server/Database[@ID=7]", "SQLSERVER:\\SQL\\x\\DEFAULT\\Databases\\sales"]); // the server's own policy job names by id
        using var h = new Harness(s => s.Drivers.Register(driver));
        var node = new DataSourceNode(h.ViewModel.Factory.Explorer, driver.Source(h));
        await using (var session = await driver.OpenAsync(new ConnectionSettings { DriverId = "sqlserver" }, TestContext.Current.CancellationToken))
        {
            await node.ReadPolicyHealthAsync(session);
        }

        node.PolicyHealth.Count.ShouldBe(3);
        var text = node.HealthText(_ => true);
        text.ShouldContain("\nServer rule: Scripted");
        text.ShouldContain("\nDatabase rule: shop");
        text.ShouldContain("\nScheduled rule: sales");
    }
}
