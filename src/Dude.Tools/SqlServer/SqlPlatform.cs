namespace Dude.Tools.SqlServer;

/// <summary>
/// A platform a SQL database project targets: its display name, the schema provider (DSP) the project file names, the
/// DacFx model version it builds with, and the system database packages (master, msdb) it can reference.
/// </summary>
public sealed record SqlPlatform(string Name, string Provider, string ModelVersion, IReadOnlyList<VendorPackage> SystemPackages)
{
    private const string Prefix = "Microsoft.Data.Tools.Schema.Sql.";
    private const string Master = "Microsoft.SqlServer.Dacpacs.Master";
    private const string Msdb = "Microsoft.SqlServer.Dacpacs.Msdb";
    private const string AzureMaster = "Microsoft.SqlServer.Dacpacs.Azure.Master";

    /// <summary>The DSP of the project file.</summary>
    public string Dsp => Prefix + Provider + "DatabaseSchemaProvider";

    private static VendorPackage Dacpac(string id, string version, string sha512, string database) => new(id, version, sha512, [$"tools/{database}.dacpac"]);

    /// <summary>The platforms offered, oldest SQL Server first, then the cloud ones.</summary>
    public static IReadOnlyList<SqlPlatform> All { get; } =
    [
        new("SQL Server 2016", "Sql130", "Sql130",
        [
            Dacpac(Master, "130.0.2", "bdsyjOe+bqTLnVjBgGQpNRiHWynQfQi24BYrhQfDVWu0nklTqLVIoqRROdbzIaN5UE5WSUs4ScfJPbxpid7RHg==", "master"),
            Dacpac(Msdb, "130.1.2", "MQUmNVw2gAsL8Zn87QTCt5TCd95KsrJoCs1KWap8JXWR5EgG39Ymtnq8opIVZcK+BZB8A6Yzaww/NN9OrFo1QQ==", "msdb"),
        ]),
        new("SQL Server 2017", "Sql140", "Sql140",
        [
            Dacpac(Master, "140.0.5", "+UMeA+2FQc58qwYDvMc+cQNDsfv3m3UaxSI91q04UwrqnIHQvxYG+VDRtxiD9nqziGrbHrIxCZSlAF94cjsfVw==", "master"),
            Dacpac(Msdb, "140.0.4", "IwFvVQ7WXyxcphnyzWtfsgLko6qeQzgFsR0tsX4VIfyc0XfuVgJecQvTAdEUHUHIOomFQ61qV2dexPPS2/7b3Q==", "msdb"),
        ]),
        new("SQL Server 2019", "Sql150", "Sql150",
        [
            Dacpac(Master, "150.1.3", "NcQM6eZzuN5Y+RUVxtHpGUo1ttsTga2RLQqqQ0MuWmgGZuGMXpgNuc3BNLa5teLUb0Ey9n0uZSZlk61tReesJw==", "master"),
            Dacpac(Msdb, "150.0.1", "Ovzw5iFfqGFLqyr7UGUcKxiR9Z9qdp7z//0AWmjWl6vAkY86DIr/T4BEbByCrBcKOg6RRhq1/fRT1AlTDngWXg==", "msdb"),
        ]),
        new("SQL Server 2022", "Sql160", "Sql160",
        [
            Dacpac(Master, "160.2.9", "392INVF1OnKgyW+3nIm3u/G7wGXX2VTqIF2m3zpx3P28o+oJnqTMSs1jvGyGSWo+HUxJRH9asK4P62JIHzb2MQ==", "master"),
            Dacpac(Msdb, "160.1.4", "YE+Arcva5My7eB88kNbeBDGdwSwHOpOb3g8yX0OM/G9Rxu6pALeodPjAQjfEHQVeZ1u8pz5jc7xi8wT+9wJY0w==", "msdb"),
        ]),
        new("SQL Server 2025 / Azure SQL Managed Instance", "Sql170", "Sql170",
        [
            Dacpac(Master, "170.0.3", "zEaBy6WilYj10RaXtGqOXo3Z0sgAH6jPB6Cgp4aKXLBYqNshStXh3zm4/2yMSHTidWXUS59dkp+0uVWEUoyIJQ==", "master"),
            Dacpac(Msdb, "170.0.3", "EKQJgSyUvlIHiok36//Yn0237ytaeLmAvu9F95/nwXSCShTstjgSQRHn7BlNpqUXrDcsbDBFTm8TGjS0v9G0yQ==", "msdb"),
        ]),
        new("Azure SQL Database", "SqlAzureV12", "SqlAzure",
        [
            Dacpac(AzureMaster, "170.0.5", "Z13SMaDfUx0zKcnqndu5rc1y3tB1Uig8mM9aFPgXvqeZtge1DoYYW0HmYCr6GsKEow+LPljXTaAfVUAnYxidVw==", "master"),
        ]),
        new("Azure Synapse Analytics (dedicated pool)", "SqlDw", "SqlDw", []),
        new("Azure Synapse Analytics (serverless pool)", "SqlServerless", "SqlServerless", []),
        new("Microsoft Fabric warehouse", "SqlDwUnified", "SqlDwUnified", []),
        new("Microsoft Fabric SQL database", "SqlDbFabric", "SqlDbFabric", []),
    ];

    /// <summary>The default platform of new projects (SQL Server 2022).</summary>
    public static SqlPlatform Default => All[3];

    /// <summary>The platform of a DSP ("…Sql160DatabaseSchemaProvider"); null when it is not one DUDE knows.</summary>
    public static SqlPlatform? FromDsp(string? dsp) =>
        dsp is null ? null : All.FirstOrDefault(p => string.Equals(p.Dsp, dsp.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The platform of a SQL Server major version (13 = 2016 … 17 = 2025); newer versions get the newest, older ones 2016.</summary>
    public static SqlPlatform ForMajorVersion(int major) => All[Math.Clamp(major - 13, 0, 4)];

    /// <summary>The system databases the platform can reference ("master", "msdb").</summary>
    public IEnumerable<string> SystemDatabases => SystemPackages.Select(DatabaseOf);

    /// <summary>The package of a system database reference; null when the platform has none for it.</summary>
    public VendorPackage? SystemPackage(string database) =>
        SystemPackages.FirstOrDefault(p => string.Equals(DatabaseOf(p), database, StringComparison.OrdinalIgnoreCase));

    /// <summary>The known package of a system database reference (any platform), by id and version.</summary>
    public static VendorPackage? FindSystemPackage(string id, string? version) =>
        All.SelectMany(p => p.SystemPackages).FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase) && p.Version == version);

    private static string DatabaseOf(VendorPackage package) => Path.GetFileNameWithoutExtension(package.Assets[0]);

    public override string ToString() => Name;
}
