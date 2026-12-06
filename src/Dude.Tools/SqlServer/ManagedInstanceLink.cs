using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace Dude.Tools.SqlServer;

/// <summary>One readiness check of a Managed Instance link: what was checked, whether it passed, and what was found.</summary>
public sealed record LinkCheck(string Name, bool Passed, string Detail);

/// <summary>What the SQL Server side of a Managed Instance link is made of.</summary>
public sealed record LinkSetup
{
    /// <summary>The databases to replicate.</summary>
    public required IReadOnlyList<string> Databases { get; init; }

    /// <summary>The availability group created on SQL Server (holds the databases).</summary>
    public required string AvailabilityGroup { get; init; }

    /// <summary>The distributed availability group joining it to the managed instance's.</summary>
    public required string DistributedGroup { get; init; }

    /// <summary>The managed instance's availability group (created by Azure).</summary>
    public required string InstanceAvailabilityGroup { get; init; }

    /// <summary>The managed instance's name and host (its database mirroring endpoint listens on 5022).</summary>
    public required string InstanceName { get; init; }

    public required string InstanceHost { get; init; }

    /// <summary>This server's mirroring endpoint as the instance reaches it (TCP://host:5022).</summary>
    public required string SourceEndpoint { get; init; }

    /// <summary>The certificate that authenticates this server's endpoint.</summary>
    public string Certificate { get; init; } = "DUDE_link_certificate";

    /// <summary>The instance's endpoint certificate (its public key, 0x…), once Azure gave it.</summary>
    public string? InstanceCertificate { get; init; }

    /// <summary>A password for the master database's key, when one has to be created.</summary>
    public string MasterKeyPassword { get; init; } = string.Empty;

    public bool Synchronous { get; init; }
}

/// <summary>
/// The SQL Server side of a link to an Azure SQL Managed Instance: the readiness checks (version, Always On, the
/// databases' recovery model and backups, the mirroring endpoint and the master key), the T-SQL that creates the
/// certificates, the endpoint and the availability groups, and the role change of a planned failover. Azure's side
/// goes through Resource Manager (see Dude.Core.CloudServices.ArmClient).
/// </summary>
public static class ManagedInstanceLink
{
    /// <summary>The lowest major version that can be linked (SQL Server 2016).</summary>
    public const int MinimumMajor = 13;

    /// <summary>Checks the server and each database; every check runs, failed ones say why.</summary>
    public static async Task<IReadOnlyList<LinkCheck>> CheckAsync(string connection, IReadOnlyList<string> databases, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(databases);
        await using var sql = new SqlConnection(DacTasks.WithDatabase(connection, "master"));
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        var checks = new List<LinkCheck>();
        var server = await RowAsync(sql, """
            SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int), CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)),
                   CAST(SERVERPROPERTY('Edition') AS nvarchar(128)), CAST(ISNULL(SERVERPROPERTY('IsHadrEnabled'), 0) AS int),
                   (SELECT COUNT(*) FROM sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##')
            """, [], cancellationToken).ConfigureAwait(false);
        checks.AddRange(ServerChecks((int)server[0]!, (string)server[1]!, (string)server[2]!, (int)server[3]! == 1, (int)server[4]! > 0));

        var endpoint = await RowAsync(sql, """
            SELECT TOP (1) e.name, e.state_desc, t.port, e.connection_auth_desc, ISNULL(c.name, '')
            FROM sys.database_mirroring_endpoints e JOIN sys.tcp_endpoints t ON t.endpoint_id = e.endpoint_id
            LEFT JOIN sys.certificates c ON c.certificate_id = e.certificate_id
            """, [], cancellationToken).ConfigureAwait(false);
        checks.Add(EndpointCheck(endpoint));

        if (databases.Count == 0)
        {
            checks.Add(new("databases", false, "no database chosen"));
        }

        foreach (var database in databases)
        {
            var row = await RowAsync(sql, """
                SELECT d.recovery_model_desc, d.state_desc,
                       (SELECT COUNT(*) FROM msdb.dbo.backupset b WHERE b.database_name = d.name AND b.type = 'D'),
                       CASE WHEN d.replica_id IS NULL THEN 0 ELSE 1 END
                FROM sys.databases d WHERE d.name = @name
                """, [new SqlParameter("@name", database)], cancellationToken).ConfigureAwait(false);
            if (row.Length == 0)
            {
                checks.Add(new($"database:{database}", false, "not found"));
                continue;
            }

            checks.Add(DatabaseCheck(database, (string)row[0]!, (string)row[1]!, (int)row[2]! > 0, (int)row[3]! == 1));
        }

        return checks;
    }

    /// <summary>The server's checks: a version that can be linked (2016 or later, not Express), Always On, the master key.</summary>
    internal static IEnumerable<LinkCheck> ServerChecks(int major, string version, string edition, bool alwaysOn, bool masterKey) =>
    [
        new("version", major >= MinimumMajor && !edition.StartsWith("Express", StringComparison.OrdinalIgnoreCase), $"{version} · {edition}"),
        new("always-on", alwaysOn, alwaysOn ? "enabled" : "disabled"),
        new("master-key", true, masterKey ? "present" : "created by the setup"),
    ];

    /// <summary>The mirroring endpoint (name, state, port, authentication, certificate): none yet, or started with certificate authentication.</summary>
    internal static LinkCheck EndpointCheck(object?[] endpoint) => endpoint.Length == 0
        ? new("endpoint", true, "created by the setup (port 5022)")
        : new("endpoint", (string)endpoint[1]! == "STARTED" && ((string)endpoint[3]!).Contains("CERTIFICATE", StringComparison.Ordinal),
            $"{endpoint[0]} · {endpoint[1]} · {endpoint[2]} · {endpoint[3]}" + ((string)endpoint[4]! is { Length: > 0 } certificate ? $" · {certificate}" : string.Empty));

    /// <summary>A database: full recovery, a full backup, not in an availability group already.</summary>
    internal static LinkCheck DatabaseCheck(string database, string recovery, string state, bool backedUp, bool inGroup)
    {
        var problems = new List<string>();
        if (recovery != "FULL")
        {
            problems.Add($"recovery model {recovery} (needs FULL)");
        }

        if (!backedUp)
        {
            problems.Add("no full backup yet");
        }

        if (inGroup)
        {
            problems.Add("already in an availability group");
        }

        return new($"database:{database}", problems.Count == 0, problems.Count == 0 ? $"{recovery} · {state}" : string.Join("; ", problems));
    }

    /// <summary>Creates the master key (when there is none) and the endpoint certificate; returns its public key (0x…) for Azure to trust.</summary>
    public static async Task<string> CreateCertificateAsync(string connection, LinkSetup setup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setup);
        await using var sql = new SqlConnection(DacTasks.WithDatabase(connection, "master"));
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RunAsync(sql, CertificateScript(setup), cancellationToken).ConfigureAwait(false);
        var blob = await RowAsync(sql, "SELECT CERTENCODED(CERT_ID(@name))", [new SqlParameter("@name", setup.Certificate)], cancellationToken).ConfigureAwait(false);
        return "0x" + Convert.ToHexString((byte[])blob[0]!);
    }

    /// <summary>Trusts the instance's certificate, creates the endpoint when there is none, then the availability group and the distributed one.</summary>
    public static async Task CreateGroupsAsync(string connection, LinkSetup setup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(setup);
        await using var sql = new SqlConnection(DacTasks.WithDatabase(connection, "master"));
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        var server = (string)(await RowAsync(sql, "SELECT @@SERVERNAME", [], cancellationToken).ConfigureAwait(false))[0]!;
        foreach (var batch in GroupsScript(setup, server).Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries))
        {
            await RunAsync(sql, batch, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The planned failover's step on SQL Server: the distributed group's role here becomes secondary.</summary>
    public static async Task DemoteAsync(string connection, string distributedGroup, CancellationToken cancellationToken = default)
    {
        await using var sql = new SqlConnection(DacTasks.WithDatabase(connection, "master"));
        await sql.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RunAsync(sql, FailoverScript(distributedGroup), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Everything the link runs on SQL Server, as one script to read or run elsewhere (GO between batches).</summary>
    public static string Script(LinkSetup setup, string server = "<this server>")
    {
        ArgumentNullException.ThrowIfNull(setup);
        return CertificateScript(setup) + "\nGO\n" + GroupsScript(setup, server);
    }

    /// <summary>The planned failover's T-SQL (after Azure made the instance primary).</summary>
    public static string FailoverScript(string distributedGroup) => $"ALTER AVAILABILITY GROUP {Quote(distributedGroup)} SET (ROLE = SECONDARY);";

    internal static string CertificateScript(LinkSetup setup)
    {
        var script = new StringBuilder();
        script.AppendLine(CultureInfo.InvariantCulture, $"""
            IF NOT EXISTS (SELECT * FROM sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##')
                CREATE MASTER KEY ENCRYPTION BY PASSWORD = {Literal(setup.MasterKeyPassword)};
            IF CERT_ID({Literal(setup.Certificate)}) IS NULL
                CREATE CERTIFICATE {Quote(setup.Certificate)} WITH SUBJECT = N'Managed Instance link endpoint', EXPIRY_DATE = '{DateTime.UtcNow.AddYears(10):yyyyMMdd}';
            """);
        return script.ToString().TrimEnd();
    }

    /// <remarks>
    /// The distributed group starts asynchronous: SQL Server refuses synchronous commit for a Managed Instance's
    /// initial secondary group. A synchronous link becomes so on Azure's side (the link's replication mode).
    /// </remarks>
    internal static string GroupsScript(LinkSetup setup, string server)
    {
        var commit = setup.Synchronous ? "SYNCHRONOUS_COMMIT" : "ASYNCHRONOUS_COMMIT";
        var instanceCertificate = Quote($"{setup.InstanceName}_certificate");
        var script = new StringBuilder();
        if (setup.InstanceCertificate is { Length: > 0 } blob)
        {
            script.AppendLine(CultureInfo.InvariantCulture, $"""
                IF CERT_ID({Literal(setup.InstanceName + "_certificate")}) IS NULL
                    CREATE CERTIFICATE {instanceCertificate} FROM BINARY = {Blob(blob)};
                """);
        }

        script.AppendLine(CultureInfo.InvariantCulture, $"""
            IF NOT EXISTS (SELECT * FROM sys.database_mirroring_endpoints)
                CREATE ENDPOINT [dbm_endpoint] STATE = STARTED AS TCP (LISTENER_PORT = 5022, LISTENER_IP = ALL)
                FOR DATABASE_MIRRORING (ROLE = ALL, AUTHENTICATION = WINDOWS NEGOTIATE CERTIFICATE {Quote(setup.Certificate)}, ENCRYPTION = REQUIRED ALGORITHM AES);
            GO
            CREATE AVAILABILITY GROUP {Quote(setup.AvailabilityGroup)} WITH (CLUSTER_TYPE = NONE)
            FOR DATABASE {string.Join(", ", setup.Databases.Select(Quote))}
            REPLICA ON {Literal(server)} WITH (ENDPOINT_URL = {Literal(setup.SourceEndpoint)}, AVAILABILITY_MODE = {commit}, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC);
            GO
            CREATE AVAILABILITY GROUP {Quote(setup.DistributedGroup)} WITH (DISTRIBUTED) AVAILABILITY GROUP ON
                {Literal(setup.AvailabilityGroup)} WITH (LISTENER_URL = {Literal(setup.SourceEndpoint)}, AVAILABILITY_MODE = ASYNCHRONOUS_COMMIT, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC),
                {Literal(setup.InstanceAvailabilityGroup)} WITH (LISTENER_URL = {Literal($"tcp://{setup.InstanceHost}:5022;Server=[{setup.InstanceName}]")}, AVAILABILITY_MODE = ASYNCHRONOUS_COMMIT, FAILOVER_MODE = MANUAL, SEEDING_MODE = AUTOMATIC);
            """);
        return script.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
    }

    private static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    private static string Literal(string text) => "N'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>A certificate blob as a binary literal: 0x and hexadecimal digits only.</summary>
    private static string Blob(string blob)
    {
        var hex = blob.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? blob[2..] : blob;
        return hex.Length > 0 && hex.All(char.IsAsciiHexDigit) ? "0x" + hex : throw new FormatException("The instance's certificate is not a hexadecimal blob.");
    }

    private static async Task RunAsync(SqlConnection sql, string text, CancellationToken cancellationToken)
    {
        await using var command = sql.CreateCommand();
        command.CommandText = text;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The first row of a query (empty when there is none); the queries above return no NULLs.</summary>
    private static async Task<object?[]> RowAsync(SqlConnection sql, string text, SqlParameter[] parameters, CancellationToken cancellationToken)
    {
        await using var command = sql.CreateCommand();
        command.CommandText = text;
        command.Parameters.AddRange(parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return [];
        }

        var row = new object?[reader.FieldCount];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = reader.GetValue(i);
        }

        return row;
    }
}
