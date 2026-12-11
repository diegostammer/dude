using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>An Azure SQL database's create statement: tier, compute size, storage, elastic pool and backup redundancy.</summary>
public sealed class AzureSqlDatabaseTests
{
    [Fact]
    public void Every_tier_offers_its_compute_sizes_and_storage()
    {
        AzureSqlDatabase.Editions.ShouldBe(["GeneralPurpose", "BusinessCritical", "Hyperscale", "Basic", "Standard", "Premium"]);
        AzureSqlDatabase.Objectives("GeneralPurpose").ShouldContain("GP_Gen5_2");
        AzureSqlDatabase.Objectives("GeneralPurpose").ShouldContain("GP_S_Gen5_1");
        AzureSqlDatabase.Objectives("BusinessCritical")[0].ShouldBe("BC_Gen5_2");
        AzureSqlDatabase.Objectives("Hyperscale").ShouldContain("HS_S_Gen5_2");
        AzureSqlDatabase.Objectives("Basic").ShouldBe(["Basic"]);
        AzureSqlDatabase.Objectives("Standard")[0].ShouldBe("S0");
        AzureSqlDatabase.Objectives("Premium")[^1].ShouldBe("P15");
        AzureSqlDatabase.Objectives("DataWarehouse").ShouldBeEmpty();
        AzureSqlDatabase.MaxSizes("GeneralPurpose")[0].ShouldBe(32);
        AzureSqlDatabase.MaxSizes("BusinessCritical")[^1].ShouldBe(4096);
        AzureSqlDatabase.MaxSizes("Basic").ShouldBe([1, 2]);
        AzureSqlDatabase.MaxSizes("Standard")[^1].ShouldBe(1024);
        AzureSqlDatabase.MaxSizes("Premium")[^1].ShouldBe(4096);
        AzureSqlDatabase.MaxSizes("Hyperscale").ShouldBeEmpty();
        AzureSqlDatabase.Redundancies.ShouldBe(["", "LOCAL", "ZONE", "GEO", "GEOZONE"]);
        AzureSqlDatabase.PoolsQuery.ShouldContain("sys.database_service_objectives");
    }

    [Fact]
    public void The_create_statement_follows_the_plan()
    {
        AzureSqlDatabase.Create(new AzureDatabasePlan { Name = "s]ales", Edition = "Standard", Objective = "S3", MaxSizeGb = 250, BackupRedundancy = "ZONE", Collation = "Latin1_General_CI_AS" })
            .ShouldBe("CREATE DATABASE [s]]ales] COLLATE Latin1_General_CI_AS (EDITION = N'Standard', SERVICE_OBJECTIVE = N'S3', MAXSIZE = 250 GB) WITH BACKUP_STORAGE_REDUNDANCY = N'ZONE';");
        AzureSqlDatabase.Create(new AzureDatabasePlan { Name = "h", Edition = "Hyperscale", Objective = "HS_Gen5_4", MaxSizeGb = 32 })
            .ShouldBe("CREATE DATABASE [h] (EDITION = N'Hyperscale', SERVICE_OBJECTIVE = N'HS_Gen5_4');");
        AzureSqlDatabase.Create(new AzureDatabasePlan { Name = "p", Edition = "GeneralPurpose", Objective = "GP_Gen5_2", ElasticPool = "pool]1" })
            .ShouldBe("CREATE DATABASE [p] (EDITION = N'GeneralPurpose', SERVICE_OBJECTIVE = ELASTIC_POOL(name = [pool]]1]));");
        Should.Throw<ArgumentNullException>(() => AzureSqlDatabase.Create(null!));
    }
}
