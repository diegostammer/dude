using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;

namespace Dude.Tools.SqlServer;

/// <summary>A warning of a deployment plan: its kind (DataIssue means rows may be lost) and text.</summary>
public sealed record DeployAlert(string Kind, string Text)
{
    public bool IsDataLoss => Kind is "DataIssue" or "DataLoss";
}

/// <summary>What a deployment would do: its script, the operations by kind ("Create [dbo].[t]") and the alerts.</summary>
public sealed record DeployPreview(string Script, IReadOnlyList<string> Operations, IReadOnlyList<DeployAlert> Alerts);

/// <summary>What a .dacpac says about itself.</summary>
public sealed record DacPackageInfo(string Name, string Version, string? Description, string Platform, IReadOnlyList<string> Variables, bool HasPreDeploy, bool HasPostDeploy);

/// <summary>A SQL login as a copy recreates it: name, SID, password hash and default database.</summary>
public sealed record SqlLogin(string Name, byte[] Sid, byte[] PasswordHash, string DefaultDatabase);

/// <summary>A data-tier application registered in a server (msdb.dbo.sysdac_instances): its name, the database it is, version and description.</summary>
public sealed record RegisteredDac(string Name, string Database, string Version, string? Description, DateTime Created);

/// <summary>
/// The data-tier application tasks of SQL Server through DacFx: extract a database's schema into a .dacpac or into a
/// new SQL project, preview (script and report with data-loss warnings) and deploy a .dacpac onto an existing or a new
/// database, register and unregister a database as a data-tier application, export a database with its data into a
/// .bacpac and import one as a new database, and copy a database (and the SQL logins its users map to) between servers.
/// Connection strings name the server; the database is given separately.
/// </summary>
public static partial class DacTasks
{
    [GeneratedRegex(@"/\*\s*((?:(?!\*/).)*?data loss could occur(?:(?!\*/).)*?)\s*\*/", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataLossComment();

    private static DacServices Services(string connection, IProgress<string>? progress)
    {
        var services = new DacServices(connection);
        if (progress is not null)
        {
            services.Message += (_, e) => progress.Report(e.Message.ToString());
        }

        return services;
    }

    /// <summary>Extracts the schema of a database (with the rows of its tables when <paramref name="withData"/>) into a .dacpac.</summary>
    public static Task ExtractAsync(string connection, string database, string dacpac, string name, Version version, bool withData = false, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Services(connection, progress).Extract(dacpac, database, name, version, null, null, new DacExtractOptions { ExtractAllTableData = withData }, cancellationToken), cancellationToken);

    /// <summary>
    /// Creates a SQL project from a database: one file per object in schema and object type folders
    /// (dbo/Tables/t.sql), and the project file targeting <paramref name="platform"/>.
    /// </summary>
    public static async Task<SqlProject> ExtractProjectAsync(string connection, string database, string folder, string name, SqlPlatform platform, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new IOException($"{folder} is not empty.");
        }

        await Task.Run(() => Services(connection, progress).Extract(folder, database, name, new Version(1, 0), null, null,
            new DacExtractOptions { ExtractTarget = DacExtractTarget.SchemaObjectType }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return SqlProject.Create(folder, name, platform);
    }

    /// <summary>The script and report of deploying a .dacpac onto a database (a new one when it does not exist), without running it.</summary>
    public static Task<DeployPreview> PreviewAsync(string dacpac, string connection, string database, SqlDeployOptions options, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var package = DacPackage.Load(dacpac);
            var result = Services(connection, null).Script(package, database, new PublishOptions
            {
                GenerateDeploymentScript = true,
                GenerateDeploymentReport = true,
                DeployOptions = options.ToDac(),
                CancelToken = cancellationToken,
            });
            return Preview(result.DatabaseScript, result.DeploymentReport);
        }, cancellationToken);

    /// <summary>The operations and alerts of a deployment report (the XML DacFx writes), plus data-loss warnings of the script.</summary>
    public static DeployPreview Preview(string script, string? report)
    {
        ArgumentNullException.ThrowIfNull(script);
        var operations = new List<string>();
        var alerts = new List<DeployAlert>();
        if (!string.IsNullOrWhiteSpace(report))
        {
            var root = XDocument.Parse(report).Root!;
            foreach (var operation in root.Descendants().Where(e => e.Name.LocalName == "Operation"))
            {
                foreach (var item in operation.Elements().Where(e => e.Name.LocalName == "Item"))
                {
                    operations.Add($"{(string?)operation.Attribute("Name")} {(string?)item.Attribute("Value")}");
                }
            }

            foreach (var alert in root.Descendants().Where(e => e.Name.LocalName == "Alert"))
            {
                foreach (var issue in alert.Elements().Where(e => e.Name.LocalName == "Issue"))
                {
                    alerts.Add(new DeployAlert((string?)alert.Attribute("Name") ?? "Alert", (string?)issue.Attribute("Value") ?? string.Empty));
                }
            }
        }

        foreach (Match match in DataLossComment().Matches(script))
        {
            var text = Regex.Replace(match.Groups[1].Value, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
            if (!alerts.Any(a => a.Text == text))
            {
                alerts.Add(new DeployAlert("DataLoss", text));
            }
        }

        return new DeployPreview(script, operations, alerts);
    }

    /// <summary>Deploys a .dacpac onto a database: it is upgraded in place, or created when it does not exist.</summary>
    public static Task DeployAsync(string dacpac, string connection, string database, SqlDeployOptions options, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var package = DacPackage.Load(dacpac);
            Services(connection, progress).Deploy(package, database, upgradeExisting: true, options.ToDac(), cancellationToken);
        }, cancellationToken);

    /// <summary>What a .dacpac says about itself.</summary>
    public static DacPackageInfo Inspect(string dacpac)
    {
        using var package = DacPackage.Load(dacpac);
        return new DacPackageInfo(package.Name, package.Version.ToString(), package.Description, package.TargetPlatform.ToString(),
            [.. package.SqlCmdVariables], package.PreDeploymentScript is not null, package.PostDeploymentScript is not null);
    }

    /// <summary>Registers a database as a data-tier application of that name and version.</summary>
    public static Task RegisterAsync(string connection, string database, string name, Version version, string? description, CancellationToken cancellationToken = default) =>
        Task.Run(() => Services(connection, null).Register(database, name, version, description), cancellationToken);

    /// <summary>Removes the data-tier application registration of a database (the database stays).</summary>
    public static Task UnregisterAsync(string connection, string database, CancellationToken cancellationToken = default) =>
        Task.Run(() => Services(connection, null).Unregister(database), cancellationToken);

    /// <summary>The data-tier applications registered in the server, by name.</summary>
    public static async Task<IReadOnlyList<RegisteredDac>> RegisteredAsync(string connection, CancellationToken cancellationToken = default)
    {
        await using var sql = new SqlConnection(connection);
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = sql.CreateCommand();
        command.CommandText = """
            IF OBJECT_ID('msdb.dbo.sysdac_instances') IS NOT NULL
                SELECT type_name, database_name, CONVERT(nvarchar(64), type_version), description, date_created FROM msdb.dbo.sysdac_instances ORDER BY type_name
            """;
        var list = new List<RegisteredDac>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new RegisteredDac(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetDateTime(4)));
        }

        return list;
    }

    /// <summary>Exports a database (schema and rows) into a .bacpac.</summary>
    public static Task ExportBacpacAsync(string connection, string database, string bacpac, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() => Services(connection, progress).ExportBacpac(bacpac, database, tables: null, cancellationToken), cancellationToken);

    /// <summary>Creates a database from a .bacpac (the database must not exist, or be empty).</summary>
    public static Task ImportBacpacAsync(string bacpac, string connection, string database, IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            using var package = BacPackage.Load(bacpac);
            Services(connection, progress).ImportBacpac(package, database, cancellationToken);
        }, cancellationToken);

    /// <summary>
    /// Copies a database to another server (or under another name on the same one) through a .bacpac in
    /// <paramref name="workFolder"/>; with <paramref name="logins"/>, the SQL logins its users map to are created on the
    /// target first (same SID and password hash) when missing. Returns the logins created.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CopyDatabaseAsync(string source, string database, string target, string targetDatabase, string workFolder, bool logins,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(workFolder);
        var bacpac = Path.Combine(workFolder, $"{database}-{Guid.NewGuid():N}.bacpac");
        try
        {
            var created = logins ? await CopyLoginsAsync(source, database, target, cancellationToken).ConfigureAwait(false) : [];
            await ExportBacpacAsync(source, database, bacpac, progress, cancellationToken).ConfigureAwait(false);
            await ImportBacpacAsync(bacpac, target, targetDatabase, progress, cancellationToken).ConfigureAwait(false);
            return created;
        }
        finally
        {
            File.Delete(bacpac);
        }
    }

    /// <summary>Creates on the target the SQL logins the database's users map to (same SID and password hash) when missing.</summary>
    public static async Task<IReadOnlyList<string>> CopyLoginsAsync(string source, string database, string target, CancellationToken cancellationToken = default) =>
        await CreateLoginsAsync(target, await ReadLoginsAsync(source, database, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    /// <summary>The SQL logins a database's users map to (not sa, not the server's own ## logins).</summary>
    public static async Task<IReadOnlyList<SqlLogin>> ReadLoginsAsync(string source, string database, CancellationToken cancellationToken = default)
    {
        var logins = new List<SqlLogin>();
        await using var sql = new SqlConnection(source);
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = sql.CreateCommand();
        command.CommandText = $"""
            SELECT l.name, l.sid, l.password_hash, l.default_database_name
            FROM {Quote(database)}.sys.database_principals u JOIN sys.sql_logins l ON l.sid = u.sid
            WHERE u.type = 'S' AND l.name <> 'sa' AND l.name NOT LIKE '##%'
            ORDER BY l.name
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            logins.Add(new SqlLogin(reader.GetString(0), (byte[])reader[1], (byte[])reader[2], reader.GetString(3)));
        }

        return logins;
    }

    /// <summary>Creates the logins the target does not have (by name or SID); returns those created.</summary>
    public static async Task<IReadOnlyList<string>> CreateLoginsAsync(string target, IReadOnlyList<SqlLogin> logins, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(logins);
        var created = new List<string>();
        await using var sql = new SqlConnection(target);
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var login in logins)
        {
            await using var command = sql.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sys.server_principals WHERE name = @name OR sid = @sid";
            command.Parameters.AddWithValue("@name", login.Name);
            command.Parameters.AddWithValue("@sid", login.Sid);
            if ((int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))! > 0)
            {
                continue;
            }

            command.Parameters.Clear();
            command.CommandText = $"CREATE LOGIN {Quote(login.Name)} WITH PASSWORD = 0x{Convert.ToHexString(login.PasswordHash)} HASHED, SID = 0x{Convert.ToHexString(login.Sid)}, " +
                $"DEFAULT_DATABASE = {Quote(login.DefaultDatabase)}, CHECK_POLICY = OFF";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            created.Add(login.Name);
        }

        return created;
    }

    /// <summary>A bracket-quoted T-SQL identifier.</summary>
    internal static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    /// <summary>The connection string with another database.</summary>
    public static string WithDatabase(string connection, string database) => new SqlConnectionStringBuilder(connection) { InitialCatalog = database }.ConnectionString;
}
