namespace Dude.Core.Containers;

/// <summary>What a local SQL container runs.</summary>
public enum SqlContainerKind
{
    /// <summary>SQL Server on Linux (Developer edition) of a chosen version.</summary>
    SqlServer,

    /// <summary>
    /// The Azure SQL Database container Microsoft documents for local development (the Azure SQL Database engine,
    /// EngineEdition 5, mcr.microsoft.com/mssql/azure-sql-db-server).
    /// </summary>
    AzureSqlDatabase,

    /// <summary>
    /// Azure SQL Edge, retired by Microsoft on 30 September 2025: DUDE deploys its documented replacement, SQL Server
    /// 2025 on Linux, instead.
    /// </summary>
    SqlEdge,
}

/// <summary>The images and settings of local SQL Server, Azure SQL Database and (replaced) SQL Edge containers.</summary>
public static class SqlContainers
{
    public const string AzureSqlDatabaseImage = "mcr.microsoft.com/mssql/azure-sql-db-server:latest";

    /// <summary>The image that stands in for the retired Azure SQL Edge.</summary>
    public const string SqlEdgeReplacementImage = "mcr.microsoft.com/mssql/server:2025-latest";

    /// <summary>SQL Server versions with Linux images.</summary>
    public static IReadOnlyList<string> Versions { get; } = ["2025", "2022", "2019", "2017"];

    public static string Image(SqlContainerKind kind, string version) => kind switch
    {
        SqlContainerKind.AzureSqlDatabase => AzureSqlDatabaseImage,
        SqlContainerKind.SqlEdge => SqlEdgeReplacementImage,
        _ => $"mcr.microsoft.com/mssql/server:{(Versions.Contains(version) ? version : Versions[0])}-latest",
    };

    /// <summary>The label value DUDE marks the container with.</summary>
    public static string Label(SqlContainerKind kind) => kind switch
    {
        SqlContainerKind.AzureSqlDatabase => "azure-sql-database",
        SqlContainerKind.SqlEdge => "sql-edge",
        _ => "sql-server",
    };

    /// <summary>The kind a DUDE container label names (null for a container DUDE did not make for SQL).</summary>
    public static SqlContainerKind? KindOf(ContainerInfo container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return container.Labels.GetValueOrDefault(DockerEngine.KindLabel) switch
        {
            "sql-server" => SqlContainerKind.SqlServer,
            "azure-sql-database" => SqlContainerKind.AzureSqlDatabase,
            "sql-edge" => SqlContainerKind.SqlEdge,
            _ => null,
        };
    }

    /// <summary>The container of a SQL Server (or Azure SQL Database) on <paramref name="hostPort"/>, its files in <paramref name="volume"/> when given.</summary>
    public static ContainerSpec Spec(SqlContainerKind kind, string version, string name, int hostPort, string password, string? volume, int memoryMb = 0)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ACCEPT_EULA"] = "Y",
            ["MSSQL_SA_PASSWORD"] = password,
        };
        if (kind != SqlContainerKind.AzureSqlDatabase)
        {
            environment["MSSQL_PID"] = "Developer";
        }

        if (memoryMb > 0)
        {
            environment["MSSQL_MEMORY_LIMIT_MB"] = memoryMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new ContainerSpec(name, Image(kind, version))
        {
            Environment = environment,
            ContainerPort = 1433,
            HostPort = hostPort,
            Volume = string.IsNullOrWhiteSpace(volume) ? null : volume.Trim(),
            VolumeTarget = "/var/opt/mssql",

            // The engine's limit leaves room above SQL Server's own for the rest of the process.
            MemoryMb = memoryMb > 0 ? memoryMb + 512 : 0,
            Labels = new Dictionary<string, string>(StringComparer.Ordinal) { [DockerEngine.KindLabel] = Label(kind) },
        };
    }

    /// <summary>SQL Server's password policy for sa: eight characters or more, from three of upper case, lower case, digits and symbols.</summary>
    public static bool StrongEnough(string password)
    {
        if (password is not { Length: >= 8 })
        {
            return false;
        }

        var classes = new[] { password.Any(char.IsUpper), password.Any(char.IsLower), password.Any(char.IsDigit), password.Any(c => !char.IsLetterOrDigit(c)) };
        return classes.Count(c => c) >= 3;
    }

    /// <summary>A container name Docker accepts: letters, digits, '_', '.' and '-', starting with a letter or digit.</summary>
    public static bool IsValidName(string name) =>
        name is { Length: > 0 } && char.IsAsciiLetterOrDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');
}
