using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The new database form of an Azure SQL Database server: the service tier picked offers its own compute sizes and
/// storage, a database can join an elastic pool, and the backup storage redundancy is chosen. The test server is boxed
/// SQL Server, so the tab is told it talks to Azure SQL Database and the script is checked, not run.
/// </summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class SqlServerAzureDatabaseUiTests(SqlServerTestServer server) : SqlServerToolUiTests(server)
{
    [AvaloniaFact]
    [Feature("ADMN-0004")]
    public async Task An_azure_database_is_created_with_a_tier_size_storage_and_pool()
    {
        var (h, u, _) = Open();
        using (h)
        {
            var admin = await u.OpenMsAdminOn(h);
            admin.EngineEdition = 5;
            await u.Category(admin, "databases");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), "sales");

            // vCore by default: General Purpose, 2 vCores, 32 GB; no data or log files.
            admin.Task!.Script.ShouldBe("CREATE DATABASE [sales] (EDITION = N'GeneralPurpose', SERVICE_OBJECTIVE = N'GP_Gen5_2', MAXSIZE = 32 GB);");
            u.Find<ComboBox>(T("Ms.F.ComputeSize")).Items.Cast<string>().ShouldContain("GP_S_Gen5_1");
            admin.Task.Fields.Single(f => f.Key == "data_path").IsShown.ShouldBeFalse();

            // A DTU tier: its sizes and storage replace the vCore ones.
            u.Pick(T("Ms.F.ServiceTier"), "Standard");
            u.Find<ComboBox>(T("Ms.F.ComputeSize")).Items.Cast<string>().ShouldBe(["S0", "S1", "S2", "S3", "S4", "S6", "S7", "S9", "S12"]);
            u.Pick(T("Ms.F.ComputeSize"), "S3");
            u.Pick(T("Ms.F.MaxSizeGb"), "250");
            u.Pick(T("Ms.F.BackupRedundancy"), "ZONE");
            h.Screenshot("mssql-azure-create-database");
            admin.Task.Script.ShouldBe("CREATE DATABASE [sales] (EDITION = N'Standard', SERVICE_OBJECTIVE = N'S3', MAXSIZE = 250 GB) WITH BACKUP_STORAGE_REDUNDANCY = N'ZONE';");

            // Hyperscale grows on its own: no size to pick.
            u.Pick(T("Ms.F.ServiceTier"), "Hyperscale");
            admin.Task.Fields.Single(f => f.Key == "max_gb").IsShown.ShouldBeFalse();
            admin.Task.Script.ShouldBe("CREATE DATABASE [sales] (EDITION = N'Hyperscale', SERVICE_OBJECTIVE = N'HS_Gen5_2') WITH BACKUP_STORAGE_REDUNDANCY = N'ZONE';");

            // In an elastic pool the database takes its compute from the pool.
            u.Pick(T("Ms.F.ServiceTier"), "GeneralPurpose");
            u.Pick(T("Ms.F.BackupRedundancy"), string.Empty);
            u.Check(T("Ms.F.InElasticPool"));
            admin.Task.Fields.Single(f => f.Key == "objective").IsShown.ShouldBeFalse();
            u.Fill(T("Ms.F.ElasticPool"), "pool1");
            admin.Task.Script.ShouldBe("CREATE DATABASE [sales] (EDITION = N'GeneralPurpose', SERVICE_OBJECTIVE = ELASTIC_POOL(name = [pool1]), MAXSIZE = 32 GB);");
            u.Click(u.Find<Button>(T("Common.Cancel")));
            admin.Task.ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
    }
}
