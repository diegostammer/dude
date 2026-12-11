using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Service Broker as a user sets it up in a database: a message type and a contract, two queues and two services, a
/// message sent from one service to the other and read in the target queue, a queue switched off and on, a route, the
/// broker of the database switched off and on, and everything dropped again.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerBrokerUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    public async Task Message_types_contracts_queues_services_and_routes_carry_a_message()
    {
        var db = await Server.NewDatabaseAsync("broker");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "broker-message-types");
                await u.Database(admin, db);

                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "//dude/order");
                u.Pick("VALIDATION", "WELL_FORMED_XML");
                admin.Task!.Script.ShouldBe("CREATE MESSAGE TYPE [//dude/order] VALIDATION = WELL_FORMED_XML;");
                await u.RunForm(admin);
                admin.Objects.Select(o => o.Name).ShouldContain("//dude/order");

                await u.Category(admin, "broker-contracts");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "//dude/contract");
                await u.Tick("//dude/order");
                u.Pick("SENT BY", "INITIATOR");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldContain("//dude/order SENT BY INITIATOR");

                foreach (var queue in new[] { "sender_q", "target_q" })
                {
                    await u.Category(admin, "broker-queues");
                    await u.NewObject(admin);
                    u.Fill(T("DataSource.Name"), queue);
                    u.Check("RETENTION", queue == "target_q");
                    await u.RunForm(admin);
                }

                admin.Objects.Select(o => o.Name).ShouldBe(["dbo.sender_q", "dbo.target_q"]);
                admin.Objects[1].Detail.ShouldContain("RETENTION");

                await u.Category(admin, "broker-services");
                foreach (var (service, queue) in new[] { ("//dude/sender", "dbo.sender_q"), ("//dude/target", "dbo.target_q") })
                {
                    await u.NewObject(admin);
                    u.Fill(T("DataSource.Name"), service);
                    u.Pick("ON QUEUE", queue);
                    await u.Tick("//dude/contract");
                    await u.RunForm(admin);
                }

                admin.Objects.Select(o => o.Name).ShouldBe(["//dude/sender", "//dude/target"]);
                admin.Objects[0].Detail.ShouldContain("BROKER ON");

                // A message from the sender to the target, found in the target's queue.
                u.Select(admin, "//dude/sender");
                await u.Act(admin, "Ms.A.SendMessage");
                u.Pick("TO SERVICE", "//dude/target");
                u.Pick("ON CONTRACT", "//dude/contract");
                u.Pick("MESSAGE TYPE", "//dude/order");
                u.Fill(T("Ms.F.Body"), "<order id=\"7\"/>");
                admin.Task!.Script.ShouldContain("BEGIN DIALOG CONVERSATION @dialog FROM SERVICE [//dude/sender] TO SERVICE N'//dude/target' ON CONTRACT [//dude/contract] WITH ENCRYPTION = OFF;");
                h.Screenshot("mssql-broker-send");
                await u.RunForm(admin);

                await u.Category(admin, "broker-queues");
                u.Select(admin, "dbo.target_q");
                await BackupUserExtensions.UntilAsync(async () => (int)(await Server.ScalarAsync("SELECT COUNT(*) FROM dbo.target_q", db))! > 0, "the message to arrive");
                await u.Act(admin, "Ms.A.Messages");
                admin.StatusIsError.ShouldBeFalse(admin.Status);
                var row = admin.Results.Rows.ShouldHaveSingleItem();
                row[admin.Results.Columns.ToList().IndexOf("body")].ShouldContain("<order id=\"7\"");
                row[admin.Results.Columns.ToList().IndexOf("message_type")].ShouldBe("//dude/order");
                u.Click(u.Find<Avalonia.Controls.Button>(T("Common.Close")));
                admin.HasResults.ShouldBeFalse();

                // The queue stops and starts receiving.
                u.Select(admin, "dbo.target_q");
                await u.Do(admin, "Design.Action.disable");
                (await Server.ScalarAsync("SELECT is_receive_enabled FROM sys.service_queues WHERE name = 'target_q'", db)).ShouldBe(false);
                u.Select(admin, "dbo.target_q");
                await u.Do(admin, "Design.Action.enable");
                (await Server.ScalarAsync("SELECT is_receive_enabled FROM sys.service_queues WHERE name = 'target_q'", db)).ShouldBe(true);

                // A route to the target service.
                await u.Category(admin, "broker-routes");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "to_target");
                u.Fill("SERVICE_NAME", "//dude/target");
                u.Fill("LIFETIME", "3600");
                admin.Task!.Script.ShouldBe("CREATE ROUTE [to_target] WITH SERVICE_NAME = N'//dude/target', LIFETIME = 3600, ADDRESS = N'LOCAL';");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldContain("LOCAL");
                u.Select(admin, "to_target");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();

                // The database's broker off and on again.
                await u.Category(admin, "broker-services");
                await u.Act(admin, "Ms.A.Broker");
                u.Pick("SET", "DISABLE_BROKER");
                await u.RunForm(admin);
                (await Server.ScalarAsync($"SELECT is_broker_enabled FROM sys.databases WHERE name = '{db}'")).ShouldBe(false);
                await u.Act(admin, "Ms.A.Broker");
                u.Pick("SET", "ENABLE_BROKER");
                await u.RunForm(admin);
                (await Server.ScalarAsync($"SELECT is_broker_enabled FROM sys.databases WHERE name = '{db}'")).ShouldBe(true);

                // Everything dropped, services first.
                foreach (var service in new[] { "//dude/sender", "//dude/target" })
                {
                    u.Select(admin, service);
                    await u.Do(admin, "Design.Action.drop");
                }

                await u.Category(admin, "broker-queues");
                foreach (var queue in new[] { "dbo.sender_q", "dbo.target_q" })
                {
                    u.Select(admin, queue);
                    await u.Do(admin, "Design.Action.drop");
                }

                await u.Category(admin, "broker-contracts");
                u.Select(admin, "//dude/contract");
                await u.Do(admin, "Design.Action.drop");
                await u.Category(admin, "broker-message-types");
                u.Select(admin, "//dude/order");
                await u.Do(admin, "Design.Action.drop");
                admin.Objects.ShouldBeEmpty();

                // A queue that starts a procedure when messages come.
                await Server.ExecuteAsync("CREATE PROCEDURE dbo.on_message AS RETURN 0;", db);
                await u.Category(admin, "broker-queues");
                await u.NewObject(admin);
                u.Fill(T("DataSource.Name"), "active_q");
                u.Pick("PROCEDURE_NAME", "dbo.on_message");
                u.Fill("MAX_QUEUE_READERS", "2");
                u.Pick("EXECUTE AS", "OWNER");
                await u.RunForm(admin);
                admin.Objects.ShouldHaveSingleItem().Detail.ShouldContain("ACTIVATION [dbo].[on_message] x2");
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }
}
