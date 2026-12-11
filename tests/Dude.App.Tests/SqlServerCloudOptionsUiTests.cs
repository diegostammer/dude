using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// What the administration tab offers by server: SQL Server 2025's automatic index compaction in database properties
/// (hidden before 2025), the database time zone of Azure SQL, Windows and Microsoft Entra logins on a managed instance,
/// and the boxed new-database form where the server is not Azure SQL Database. The cloud variants are told to the tab
/// (the test server is boxed SQL Server) and their scripts are checked, not run.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerCloudOptionsUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("ADMN-0131")]
    public async Task Automatic_index_compaction_and_the_time_zone_show_where_the_server_has_them()
    {
        var db = await Server.NewDatabaseAsync("opts");
        try
        {
            var (h, u, _) = Open();
            using (h)
            {
                var admin = await u.OpenMsAdminOn(h);
                await u.Category(admin, "databases");
                u.Select(admin, db);
                await u.Act(admin, "Properties.Title");
                u.TryFind<ComboBox>("TIME_ZONE").ShouldBeNull();
                if (Server.Major >= 17)
                {
                    // 2025 knows the option; boxed SQL Server does not let it be switched on yet and says so.
                    u.Find<CheckBox>("AUTOMATIC_INDEX_COMPACTION").IsChecked.ShouldBe(false);
                    u.Check("AUTOMATIC_INDEX_COMPACTION");
                    admin.Task!.Script.ShouldBe($"ALTER DATABASE [{db}] SET AUTOMATIC_INDEX_COMPACTION = ON;");
                    h.Screenshot("mssql-database-compaction");
                    await u.RunForm(admin, succeeds: false);
                    admin.Status.ShouldNotBeNull().ShouldContain("Automatic Index Compaction");
                    u.Click(u.Find<Button>(T("Common.Cancel")));
                }
                else
                {
                    u.TryFind<CheckBox>("AUTOMATIC_INDEX_COMPACTION").ShouldBeNull();
                    u.Click(u.Find<Button>(T("Common.Cancel")));
                }

                // Azure SQL: the database's time zone, from the zones the server knows.
                var zones = (await Rows("SELECT TOP (2) name FROM sys.time_zone_info ORDER BY name", "master")).Select(r => (string)r[0]!).ToList();
                admin.EngineEdition = 5;
                u.Select(admin, db);
                await u.Act(admin, "Properties.Title");
                u.Find<ComboBox>("TIME_ZONE").SelectedItem.ShouldBe("LOCAL");
                u.Find<ComboBox>("TIME_ZONE").Items.Count.ShouldBeGreaterThan(100);
                u.PickScrolling("TIME_ZONE", zones[1]);
                admin.Task!.Script.ShouldBe($"USE [{db}]; ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = N'{zones[1]}';");
                u.PickScrolling("TIME_ZONE", zones[0]);
                u.PickScrolling("TIME_ZONE", "LOCAL");
                admin.Task.Statements.ShouldBeEmpty();
                u.Click(u.Find<Button>(T("Common.Cancel")));
                await h.Services.Connections.DisconnectAllAsync();
            }
        }
        finally
        {
            await Server.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("ADMN-0130")]
    public async Task A_managed_instance_makes_windows_and_entra_logins()
    {
        var (h, u, _) = Open();
        using (h)
        {
            var admin = await u.OpenMsAdminOn(h);
            admin.EngineEdition = 8;
            await u.Category(admin, "logins");
            await u.NewObject(admin);
            u.Find<ComboBox>(T("Accounts.Plugin")).Items.Cast<string>().ShouldBe(["WITH PASSWORD", "FROM WINDOWS", "FROM EXTERNAL PROVIDER"]);

            // A Windows account logs in as its Microsoft Entra identity; its migrated users are mapped to the login.
            u.Fill(T("DataSource.Name"), @"CONTOSO\ada");
            u.Pick(T("Accounts.Plugin"), "FROM WINDOWS");
            admin.Task!.Statements.ShouldBeEmpty();
            u.Fill(T("Ms.F.EntraName"), "ada@contoso.com");
            u.Pick("DEFAULT_DATABASE", "msdb");
            await u.Tick("msdb");
            h.Screenshot("mssql-mi-windows-login");
            admin.Task.Statements.ShouldBe(
            [
                "CREATE LOGIN [ada@contoso.com] FROM EXTERNAL PROVIDER WITH DEFAULT_DATABASE = [msdb];",
                @"USE [msdb]; ALTER USER [CONTOSO\ada] WITH LOGIN = [ada@contoso.com];",
            ]);

            // A Microsoft Entra principal, with its object id.
            u.Pick(T("Accounts.Plugin"), "FROM EXTERNAL PROVIDER");
            u.Fill(T("DataSource.Name"), "Sales Team");
            u.Fill("OBJECT_ID", "6d4f1c2a-0000-4000-8000-000000000001");
            await u.Tick("msdb", false);
            admin.Task.Script.ShouldBe("CREATE LOGIN [Sales Team] FROM EXTERNAL PROVIDER WITH OBJECT_ID = '6d4f1c2a-0000-4000-8000-000000000001', DEFAULT_DATABASE = [msdb];");
            u.Fill("OBJECT_ID", string.Empty);
            admin.Task.Script.ShouldBe("CREATE LOGIN [Sales Team] FROM EXTERNAL PROVIDER WITH DEFAULT_DATABASE = [msdb];");
            u.Click(u.Find<Button>(T("Common.Cancel")));

            // A boxed server keeps every kind and the usual Windows login; the new-database form is the usual one.
            admin.EngineEdition = 3;
            await u.NewObject(admin);
            u.Find<ComboBox>(T("Accounts.Plugin")).Items.Cast<string>().ShouldContain("FROM CERTIFICATE");
            u.Fill(T("DataSource.Name"), @"CONTOSO\ada");
            u.Pick(T("Accounts.Plugin"), "FROM WINDOWS");
            u.TryFind<TextBox>(T("Ms.F.EntraName")).ShouldBeNull();
            admin.Task!.Script.ShouldBe(@"CREATE LOGIN [CONTOSO\ada] FROM WINDOWS WITH DEFAULT_DATABASE = [master];");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await u.Category(admin, "databases");
            await u.NewObject(admin);
            u.TryFind<ComboBox>(T("Ms.F.ServiceTier")).ShouldBeNull();
            u.Find<ComboBox>("RECOVERY").IsEffectivelyVisible.ShouldBeTrue();
            u.Click(u.Find<Button>(T("Common.Cancel")));
            await h.Services.Connections.DisconnectAllAsync();
        }
    }
}
