using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server databases and their storage as a user manages them: a database made from the new-database form, taken
/// offline and back, shrunk, snapshotted and reverted, detached and attached again, dropped; a table compressed and
/// partitioned, its indexes made, rebuilt, reorganized, disabled and dropped, its statistics made, updated, read and
/// dropped.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerDatabasesUiTests(SqlServerUi ms)
{
    [AvaloniaFact]
    [Feature("ADMN-0118", "BKUP-0057", "ADMN-0119", "ADMN-0128", "BKUP-0056", "BKUP-0005")]
    public async Task A_database_is_made_taken_offline_shrunk_snapshotted_detached_attached_and_dropped()
    {
        var name = $"made_{Guid.NewGuid():N}"[..13];
        var snapshot = name + "_ss";
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms);
            await u.Category(admin, "databases");
            await u.NewObject(admin);
            u.Fill(T("DataSource.Name"), name);
            u.Pick("AUTHORIZATION", "sa");
            var collation = ms.Major >= 15 ? "Latin1_General_100_CI_AS_SC_UTF8" : "Latin1_General_100_CI_AS_SC"; // UTF-8 collations came with 2019
            u.Fill("COLLATE", collation);
            u.Pick("RECOVERY", "SIMPLE");
            u.Pick("COMPATIBILITY_LEVEL", "140");
            u.Fill("SIZE (MB)", "16");
            u.Fill("FILEGROWTH (MB)", "32");
            u.Fill("LOG SIZE (MB)", "8");
            u.Fill("LOG FILEGROWTH (MB)", "16");
            admin.Task!.Script.ShouldContain($"FILENAME = N'/var/opt/mssql/data/{name}.mdf', SIZE = 16MB, FILEGROWTH = 32MB");
            h.Screenshot("mssql-new-database");
            await u.RunForm(admin);
            (await ms.ScalarAsync($"SELECT CONCAT(collation_name COLLATE DATABASE_DEFAULT, '|', recovery_model_desc COLLATE DATABASE_DEFAULT, '|', compatibility_level, '|', SUSER_SNAME(owner_sid) COLLATE DATABASE_DEFAULT) FROM sys.databases WHERE name = '{name}'", "master"))
                .ShouldBe($"{collation}|SIMPLE|140|sa");
            (await ms.ScalarAsync("SELECT size / 128 FROM sys.database_files WHERE type = 0", name)).ShouldBe(16);
            await ms.SqlAsync("CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t VALUES (1, N'before');", name);

            // Offline and back.
            u.Select(admin, name);
            await u.Do(admin, "Ms.A.Offline");
            admin.Objects.Single(o => o.Name == name)["state"].ShouldBe("OFFLINE");
            u.TryFind<Button>(T("Ms.A.Shrink")).ShouldBeNull();
            u.Select(admin, name);
            await u.Do(admin, "Ms.A.Online");
            admin.Objects.Single(o => o.Name == name)["state"].ShouldBe("ONLINE");

            // Shrunk as a whole, then its log file alone.
            u.Select(admin, name);
            await u.Act(admin, "Ms.A.Shrink");
            u.Fill("target_percent", "20");
            u.Pick(T("Ms.F.ShrinkOption"), "NOTRUNCATE");
            admin.Task!.Script.ShouldBe($"DBCC SHRINKDATABASE ([{name}], 20, NOTRUNCATE);");
            await u.RunForm(admin);
            u.Select(admin, name);
            await u.Act(admin, "Ms.A.Shrink");
            u.Pick(T("Backup.File"), name + "_log");
            u.Fill("target_size (MB)", "4");
            await u.RunForm(admin);
            u.Select(admin, name);
            await u.Act(admin, "Ms.A.Shrink");
            u.Pick(T("Backup.File"), name);
            u.Pick(T("Ms.F.ShrinkOption"), "TRUNCATEONLY");
            admin.Task!.Script.ShouldBe($"DBCC SHRINKFILE ([{name}], TRUNCATEONLY);");
            await u.RunForm(admin);

            // A snapshot; the source changed, then reverted to it.
            u.Select(admin, name);
            await u.Act(admin, "Ms.A.Snapshot");
            u.Fill(T("DataSource.Name"), snapshot);
            await u.RunForm(admin);
            await ms.SqlAsync("UPDATE dbo.t SET v = N'after';", name);
            await u.Category(admin, "snapshots");
            admin.Objects.Single(o => o.Name == snapshot)["source"].ShouldBe(name);
            u.Select(admin, snapshot);
            await u.Do(admin, "Ms.A.Revert");
            (await ms.ScalarAsync("SELECT v FROM dbo.t", name)).ShouldBe("before");
            u.Select(admin, snapshot);
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.ShouldNotContain(o => o.Name == snapshot);

            // Detached, then attached again from its files.
            await u.Category(admin, "databases");
            u.Select(admin, name);
            await u.Act(admin, "Ms.A.Detach");
            u.Check("UPDATE STATISTICS");
            admin.Task!.Script.ShouldContain("@skipchecks = 'false'");
            await u.RunForm(admin);
            admin.Objects.ShouldNotContain(o => o.Name == name);
            await u.Act(admin, "Ms.A.Attach");
            u.Fill(T("DataSource.Name"), name);
            u.Fill(T("DataSource.Files"), $"/var/opt/mssql/data/{name}.mdf\n/var/opt/mssql/data/{name}_log.ldf");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT v FROM dbo.t", name)).ShouldBe("before");

            u.Select(admin, name);
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.ShouldNotContain(o => o.Name == name);
            u.Select(admin, "master");
            u.TryFind<Button>(T("Design.Action.drop")).ShouldBeNull();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.SqlAsync($"IF DB_ID('{snapshot}') IS NOT NULL DROP DATABASE [{snapshot}];", "master");
            await ms.DropDatabaseAsync(name);
        }
    }

    private const string Sales = """
        CREATE TABLE dbo.sales (id int NOT NULL CONSTRAINT pk_sales PRIMARY KEY, sold date NOT NULL, amount decimal(10, 2) NOT NULL, region nvarchar(20) NOT NULL);
        INSERT dbo.sales SELECT TOP (3000) ROW_NUMBER() OVER (ORDER BY (SELECT 1)), DATEADD(day, ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 900, '2023-06-01'),
          ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 500, CASE ROW_NUMBER() OVER (ORDER BY (SELECT 1)) % 3 WHEN 0 THEN N'north' WHEN 1 THEN N'south' ELSE N'west' END
        FROM sys.all_columns a CROSS JOIN sys.all_columns b;
        """;

    [AvaloniaFact]
    [Feature("ADMN-0124", "ADMN-0123", "ADMN-0120", "ADMN-0121", "ADMN-0122")]
    public async Task Tables_are_compressed_and_partitioned_and_their_indexes_and_statistics_managed()
    {
        var db = await ms.NewDatabaseAsync("stor", Sales + """
            CREATE TABLE dbo.heap (id int NOT NULL, at date NOT NULL);
            CREATE TABLE dbo.clus (id int NOT NULL, at date NOT NULL);
            CREATE CLUSTERED INDEX cx_clus ON dbo.clus (id);
            """);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var admin = await u.OpenMsAdmin(h, ms, db);
            await u.Category(admin, "tables");
            admin.Objects.Single(o => o.Name == "dbo.sales")["rows"].ShouldBe("3000");

            // Compression: estimated, then applied.
            u.Select(admin, "dbo.sales");
            await u.Act(admin, "Ms.A.Estimate");
            u.Pick("DATA_COMPRESSION", "ROW");
            u.Click(u.Find<Button>(T("Design.Run")));
            await Until(() => !admin.IsBusy && admin.Results.Columns.Contains("size_with_requested_compression_setting(KB)"), "the estimate");
            u.Click(u.Find<Button>(T("Common.Close")));
            u.Select(admin, "dbo.sales");
            await u.Act(admin, "Ms.A.Compress");
            u.Pick("DATA_COMPRESSION", "PAGE");
            u.Check("ALTER INDEX ALL");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.sales")["compression"].ShouldBe("PAGE");

            // Partitioned by date: the primary key is rebuilt on the scheme with the column added.
            u.Select(admin, "dbo.sales");
            await u.Act(admin, "Ms.A.Partition");
            u.Pick(T("Table.Column"), "sold");
            u.Fill("FOR VALUES", "'2024-01-01', '2025-01-01'");
            admin.Task!.Script.ShouldContain("CREATE PARTITION FUNCTION [pf_dbo_sales](date) AS RANGE RIGHT FOR VALUES ('2024-01-01', '2025-01-01');");
            admin.Task!.Script.ShouldContain("ADD CONSTRAINT [pk_sales] PRIMARY KEY CLUSTERED ([id], [sold]) ON [ps_dbo_sales]([sold]);");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.sales")["partitions"].ShouldBe("3");

            // A heap gets a clustered index on the scheme; a clustered index that is no key is made again on it.
            u.Select(admin, "dbo.heap");
            await u.Act(admin, "Ms.A.Partition");
            u.Pick(T("Table.Column"), "at");
            u.Fill("FOR VALUES", "'2024-01-01'");
            admin.Task!.Script.ShouldContain("CREATE CLUSTERED INDEX [cx_dbo_heap_at] ON [dbo].[heap] ([at]) ON [ps_dbo_heap]([at]);");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.heap")["partitions"].ShouldBe("2");
            u.Select(admin, "dbo.clus");
            await u.Act(admin, "Ms.A.Partition");
            u.Pick(T("Table.Column"), "at");
            u.Fill("FOR VALUES", "'2024-01-01'");
            admin.Task!.Script.ShouldContain("CREATE CLUSTERED INDEX [cx_clus] ON [dbo].[clus] ([id]) WITH (DROP_EXISTING = ON) ON [ps_dbo_clus]([at]);");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.clus")["partitions"].ShouldBe("2");

            // A filtered index with included columns from the table's actions; a unique one from the indexes list.
            u.Select(admin, "dbo.sales");
            await u.Act(admin, "Ms.A.NewIndex");
            u.Fill(T("DataSource.Name"), "ix_sales_region");
            u.Fill(T("Explorer.Columns"), "region");
            u.Fill("INCLUDE", "amount");
            u.Fill("WHERE", "amount > 100");
            u.Fill("FILLFACTOR", "80");
            u.Pick("DATA_COMPRESSION", "ROW");
            await u.RunForm(admin);
            await u.Category(admin, "indexes");
            await u.NewObject(admin);
            u.Pick(T("Import.Table"), "dbo.sales");
            u.Fill(T("DataSource.Name"), "ux_sales_id_sold");
            u.Check("UNIQUE");
            u.Check("ONLINE = ON");
            u.Fill(T("Explorer.Columns"), "id, sold");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT CONCAT(has_filter, '|', fill_factor) FROM sys.indexes WHERE name = 'ix_sales_region'", db)).ShouldBe("1|80");
            (await ms.ScalarAsync("SELECT is_unique FROM sys.indexes WHERE name = 'ux_sales_id_sold'", db)).ShouldBe(true);
            await u.NewObject(admin);
            u.Pick(T("Properties.Kind"), "NONCLUSTERED COLUMNSTORE");
            u.TryFind<TextBox>("INCLUDE").ShouldBeNull();
            u.Pick(T("Properties.Kind"), "CLUSTERED COLUMNSTORE");
            u.TryFind<TextBox>(T("Explorer.Columns")).ShouldBeNull();
            u.Click(u.Find<Button>(T("Common.Cancel")));

            // Rebuilt, reorganized, disabled, rebuilt back to use, dropped.
            u.Select(admin, "dbo.sales.ix_sales_region");
            await u.Act(admin, "Design.Action.rebuild");
            u.Fill("FILLFACTOR", "90");
            u.Check("SORT_IN_TEMPDB = ON");
            u.Pick("DATA_COMPRESSION", "PAGE");
            await u.RunForm(admin);
            (await ms.ScalarAsync("SELECT fill_factor FROM sys.indexes WHERE name = 'ix_sales_region'", db)).ShouldBe((byte)90);
            u.Select(admin, "dbo.sales.ix_sales_region");
            await u.Do(admin, "Design.Action.reorganize");
            u.Select(admin, "dbo.sales.ix_sales_region");
            await u.Do(admin, "Design.Action.disable");
            admin.Objects.Single(o => o.Name == "dbo.sales.ix_sales_region")["state"].ShouldBe("DISABLED");
            u.Select(admin, "dbo.sales.ix_sales_region");
            u.TryFind<Button>(T("Design.Action.reorganize")).ShouldBeNull();
            await u.Act(admin, "Design.Action.rebuild");
            u.Check("ONLINE = ON");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.sales.ix_sales_region")["state"].ShouldBe(string.Empty);
            u.Select(admin, "dbo.sales.ux_sales_id_sold");
            await u.Do(admin, "Design.Action.drop");
            admin.Objects.ShouldNotContain(o => o.Name == "dbo.sales.ux_sales_id_sold");

            // Statistics: made from the table with a sample, updated with a full scan, their histogram read, dropped.
            await u.Category(admin, "tables");
            u.Select(admin, "dbo.sales");
            await u.Act(admin, "Explorer.Statistics");
            u.Fill(T("DataSource.Name"), "st_amount");
            u.Fill(T("Explorer.Columns"), "amount");
            u.Fill("WHERE", "region = N'north'");
            u.Pick(T("Ms.F.Sample"), "SAMPLE");
            u.Fill("PERCENT", "60");
            u.Check("NORECOMPUTE");
            admin.Task!.Script.ShouldBe("CREATE STATISTICS [st_amount] ON [dbo].[sales] (amount) WHERE region = N'north' WITH SAMPLE 60 PERCENT, NORECOMPUTE;");
            await u.RunForm(admin);
            await u.Category(admin, "statistics");
            u.Select(admin, "dbo.sales.st_amount");
            await u.Act(admin, "Ms.A.Update");
            u.Pick(T("Ms.F.Sample"), "FULLSCAN");
            await u.RunForm(admin);
            admin.Objects.Single(o => o.Name == "dbo.sales.st_amount")["sampled"].ShouldBe(admin.Objects.Single(o => o.Name == "dbo.sales.st_amount")["rows"]);
            u.Select(admin, "dbo.sales.st_amount");
            await u.Act(admin, "Ms.A.Histogram");
            admin.Results.Columns.ShouldContain("RANGE_HI_KEY");
            admin.Results.Rows.ShouldNotBeEmpty();
            u.Click(u.Find<Button>(T("Common.Close")));
            await u.NewObject(admin);
            u.Pick(T("Import.Table"), "dbo.sales");
            u.Fill(T("DataSource.Name"), "st_region");
            u.Fill(T("Explorer.Columns"), "region");
            await u.RunForm(admin);
            u.Select(admin, "dbo.sales.st_region");
            await u.Act(admin, "Ms.A.Update");
            u.Pick(T("Ms.F.Sample"), "RESAMPLE");
            await u.RunForm(admin);
            foreach (var statistic in new[] { "dbo.sales.st_amount", "dbo.sales.st_region" })
            {
                u.Select(admin, statistic);
                await u.Do(admin, "Design.Action.drop");
            }

            (await ms.ScalarAsync("SELECT COUNT(*) FROM sys.stats WHERE name LIKE 'st[_]%'", db)).ShouldBe(0);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
