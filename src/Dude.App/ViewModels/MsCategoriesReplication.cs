using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Replication in the SQL Server administration tab: the server made its own distributor, snapshot and transactional
/// publications of a database with their articles, push subscriptions with their distribution agents, and the replication
/// monitor (every agent's last status and the history of a publication).
/// </summary>
public static partial class MsCategories
{
    private const string Distributor = """
        SELECT db.name, ISNULL(s.data_source, '') AS distributor, CONCAT(SUSER_SNAME(db.owner_sid), '') AS owner
        FROM sys.databases db LEFT JOIN sys.servers s ON s.name = N'repl_distributor' WHERE db.is_distributor = 1 ORDER BY db.name
        """;

    private static IEnumerable<MsCategory> Replication() =>
    [
        new("distribution", false, Distributor)
        {
            New = _ => Task.FromResult(Distribution()),
            Actions =
            [
                new("Ms.A.ReplicationMonitor") { Query = (_, r) => Dude.Tools.SqlServer.Replication.Monitor(r.Name) },
                new("Ms.A.DisableDistribution") { Run = (_, r) => Dude.Tools.SqlServer.Replication.DisableDistribution(r.Name) },
            ],
        },
        new("publications", true, """
            IF OBJECT_ID(N'dbo.syspublications') IS NULL SELECT TOP (0) CAST(N'' AS sysname) AS name
            ELSE EXEC (N'SELECT p.name, CASE p.repl_freq WHEN 0 THEN ''TRANSACTIONAL'' ELSE ''SNAPSHOT'' END AS type,
              CASE p.status WHEN 1 THEN ''ACTIVE'' ELSE ''INACTIVE'' END AS status,
              ISNULL(STUFF((SELECT N'', '' + a.name FROM dbo.sysarticles a WHERE a.pubid = p.pubid ORDER BY a.name FOR XML PATH('''')), 1, 2, N''''), N'''') AS articles
              FROM dbo.syspublications p ORDER BY p.name');
            """)
        {
            New = Publication,
            Actions =
            [
                new("Ms.A.StartSnapshot") { Run = (_, r) => [Dude.Tools.SqlServer.Replication.StartSnapshot(r.Name)] },
                new("Agent.History") { Query = (_, r) => Dude.Tools.SqlServer.Replication.OnDistributor(Dude.Tools.SqlServer.Replication.History(Dude.Tools.SqlServer.Replication.ThisDistributor, r.Name)) },
                Drop with { Run = (vm, r) => Dude.Tools.SqlServer.Replication.DropPublication(vm.Database!, r.Name) },
            ],
        },
        new("subscriptions", true, """
            IF OBJECT_ID(N'dbo.syssubscriptions') IS NULL SELECT TOP (0) CAST(N'' AS sysname) AS name
            ELSE EXEC (N'SELECT DISTINCT CONCAT(p.name, N'' -> '', s.srvname, N''.'', s.dest_db) AS name, p.name AS publication, s.srvname AS subscriber, s.dest_db AS subscriber_db,
              CASE s.status WHEN 0 THEN ''INACTIVE'' WHEN 1 THEN ''SUBSCRIBED'' ELSE ''ACTIVE'' END AS status
              FROM dbo.syssubscriptions s JOIN dbo.sysarticles a ON a.artid = s.artid JOIN dbo.syspublications p ON p.pubid = a.pubid
              WHERE s.srvid >= 0 ORDER BY 1');
            """)
        {
            New = Subscription,
            Actions =
            [
                new("Ms.A.Synchronize")
                {
                    Run = (vm, r) => [Dude.Tools.SqlServer.Replication.Synchronize(vm.Database!, r["publication"], r["subscriber_db"])],
                },
                Drop with { Run = (_, r) => [Dude.Tools.SqlServer.Replication.DropSubscription(r["publication"], r["subscriber"], r["subscriber_db"])] },
            ],
        },
    ];

    /// <summary>The fields of an agent's sign-in: empty login for Windows authentication.</summary>
    private static MsField[] AgentLogin() => [Text("login", "Ms.F.AgentLogin"), Secret("password", "DataSource.Password").When(t => t["login"].Length > 0)];

    private static ReplicationLogin LoginOf(MsTask t) => new(t["login"], t["password"]);

    private static MsTask Distribution() => new(string.Empty, "master", t => t["database"].Length == 0 || t["distributor_password"].Length == 0 ? []
        : Dude.Tools.SqlServer.Replication.ConfigureDistribution(t["database"], t["data"], t["snapshots"], t["distributor_password"], LoginOf(t)),
        [
            Text("database", "Ms.F.DistributionDatabase", "distribution"),
            Text("data", "Ms.F.DataFolder", "/var/opt/mssql/data"),
            Text("snapshots", "Ms.F.SnapshotFolder", "/var/opt/mssql/data/ReplData"),
            Secret("distributor_password", "Ms.F.DistributorPassword"),
            .. AgentLogin(),
        ])
    {
        Hint = Loc.Instance["Ms.H.Distribution"],
    };

    private static async Task<MsTask> Publication(MsAdminViewModel vm)
    {
        var tables = await vm.NamesAsync("""
            SELECT CONCAT(s.name, '.', t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0 AND OBJECTPROPERTY(t.object_id, 'TableHasPrimaryKey') = 1 ORDER BY 1
            """, vm.Database).ConfigureAwait(true);
        var database = vm.Database;
        return new MsTask(string.Empty, database, t => t["name"].Length == 0 || !t.Ticked("articles").Any() ? []
            : Dude.Tools.SqlServer.Replication.CreatePublication(new PublicationPlan(database!, t["name"], t["type"] == "TRANSACTIONAL", [.. t.Ticked("articles").Select(i => i.Name)], LoginOf(t))),
            [
                Text("name", "DataSource.Name"),
                Choice("type", "Ms.F.PublicationType", ["SNAPSHOT", "TRANSACTIONAL"]),
                Items("articles", "Ms.F.Articles", tables),
                .. AgentLogin(),
            ])
        {
            Hint = Loc.Instance["Ms.H.Publication"],
        };
    }

    private static async Task<MsTask> Subscription(MsAdminViewModel vm)
    {
        var publications = await vm.NamesAsync("IF OBJECT_ID(N'dbo.syspublications') IS NOT NULL EXEC (N'SELECT name FROM dbo.syspublications ORDER BY name');", vm.Database).ConfigureAwait(true);
        var databases = await vm.NamesAsync("SELECT name FROM sys.databases WHERE database_id > 4 AND is_distributor = 0 ORDER BY name").ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => t["publication"].Length == 0 || t["database"].Length == 0 ? []
            : Dude.Tools.SqlServer.Replication.CreateSubscription(new SubscriptionPlan(t["publication"], t["subscriber"], t["database"], LoginOf(t), t["schedule"])),
            [
                Choice("publication", "Ms.F.Publication", publications),
                Text("subscriber", "Ms.F.Subscriber"),
                Choice("database", "Ms.F.SubscriptionDatabase", databases),
                Choice("schedule", "Ms.F.Schedule", Dude.Tools.SqlServer.Replication.Schedules.Keys),
                .. AgentLogin(),
            ])
        {
            Hint = Loc.Instance["Ms.H.Subscription"],
        };
    }
}
