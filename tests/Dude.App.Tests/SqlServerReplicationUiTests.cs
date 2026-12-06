using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Snapshot replication on one server as a user sets it up: the server made its own distributor, a database published,
/// a push subscription to another database, the snapshot taken and the subscription brought up to date, the agents read
/// in the replication monitor and the publication's history, and everything taken away again.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerReplicationUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    private const string Publication = "dude_pub";

    private static int Column(MsAdminViewModel admin, string name) => admin.Results.Columns.ToList().IndexOf(name);

    private static void SignIn(User u)
    {
        u.Fill(T("Ms.F.AgentLogin"), "sa");
        u.Fill(T("DataSource.Password"), SqlServerTestServer.SaPassword);
    }

    [AvaloniaFact]
    [Feature("ADMN-0135", "ADMN-0136")]
    public async Task A_database_is_published_subscribed_synchronized_and_monitored()
    {
        var published = await Server.NewDatabaseAsync("repl");
        var subscriber = await Server.NewDatabaseAsync("replsub");
        await Server.ExecuteAsync("CREATE TABLE dbo.items (id int PRIMARY KEY, name nvarchar(40) NOT NULL); INSERT dbo.items VALUES (1, N'one'), (2, N'two'), (3, N'three'); CREATE TABLE dbo.loose (v int);", published);
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);

                // The server distributes for itself.
                await u.Category(admin, "distribution");
                admin.Objects.ShouldBeEmpty();
                await u.NewObject(admin);
                u.Find<TextBox>(T("Ms.F.DistributionDatabase")).Text.ShouldBe("distribution");
                u.Fill(T("Ms.F.DistributorPassword"), "Dist-Pass-2026");
                SignIn(u);
                admin.Task!.Script.ShouldContain("EXEC sp_adddistpublisher @publisher = @server, @distribution_db = N'distribution', @security_mode = 0, @login = N'sa'");
                h.Screenshot("mssql-replication-distribution");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Name.ShouldBe("distribution");

                // A snapshot publication of the table with a primary key (the other one is not offered).
                await u.Category(admin, "publications");
                await u.Database(admin, published);
                admin.Objects.ShouldBeEmpty();
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), Publication);
                u.Pick(T("Ms.F.PublicationType"), "SNAPSHOT");
                u.TryFind<CheckBox>("dbo.loose").ShouldBeNull();
                await u.Tick("dbo.items");
                SignIn(u);
                admin.Task!.Script.ShouldContain("EXEC sp_addarticle @publication = N'dude_pub', @article = N'items', @source_owner = N'dbo', @source_object = N'items'");
                await u.RunForm(admin);
                var publication = admin.Objects.ShouldHaveSingleItem();
                publication.Name.ShouldBe(Publication);
                publication["type"].ShouldBe("SNAPSHOT");
                publication["articles"].ShouldBe("items");

                // A push subscription into the other database, run when started.
                await u.Category(admin, "subscriptions");
                await u.NewObject(admin);
                u.Pick(T("Ms.F.Publication"), Publication);
                u.Pick(T("Ms.F.SubscriptionDatabase"), subscriber);
                u.Pick(T("Ms.F.Schedule"), "ONCE");
                SignIn(u);
                h.Screenshot("mssql-replication-subscription");
                await u.RunForm(admin);
                var subscription = admin.Objects.ShouldHaveSingleItem();
                subscription["subscriber_db"].ShouldBe(subscriber);

                // The snapshot taken, then the subscription brought up to date.
                await u.Category(admin, "publications");
                u.Select(admin, Publication);
                await u.Do(admin, "Ms.A.StartSnapshot");
                await BackupUserExtensions.UntilAsync(async () => (int)(await Server.ScalarAsync("SELECT COUNT(*) FROM distribution.dbo.MSsnapshot_history WHERE runstatus = 2"))! > 0, "the snapshot", 240);
                await u.Category(admin, "subscriptions");
                u.Select(admin, admin.Objects[0].Name);
                await u.Do(admin, "Ms.A.Synchronize");
                await BackupUserExtensions.UntilAsync(async () => (int)(await Server.ScalarAsync("SELECT COUNT(*) FROM sys.tables WHERE name = 'items'", subscriber))! > 0
                    && (int)(await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.items", subscriber))! == 3, "the rows at the subscriber", 240);

                // The replication monitor: the snapshot agent succeeded, the distribution agent is there.
                await u.Category(admin, "distribution");
                u.Select(admin, "distribution");
                await u.Act(admin, "Ms.A.ReplicationMonitor");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                var snapshot = admin.Results.Rows.Single(r => r[0] == "SNAPSHOT");
                snapshot[Column(admin, "publication")].ShouldBe(Publication);
                snapshot[Column(admin, "status")].ShouldBe("SUCCEEDED");
                admin.Results.Rows.Single(r => r[0] == "DISTRIBUTION")[Column(admin, "subscriber_db")].ShouldBe(subscriber);
                h.Screenshot("mssql-replication-monitor");
                u.Click(u.Find<Button>(T("Common.Close")));

                await u.Category(admin, "publications");
                u.Select(admin, Publication);
                await u.Act(admin, "Agent.History");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                admin.Results.Rows.ShouldContain(r => r[0] == "SNAPSHOT" && r[1] == "SUCCEEDED");
                u.Click(u.Find<Button>(T("Common.Close")));

                // Everything taken away: the subscription, the publication, the distributor.
                await u.Category(admin, "subscriptions");
                u.Select(admin, admin.Objects[0].Name);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                await u.Category(admin, "publications");
                u.Select(admin, Publication);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                (await Server.ScalarAsync($"SELECT is_published FROM sys.databases WHERE name = '{published}'")).ShouldBe(false);
                await u.Category(admin, "distribution");
                u.Select(admin, "distribution");
                await u.Do(admin, "Ms.A.DisableDistribution");
                admin.Objects.ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                BEGIN TRY EXEC sp_removedbreplication @dbname = N'{published}'; END TRY BEGIN CATCH END CATCH;
                BEGIN TRY IF EXISTS (SELECT 1 FROM sys.databases WHERE is_distributor = 1) EXEC sp_dropdistributor @no_checks = 1, @ignore_distributor = 1; END TRY BEGIN CATCH END CATCH;
                """);
            await Server.DropDatabaseAsync(subscriber);
            await Server.DropDatabaseAsync(published);
        }
    }
}
