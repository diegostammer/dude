using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>A new Azure SQL database: its service tier (edition), compute size, storage, elastic pool and backup redundancy.</summary>
public sealed record AzureDatabasePlan
{
    public required string Name { get; init; }

    /// <summary>One of <see cref="AzureSqlDatabase.Editions"/>.</summary>
    public required string Edition { get; init; }

    /// <summary>The compute size (service objective) of the edition; ignored in an elastic pool.</summary>
    public string Objective { get; init; } = string.Empty;

    /// <summary>The largest size the data may grow to, in GB (0: the edition's default).</summary>
    public int MaxSizeGb { get; init; }

    /// <summary>The elastic pool the database joins (empty: none, it has its own compute).</summary>
    public string ElasticPool { get; init; } = string.Empty;

    /// <summary>LOCAL, ZONE, GEO or GEOZONE (empty: the server's default).</summary>
    public string BackupRedundancy { get; init; } = string.Empty;

    public string Collation { get; init; } = string.Empty;
}

/// <summary>
/// The choices of an Azure SQL database as its CREATE DATABASE takes them: the compute sizes and the storage each
/// service tier offers, and the statement that makes the database.
/// </summary>
public static class AzureSqlDatabase
{
    /// <summary>The service tiers: vCore (General Purpose, Business Critical, Hyperscale) and DTU (Basic, Standard, Premium).</summary>
    public static IReadOnlyList<string> Editions { get; } = ["GeneralPurpose", "BusinessCritical", "Hyperscale", "Basic", "Standard", "Premium"];

    /// <summary>The backup storage redundancies.</summary>
    public static IReadOnlyList<string> Redundancies { get; } = ["", "LOCAL", "ZONE", "GEO", "GEOZONE"];

    private static readonly int[] Cores = [2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 24, 32, 40, 80];

    private static string[] VCore(string prefix) => [.. Cores.Select(c => string.Create(CultureInfo.InvariantCulture, $"{prefix}_Gen5_{c}"))];

    /// <summary>The compute sizes of a service tier, the serverless ones of General Purpose and Hyperscale included.</summary>
    public static IReadOnlyList<string> Objectives(string edition) => edition switch
    {
        "GeneralPurpose" => [.. VCore("GP"), .. new[] { 1, 2, 4, 6, 8 }.Select(c => string.Create(CultureInfo.InvariantCulture, $"GP_S_Gen5_{c}"))],
        "BusinessCritical" => VCore("BC"),
        "Hyperscale" => [.. VCore("HS"), "HS_S_Gen5_2", "HS_S_Gen5_4", "HS_S_Gen5_8"],
        "Basic" => ["Basic"],
        "Standard" => ["S0", "S1", "S2", "S3", "S4", "S6", "S7", "S9", "S12"],
        "Premium" => ["P1", "P2", "P4", "P6", "P11", "P15"],
        _ => [],
    };

    /// <summary>The data sizes (GB) a service tier allows; Hyperscale grows on its own and takes none.</summary>
    public static IReadOnlyList<int> MaxSizes(string edition) => edition switch
    {
        "GeneralPurpose" => [32, 64, 128, 256, 512, 1024, 2048, 4096],
        "BusinessCritical" => [32, 64, 128, 256, 512, 1024, 2048, 4096],
        "Basic" => [1, 2],
        "Standard" => [1, 2, 5, 10, 20, 50, 100, 250, 500, 750, 1024],
        "Premium" => [1, 2, 5, 10, 20, 50, 100, 250, 500, 750, 1024, 4096],
        _ => [],
    };

    /// <summary>The elastic pools the logical server's databases are in (none where the catalog view is missing).</summary>
    public const string PoolsQuery = """
        DECLARE @pools TABLE (name sysname);
        IF OBJECT_ID(N'sys.database_service_objectives') IS NOT NULL
          INSERT @pools EXEC (N'SELECT DISTINCT elastic_pool_name FROM sys.database_service_objectives WHERE elastic_pool_name IS NOT NULL');
        SELECT name FROM @pools ORDER BY name;
        """;

    /// <summary>The CREATE DATABASE of the plan; one in an elastic pool takes its compute from the pool.</summary>
    public static string Create(AzureDatabasePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        List<string> options = [$"EDITION = {TSql.Literal(plan.Edition)}"];
        options.Add(plan.ElasticPool.Length > 0
            ? $"SERVICE_OBJECTIVE = ELASTIC_POOL(name = {TSql.Name(plan.ElasticPool)})"
            : $"SERVICE_OBJECTIVE = {TSql.Literal(plan.Objective)}");
        if (plan.MaxSizeGb > 0 && MaxSizes(plan.Edition).Count > 0)
        {
            options.Add(string.Create(CultureInfo.InvariantCulture, $"MAXSIZE = {plan.MaxSizeGb} GB"));
        }

        var collate = plan.Collation.Length > 0 ? $" COLLATE {plan.Collation}" : string.Empty;
        var redundancy = plan.BackupRedundancy.Length > 0 ? $" WITH BACKUP_STORAGE_REDUNDANCY = {TSql.Literal(plan.BackupRedundancy)}" : string.Empty;
        return $"CREATE DATABASE {TSql.Name(plan.Name)}{collate} ({string.Join(", ", options)}){redundancy};";
    }
}
