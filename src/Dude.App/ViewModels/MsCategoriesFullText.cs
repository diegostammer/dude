using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Full-text search in the SQL Server administration tab: catalogs made, changed (accent sensitivity, default, owner),
/// rebuilt, reorganized and dropped; full-text indexes made on a table's columns, enabled, disabled, their change
/// tracking set, populated (full, incremental or from tracked changes) and stopped; and populations scheduled as Agent
/// jobs, for one index or a whole catalog.
/// </summary>
public static partial class MsCategories
{
    /// <summary>The kinds of population ALTER FULLTEXT INDEX … START starts.</summary>
    internal static readonly string[] Populations = ["FULL", "INCREMENTAL", "UPDATE"];

    /// <summary>The start of the name of the Agent jobs that populate full-text indexes on a schedule.</summary>
    internal const string FullTextJob = "Full-text population: ";

    /// <summary>The population state of a catalog (FULLTEXTCATALOGPROPERTY's PopulateStatus) as words.</summary>
    private const string CatalogStatus = """
        CASE FULLTEXTCATALOGPROPERTY(c.name, 'PopulateStatus') WHEN 0 THEN 'IDLE' WHEN 1 THEN 'FULL POPULATION' WHEN 2 THEN 'PAUSED' WHEN 3 THEN 'THROTTLED'
          WHEN 4 THEN 'RECOVERING' WHEN 5 THEN 'SHUTDOWN' WHEN 6 THEN 'INCREMENTAL POPULATION' WHEN 7 THEN 'BUILDING INDEX' WHEN 8 THEN 'DISK FULL' WHEN 9 THEN 'CHANGE TRACKING' ELSE '' END
        """;

    private static IEnumerable<MsCategory> FullTextCategories() =>
    [
        new("fulltext-catalogs", true, $"""
            SELECT c.name, CASE c.is_default WHEN 1 THEN 'DEFAULT' ELSE '' END AS is_default,
              CASE c.is_accent_sensitivity_on WHEN 1 THEN 'ACCENT_SENSITIVITY = ON' ELSE 'ACCENT_SENSITIVITY = OFF' END AS accent,
              ISNULL(USER_NAME(c.principal_id), '') AS owner, {CatalogStatus} AS status,
              CAST(FULLTEXTCATALOGPROPERTY(c.name, 'ItemCount') AS int) AS items,
              (SELECT COUNT(*) FROM sys.fulltext_indexes i WHERE i.fulltext_catalog_id = c.fulltext_catalog_id) AS indexes,
              CASE WHEN EXISTS (SELECT 1 FROM msdb.dbo.sysjobs j WHERE j.name = N'{FullTextJob}' + DB_NAME() + N'.' + c.name) THEN 'SCHEDULED' ELSE '' END AS schedule
            FROM sys.fulltext_catalogs c ORDER BY c.name
            """)
        {
            New = vm => Catalog(vm, null),
            Actions =
            [
                new("Properties.Title") { Form = Catalog },
                new("Design.Action.rebuild") { Run = (_, r) => [$"ALTER FULLTEXT CATALOG {Q(r.Name)} REBUILD;"] },
                new("Design.Action.reorganize") { Run = (_, r) => [$"ALTER FULLTEXT CATALOG {Q(r.Name)} REORGANIZE;"] },
                new("Ms.A.MakeDefault") { When = r => r["is_default"] != "DEFAULT", Run = (_, r) => [$"ALTER FULLTEXT CATALOG {Q(r.Name)} AS DEFAULT;"] },
                new("Ms.A.Populate") { When = r => r["indexes"] != "0", Form = (vm, r) => Task.FromResult(Populate(vm.Database!, r.Name, catalog: true, scheduled: false)) },
                new("Ms.A.SchedulePopulation") { When = r => r["indexes"] != "0", Form = (vm, r) => Task.FromResult(Populate(vm.Database!, r.Name, catalog: true, scheduled: true)) },
                new("Ms.A.Unschedule") { When = r => r["schedule"] == "SCHEDULED", Run = (vm, r) => [Unschedule(vm.Database!, r.Name)] },
                Drop with { Run = (_, r) => [$"DROP FULLTEXT CATALOG {Q(r.Name)};"] },
            ],
        },
        new("fulltext-indexes", true, $"""
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name) AS name, c.name AS catalog, k.name AS key_index,
              (SELECT STRING_AGG(COL_NAME(ic.object_id, ic.column_id), ', ') FROM sys.fulltext_index_columns ic WHERE ic.object_id = i.object_id) AS columns,
              i.change_tracking_state_desc AS change_tracking, CASE i.is_enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              CASE WHEN i.stoplist_id IS NULL THEN 'OFF' WHEN i.stoplist_id = 0 THEN 'SYSTEM' ELSE ISNULL(s.name, '') END AS stoplist,
              CASE OBJECTPROPERTYEX(i.object_id, 'TableFulltextPopulateStatus') WHEN 0 THEN 'IDLE' WHEN 1 THEN 'FULL POPULATION' WHEN 2 THEN 'INCREMENTAL POPULATION'
                WHEN 3 THEN 'PROPAGATING TRACKED CHANGES' WHEN 4 THEN 'BACKGROUND UPDATE' WHEN 5 THEN 'THROTTLED OR PAUSED' ELSE '' END AS population,
              CAST(OBJECTPROPERTYEX(i.object_id, 'TableFulltextItemCount') AS int) AS items,
              CASE WHEN EXISTS (SELECT 1 FROM msdb.dbo.sysjobs j WHERE j.name = N'{FullTextJob}' + DB_NAME() + N'.' + SCHEMA_NAME(t.schema_id) + N'.' + t.name) THEN 'SCHEDULED' ELSE '' END AS schedule
            FROM sys.fulltext_indexes i JOIN sys.tables t ON t.object_id = i.object_id
            JOIN sys.fulltext_catalogs c ON c.fulltext_catalog_id = i.fulltext_catalog_id
            JOIN sys.indexes k ON k.object_id = i.object_id AND k.index_id = i.unique_index_id
            LEFT JOIN sys.fulltext_stoplists s ON s.stoplist_id = i.stoplist_id
            ORDER BY 1
            """)
        {
            New = vm => FullTextIndex(vm, null),
            Actions =
            [
                new("Ms.A.Populate") { When = r => Is(r, "state", "ENABLED"), Form = (vm, r) => Task.FromResult(Populate(vm.Database!, r.Name, catalog: false, scheduled: false)) },
                new("Ms.A.StopPopulation") { Run = (_, r) => [$"ALTER FULLTEXT INDEX ON {Qualified(r.Name)} STOP POPULATION;"] },
                new("Ms.A.ChangeTracking") { Form = (vm, r) => Task.FromResult(ChangeTracking(vm, r)) },
                new("Ms.A.SchedulePopulation") { Form = (vm, r) => Task.FromResult(Populate(vm.Database!, r.Name, catalog: false, scheduled: true)) },
                new("Ms.A.Unschedule") { When = r => r["schedule"] == "SCHEDULED", Run = (vm, r) => [Unschedule(vm.Database!, r.Name)] },
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER FULLTEXT INDEX ON {Qualified(r.Name)} ENABLE;"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER FULLTEXT INDEX ON {Qualified(r.Name)} DISABLE;"] },
                Drop with { Run = (_, r) => [$"DROP FULLTEXT INDEX ON {Qualified(r.Name)};"] },
            ],
        },
    ];

    /// <summary>A new catalog (row null) or a catalog's properties: accent sensitivity (a rebuild), default, owner.</summary>
    private static async Task<MsTask> Catalog(MsAdminViewModel vm, MsRow? row)
    {
        var owners = await vm.NamesAsync("SELECT name FROM sys.database_principals WHERE type IN ('S','U','G','R','E','X') AND name NOT IN ('guest', 'INFORMATION_SCHEMA', 'sys', 'public') ORDER BY name").ConfigureAwait(true);
        return CatalogForm(vm.Database, owners, row);
    }

    internal static MsTask CatalogForm(string? database, IReadOnlyList<string> owners, MsRow? row) =>
        new(string.Empty, database, t =>
        {
            var name = row?.Name ?? t["name"];
            var accent = $"ACCENT_SENSITIVITY = {t["accent"]}";
            if (name.Length == 0)
            {
                return [];
            }

            if (row is null)
            {
                var owner = t["owner"].Length > 0 ? $" AUTHORIZATION {Q(t["owner"])}" : string.Empty;
                return [$"CREATE FULLTEXT CATALOG {Q(name)} WITH {accent}{(t.On("default") ? " AS DEFAULT" : string.Empty)}{owner};"];
            }

            return
            [
                .. Changed(t, "accent") ? new[] { $"ALTER FULLTEXT CATALOG {Q(name)} REBUILD WITH {accent};" } : [],
                .. Changed(t, "default") && t.On("default") ? new[] { $"ALTER FULLTEXT CATALOG {Q(name)} AS DEFAULT;" } : [],
                .. Changed(t, "owner") && t["owner"].Length > 0 ? new[] { $"ALTER AUTHORIZATION ON FULLTEXT CATALOG::{Q(name)} TO {Q(t["owner"])};" } : [],
            ];
        },
        [
            .. row is null ? [Text("name", "DataSource.Name")] : Array.Empty<MsField>(),
            Choice("accent", "ACCENT_SENSITIVITY", ["ON", "OFF"], row is null || row["accent"].EndsWith("ON", StringComparison.Ordinal) ? "ON" : "OFF"),
            Check("default", "AS DEFAULT", row?["is_default"] == "DEFAULT"),
            Choice("owner", "AUTHORIZATION", ["", .. owners], row?["owner"] ?? string.Empty),
        ])
        {
            Hint = Loc.Instance["Ms.H.FullText"],
        };

    /// <summary>A full-text index on a table: the table (given, or chosen), its key index, the catalog, the columns and how changes are tracked.</summary>
    private static async Task<MsTask> FullTextIndex(MsAdminViewModel vm, string? table)
    {
        var tables = table is null ? await vm.NamesAsync(Tables).ConfigureAwait(true) : [table];

        // Unique, single-column, non-nullable indexes are what a full-text index can key on; text-like columns are what it indexes.
        var keys = await vm.TableAsync("""
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name), i.name FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id
            WHERE i.is_unique = 1 AND i.is_disabled = 0 AND i.has_filter = 0 AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0) = 1
              AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND c.is_nullable = 1)
            ORDER BY 1, 2
            """).ConfigureAwait(true);
        var columns = await vm.TableAsync("""
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name), c.name FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
            WHERE TYPE_NAME(c.system_type_id) IN ('char', 'varchar', 'nchar', 'nvarchar', 'text', 'ntext', 'xml', 'varbinary', 'image') ORDER BY 1, c.column_id
            """).ConfigureAwait(true);
        var catalogs = await vm.NamesAsync("SELECT name FROM sys.fulltext_catalogs ORDER BY is_default DESC, name").ConfigureAwait(true);
        var stoplists = await vm.NamesAsync("SELECT name FROM sys.fulltext_stoplists ORDER BY name").ConfigureAwait(true);
        return FullTextIndexForm(vm.Database, tables, keys, columns, catalogs, stoplists);
    }

    internal static MsTask FullTextIndexForm(string? database, IReadOnlyList<string> tables, TextTable keys, TextTable columns, IReadOnlyList<string> catalogs, IReadOnlyList<string> stoplists)
    {
        IReadOnlyList<string> Of(TextTable table, string name) => [.. table.Rows.Where(r => r[0] == name).Select(r => r[1])];
        return new MsTask(string.Empty, database, t =>
        {
            var ticked = t.Ticked("columns").Select(i => i.Name).ToList();
            if (t["table"].Length == 0 || t["key"].Length == 0 || ticked.Count == 0)
            {
                return [];
            }

            var language = t["language"].Length > 0 ? $" LANGUAGE {(int.TryParse(t["language"], out var lcid) ? $"{lcid}" : S(t["language"]))}" : string.Empty;
            var catalog = t["catalog"].Length > 0 ? $" ON {Q(t["catalog"])}" : string.Empty;
            var stoplist = t["stoplist"] switch { "SYSTEM" => "SYSTEM", "OFF" => "OFF", var name => Q(name) };
            return [$"CREATE FULLTEXT INDEX ON {Qualified(t["table"])} ({string.Join(", ", ticked.Select(c => Q(c) + language))}) KEY INDEX {Q(t["key"])}{catalog} WITH (CHANGE_TRACKING = {t["tracking"]}, STOPLIST = {stoplist});"];
        },
        [
            Choice("table", "Import.Table", tables),
            Choice("key", "KEY INDEX", []).OptionsFrom(t => Of(keys, t["table"])),
            Items("columns", "Ms.F.Columns", []).ItemsFrom(t => Of(columns, t["table"])),
            Text("language", "LANGUAGE"),
            Choice("catalog", "ON", ["", .. catalogs], catalogs.FirstOrDefault() ?? string.Empty),
            Choice("tracking", "CHANGE_TRACKING", ["AUTO", "MANUAL", "OFF", "OFF, NO POPULATION"]),
            Choice("stoplist", "STOPLIST", ["SYSTEM", "OFF", .. stoplists]),
        ])
        {
            Hint = Loc.Instance["Ms.H.FullText"],
        };
    }

    /// <summary>How an index follows changes to its table: AUTO, MANUAL (applied by an update population) or OFF.</summary>
    internal static MsTask ChangeTracking(MsAdminViewModel vm, MsRow row) =>
        new(string.Empty, vm.Database, t => Changed(t, "tracking") ? [$"ALTER FULLTEXT INDEX ON {Qualified(row.Name)} SET CHANGE_TRACKING = {t["tracking"]};"] : [],
            [Choice("tracking", "CHANGE_TRACKING", ["AUTO", "MANUAL", "OFF"], row["change_tracking"])]);

    /// <summary>
    /// A population of an index, or of every index of a catalog, started now or by an Agent job on a schedule (named after
    /// the index or the catalog). A catalog's indexes are looked up when the statement runs, so a job covers the indexes
    /// added to it later.
    /// </summary>
    internal static MsTask Populate(string database, string name, bool catalog, bool scheduled)
    {
        string Start(string kind) => catalog
            ? $"""
                DECLARE @sql nvarchar(max) = N'';
                SELECT @sql += N'ALTER FULLTEXT INDEX ON ' + QUOTENAME(SCHEMA_NAME(t.schema_id)) + N'.' + QUOTENAME(t.name) + N' START {kind} POPULATION;'
                FROM sys.fulltext_indexes i JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.fulltext_catalogs c ON c.fulltext_catalog_id = i.fulltext_catalog_id
                WHERE c.name = {S(name)};
                EXEC sys.sp_executesql @sql;
                """
            : $"ALTER FULLTEXT INDEX ON {Qualified(name)} START {kind} POPULATION;";
        return new MsTask(string.Empty, scheduled ? "msdb" : database, t =>
        {
            if (!scheduled)
            {
                return [Start(t["kind"])];
            }

            var job = new JobDefinition { Name = FullTextJob + database + "." + name, Description = FullTextJob.TrimEnd(' ', ':'), Category = "Full-Text" };
            job.Steps.Add(new JobStep { Name = t["kind"], Command = Start(t["kind"]), Database = database, OnSuccess = StepAction.QuitWithSuccess, OnFailure = StepAction.QuitWithFailure });
            job.Schedules.Add(new JobSchedule
            {
                Name = job.Name,
                Frequency = t["schedule"] switch { "ONCE" => ScheduleFrequency.Once, "WEEKLY" => ScheduleFrequency.Weekly, _ => ScheduleFrequency.Daily },
                StartTime = TimeSpan.TryParse(t["at"], System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : TimeSpan.FromHours(2),
            });
            return [Unschedule(database, name), SqlAgent.SaveJob(job)];
        },
        [
            Choice("kind", "POPULATION", Populations),
            .. scheduled ? [Choice("schedule", "Ms.F.Schedule", ["DAILY", "WEEKLY", "ONCE"]), Text("at", "Ms.F.At", "02:00")] : Array.Empty<MsField>(),
        ])
        {
            Hint = Loc.Instance["Ms.H.FullText"],
        };
    }

    /// <summary>Removes the Agent job that populates an index or a catalog on a schedule, when there is one.</summary>
    internal static string Unschedule(string database, string name) =>
        $"IF EXISTS (SELECT 1 FROM msdb.dbo.sysjobs WHERE name = {S(FullTextJob + database + "." + name)}) EXEC msdb.dbo.sp_delete_job @job_name = {S(FullTextJob + database + "." + name)};";
}
