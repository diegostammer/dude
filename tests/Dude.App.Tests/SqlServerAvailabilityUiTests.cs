using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Always On on the one-node test server (HADR enabled, no cluster): the server's HADR state, a group made with the
/// wizard (database prepared, endpoint and certificate made, this replica and a second one named for later), the group's
/// dashboard, a database added and removed, the failover script for the second replica opened in a console, and the
/// group dropped.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAvailabilityUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("ADMN-0132", "ADMN-0133", "ADMN-0134")]
    public async Task A_group_is_made_watched_extended_failed_over_by_script_and_dropped()
    {
        var group = Unique("ag");
        var db = await Server.NewDatabaseAsync("agdb", "CREATE TABLE dbo.t (id int PRIMARY KEY); INSERT dbo.t VALUES (1);");
        var other = await Server.NewDatabaseAsync("agdb2");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "availability-groups");
                await u.Act(admin, "Ms.A.HadrState");
                admin.Results.Rows.ShouldHaveSingleItem()[0].ShouldBe("1");

                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), group);
                u.Pick("CLUSTER_TYPE", "NONE");
                await u.Tick(db);
                u.Check(T("Ms.F.AgPrepare"));
                u.Check(T("Ms.F.AgEndpoint"));
                u.Fill("ENDPOINT", "dude_hadr");
                u.Fill("CERTIFICATE", "dude_hadr_cert");
                if (u.TryFind<TextBox>("MASTER KEY") is { IsVisible: true })
                {
                    u.Fill("MASTER KEY", "Mk-Pass-2026!");
                }

                u.Fill("ENDPOINT_URL", "tcp://localhost:5022");
                u.Pick("AVAILABILITY_MODE", "ASYNCHRONOUS_COMMIT");
                u.Pick("FAILOVER_MODE", "MANUAL");
                u.Pick("SEEDING_MODE", "AUTOMATIC");
                u.Pick("ALLOW_CONNECTIONS", "ALL");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.AgReplicas")), "node2 tcp://node2:5022");
                u.Fill("LISTENER", "dude-listener");
                u.TypeInto(u.Find<TextBox>(T("Ms.F.ListenerIp")), "10.0.0.5 255.255.255.0");
                admin.Task!.Script.ShouldContain(" LISTENER N'dude-listener' (WITH IP ((N'10.0.0.5', N'255.255.255.0')), PORT = 1433);");
                u.Fill("LISTENER", string.Empty); // a listener needs a cluster: this group goes without one
                admin.Task!.Script.ShouldContain($"ALTER DATABASE [{db}] SET RECOVERY FULL;");
                admin.Task!.Script.ShouldContain("CREATE ENDPOINT [dude_hadr] STATE = STARTED AS TCP (LISTENER_PORT = 5022)");
                admin.Task!.Script.ShouldContain($"CREATE AVAILABILITY GROUP [{group}] WITH (CLUSTER_TYPE = NONE) FOR DATABASE [{db}] REPLICA ON N'");
                admin.Task!.Script.ShouldContain("N'node2' WITH (ENDPOINT_URL = N'tcp://node2:5022', AVAILABILITY_MODE = ASYNCHRONOUS_COMMIT, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC, SECONDARY_ROLE (ALLOW_CONNECTIONS = ALL))");
                h.Screenshot("mssql-availability-group");
                await u.RunForm(admin);
                var row = admin.Objects.ShouldHaveSingleItem();
                row.Name.ShouldBe(group);
                row["role"].ShouldBe("PRIMARY");
                row["replicas"].ShouldBe("2");
                row["cluster_type"].ShouldBe("NONE");

                // The dashboard: this replica primary, its database synchronized; the second replica not connected.
                u.Select(admin, group);
                await RefreshDashboard(u, admin, db);
                var columns = admin.Results.Columns.ToList();
                var local = admin.Results.Rows.First(r => r[columns.IndexOf("database_name")] == db);
                local[columns.IndexOf("role")].ShouldBe("PRIMARY");
                local[columns.IndexOf("estimated_data_loss_s")].ShouldBe("0");
                columns.ShouldContain("estimated_recovery_s");
                admin.Results.Rows.First(r => r[0] == "node2")[columns.IndexOf("connected")].ShouldBe("DISCONNECTED");

                // A database added, then removed.
                u.Select(admin, group);
                await u.Act(admin, "Ms.A.AddDatabase");
                await u.Tick(other);
                await u.RunForm(admin);
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM sys.availability_databases_cluster WHERE database_name = '{other}'")).ShouldBe(1);
                u.Select(admin, group);
                await u.Act(admin, "Ms.A.RemoveDatabase");
                await u.Tick(other);
                await u.RunForm(admin);
                (await Server.ScalarAsync($"SELECT COUNT(*) FROM sys.availability_databases_cluster WHERE database_name = '{other}'")).ShouldBe(0);

                // The failover to node2 is a script for the replicas, opened in a console.
                u.Select(admin, group);
                await u.Act(admin, "Ms.A.Failover");
                u.TryFind<Button>(T("Design.Run")).ShouldBeNull();
                u.Pick(T("Ms.F.FailoverTarget"), "node2");
                u.Pick(T("Properties.Kind"), "FAILOVER");
                var name = (await Server.ScalarAsync("SELECT @@SERVERNAME"))!.ToString();
                admin.Task!.Script.ShouldBe($":CONNECT {name}\nALTER AVAILABILITY GROUP [{group}] SET (ROLE = SECONDARY);\nGO\n:CONNECT node2\nALTER AVAILABILITY GROUP [{group}] FORCE_FAILOVER_ALLOW_DATA_LOSS;"
                    + $"\nGO\n:CONNECT {name}\nALTER DATABASE [{db}] SET HADR RESUME;");
                u.Pick(T("Properties.Kind"), "FORCE_FAILOVER_ALLOW_DATA_LOSS");
                admin.Task!.Script.ShouldBe($":CONNECT node2\nALTER AVAILABILITY GROUP [{group}] FORCE_FAILOVER_ALLOW_DATA_LOSS;");
                u.Click(u.Find<Button>(T("File.OpenInConsole")));
                var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
                console.Text.ShouldContain($":CONNECT node2\nALTER AVAILABILITY GROUP [{group}] FORCE_FAILOVER_ALLOW_DATA_LOSS;");
                u.Click(u.TabHeader(h, admin));
                u.Click(u.Find<Button>(T("Common.Cancel")));

                // The endpoints the server listens on.
                await u.Act(admin, "Ms.A.Endpoints");
                admin.Results.Rows.ShouldHaveSingleItem()[0].ShouldBe("dude_hadr");

                u.Select(admin, group);
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.ExecuteAsync($"""
                IF EXISTS (SELECT 1 FROM sys.availability_groups WHERE name = '{group}') DROP AVAILABILITY GROUP [{group}];
                IF EXISTS (SELECT 1 FROM sys.endpoints WHERE name = 'dude_hadr') DROP ENDPOINT dude_hadr;
                IF CERT_ID('dude_hadr_cert') IS NOT NULL DROP CERTIFICATE dude_hadr_cert;
                """);
            await Server.DropDatabaseAsync(db);
            await Server.DropDatabaseAsync(other);
        }
    }

    /// <summary>Shows the dashboard until the group's database reports (seeding a one-node group takes a moment).</summary>
    private static async Task RefreshDashboard(User u, MsAdminViewModel admin, string db)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await u.Act(admin, "Ms.A.Dashboard");
            admin.StatusIsError.ShouldBeFalse(admin.Status);
            var column = admin.Results.Columns.ToList().IndexOf("database_name");
            if (admin.Results.Rows.Any(r => r[column] == db) || DateTime.UtcNow > deadline)
            {
                return;
            }

            await Task.Delay(1000, TestContext.Current.CancellationToken);
            u.Select(admin, admin.Selected!.Name);
        }
    }
}
