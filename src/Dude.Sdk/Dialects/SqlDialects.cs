using Dude.Sdk.Drivers;

namespace Dude.Sdk.Dialects;

/// <summary>Finds the dialect a driver's text is written in.</summary>
public static class SqlDialects
{
    /// <summary>Driver ids and URL schemes that mean SQL Server or Azure SQL.</summary>
    private static readonly HashSet<string> SqlServerNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "sqlserver", "mssql", "azuresql", "azure-sql", "jdbc:sqlserver",
    };

    /// <summary>
    /// The dialect of <paramref name="driver"/>: its own, except that a SQL Server driver (known by its id or URL schemes)
    /// whose dialect is not Transact-SQL gets <see cref="TSqlDialect"/>, so that consoles, the formatter and completion speak
    /// T-SQL whatever dialect object the driver hands out.
    /// </summary>
    public static SqlDialect For(IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        return driver.Dialect is TSqlDialect || !IsSqlServer(driver.Info) ? driver.Dialect : TSqlDialect.Instance;
    }

    /// <summary>True when the driver speaks to SQL Server or Azure SQL.</summary>
    public static bool IsSqlServer(DriverInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return SqlServerNames.Contains(info.Id) || info.UrlSchemes.Any(SqlServerNames.Contains);
    }
}
