using System.Text.Json;

namespace Dude.Tools.SqlServer;

/// <summary>
/// A check of an instance or of each database: its query lists what fails it, as rows of a target and a detail.
/// Security checks make the vulnerability assessment, the others the best-practice assessment.
/// </summary>
public sealed record AssessmentRule(string Id, bool Security, bool PerDatabase, string Severity, string Query);

/// <summary>What failed a check: the server, a database or an object in one, with what was found.</summary>
public sealed record AssessmentFinding(string Rule, string Target, string Detail)
{
    /// <summary>What a baseline remembers of a finding, to tell an approved one from a new one.</summary>
    public string Key => $"{Rule}|{Target}|{Detail}";
}

/// <summary>
/// The checks DUDE runs against a SQL Server instance and its databases, written from Microsoft's public guidance on
/// configuration and security, and the baseline of findings a user approved as expected.
/// </summary>
public static class SqlAssessment
{
    public static IReadOnlyList<AssessmentRule> Rules { get; } =
    [
        new("SaEnabled", true, false, "High", "SELECT name, N'' FROM sys.server_principals WHERE sid = 0x01 AND is_disabled = 0"),
        new("XpCmdShell", true, false, "High", "SELECT name, CAST(value_in_use AS nvarchar(10)) FROM sys.configurations WHERE name = N'xp_cmdshell' AND CAST(value_in_use AS int) = 1"),
        new("LoginPolicy", true, false, "Medium", "SELECT name, N'CHECK_POLICY = OFF' FROM sys.sql_logins WHERE is_policy_checked = 0 AND name NOT LIKE N'##%' ORDER BY name"),
        new("Sysadmins", true, false, "Information", """
            SELECT m.name, m.type_desc FROM sys.server_role_members r JOIN sys.server_principals m ON m.principal_id = r.member_principal_id
            WHERE r.role_principal_id = SUSER_ID(N'sysadmin') AND m.name NOT LIKE N'##%' AND m.name NOT LIKE N'NT SERVICE\%' AND m.name NOT LIKE N'NT AUTHORITY\%' ORDER BY m.name
            """),
        new("GuestAccess", true, true, "Medium", """
            SELECT DB_NAME(), N'guest' FROM sys.database_permissions
            WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID(N'guest') AND permission_name = N'CONNECT' AND state IN ('G', 'W') AND DB_NAME() NOT IN (N'master', N'tempdb', N'msdb')
            """),
        new("Trustworthy", true, true, "High", "SELECT name, N'TRUSTWORTHY ON' FROM sys.databases WHERE database_id = DB_ID() AND is_trustworthy_on = 1 AND name <> N'msdb'"),
        new("OrphanUsers", true, true, "Medium", """
            SELECT DB_NAME() + N'.' + dp.name, N'' FROM sys.database_principals dp LEFT JOIN sys.server_principals sp ON sp.sid = dp.sid
            WHERE dp.type = 'S' AND dp.authentication_type = 1 AND sp.sid IS NULL ORDER BY dp.name
            """),
        new("AutoClose", false, true, "Medium", "SELECT name, N'AUTO_CLOSE ON' FROM sys.databases WHERE database_id = DB_ID() AND is_auto_close_on = 1"),
        new("AutoShrink", false, true, "Medium", "SELECT name, N'AUTO_SHRINK ON' FROM sys.databases WHERE database_id = DB_ID() AND is_auto_shrink_on = 1"),
        new("PageVerify", false, true, "High", "SELECT name, page_verify_option_desc FROM sys.databases WHERE database_id = DB_ID() AND page_verify_option_desc <> N'CHECKSUM'"),
        new("NoBackup", false, true, "High", """
            SELECT d.name, ISNULL(CONVERT(nvarchar(19), MAX(b.backup_finish_date), 120), N'') FROM sys.databases d
            LEFT JOIN msdb.dbo.backupset b ON b.database_name = d.name AND b.type = 'D'
            WHERE d.database_id = DB_ID() AND d.name <> N'tempdb' GROUP BY d.name
            HAVING MAX(b.backup_finish_date) IS NULL OR MAX(b.backup_finish_date) < DATEADD(DAY, -7, GETDATE())
            """),
        new("MaxMemory", false, false, "Low", "SELECT name, CAST(value_in_use AS nvarchar(20)) FROM sys.configurations WHERE name = N'max server memory (MB)' AND CAST(value_in_use AS bigint) = 2147483647"),
    ];

    /// <summary>The checks of one assessment: security (vulnerabilities) or best practices.</summary>
    public static IReadOnlyList<AssessmentRule> Of(bool security) => [.. Rules.Where(r => r.Security == security)];

    /// <summary>The query of a check, in the database a per-database check looks at.</summary>
    public static string QueryFor(AssessmentRule rule, string database)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.PerDatabase ? $"USE {TSql.Name(database)};\n{rule.Query}" : rule.Query;
    }

    /// <summary>A baseline as JSON: the approved findings' keys, sorted.</summary>
    public static string SerializeBaseline(IEnumerable<string> keys) =>
        JsonSerializer.Serialize(keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The approved findings' keys of a baseline file's text; an unreadable one approves nothing.</summary>
    public static IReadOnlySet<string> ParseBaseline(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<List<string>>(json) ?? []).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
