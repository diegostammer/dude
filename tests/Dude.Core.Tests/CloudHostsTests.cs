using Dude.Core.Connections;

namespace Dude.Core.Tests;

/// <summary>Cloud and local connections told apart (for their icons), and idle limits per connection type.</summary>
public sealed class CloudHostsTests
{
    [Theory]
    [Feature("CONN-0313")]
    [InlineData("shop.database.windows.net", "Cloud")]
    [InlineData("SHOP.DATABASE.WINDOWS.NET.", "Cloud")]
    [InlineData("ws-1.datawarehouse.fabric.microsoft.com", "Cloud")]
    [InlineData("db.abc.eu-west-1.rds.amazonaws.com", "Cloud")]
    [InlineData("localhost", "Database")]
    [InlineData("sql01.corp.example", "Database")]
    [InlineData("", "Database")]
    public void A_managed_services_host_name_makes_a_cloud_connection(string host, string icon) =>
        CloudHosts.DefaultIcon(new DataSource { Host = host }).ShouldBe(icon);

    [Fact]
    [Feature("CONN-0313")]
    public void A_cloud_sign_in_makes_a_cloud_connection_wherever_it_points()
    {
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", PasswordSource = PasswordSource.AwsIam }).ShouldBeTrue();
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", PasswordSource = PasswordSource.AzureEntra }).ShouldBeTrue();
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", PasswordSource = PasswordSource.GoogleCloud }).ShouldBeTrue();
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", Properties = new(StringComparer.OrdinalIgnoreCase) { ["authentication"] = "entra-default" } }).ShouldBeTrue();
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", Properties = new(StringComparer.OrdinalIgnoreCase) { ["authentication"] = "sql" } }).ShouldBeFalse();
        CloudHosts.IsCloud(new DataSource { Host = "10.0.0.5", PasswordSource = PasswordSource.Saved }).ShouldBeFalse();
    }

    [Fact]
    [Feature("CONN-0131")]
    public void A_connection_closes_after_its_own_idle_limit_or_else_its_types()
    {
        ConnectionType[] custom = [new() { Name = "Batch", IdleDisconnectMinutes = 20 }];
        ConnectionTypes.IdleDisconnectMinutesOf(new DataSource { ConnectionType = "Batch" }, custom).ShouldBe(20);
        ConnectionTypes.IdleDisconnectMinutesOf(new DataSource { ConnectionType = "Batch", IdleDisconnectMinutes = 3 }, custom).ShouldBe(3);
        ConnectionTypes.IdleDisconnectMinutesOf(new DataSource()).ShouldBe(0, "no limit unless a type or the connection sets one");
    }
}
