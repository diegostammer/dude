using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// Server and database properties in the SQL Server administration tab: the server's configuration options and its
/// main settings (memory, processors, connections, database defaults), a database's options, files, filegroups,
/// database scoped configuration and extended properties.
/// </summary>
public static partial class MsCategories
{
    /// <summary>The server settings the server properties form edits, with the sp_configure option behind each.</summary>
    internal static readonly (string Key, string Option)[] ServerSettings =
    [
        ("min_memory", "min server memory (MB)"),
        ("max_memory", "max server memory (MB)"),
        ("max_dop", "max degree of parallelism"),
        ("cost_threshold", "cost threshold for parallelism"),
        ("user_connections", "user connections"),
        ("remote_timeout", "remote query timeout (s)"),
        ("fill_factor", "fill factor (%)"),
        ("backup_compression", "backup compression default"),
        ("backup_checksum", "backup checksum default"),
        ("contained", "contained database authentication"),
        ("remote_admin", "remote admin connections"),
    ];

    private static IEnumerable<MsCategory> ServerProperties() =>
    [
        new("configuration", false, """
            SELECT name, CAST(value AS nvarchar(30)) AS value, CAST(value_in_use AS nvarchar(30)) AS in_use, CAST(minimum AS nvarchar(30)) AS minimum,
              CAST(maximum AS nvarchar(30)) AS maximum, CASE is_advanced WHEN 1 THEN 'ADVANCED' ELSE '' END AS advanced, CASE is_dynamic WHEN 1 THEN 'RECONFIGURE' ELSE 'RESTART' END AS applies
            FROM sys.configurations ORDER BY name
            """)
        {
            Actions = [new("Ms.A.SetValue") { Form = (_, r) => Task.FromResult(Configure(r)) }],
            Tools = [new MsTool("Ms.A.ServerProperties") { Form = ServerForm }],
        },
    ];

    private static MsTask Configure(MsRow row) =>
        new(string.Empty, "master", t => t["value"].Length == 0 || t["value"] == row["value"] ? [] :
            [
                .. row["advanced"] == "ADVANCED" ? new[] { "EXEC sp_configure 'show advanced options', 1; RECONFIGURE;" } : [],
                $"EXEC sp_configure {S(row.Name)}, {Number(t["value"], 0)}; RECONFIGURE;",
            ],
            [Text("value", "Ms.F.Value", row["value"])])
        { Hint = $"{row["minimum"]} – {row["maximum"]} · {row["applies"]}" };

    /// <summary>The server's main settings on one form, each written with sp_configure when changed.</summary>
    private static async Task<MsTask> ServerForm(MsAdminViewModel vm)
    {
        var options = string.Join(", ", ServerSettings.Select(s => S(s.Option)));
        var values = (await vm.TableAsync($"SELECT name, CAST(value AS nvarchar(30)) FROM sys.configurations WHERE name IN ({options})", "master").ConfigureAwait(true))
            .Rows.ToDictionary(r => r[0], r => r[1]);
        var facts = await vm.TableAsync("""
            SELECT CAST(SERVERPROPERTY('IsIntegratedSecurityOnly') AS int), cpu_count, CAST(physical_memory_kb / 1024 AS bigint),
              CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000))
            FROM sys.dm_os_sys_info
            """, "master").ConfigureAwait(true);
        var f = facts.Rows[0];
        string Value(string option) => values[option]; // asked only for the options the server has
        var flags = new HashSet<string> { "backup_compression", "backup_checksum", "contained", "remote_admin" };
        return new MsTask(string.Empty, "master", t =>
        {
            var changed = ServerSettings.Where(s => values.ContainsKey(s.Option) && Changed(t, s.Key)).ToList();
            return changed.Count == 0 ? [] :
            [
                "EXEC sp_configure 'show advanced options', 1; RECONFIGURE;",
                .. changed.Select(s => $"EXEC sp_configure {S(s.Option)}, {(flags.Contains(s.Key) ? (t.On(s.Key) ? 1 : 0) : Number(t[s.Key], 0))};"),
                "RECONFIGURE;",
            ];
        },
        [.. ServerSettings.Where(s => values.ContainsKey(s.Option)).Select(s => flags.Contains(s.Key) ? Check(s.Key, s.Option, Value(s.Option) == "1") : Text(s.Key, s.Option, Value(s.Option)))])
        {
            // What the form cannot change from T-SQL, shown for reference.
            Hint = $"{(f[0] == "1" ? "Windows" : "SQL Server + Windows")} · CPU {f[1]} · RAM {f[2]} MB · {f[3]} · {f[4]} · {f[5]}",
        };
    }

    private static IEnumerable<MsCategory> DatabaseProperties() =>
    [
        new("files", true, """
            SELECT f.name, f.type_desc AS type, ISNULL(g.name, '') AS filegroup, f.physical_name AS path, f.size / 128 AS size_mb,
              CASE f.is_percent_growth WHEN 1 THEN CONCAT(f.growth, '%') ELSE CONCAT(f.growth / 128, ' MB') END AS growth,
              CASE f.max_size WHEN -1 THEN 'UNLIMITED' WHEN 0 THEN 'NONE' ELSE CONCAT(CAST(f.max_size AS bigint) / 128, ' MB') END AS max_size
            FROM sys.database_files f LEFT JOIN sys.filegroups g ON g.data_space_id = f.data_space_id ORDER BY f.file_id
            """)
        {
            New = NewFile,
            Actions =
            [
                new("Properties.Title") { Form = (vm, r) => Task.FromResult(FileSize(vm, r)) },
                Drop with { Run = (vm, r) => [$"DBCC SHRINKFILE ({S(r.Name)}, EMPTYFILE);", $"ALTER DATABASE {Q(vm.Database!)} REMOVE FILE {Q(r.Name)};"] },
            ],
        },
        new("filegroups", true, """
            SELECT g.name, g.type_desc AS type, CASE g.is_default WHEN 1 THEN 'DEFAULT' ELSE '' END AS is_default, CASE g.is_read_only WHEN 1 THEN 'READ_ONLY' ELSE '' END AS read_only,
              (SELECT COUNT(*) FROM sys.database_files f WHERE f.data_space_id = g.data_space_id) AS files
            FROM sys.filegroups g ORDER BY g.data_space_id
            """)
        {
            New = vm => Task.FromResult(new MsTask(string.Empty, vm.Database, t => t["name"].Length == 0 ? [] :
                [$"ALTER DATABASE {Q(vm.Database!)} ADD FILEGROUP {Q(t["name"])}{(t["contains"].Length > 0 ? " CONTAINS " + t["contains"] : string.Empty)};"],
                [Text("name", "DataSource.Name"), Choice("contains", "CONTAINS", [string.Empty, "FILESTREAM", "MEMORY_OPTIMIZED_DATA"])])),
            Actions =
            [
                new("Ms.A.MakeDefault") { When = r => r["is_default"] != "DEFAULT" && r["type"] == "ROWS_FILEGROUP", Run = (vm, r) => [$"ALTER DATABASE {Q(vm.Database!)} MODIFY FILEGROUP {Q(r.Name)} DEFAULT;"] },
                new("Ms.A.ReadOnly") { When = r => r["read_only"] != "READ_ONLY" && r.Name != "PRIMARY" && r["files"] != "0", Run = (vm, r) => [$"ALTER DATABASE {Q(vm.Database!)} MODIFY FILEGROUP {Q(r.Name)} READ_ONLY;"] },
                new("Ms.A.ReadWrite") { When = r => r["read_only"] == "READ_ONLY", Run = (vm, r) => [$"ALTER DATABASE {Q(vm.Database!)} MODIFY FILEGROUP {Q(r.Name)} READ_WRITE;"] },
                Drop with { When = r => r.Name != "PRIMARY" && r["files"] == "0", Run = (vm, r) => [$"ALTER DATABASE {Q(vm.Database!)} REMOVE FILEGROUP {Q(r.Name)};"] },
            ],
        },
        new("scoped-configuration", true, """
            SELECT name, ISNULL(CAST(value AS nvarchar(200)), '') AS value, ISNULL(CAST(value_for_secondary AS nvarchar(200)), '') AS secondary
            FROM sys.database_scoped_configurations ORDER BY name
            """)
        {
            Actions = [new("Ms.A.SetValue") { Form = (vm, r) => Task.FromResult(Scoped(vm, r)) }],
            Tools = [new MsTool("Ms.A.ClearPlans") { Form = vm => Task.FromResult(new MsTask(string.Empty, vm.Database, _ => ["ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;"])) }],
        },
        new("extended-properties", true, """
            SELECT p.name, CAST(p.value AS nvarchar(4000)) AS value FROM sys.extended_properties p WHERE p.class = 0 ORDER BY p.name
            """)
        {
            New = vm => Task.FromResult(ExtendedProperty(vm, null)),
            Actions =
            [
                new("Properties.Title") { Form = (vm, r) => Task.FromResult(ExtendedProperty(vm, r)) },
                Drop with { Run = (_, r) => [$"EXEC sys.sp_dropextendedproperty @name = {S(r.Name)};"] },
            ],
        },
    ];

    private static async Task<MsTask> NewFile(MsAdminViewModel vm)
    {
        var groups = await vm.NamesAsync("SELECT name FROM sys.filegroups WHERE type = 'FG' ORDER BY data_space_id").ConfigureAwait(true);
        var folder = await vm.ValueAsync("SELECT LEFT(physical_name, LEN(physical_name) - CHARINDEX(CASE WHEN physical_name LIKE '%\\%' THEN '\\' ELSE '/' END, REVERSE(physical_name)) + 1) FROM sys.database_files WHERE file_id = 1").ConfigureAwait(true);
        var database = vm.Database!;
        return new MsTask(string.Empty, database, t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var log = t["type"] == "LOG";
            var path = t["path"].Length > 0 ? t["path"] : $"{folder}{database}_{t["name"]}{(log ? ".ldf" : ".ndf")}";
            var max = Number(t["max_size"], 0) > 0 ? $", MAXSIZE = {Number(t["max_size"], 0)}MB" : string.Empty;
            return [$"ALTER DATABASE {Q(database)} ADD {(log ? "LOG FILE" : "FILE")} (NAME = {S(t["name"])}, FILENAME = {S(path)}, SIZE = {Number(t["size"], 8)}MB, FILEGROWTH = {Number(t["growth"], 64)}MB{max}){(log ? string.Empty : $" TO FILEGROUP {Q(t["filegroup"])}")};"];
        },
        [
            Text("name", "DataSource.Name"),
            Choice("type", "Properties.Kind", ["ROWS", "LOG"]),
            Choice("filegroup", "TO FILEGROUP", groups, "PRIMARY").When(t => t["type"] == "ROWS"),
            Text("path", "FILENAME"),
            Text("size", "SIZE (MB)", "8"),
            Text("growth", "FILEGROWTH (MB)", "64"),
            Text("max_size", "MAXSIZE (MB)"),
        ]);
    }

    private static MsTask FileSize(MsAdminViewModel vm, MsRow row)
    {
        var database = vm.Database!;
        var size = row["size_mb"];
        return new MsTask(string.Empty, database, t =>
        {
            List<string> settings = [];
            if (Number(t["size"], 0) > Number(size, 0))
            {
                settings.Add($"SIZE = {Number(t["size"], 0)}MB");
            }

            if (Changed(t, "growth"))
            {
                settings.Add($"FILEGROWTH = {t["growth"]}");
            }

            if (Changed(t, "max_size"))
            {
                settings.Add($"MAXSIZE = {(t["max_size"] == "UNLIMITED" ? "UNLIMITED" : $"{Number(t["max_size"].Replace(" MB", string.Empty, StringComparison.Ordinal), 0)}MB")}");
            }

            return [.. settings.Select(s => $"ALTER DATABASE {Q(database)} MODIFY FILE (NAME = {S(row.Name)}, {s});")];
        },
        [
            Text("size", "SIZE (MB)", size),
            Text("growth", "FILEGROWTH", row["growth"].Replace(" ", string.Empty, StringComparison.Ordinal)),
            Text("max_size", "MAXSIZE", row["max_size"]),
        ])
        { Hint = row["path"] };
    }

    /// <summary>Scoped configurations that take a number; the others shown as 0 or 1 are switches.</summary>
    private static readonly string[] NumericScoped = ["MAXDOP", "PAUSED_RESUMABLE_INDEX_ABORT_DURATION_MINUTES"];

    internal static MsTask Scoped(MsAdminViewModel vm, MsRow row)
    {
        var isSwitch = row["value"] is "0" or "1" && !NumericScoped.Contains(row.Name);
        return new MsTask(string.Empty, vm.Database, t => t["value"].Length == 0 ? [] :
            [$"ALTER DATABASE SCOPED CONFIGURATION{(t.On("secondary") ? " FOR SECONDARY" : string.Empty)} SET {row.Name} = {ScopedValue(t["value"])};"],
            [
                isSwitch ? Choice("value", "Ms.F.Value", ["ON", "OFF", "PRIMARY"], row["value"] == "1" ? "ON" : "OFF") : Text("value", "Ms.F.Value", row["value"]),
                Check("secondary", "FOR SECONDARY"),
            ]);
    }

    /// <summary>A scoped configuration value as ALTER DATABASE SCOPED CONFIGURATION takes it: numbers and keywords bare, other text quoted.</summary>
    internal static string ScopedValue(string value) =>
        long.TryParse(value, out _) || value.ToUpperInvariant() is "ON" or "OFF" or "PRIMARY" or "WHEN_SUPPORTED" or "FAIL_UNSUPPORTED" ? value.ToUpperInvariant() : S(value);

    private static MsTask ExtendedProperty(MsAdminViewModel vm, MsRow? row) =>
        new(string.Empty, vm.Database, t => t["name"].Length == 0 ? [] :
            [$"EXEC sys.{(row is null ? "sp_addextendedproperty" : "sp_updateextendedproperty")} @name = {S(t["name"])}, @value = {S(t["value"])};"],
            [Text("name", "DataSource.Name", row?.Name ?? string.Empty).When(_ => row is null), Lines("value", "Ms.F.Value", row?["value"] ?? string.Empty)]);

    private static readonly string[] PageVerify = ["CHECKSUM", "TORN_PAGE_DETECTION", "NONE"];

    /// <summary>A database's options on one form; only what changed is written.</summary>
    internal static async Task<MsTask> DatabaseOptions(MsAdminViewModel vm, MsRow row)
    {
        var database = row.Name;
        var current = (await vm.TableAsync($"""
            SELECT SUSER_SNAME(owner_sid), recovery_model_desc, CAST(compatibility_level AS nvarchar(10)), page_verify_option_desc, user_access_desc,
              is_auto_close_on, is_auto_shrink_on, is_auto_create_stats_on, is_auto_update_stats_on, is_auto_update_stats_async_on, is_read_only,
              snapshot_isolation_state, is_read_committed_snapshot_on, is_trustworthy_on,
              (SELECT COUNT(*) FROM sys.change_tracking_databases c WHERE c.database_id = d.database_id),
              ISNULL(CAST(DATABASEPROPERTYEX(name, 'IsAutomaticIndexCompactionOn') AS nvarchar(5)), '')
            FROM sys.databases d WHERE name = {S(database)}
            """, "master").ConfigureAwait(true)).Rows[0];
        var compaction = current[15]; // empty where the server has no automatic index compaction (before 2025)
        var azure = vm.EngineEdition is 5 or 8;
        var timeZone = await vm.ValueAsync("SELECT CAST(value AS nvarchar(128)) FROM sys.database_scoped_configurations WHERE name = 'TIME_ZONE'", database).ConfigureAwait(true);
        var hasTimeZone = azure || timeZone.Length > 0; // a database time zone: Azure SQL Database and Managed Instance
        var zones = hasTimeZone ? await vm.NamesAsync("SELECT name FROM sys.time_zone_info ORDER BY name", "master").ConfigureAwait(true) : [];
        var queryStore = vm.Major >= 13
            ? await vm.ValueAsync("SELECT actual_state_desc FROM sys.database_query_store_options", database).ConfigureAwait(true)
            : string.Empty;
        var logins = await vm.NamesAsync(Logins, "master").ConfigureAwait(true);
        string[] levels = [.. new[] { 100, 110, 120, 130, 140, 150, 160, 170 }.Where(l => l <= vm.Major * 10).Reverse().Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        (string Key, string Option, int Column)[] switches =
        [
            ("auto_close", "AUTO_CLOSE", 5), ("auto_shrink", "AUTO_SHRINK", 6), ("auto_create", "AUTO_CREATE_STATISTICS", 7), ("auto_update", "AUTO_UPDATE_STATISTICS", 8),
            ("auto_async", "AUTO_UPDATE_STATISTICS_ASYNC", 9), ("snapshot", "ALLOW_SNAPSHOT_ISOLATION", 11), ("rcsi", "READ_COMMITTED_SNAPSHOT", 12), ("trustworthy", "TRUSTWORTHY", 13),
        ];
        return new MsTask(string.Empty, "master", t =>
        {
            var name = Q(database);
            List<string> statements = [];
            if (Changed(t, "owner") && t["owner"].Length > 0)
            {
                statements.Add($"ALTER AUTHORIZATION ON DATABASE::{name} TO {Q(t["owner"])};");
            }

            if (Changed(t, "recovery"))
            {
                statements.Add($"ALTER DATABASE {name} SET RECOVERY {t["recovery"]};");
            }

            if (Changed(t, "level"))
            {
                statements.Add($"ALTER DATABASE {name} SET COMPATIBILITY_LEVEL = {t["level"]};");
            }

            if (Changed(t, "page_verify"))
            {
                statements.Add($"ALTER DATABASE {name} SET PAGE_VERIFY {t["page_verify"]};");
            }

            statements.AddRange(switches.Where(s => Changed(t, s.Key)).Select(s => $"ALTER DATABASE {name} SET {s.Option} {OnOff(t.On(s.Key))}{(s.Key == "rcsi" ? " WITH ROLLBACK IMMEDIATE" : string.Empty)};"));
            if (Changed(t, "change_tracking"))
            {
                statements.Add(t.On("change_tracking")
                    ? $"ALTER DATABASE {name} SET CHANGE_TRACKING = ON (CHANGE_RETENTION = {Number(t["retention"], 2)} DAYS, AUTO_CLEANUP = ON);"
                    : $"ALTER DATABASE {name} SET CHANGE_TRACKING = OFF;");
            }

            if (vm.Major >= 13 && Changed(t, "query_store"))
            {
                statements.Add($"ALTER DATABASE {name} SET QUERY_STORE = {OnOff(t.On("query_store"))};");
            }

            if (compaction.Length > 0 && Changed(t, "compaction"))
            {
                statements.Add($"ALTER DATABASE {name} SET AUTOMATIC_INDEX_COMPACTION = {OnOff(t.On("compaction"))};");
            }

            if (hasTimeZone && Changed(t, "time_zone"))
            {
                statements.Add($"USE {name}; ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = {(t["time_zone"] == "LOCAL" ? "LOCAL" : S(t["time_zone"]))};");
            }

            if (Changed(t, "read_only"))
            {
                statements.Add($"ALTER DATABASE {name} SET {(t.On("read_only") ? "READ_ONLY" : "READ_WRITE")} WITH ROLLBACK IMMEDIATE;");
            }

            if (Changed(t, "access"))
            {
                statements.Add($"ALTER DATABASE {name} SET {t["access"]} WITH ROLLBACK IMMEDIATE;");
            }

            return statements;
        },
        [
            Choice("owner", "AUTHORIZATION", logins, current[0]),
            Choice("recovery", "RECOVERY", ["FULL", "SIMPLE", "BULK_LOGGED"], current[1]),
            Choice("level", "COMPATIBILITY_LEVEL", levels, current[2]),
            Choice("page_verify", "PAGE_VERIFY", PageVerify, current[3]),
            Choice("access", "Ms.F.UserAccess", ["MULTI_USER", "RESTRICTED_USER", "SINGLE_USER"], current[4]),
            .. switches.Select(s => Check(s.Key, s.Option, current[s.Column] is "True" or "1")),
            Check("read_only", "READ_ONLY", current[10] == "True"),
            Check("change_tracking", "CHANGE_TRACKING", current[14] != "0"),
            Text("retention", "CHANGE_RETENTION (DAYS)", "2").When(t => t.On("change_tracking") && current[14] == "0"),
            Check("query_store", "QUERY_STORE", queryStore is "READ_WRITE" or "READ_ONLY").When(_ => vm.Major >= 13),
            Check("compaction", "AUTOMATIC_INDEX_COMPACTION", compaction == "1").When(_ => compaction.Length > 0),
            Choice("time_zone", "TIME_ZONE", ["LOCAL", .. zones], timeZone.Length > 0 ? timeZone : "LOCAL").When(_ => hasTimeZone),
        ]);
    }
}
