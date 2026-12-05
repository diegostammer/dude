using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Drivers.MySql;
using Dude.Drivers.SqlServer;
using Dude.Sdk.Modeling;

namespace Dude.App.Tests;

/// <summary>The table designer's SQL Server settings where a user cannot reach them by typing (blank or bad values).</summary>
public class SqlServerDesignUnitTests
{
    private static TableDesignViewModel Designer(IModelSql sql, ModelTable table) => new(table, sql, () => [], _ => { }, () => { }, sql.TargetVersions[^1]);

    [AvaloniaFact]
    [Feature("DSGN-0004", "DSGN-0113")]
    public void Index_clustering_bucket_counts_partition_schemes_and_list_partitions_take_blank_and_bad_values()
    {
        var table = new ModelTable { Name = "t", Columns = [new ModelColumn { Name = "id", Type = "INT" }] };
        var designer = Designer(SqlServerModelSql.Instance, table);
        designer.AddIndex();
        var index = designer.Indexes.Single();
        index.Clustering = "CLUSTERED";
        (index.Index.Clustered, index.Clustering).ShouldBe((true, "CLUSTERED"));
        index.Clustering = "NONCLUSTERED";
        (index.Index.Clustered, index.Clustering).ShouldBe((false, "NONCLUSTERED"));
        index.Clustering = string.Empty;
        (index.Index.Clustered, index.Clustering).ShouldBe(((bool?)null, string.Empty));
        index.BucketCount = "many";
        index.Index.BucketCount.ShouldBeNull();
        index.BucketCount = "-4";
        index.Index.BucketCount.ShouldBeNull();
        designer.HasIndexExtras.ShouldBeTrue("SQL Server has JSON and vector indexes");

        designer.PartitionScheme = "ps";
        (table.Partitioning, designer.PartitionScheme).ShouldBe((null, string.Empty), "no scheme without partitioning");
        designer.PartitionMethod = "RANGE LEFT";
        designer.AddPartition();
        table.Partitioning!.Partitions.Single().Values.ShouldBe("0", "a boundary of a partition function");
        designer.PartitionMethod = "SCHEME";
        designer.PartitionScheme = "ps";
        designer.PartitionScheme = "  ";
        table.Partitioning!.Scheme.ShouldBeNull();

        // MySQL: full-text and spatial indexes need no clustering; LIST partitions start with a value list.
        var mysqlTable = new ModelTable { Name = "m", Columns = [new ModelColumn { Name = "id", Type = "INT" }] };
        var mysql = Designer(MySqlModelSql.Instance, mysqlTable);
        mysql.HasIndexExtras.ShouldBeFalse();
        mysql.PartitionMethod = "LIST";
        mysql.AddPartition();
        mysqlTable.Partitioning!.Partitions.Single().Values.ShouldBe("IN (0)");
    }
}
