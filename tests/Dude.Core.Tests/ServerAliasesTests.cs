using Dude.Core.Connections;
using Dude.Core.Settings;
using Dude.Sdk.Connections;

namespace Dude.Core.Tests;

/// <summary>Server aliases read from lines and applied to data sources; the list of recent connections.</summary>
public sealed class ServerAliasesTests
{
    [Fact]
    [Feature("CONN-0012")]
    public void Aliases_are_read_written_and_point_data_sources_at_their_server()
    {
        var (aliases, problems) = ServerAliases.Parse("prod = db1\\SQLEXPRESS,1433\n sqlserver: test=db2 \n\nnoequals\n = nohost-name\nname =\nbad = h,port\nhigh = h,70000\n:empty = h");
        aliases.Select(a => (a.Name, a.Host, a.Port, a.DriverId)).ShouldBe([("prod", "db1\\SQLEXPRESS", (int?)1433, (string?)null), ("test", "db2", null, "sqlserver"), ("empty", "h", null, null)]);
        problems.ShouldBe(["noequals", "= nohost-name", "name =", "bad = h,port", "high = h,70000"]);
        ServerAliases.Format(aliases).ShouldBe("prod = db1\\SQLEXPRESS,1433\nsqlserver:test = db2\nempty = h");

        var source = new DataSource { Name = "s", DriverId = "sqlserver", Host = "PROD", Port = 5000 };
        ServerAliases.Apply(source, aliases).ShouldBe(source with { Host = "db1\\SQLEXPRESS", Port = 1433 });
        ServerAliases.Apply(source with { Host = "test" }, aliases).ShouldBe(source with { Host = "db2", Port = 5000 }, "no port keeps the data source's");
        ServerAliases.Apply(source with { Host = "test", DriverId = "postgresql" }, aliases).Host.ShouldBe("test", "an alias for SQL Server only");
        ServerAliases.Apply(source with { Host = "other" }, aliases).Host.ShouldBe("other");
        ServerAliases.Apply(source with { Transport = Transport.Socket }, aliases).Host.ShouldBe("PROD", "a socket is no server name");
        Should.Throw<ArgumentNullException>(() => ServerAliases.Parse(null!));
        Should.Throw<ArgumentNullException>(() => ServerAliases.Format(null!));
        Should.Throw<ArgumentNullException>(() => ServerAliases.Apply(null!, aliases));
        Should.Throw<ArgumentNullException>(() => ServerAliases.Apply(source, null!));
    }

    [Fact]
    [Feature("CONN-0279")]
    public void Recent_connections_keep_the_latest_sixty_once_each()
    {
        var recent = new List<RecentConnection>();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var ids = Enumerable.Range(0, 62).Select(_ => Guid.NewGuid()).ToList();
        for (var i = 0; i < ids.Count; i++)
        {
            RecentConnections.Touch(recent, ids[i], start.AddMinutes(i));
        }

        recent.Count.ShouldBe(RecentConnections.Limit);
        recent[0].DataSourceId.ShouldBe(ids[61]);
        RecentConnections.Touch(recent, ids[10], start.AddDays(1));
        recent.Count.ShouldBe(RecentConnections.Limit);
        recent[0].DataSourceId.ShouldBe(ids[10]);
        recent.Count(r => r.DataSourceId == ids[10]).ShouldBe(1);

        var zed = new DataSource { Id = ids[10], Name = "zed" };
        var alpha = new DataSource { Id = ids[61], Name = "Alpha" };
        RecentConnections.Of(recent, [zed, alpha], RecentSort.Date).Select(r => r.Source.Name).ShouldBe(["zed", "Alpha"]);
        RecentConnections.Of(recent, [zed, alpha], RecentSort.Name).Select(r => r.Source.Name).ShouldBe(["Alpha", "zed"]);
        Should.Throw<ArgumentNullException>(() => RecentConnections.Touch(null!, ids[0], start));
        Should.Throw<ArgumentNullException>(() => RecentConnections.Of(null!, [], RecentSort.Date));
        Should.Throw<ArgumentNullException>(() => RecentConnections.Of(recent, null!, RecentSort.Date));
    }
}
