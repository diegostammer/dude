using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>The replication statements DUDE writes: distributor, publications, push subscriptions and the monitor.</summary>
public sealed class ReplicationTests
{
    private static readonly ReplicationLogin Sa = new("sa", "pw'1");

    private static readonly ReplicationLogin Windows = new(string.Empty, string.Empty);

    [Fact]
    public void The_distributor_is_configured_and_disabled()
    {
        var statements = Replication.ConfigureDistribution("distribution", "/data", "/data/ReplData", "secret", Sa);
        statements[0].ShouldBe("DECLARE @server sysname = @@SERVERNAME;\nEXEC sp_adddistributor @distributor = @server, @password = N'secret';");
        statements[1].ShouldBe("EXEC sp_adddistributiondb @database = N'distribution', @data_folder = N'/data', @log_folder = N'/data', @security_mode = 1;");
        statements[2].ShouldBe("EXEC master.dbo.xp_create_subdir N'/data/ReplData';");
        statements[3].ShouldEndWith("@distribution_db = N'distribution', @security_mode = 0, @login = N'sa', @password = N'pw''1', @working_directory = N'/data/ReplData', @publisher_type = N'MSSQLSERVER';");
        var plain = Replication.ConfigureDistribution("d", "", "", "s", Windows);
        plain[1].ShouldBe("EXEC sp_adddistributiondb @database = N'd', @security_mode = 1;");
        plain.Count.ShouldBe(3);
        plain[2].ShouldEndWith("@distribution_db = N'd', @security_mode = 1, @publisher_type = N'MSSQLSERVER';");
        Windows.Integrated.ShouldBeTrue();
        Replication.DisableDistribution("d").ShouldBe(
        [
            "DECLARE @server sysname = @@SERVERNAME;\nEXEC sp_dropdistpublisher @publisher = @server, @no_checks = 0;",
            "EXEC sp_dropdistributiondb @database = N'd';",
            "EXEC sp_dropdistributor @no_checks = 0;",
        ]);
    }

    [Fact]
    public void Publications_have_agents_and_articles()
    {
        var snapshot = Replication.CreatePublication(new PublicationPlan("shop", "p", false, ["sales.orders", "items"], Sa));
        snapshot.Count.ShouldBe(5);
        snapshot[0].ShouldBe("EXEC sp_replicationdboption @dbname = N'shop', @optname = N'publish', @value = N'true';");
        snapshot[1].ShouldContain("@repl_freq = N'snapshot'");
        snapshot[2].ShouldBe("EXEC sp_addpublication_snapshot @publication = N'p', @publisher_security_mode = 0, @publisher_login = N'sa', @publisher_password = N'pw''1';");
        snapshot[3].ShouldBe("EXEC sp_addarticle @publication = N'p', @article = N'orders', @source_owner = N'sales', @source_object = N'orders', @type = N'logbased';");
        snapshot[4].ShouldContain("@source_owner = N'dbo', @source_object = N'items'");
        var transactional = Replication.CreatePublication(new PublicationPlan("shop", "t", true, [], Windows));
        transactional[1].ShouldEndWith("EXEC sp_addlogreader_agent @publisher_security_mode = 1;");
        transactional[2].ShouldContain("@repl_freq = N'continuous'");
        Should.Throw<ArgumentNullException>(() => Replication.CreatePublication(null!));
        Replication.StartSnapshot("p").ShouldBe("EXEC sp_startpublication_snapshot @publication = N'p';");
        var drop = Replication.DropPublication("shop", "p");
        drop[1].ShouldBe("EXEC sp_droppublication @publication = N'p';");
        drop[2].ShouldContain("@dbname = N'shop', @optname = N'publish', @value = N'false'");
    }

    [Fact]
    public void Subscriptions_run_on_their_schedule()
    {
        var once = Replication.CreateSubscription(new SubscriptionPlan("p", "", "copy", Sa, "ONCE")).ShouldHaveSingleItem();
        once.ShouldContain("@subscriber = @server, @destination_db = N'copy'");
        once.ShouldContain("@subscriber_security_mode = 0, @subscriber_login = N'sa', @subscriber_password = N'pw''1', @frequency_type = 1;");
        var daily = Replication.CreateSubscription(new SubscriptionPlan("p", "far", "copy", Windows, "DAILY")).ShouldHaveSingleItem();
        daily.ShouldContain("@subscriber = N'far'");
        daily.ShouldContain("@subscriber_security_mode = 1, @frequency_type = 4, @frequency_interval = 1");
        Replication.CreateSubscription(new SubscriptionPlan("p", "", "copy", Sa, "CONTINUOUS"))[0].ShouldContain("@frequency_type = 64;");
        Replication.CreateSubscription(new SubscriptionPlan("p", "", "copy", Sa, "??"))[0].ShouldContain("@frequency_type = 1;");
        Should.Throw<ArgumentNullException>(() => Replication.CreateSubscription(null!));
        Replication.DropSubscription("p", "s", "d").ShouldBe("EXEC sp_dropsubscription @publication = N'p', @article = N'all', @subscriber = N's', @destination_db = N'd';");
        Replication.Synchronize("shop", "p", "copy").ShouldContain("INSERT #job EXEC (N'DECLARE @distribution sysname");
    }

    [Fact]
    public void The_monitor_reads_the_distribution_database()
    {
        Replication.Monitor("dist").ShouldContain("FROM [dist].dbo.MSsnapshot_agents a");
        Replication.Monitor("dist").ShouldContain("FROM [dist].dbo.MSdistribution_agents a");
        Replication.History("dist", "p").ShouldContain("WHERE a.publication = N'p'");
        var on = Replication.OnDistributor("SELECT 'x' FROM [__distribution__].dbo.MSpublications");
        on.ShouldContain("REPLACE(N'SELECT ''x'' FROM [__distribution__].dbo.MSpublications', N'[__distribution__]', QUOTENAME(@distribution));");
        Should.Throw<ArgumentNullException>(() => Replication.OnDistributor(null!));
    }
}
