namespace Dude.Core.Connections;

/// <summary>Tells cloud databases from local and on-premises ones by the host name their service gives them.</summary>
public static class CloudHosts
{
    /// <summary>Host name endings of managed database services (Azure, Fabric, AWS, Google Cloud and hosted PostgreSQL/MySQL).</summary>
    public static IReadOnlyList<string> Suffixes { get; } =
    [
        ".database.windows.net", ".database.azure.com", ".database.usgovcloudapi.net", ".database.chinacloudapi.cn",
        ".sql.azuresynapse.net", ".datawarehouse.fabric.microsoft.com", ".database.fabric.microsoft.com", ".pbidedicated.windows.net",
        ".rds.amazonaws.com", ".redshift.amazonaws.com", ".rds.amazonaws.com.cn", ".cloudsql.goog", ".alloydb.goog",
        ".neon.tech", ".supabase.co", ".aivencloud.com", ".psdb.cloud", ".ondigitalocean.com",
    ];

    /// <summary>The data source reaches a cloud service: its host is a managed service's, or it signs in with a cloud identity.</summary>
    public static bool IsCloud(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var host = source.Host.Trim().TrimEnd('.');
        return source.PasswordSource is PasswordSource.AwsIam or PasswordSource.AzureEntra or PasswordSource.GoogleCloud
            || (source.Properties.TryGetValue("authentication", out var signIn) && signIn.StartsWith("entra", StringComparison.OrdinalIgnoreCase))
            || Suffixes.Any(s => host.EndsWith(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The icon a data source shows when neither it nor its type chose one: a cloud for cloud services.</summary>
    public static string DefaultIcon(DataSource source) => IsCloud(source) ? "Cloud" : "Database";
}
