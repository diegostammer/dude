using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>
/// The data collector's statements and rows, and scripts split into batches as sqlcmd splits them (instmdw.sql has
/// GO inside comments).
/// </summary>
public sealed class DataCollectorTests
{
    [Fact]
    [Feature("MONI-0118")]
    public void Go_ends_a_batch_only_outside_comments_strings_and_quoted_names()
    {
        TSqlt.Batches("A\n/* x\nGO\n/* nested\nGO\n*/ still\nGO\n*/\nB\nGO\nC").ShouldBe(["A\n/* x\nGO\n/* nested\nGO\n*/ still\nGO\n*/\nB\n", "C"]);
        TSqlt.Batches("SELECT 'it''s\nGO\n'\nGO\nSELECT 2").ShouldBe(["SELECT 'it''s\nGO\n'\n", "SELECT 2"]);
        TSqlt.Batches("SELECT [a]]\nGO\nb], \"c\nGO\n\"\nGO\n").ShouldBe(["SELECT [a]]\nGO\nb], \"c\nGO\n\"\n"]);
        TSqlt.Batches("SELECT 1 -- it's /* not a comment start\nGO\nSELECT 2 /* one */ / 2 * 3\nGO").ShouldBe(["SELECT 1 -- it's /* not a comment start\n", "SELECT 2 /* one */ / 2 * 3\n"]);
        TSqlt.Batches("-- only a comment").ShouldBe(["-- only a comment"]);
        TSqlt.Batches("GO\n\nGO").ShouldBeEmpty();
    }

    [Fact]
    [Feature("MONI-0118")]
    public void The_collectors_settings_and_sets_are_read()
    {
        var config = CollectorConfig.From([["CollectorEnabled", 1], ["MDWInstance", "srv"], ["MDWDatabase", "MDW"], ["CacheDirectory", null], ["CacheWindow", 3]]);
        config.ShouldBe(new CollectorConfig(true, "srv", "MDW", null, 3));
        config.HasWarehouse.ShouldBeTrue();
        var none = CollectorConfig.From([["CollectorEnabled", 0], ["MDWInstance", ""], ["CacheWindow", "x"]]);
        none.ShouldBe(new CollectorConfig(false, null, null, null, 1));
        none.HasWarehouse.ShouldBeFalse();
        (config with { WarehouseDatabase = null }).HasWarehouse.ShouldBeFalse();
        var set = DataCollector.Set([2, "Server Activity", true, 0, 14, true, null]);
        set.ShouldBe(new CollectionSet(2, "Server Activity", true, 0, 14, true, string.Empty));
        set.IsCached.ShouldBeTrue();
        (set with { Mode = 1 }).IsCached.ShouldBeFalse();
        DataCollector.Set([5, null, false, 1, 1, false, "d"]).Name.ShouldBeEmpty();
    }

    [Fact]
    [Feature("MONI-0118")]
    public void The_warehouse_is_made_and_chosen_and_the_sets_driven_through_msdb()
    {
        DataCollector.CreateDatabase("M]DW").ShouldBe("IF DB_ID(N'M]DW') IS NULL CREATE DATABASE [M]]DW];");
        DataCollector.Install("MDW", "A $(TARGETPROCESS)\nGO\nB '$(ESCAPE_SQUOTE(SRVR))'").ShouldBe(["USE [MDW]", "A sqlservr\n", "B '$(ESCAPE_SQUOTE(SRVR))'", "USE master"]);
        DataCollector.Configure("srv", "MDW", "/cache", 2).ShouldBe([
            "EXEC msdb.dbo.sp_syscollector_set_warehouse_instance_name @instance_name = N'srv';",
            "EXEC msdb.dbo.sp_syscollector_set_warehouse_database_name @database_name = N'MDW';",
            "EXEC msdb.dbo.sp_syscollector_set_cache_directory @cache_directory = N'/cache';",
            "EXEC msdb.dbo.sp_syscollector_set_cache_window @cache_window = 2;",
        ]);
        DataCollector.Configure("srv", "MDW", string.Empty, 1)[2].ShouldBe("EXEC msdb.dbo.sp_syscollector_set_cache_directory @cache_directory = NULL;");
        DataCollector.Configure("srv", "MDW", null, 1)[2].ShouldEndWith("= NULL;");
        DataCollector.Start(2).ShouldBe("EXEC msdb.dbo.sp_syscollector_start_collection_set @collection_set_id = 2;");
        DataCollector.Stop(2).ShouldBe("EXEC msdb.dbo.sp_syscollector_stop_collection_set @collection_set_id = 2;");
        DataCollector.Run(1).ShouldBe("EXEC msdb.dbo.sp_syscollector_run_collection_set @collection_set_id = 1;");
        DataCollector.Upload(2).ShouldBe("EXEC msdb.dbo.sp_syscollector_upload_collection_set @collection_set_id = 2;");
        DataCollector.Update(3, 1, 7).ShouldBe("EXEC msdb.dbo.sp_syscollector_update_collection_set @collection_set_id = 3, @collection_mode = 1, @days_until_expiration = 7;");
        DataCollector.LogQuery(3).ShouldContain("WHERE collection_set_id = 3 AND ISNULL(parent_log_id, 0) = 0");
        DataCollector.IsWarehouseQuery("M'DW").ShouldBe("SELECT CASE WHEN OBJECT_ID(N'M''DW.core.snapshots') IS NOT NULL THEN 1 ELSE 0 END");
        DataCollector.Windows.ShouldBe([1, 24, 168, 720]);
        foreach (var query in new[] { DataCollector.WaitsQuery("MDW", 24), DataCollector.CountersQuery("MDW", 24), DataCollector.DiskQuery("MDW", 24), DataCollector.QueriesQuery("MDW", 24) })
        {
            query.ShouldContain("[MDW].core.snapshots s ON s.snapshot_id");
            query.ShouldContain(">= DATEADD(hour, -24, SYSDATETIMEOFFSET())");
        }
    }
}
