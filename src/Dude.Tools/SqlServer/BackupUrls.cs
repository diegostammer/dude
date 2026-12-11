namespace Dude.Tools.SqlServer;

/// <summary>How SQL Server signs in to the storage a backup URL names.</summary>
public enum UrlCredentialKind
{
    /// <summary>A shared access signature of the container (Azure Blob Storage, block blobs).</summary>
    SharedAccessSignature,

    /// <summary>The server's managed identity (SQL Server 2025 enabled by Azure Arc, Azure SQL Managed Instance).</summary>
    ManagedIdentity,

    /// <summary>An S3 access key and its secret (SQL Server 2022 and later).</summary>
    S3AccessKey,
}

/// <summary>
/// Backups to URL: whether a URL is S3 or Azure, the credential SQL Server looks up for it (named after the container
/// URL), and the statements that make that credential.
/// </summary>
public static class BackupUrls
{
    /// <summary>An S3-compatible URL (s3://endpoint[:port]/bucket/object).</summary>
    public static bool IsS3(string url) => url.TrimStart().StartsWith("s3://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the server backs up to a URL: SQL Server on Windows does; on Linux, from SQL Server 2022 (2017 and 2019 on
    /// Linux refuse with operating system error 50, even towards Azure itself).
    /// </summary>
    public static bool CanBackUpToUrl(int major, string platform) => major >= 16 || !IsLinux(platform);

    /// <summary>Whether the server restores from a URL: SQL Server on Windows does; on Linux, from SQL Server 2019.</summary>
    public static bool CanRestoreFromUrl(int major, string platform) => major >= 15 || !IsLinux(platform);

    private static bool IsLinux(string platform) => platform.Equals("Linux", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The server's error, explained when it is the refusal of a URL the server cannot use (operating system error 50,
    /// "the request is not supported").
    /// </summary>
    public static string Explained(string error, string explanation) =>
        error.Contains("Operating system error 50(", StringComparison.Ordinal) ? $"{explanation} {error}" : error;

    /// <summary>A backup URL (Azure https:// or s3://), as RESTORE takes it from a list of files.</summary>
    public static bool IsUrl(string location) => IsS3(location) || location.TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Drops the container's credential when there is one and makes it again: a SAS (without its leading "?"), the
    /// managed identity, or "access key:secret" for S3.
    /// </summary>
    public static IReadOnlyList<string> Credential(UrlCredentialKind kind, string containerUrl, string secret)
    {
        ArgumentNullException.ThrowIfNull(containerUrl);
        ArgumentNullException.ThrowIfNull(secret);
        var name = TSql.Name(containerUrl);
        var create = kind switch
        {
            UrlCredentialKind.SharedAccessSignature => $"CREATE CREDENTIAL {name} WITH IDENTITY = 'SHARED ACCESS SIGNATURE', SECRET = {Plain(secret.Trim().TrimStart('?'))};",
            UrlCredentialKind.ManagedIdentity => $"CREATE CREDENTIAL {name} WITH IDENTITY = 'Managed Identity';",
            _ => $"CREATE CREDENTIAL {name} WITH IDENTITY = 'S3 Access Key', SECRET = {Plain(secret)};",
        };
        return [$"IF EXISTS (SELECT 1 FROM sys.credentials WHERE name = {TSql.Literal(containerUrl)}) DROP CREDENTIAL {name};", create];
    }

    private static string Plain(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
}
