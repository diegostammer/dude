using System.Globalization;

namespace Dude.Tools.SqlServer;

/// <summary>How an agent signs in to a server: Windows (integrated) or a SQL Server login with its password.</summary>
/// <param name="Login">The login; empty for Windows authentication.</param>
/// <param name="Password">The login's password.</param>
public sealed record ReplicationLogin(string Login, string Password)
{
    public bool Integrated => Login.Length == 0;
}

/// <summary>A publication to make: its name, type, the tables it publishes and how its agents sign in.</summary>
/// <param name="Database">The published database.</param>
/// <param name="Name">The publication's name.</param>
/// <param name="Transactional">Transactional (changes flow continuously) or snapshot (the whole data each time).</param>
/// <param name="Articles">The tables, as schema.table.</param>
/// <param name="Agent">How the snapshot (and log reader) agents connect to the publisher.</param>
public sealed record PublicationPlan(string Database, string Name, bool Transactional, IReadOnlyList<string> Articles, ReplicationLogin Agent);

/// <summary>A push subscription to make: the publication, where its data goes, how and when the distribution agent runs.</summary>
/// <param name="Publication">The publication.</param>
/// <param name="Subscriber">The subscribing server; empty for this server.</param>
/// <param name="Database">The subscription database.</param>
/// <param name="Agent">How the distribution agent connects to the subscriber.</param>
/// <param name="Schedule">ONCE (when started), CONTINUOUS or DAILY.</param>
public sealed record SubscriptionPlan(string Publication, string Subscriber, string Database, ReplicationLogin Agent, string Schedule);

/// <summary>
/// Snapshot and transactional replication set up with the server's own procedures: the server made its own distributor
/// (distribution database and snapshot folder), publications with their articles and agents, push subscriptions with
/// their distribution agents, and the agents' state read from the distribution database (the replication monitor).
/// </summary>
public static class Replication
{
    /// <summary>The schedules of a distribution agent, with the frequency_type of sp_addpushsubscription_agent.</summary>
    public static IReadOnlyDictionary<string, int> Schedules { get; } = new Dictionary<string, int>
    {
        ["ONCE"] = 1,
        ["CONTINUOUS"] = 64,
        ["DAILY"] = 4,
    };

    private static string L(string text) => TSql.Literal(text);

    /// <summary>The parameters of an agent's sign-in (prefix publisher_ or subscriber_ or none).</summary>
    private static string Security(string prefix, ReplicationLogin login) => login.Integrated
        ? $"@{prefix}security_mode = 1"
        : $"@{prefix}security_mode = 0, @{prefix}login = {L(login.Login)}, @{prefix}password = {L(login.Password)}";

    /// <summary>Makes this server its own distributor with a distribution database and a snapshot folder (made when missing).</summary>
    public static IReadOnlyList<string> ConfigureDistribution(string database, string dataFolder, string workingDirectory, string password, ReplicationLogin publisher) =>
    [
        $"DECLARE @server sysname = @@SERVERNAME;\nEXEC sp_adddistributor @distributor = @server, @password = {L(password)};",
        $"EXEC sp_adddistributiondb @database = {L(database)}" + (dataFolder.Length > 0 ? $", @data_folder = {L(dataFolder)}, @log_folder = {L(dataFolder)}" : string.Empty) + ", @security_mode = 1;",
        .. workingDirectory.Length > 0 ? [$"EXEC master.dbo.xp_create_subdir {L(workingDirectory)};"] : Array.Empty<string>(),
        $"DECLARE @server sysname = @@SERVERNAME;\nEXEC sp_adddistpublisher @publisher = @server, @distribution_db = {L(database)}, {Security(string.Empty, publisher)}"
            + (workingDirectory.Length > 0 ? $", @working_directory = {L(workingDirectory)}" : string.Empty) + ", @publisher_type = N'MSSQLSERVER';",
    ];

    /// <summary>Takes the distributor away again (no publication may be left).</summary>
    public static IReadOnlyList<string> DisableDistribution(string database) =>
    [
        "DECLARE @server sysname = @@SERVERNAME;\nEXEC sp_dropdistpublisher @publisher = @server, @no_checks = 0;",
        $"EXEC sp_dropdistributiondb @database = {L(database)};",
        "EXEC sp_dropdistributor @no_checks = 0;",
    ];

    /// <summary>Publishes a database: the publication, its agents and an article per table.</summary>
    public static IReadOnlyList<string> CreatePublication(PublicationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var name = L(plan.Name);
        List<string> statements =
        [
            $"EXEC sp_replicationdboption @dbname = {L(plan.Database)}, @optname = N'publish', @value = N'true';",
        ];
        if (plan.Transactional)
        {
            statements.Add($"IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobs j JOIN msdb.dbo.syscategories c ON c.category_id = j.category_id WHERE c.name = N'REPL-LogReader' AND j.name LIKE N'%' + DB_NAME() + N'%')\n  EXEC sp_addlogreader_agent {Security("publisher_", plan.Agent)};");
        }

        statements.Add($"EXEC sp_addpublication @publication = {name}, @status = N'active', @repl_freq = N'{(plan.Transactional ? "continuous" : "snapshot")}', @independent_agent = N'true', @immediate_sync = N'true', @allow_push = N'true';");
        statements.Add($"EXEC sp_addpublication_snapshot @publication = {name}, {Security("publisher_", plan.Agent)};");
        foreach (var article in plan.Articles)
        {
            var (schema, table) = Split(article);
            statements.Add($"EXEC sp_addarticle @publication = {name}, @article = {L(table)}, @source_owner = {L(schema)}, @source_object = {L(table)}, @type = N'logbased';");
        }

        return statements;
    }

    private static (string Schema, string Table) Split(string name) => name.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? (name[..dot], name[(dot + 1)..]) : ("dbo", name);

    /// <summary>Starts the snapshot agent of a publication.</summary>
    public static string StartSnapshot(string publication) => $"EXEC sp_startpublication_snapshot @publication = {L(publication)};";

    /// <summary>Drops a publication with its subscriptions, and stops publishing the database when it was the last one.</summary>
    public static IReadOnlyList<string> DropPublication(string database, string publication) =>
    [
        $"EXEC sp_dropsubscription @publication = {L(publication)}, @article = N'all', @subscriber = N'all';",
        $"EXEC sp_droppublication @publication = {L(publication)};",
        $"IF NOT EXISTS (SELECT 1 FROM dbo.syspublications)\n  EXEC sp_replicationdboption @dbname = {L(database)}, @optname = N'publish', @value = N'false';",
    ];

    /// <summary>A push subscription and its distribution agent.</summary>
    public static IReadOnlyList<string> CreateSubscription(SubscriptionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var subscriber = plan.Subscriber.Length == 0 ? "@server" : L(plan.Subscriber);
        var frequency = Schedules.GetValueOrDefault(plan.Schedule, 1);
        var daily = frequency == 4 ? ", @frequency_interval = 1, @frequency_subday = 1, @active_start_time_of_day = 0" : string.Empty;
        return
        [
            $"""
            DECLARE @server sysname = @@SERVERNAME;
            EXEC sp_addsubscription @publication = {L(plan.Publication)}, @subscriber = {subscriber}, @destination_db = {L(plan.Database)}, @subscription_type = N'Push', @sync_type = N'automatic', @article = N'all';
            EXEC sp_addpushsubscription_agent @publication = {L(plan.Publication)}, @subscriber = {subscriber}, @subscriber_db = {L(plan.Database)}, {Security("subscriber_", plan.Agent)}, @frequency_type = {frequency.ToString(CultureInfo.InvariantCulture)}{daily};
            """,
        ];
    }

    /// <summary>Drops a push subscription.</summary>
    public static string DropSubscription(string publication, string subscriber, string database) =>
        $"EXEC sp_dropsubscription @publication = {L(publication)}, @article = N'all', @subscriber = {L(subscriber)}, @destination_db = {L(database)};";

    /// <summary>The run status of an agent's history row as text.</summary>
    private const string RunStatus = "CASE h.runstatus WHEN 1 THEN 'STARTED' WHEN 2 THEN 'SUCCEEDED' WHEN 3 THEN 'IN PROGRESS' WHEN 4 THEN 'IDLE' WHEN 5 THEN 'RETRYING' WHEN 6 THEN 'FAILED' ELSE 'NOT RUN' END";

    /// <summary>
    /// The replication monitor: every snapshot, log reader and distribution agent of the distribution database with its
    /// last status, message and time, and the commands a subscription still waits for (the agents of the anonymous
    /// subscriptions a publication keeps for itself left out).
    /// </summary>
    public static string Monitor(string distribution)
    {
        var d = TSql.Name(distribution);
        return $"""
            SELECT 'SNAPSHOT' AS agent, a.publication, a.publisher_db, '' AS subscriber_db, {RunStatus} AS status, ISNULL(h.comments, '') AS message, CONVERT(varchar(19), h.time, 120) AS time, '' AS pending, a.name AS job
            FROM {d}.dbo.MSsnapshot_agents a OUTER APPLY (SELECT TOP (1) runstatus, comments, time FROM {d}.dbo.MSsnapshot_history WHERE agent_id = a.id ORDER BY time DESC, timestamp DESC) h
            UNION ALL
            SELECT 'LOG READER', ISNULL(a.publication, ''), a.publisher_db, '', {RunStatus}, ISNULL(h.comments, ''), CONVERT(varchar(19), h.time, 120), '', a.name
            FROM {d}.dbo.MSlogreader_agents a OUTER APPLY (SELECT TOP (1) runstatus, comments, time FROM {d}.dbo.MSlogreader_history WHERE agent_id = a.id ORDER BY time DESC, timestamp DESC) h
            UNION ALL
            SELECT 'DISTRIBUTION', a.publication, a.publisher_db, a.subscriber_db, {RunStatus}, ISNULL(h.comments, ''), CONVERT(varchar(19), h.time, 120),
              CAST((SELECT COUNT(*) FROM {d}.dbo.MSrepl_commands c WHERE c.publisher_database_id = a.publisher_database_id AND c.xact_seqno > ISNULL(h.xact_seqno, 0x00)) AS varchar(20)), a.name
            FROM {d}.dbo.MSdistribution_agents a OUTER APPLY (SELECT TOP (1) runstatus, comments, time, xact_seqno FROM {d}.dbo.MSdistribution_history WHERE agent_id = a.id ORDER BY time DESC, timestamp DESC) h
            WHERE a.subscriber_id >= 0
            ORDER BY publication, agent;
            """;
    }

    /// <summary>The name a query uses for the distribution database when it is looked up as the query runs.</summary>
    public const string ThisDistributor = "__distribution__";

    /// <summary>
    /// A query run against the server's distribution database, whatever its name: <see cref="ThisDistributor"/> in it
    /// (as a quoted name) becomes the database the server distributes from.
    /// </summary>
    public static string OnDistributor(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return $"""
            DECLARE @distribution sysname = (SELECT TOP (1) name FROM sys.databases WHERE is_distributor = 1 ORDER BY name);
            DECLARE @sql nvarchar(max) = REPLACE({L(query)}, N'{TSql.Name(ThisDistributor)}', QUOTENAME(@distribution));
            EXEC (@sql);
            """;
    }

    /// <summary>The distribution agent's job of a push subscription (looked up in the distribution database).</summary>
    public static string DistributionJob(string publisherDatabase, string publication, string subscriberDatabase) => OnDistributor($"""
        SELECT TOP (1) name FROM {TSql.Name(ThisDistributor)}.dbo.MSdistribution_agents
        WHERE publisher_db = {L(publisherDatabase)} AND publication = {L(publication)} AND subscriber_db = {L(subscriberDatabase)} ORDER BY id
        """);

    /// <summary>Starts the distribution agent of a push subscription, which brings the subscription up to date.</summary>
    public static string Synchronize(string publisherDatabase, string publication, string subscriberDatabase) => $"""
        CREATE TABLE #job (name sysname NOT NULL);
        INSERT #job EXEC ({L(DistributionJob(publisherDatabase, publication, subscriberDatabase))});
        DECLARE @job sysname = (SELECT TOP (1) name FROM #job);
        DROP TABLE #job;
        EXEC msdb.dbo.sp_start_job @job_name = @job;
        """;

    /// <summary>The history of the agents of a publication, newest first.</summary>
    public static string History(string distribution, string publication)
    {
        var d = TSql.Name(distribution);
        var p = L(publication);
        return $"""
            SELECT TOP (200) agent, status, message, time FROM (
              SELECT 'SNAPSHOT' AS agent, {RunStatus} AS status, h.comments AS message, CONVERT(varchar(19), h.time, 120) AS time, h.time AS at
              FROM {d}.dbo.MSsnapshot_history h JOIN {d}.dbo.MSsnapshot_agents a ON a.id = h.agent_id WHERE a.publication = {p}
              UNION ALL
              SELECT 'DISTRIBUTION', {RunStatus}, h.comments, CONVERT(varchar(19), h.time, 120), h.time
              FROM {d}.dbo.MSdistribution_history h JOIN {d}.dbo.MSdistribution_agents a ON a.id = h.agent_id WHERE a.publication = {p} AND a.subscriber_id >= 0
            ) x ORDER BY at DESC;
            """;
    }
}
