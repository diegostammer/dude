using Dude.App.Localization;
using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// The database-level categories: users, roles, application roles, schemas, certificates and keys, audit
/// specifications, row-level security, dynamic data masking, sensitivity classification, tables (compression and
/// partitioning), indexes, statistics, database triggers and ledger tables.
/// </summary>
public static partial class MsCategories
{
    private const string Schemas = "SELECT name FROM sys.schemas WHERE schema_id < 16384 AND name NOT IN ('sys', 'INFORMATION_SCHEMA', 'guest') ORDER BY name";

    private const string Tables = "SELECT CONCAT(SCHEMA_NAME(schema_id), '.', name) FROM sys.tables WHERE is_ms_shipped = 0 ORDER BY 1";

    private const string Users = "SELECT name FROM sys.database_principals WHERE type IN ('S','U','G','E','X','C','K') AND principal_id > 4 ORDER BY name";

    private static readonly string[] UserKinds = ["FOR LOGIN", "WITHOUT LOGIN", "WITH PASSWORD", "FROM CERTIFICATE", "FROM ASYMMETRIC KEY", "FROM EXTERNAL PROVIDER"];

    private static readonly string[] Labels = ["Public", "General", "Confidential", "Confidential - GDPR", "Highly Confidential", "Highly Confidential - GDPR"];

    private static readonly string[] InformationTypes = ["Banking", "Contact Info", "Credentials", "Credit Card", "Date Of Birth", "Financial", "Health", "Name", "National ID", "Networking", "SSN", "Other"];

    /// <summary>Column-name patterns and the information type they suggest (DUDE's own list).</summary>
    internal static readonly (string Pattern, string Type)[] Recommendations =
    [
        ("%mail%", "Contact Info"), ("%phone%", "Contact Info"), ("%address%", "Contact Info"), ("%zip%", "Contact Info"), ("%postal%", "Contact Info"),
        ("%birth%", "Date Of Birth"), ("%ssn%", "SSN"), ("%social%", "SSN"), ("%passport%", "National ID"), ("%national%", "National ID"),
        ("%card%", "Credit Card"), ("%iban%", "Banking"), ("%account%", "Banking"), ("%salary%", "Financial"), ("%income%", "Financial"),
        ("%password%", "Credentials"), ("%pwd%", "Credentials"), ("%secret%", "Credentials"), ("%health%", "Health"), ("%diagnos%", "Health"),
        ("%first%name%", "Name"), ("%last%name%", "Name"), ("%surname%", "Name"), ("%ip%address%", "Networking"),
    ];

    private static IEnumerable<MsCategory> InDatabase() =>
    [
        new("users", true, """
            SELECT p.name, p.type_desc AS type, p.authentication_type_desc AS authentication, ISNULL(p.default_schema_name, '') AS default_schema, ISNULL(l.name, '') AS login
            FROM sys.database_principals p LEFT JOIN sys.server_principals l ON l.sid = p.sid
            WHERE p.type IN ('S','U','G','E','X','C','K') AND p.principal_id > 4 ORDER BY p.name
            """)
        {
            New = vm => User(vm, null),
            Actions = [new("Properties.Title") { Form = User }, new("Settings.Page.Permissions") { Opens = "permissions" }, Drop with { Run = (_, r) => [$"DROP USER {Q(r.Name)};"] }],
        },
        new("database-roles", true, """
            SELECT r.name, ISNULL(o.name, '') AS owner, CASE r.is_fixed_role WHEN 1 THEN 'FIXED' ELSE '' END AS fixed,
              (SELECT COUNT(*) FROM sys.database_role_members m WHERE m.role_principal_id = r.principal_id) AS members
            FROM sys.database_principals r LEFT JOIN sys.database_principals o ON o.principal_id = r.owning_principal_id WHERE r.type = 'R' ORDER BY r.name
            """)
        {
            New = vm => DatabaseRole(vm, null),
            Actions =
            [
                new("Properties.Title") { Form = DatabaseRole, When = r => r.Name != "public" },
                new("Settings.Page.Permissions") { Opens = "permissions", When = r => !Is(r, "fixed", "FIXED") },
                Drop with { When = r => !Is(r, "fixed", "FIXED") && r.Name != "public", Run = (_, r) => [$"DROP ROLE {Q(r.Name)};"] },
            ],
        },
        new("application-roles", true, "SELECT name, ISNULL(default_schema_name, '') AS default_schema, CONVERT(varchar(19), create_date, 120) AS created FROM sys.database_principals WHERE type = 'A' ORDER BY name")
        {
            New = vm => ApplicationRole(vm, null),
            Actions = [new("Properties.Title") { Form = ApplicationRole }, new("Settings.Page.Permissions") { Opens = "permissions" }, Drop with { Run = (_, r) => [$"DROP APPLICATION ROLE {Q(r.Name)};"] }],
        },
        new("schemas", true, """
            SELECT s.name, p.name AS owner, (SELECT COUNT(*) FROM sys.objects o WHERE o.schema_id = s.schema_id) AS objects
            FROM sys.schemas s JOIN sys.database_principals p ON p.principal_id = s.principal_id
            WHERE s.schema_id < 16384 AND s.name NOT IN ('sys', 'INFORMATION_SCHEMA', 'guest') ORDER BY s.name
            """)
        {
            New = vm => SchemaOwner(vm, null),
            Actions = [new("Ms.A.Owner") { Form = SchemaOwner }, new("Settings.Page.Permissions") { Opens = "schema-permissions" }, Drop with { Run = (_, r) => [$"DROP SCHEMA {Q(r.Name)};"] }],
        },
        new("certificates", true, """
            SELECT name, subject, CONVERT(varchar(10), expiry_date, 23) AS expiry, pvt_key_encryption_type_desc AS private_key
            FROM sys.certificates WHERE name NOT LIKE '##%' ORDER BY name
            """)
        {
            New = vm => Task.FromResult(Certificate(vm)),
            Actions = [new("Ms.A.BackupKey") { Form = (vm, r) => Task.FromResult(BackupCertificate(vm, r.Name)) }, Drop with { Run = (_, r) => [$"DROP CERTIFICATE {Q(r.Name)};"] }],
        },
        new("keys", true, """
            SELECT name, 'SYMMETRIC KEY' AS kind, algorithm_desc AS algorithm FROM sys.symmetric_keys
            UNION ALL SELECT name, 'ASYMMETRIC KEY', algorithm_desc FROM sys.asymmetric_keys ORDER BY 1
            """)
        {
            New = vm => Key(vm),
            Actions =
            [
                new("Ms.A.BackupKey") { When = r => r.Name == "##MS_DatabaseMasterKey##", Form = (vm, _) => Task.FromResult(BackupMasterKey(vm)) },
                Drop with { Run = (_, r) => [r.Name == "##MS_DatabaseMasterKey##" ? "DROP MASTER KEY;" : $"DROP {r["kind"]} {Q(r.Name)};"] },
            ],
        },
        new("database-audit-specs", true, """
            SELECT s.name, a.name AS audit, CASE s.is_state_enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              ISNULL((SELECT STRING_AGG(d.audit_action_name, ', ') FROM sys.database_audit_specification_details d WHERE d.database_specification_id = s.database_specification_id), '') AS actions
            FROM sys.database_audit_specifications s JOIN sys.server_audits a ON a.audit_guid = s.audit_guid ORDER BY s.name
            """)
        {
            New = vm => AuditSpecification(vm, true),
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER DATABASE AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = ON);"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER DATABASE AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = OFF);"] },
                Drop with { Run = (_, r) => [$"ALTER DATABASE AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = OFF);", $"DROP DATABASE AUDIT SPECIFICATION {Q(r.Name)};"] },
            ],
        },
        new("security-policies", true, """
            SELECT CONCAT(SCHEMA_NAME(p.schema_id), '.', p.name) AS name, CASE p.is_enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              ISNULL((SELECT STRING_AGG(CONCAT(sp.predicate_type_desc, ' ', OBJECT_SCHEMA_NAME(sp.target_object_id), '.', OBJECT_NAME(sp.target_object_id)), ', ')
                FROM sys.security_predicates sp WHERE sp.object_id = p.object_id), '') AS predicates
            FROM sys.security_policies p ORDER BY 1
            """)
        {
            New = SecurityPolicy,
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER SECURITY POLICY {Qualified(r.Name)} WITH (STATE = ON);"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER SECURITY POLICY {Qualified(r.Name)} WITH (STATE = OFF);"] },
                new("SqlProj.Template.Script") { Script = PolicyScript },
                Drop with { Run = (_, r) => [$"DROP SECURITY POLICY {Qualified(r.Name)};"] },
            ],
        },
        new("masked-columns", true, """
            SELECT CONCAT(OBJECT_SCHEMA_NAME(c.object_id), '.', OBJECT_NAME(c.object_id), '.', c.name) AS name, c.masking_function
            FROM sys.masked_columns c WHERE c.is_masked = 1 ORDER BY 1
            """)
        {
            New = Mask,
            Actions =
            [
                new("SqlProj.Template.Script") { Script = (_, r) => Task.FromResult($"ALTER TABLE {ColumnTable(r.Name)} ALTER COLUMN {Q(ColumnName(r.Name))} ADD MASKED WITH (FUNCTION = '{r["masking_function"]}');") },
                new("Ms.A.Unmask") { Form = Unmask },
                Drop with { Run = (_, r) => [$"ALTER TABLE {ColumnTable(r.Name)} ALTER COLUMN {Q(ColumnName(r.Name))} DROP MASKED;"] },
            ],
        },
        new("classifications", true, """
            SELECT CONCAT(SCHEMA_NAME(o.schema_id), '.', o.name, '.', c.name) AS name, ISNULL(sc.label, '') AS label, ISNULL(sc.information_type, '') AS information_type, sc.rank_desc AS rank
            FROM sys.sensitivity_classifications sc JOIN sys.objects o ON o.object_id = sc.major_id
            JOIN sys.columns c ON c.object_id = sc.major_id AND c.column_id = sc.minor_id ORDER BY 1
            """)
        {
            MinMajor = 15,
            New = vm => Classify(vm, null),
            Actions =
            [
                new("Properties.Title") { Form = Classify },
                Drop with { Run = (_, r) => [$"DROP SENSITIVITY CLASSIFICATION FROM {ColumnTable(r.Name)}.{Q(ColumnName(r.Name))};"] },
            ],
            Tools = [new MsTool("Ms.A.Recommend") { Query = _ => RecommendQuery() }, new MsTool("Reports.Report") { Query = _ => ClassificationReport }],
        },
        new("tables", true, """
            SELECT CONCAT(s.name, '.', t.name) AS name, SUM(p.rows) AS rows, MAX(p.data_compression_desc) AS compression, COUNT(*) AS partitions
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
            WHERE t.is_ms_shipped = 0 GROUP BY s.name, t.name ORDER BY 1
            """)
        {
            Actions =
            [
                new("Ms.A.Estimate") { Form = (vm, r) => Task.FromResult(Compression(vm, r, true)) },
                new("Ms.A.Compress") { Form = (vm, r) => Task.FromResult(Compression(vm, r, false)) },
                new("Ms.A.Partition") { Form = Partition },
                new("Explorer.Statistics") { Form = (vm, r) => NewStatistics(vm, r.Name) },
                new("Ms.A.NewIndex") { Form = (vm, r) => NewIndex(vm, r.Name) },
                new("Ms.A.FullTextIndex") { Form = (vm, r) => FullTextIndex(vm, r.Name) },
                new("Ms.A.BcpExport") { Form = (vm, r) => Task.FromResult(BcpForm(vm, BcpDirection.Out, r.Name)) },
                new("Ms.A.BcpImport") { Form = (vm, r) => Task.FromResult(BcpForm(vm, BcpDirection.In, r.Name)) },
            ],
            Tools = [new MsTool("Ms.A.BcpQuery") { Form = vm => Task.FromResult(BcpForm(vm, BcpDirection.QueryOut, null)) }],
        },
        new("indexes", true, """
            SELECT CONCAT(OBJECT_SCHEMA_NAME(i.object_id), '.', OBJECT_NAME(i.object_id), '.', i.name) AS name, i.type_desc AS type,
              CONCAT(CAST(ROUND(ISNULL(MAX(s.avg_fragmentation_in_percent), 0), 1) AS decimal(5, 1)), '%') AS fragmentation, ISNULL(SUM(s.page_count), 0) AS pages,
              CASE i.is_disabled WHEN 1 THEN 'DISABLED' ELSE '' END AS state
            FROM sys.indexes i OUTER APPLY (SELECT avg_fragmentation_in_percent, page_count FROM sys.dm_db_index_physical_stats(DB_ID(), i.object_id, i.index_id, NULL, 'LIMITED') WHERE i.is_disabled = 0) s
            WHERE i.index_id > 0 AND OBJECTPROPERTY(i.object_id, 'IsUserTable') = 1 AND i.type IN (1, 2, 5, 6)
            GROUP BY i.object_id, i.name, i.type_desc, i.is_disabled ORDER BY 1
            """)
        {
            New = vm => NewIndex(vm, null),
            Actions =
            [
                new("Design.Action.rebuild") { Form = (vm, r) => Task.FromResult(Rebuild(vm, r)) },
                new("Design.Action.reorganize") { When = r => !Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER INDEX {Q(ColumnName(r.Name))} ON {ColumnTable(r.Name)} REORGANIZE;"] },
                new("Design.Action.disable") { When = r => !Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER INDEX {Q(ColumnName(r.Name))} ON {ColumnTable(r.Name)} DISABLE;"] },
                Drop with { Run = (_, r) => [$"DROP INDEX {Q(ColumnName(r.Name))} ON {ColumnTable(r.Name)};"] },
            ],
        },
        new("statistics", true, """
            SELECT CONCAT(OBJECT_SCHEMA_NAME(s.object_id), '.', OBJECT_NAME(s.object_id), '.', s.name) AS name, ISNULL(CONVERT(varchar(19), p.last_updated, 120), '') AS updated,
              ISNULL(p.rows, 0) AS rows, ISNULL(p.rows_sampled, 0) AS sampled, ISNULL(p.modification_counter, 0) AS modifications
            FROM sys.stats s OUTER APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) p
            WHERE OBJECTPROPERTY(s.object_id, 'IsUserTable') = 1 ORDER BY 1
            """)
        {
            New = vm => NewStatistics(vm, null),
            Actions =
            [
                new("Ms.A.Update") { Form = (vm, r) => Task.FromResult(UpdateStatistics(vm, r.Name)) },
                new("Ms.A.Histogram") { Query = (_, r) => $"DBCC SHOW_STATISTICS ({S(ColumnTable(r.Name))}, {Q(ColumnName(r.Name))}) WITH HISTOGRAM;" },
                Drop with { Run = (_, r) => [$"DROP STATISTICS {ColumnTable(r.Name)}.{Q(ColumnName(r.Name))};"] },
            ],
        },
        new("database-triggers", true, """
            SELECT t.name, CASE t.is_disabled WHEN 1 THEN 'DISABLED' ELSE 'ENABLED' END AS state,
              ISNULL((SELECT STRING_AGG(e.type_desc, ', ') FROM sys.trigger_events e WHERE e.object_id = t.object_id), '') AS events
            FROM sys.triggers t WHERE t.parent_class = 0 ORDER BY t.name
            """)
        {
            New = vm => Task.FromResult(Trigger(false, vm.Database)),
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ENABLE TRIGGER {Q(r.Name)} ON DATABASE;"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"DISABLE TRIGGER {Q(r.Name)} ON DATABASE;"] },
                Drop with { Run = (_, r) => [$"DROP TRIGGER {Q(r.Name)} ON DATABASE;"] },
            ],
        },
        new("ledger", true, """
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name) AS name, t.ledger_type_desc AS ledger_type,
              ISNULL((SELECT CONCAT(SCHEMA_NAME(v.schema_id), '.', v.name) FROM sys.views v WHERE v.object_id = t.ledger_view_id), '') AS ledger_view
            FROM sys.tables t WHERE t.ledger_type IN (2, 3) AND t.is_dropped_ledger_table = 0 ORDER BY 1
            """)
        {
            MinMajor = 16,
            New = vm => Task.FromResult(LedgerTable(vm)),
            Actions =
            [
                new("Ms.A.LedgerView") { Query = (_, r) => $"SELECT * FROM {Qualified(r["ledger_view"])};" },
                Drop with { Run = (_, r) => [$"DROP TABLE {Qualified(r.Name)};"] },
            ],
            Tools =
            [
                new MsTool("Ms.A.Digest") { Query = _ => "EXEC sys.sp_generate_database_ledger_digest;" },
                new MsTool("Audit.Verify") { Form = VerifyLedger },
            ],
        },
    ];

    /// <summary>"schema.table" of "schema.table.column", quoted.</summary>
    internal static string ColumnTable(string name) => Qualified(name[..name.LastIndexOf('.')]);

    internal static string ColumnName(string name) => name[(name.LastIndexOf('.') + 1)..];

    // ---- Principals ------------------------------------------------------------------------------------------------

    private static async Task<MsTask> User(MsAdminViewModel vm, MsRow? row)
    {
        var logins = await vm.NamesAsync(Logins, "master").ConfigureAwait(true);
        var schemas = await vm.NamesAsync(Schemas).ConfigureAwait(true);
        var roles = await vm.NamesAsync("SELECT name FROM sys.database_principals WHERE type = 'R' AND name <> 'public' ORDER BY name").ConfigureAwait(true);
        var certificates = await vm.NamesAsync("SELECT name FROM sys.certificates WHERE name NOT LIKE '##%' ORDER BY name").ConfigureAwait(true);
        var keys = await vm.NamesAsync("SELECT name FROM sys.asymmetric_keys ORDER BY name").ConfigureAwait(true);
        List<string> memberOf = [], owned = [];
        if (row is not null)
        {
            memberOf = await vm.NamesAsync($"""
                SELECT r.name FROM sys.database_role_members m JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
                JOIN sys.database_principals p ON p.principal_id = m.member_principal_id WHERE p.name = {S(row.Name)}
                """).ConfigureAwait(true);
            owned = await vm.NamesAsync($"SELECT s.name FROM sys.schemas s JOIN sys.database_principals p ON p.principal_id = s.principal_id WHERE p.name = {S(row.Name)}").ConfigureAwait(true);
        }

        var isNew = row is null;
        var database = vm.Database;
        return new MsTask(string.Empty, database, t =>
        {
            if (t["name"].Length == 0 || (isNew && t["kind"] == "WITH PASSWORD" && t["password"].Length == 0))
            {
                return [];
            }

            var name = Q(t["name"]);
            List<string> statements = [];
            var schema = t["default_schema"].Length > 0 ? $"DEFAULT_SCHEMA = {Q(t["default_schema"])}" : string.Empty;
            if (isNew)
            {
                var with = schema.Length > 0 ? $" WITH {schema}" : string.Empty;
                statements.Add(t["kind"] switch
                {
                    "FOR LOGIN" => $"CREATE USER {name} FOR LOGIN {Q(t["login"])}{with};",
                    "WITHOUT LOGIN" => $"CREATE USER {name} WITHOUT LOGIN{with};",
                    "WITH PASSWORD" => $"CREATE USER {name} WITH PASSWORD = {S(t["password"])}{(schema.Length > 0 ? ", " + schema : string.Empty)};",
                    "FROM CERTIFICATE" => $"CREATE USER {name} FROM CERTIFICATE {Q(t["certificate"])};",
                    "FROM ASYMMETRIC KEY" => $"CREATE USER {name} FROM ASYMMETRIC KEY {Q(t["asymmetric_key"])};",
                    _ => $"CREATE USER {name} FROM EXTERNAL PROVIDER{with};",
                });
            }
            else
            {
                List<string> changes = [];
                if (t["name"] != row!.Name)
                {
                    changes.Add($"NAME = {name}");
                }

                if (Changed(t, "default_schema") && schema.Length > 0)
                {
                    changes.Add(schema);
                }

                if (Changed(t, "login") && t["login"].Length > 0)
                {
                    changes.Add($"LOGIN = {Q(t["login"])}");
                }

                if (t["password"].Length > 0)
                {
                    changes.Add($"PASSWORD = {S(t["password"])}");
                }

                if (changes.Count > 0)
                {
                    statements.Add($"ALTER USER {Q(row.Name)} WITH {string.Join(", ", changes)};");
                }
            }

            var (addedRoles, removedRoles) = t.Changes("roles");
            statements.AddRange(addedRoles.Select(r => $"ALTER ROLE {Q(r)} ADD MEMBER {name};"));
            statements.AddRange(removedRoles.Select(r => $"ALTER ROLE {Q(r)} DROP MEMBER {name};"));
            var (addedSchemas, removedSchemas) = t.Changes("schemas");
            statements.AddRange(addedSchemas.Select(s => $"ALTER AUTHORIZATION ON SCHEMA::{Q(s)} TO {name};"));
            statements.AddRange(removedSchemas.Select(s => $"ALTER AUTHORIZATION ON SCHEMA::{Q(s)} TO [dbo];"));
            return statements;
        },
        [
            Text("name", "DataSource.Name", row?.Name ?? string.Empty),
            Choice("kind", "Properties.Kind", UserKinds).When(_ => isNew),
            Choice("login", "Accounts.Login", isNew ? logins : ["", .. logins], row?["login"] ?? string.Empty).When(t => isNew ? t["kind"] == "FOR LOGIN" : row!["login"].Length > 0),
            Secret("password", "PASSWORD").When(t => isNew ? t["kind"] == "WITH PASSWORD" : row!["authentication"] == "DATABASE"),
            Choice("certificate", "CERTIFICATE", certificates).When(t => isNew && t["kind"] == "FROM CERTIFICATE"),
            Choice("asymmetric_key", "ASYMMETRIC KEY", keys).When(t => isNew && t["kind"] == "FROM ASYMMETRIC KEY"),
            Choice("default_schema", "DEFAULT_SCHEMA", ["", .. schemas], row?["default_schema"] ?? "dbo").When(t => !isNew || t["kind"] is not ("FROM CERTIFICATE" or "FROM ASYMMETRIC KEY")),
            Items("schemas", "Ms.F.OwnedSchemas", schemas, owned),
            Items("roles", "Accounts.Roles", roles, memberOf),
        ]);
    }

    private static async Task<MsTask> DatabaseRole(MsAdminViewModel vm, MsRow? row)
    {
        var principals = await vm.NamesAsync("SELECT name FROM sys.database_principals WHERE type IN ('S','U','G','E','X','C','K','R') AND principal_id > 4 AND is_fixed_role = 0 AND name <> 'public' ORDER BY name").ConfigureAwait(true);
        var members = row is null ? [] : await vm.NamesAsync($"""
            SELECT p.name FROM sys.database_role_members m JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
            JOIN sys.database_principals p ON p.principal_id = m.member_principal_id WHERE r.name = {S(row.Name)}
            """).ConfigureAwait(true);
        var owners = await vm.NamesAsync("SELECT name FROM sys.database_principals WHERE type IN ('S','U','G','E','X','R') AND name <> 'public' ORDER BY name").ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => RoleScript(t, row?.Name, "ROLE"),
        [
            Text("name", "DataSource.Name").When(_ => row is null),
            Choice("owner", "AUTHORIZATION", ["", .. owners]).When(_ => row is null),
            Items("members", "Ms.F.Members", principals.Where(p => p != row?.Name), members),
        ]);
    }

    private static async Task<MsTask> ApplicationRole(MsAdminViewModel vm, MsRow? row)
    {
        var schemas = await vm.NamesAsync(Schemas).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            if (t["name"].Length == 0 || (row is null && t["password"].Length == 0))
            {
                return [];
            }

            List<string> options = [];
            if (row is not null && t["name"] != row.Name)
            {
                options.Add($"NAME = {Q(t["name"])}");
            }

            if (t["password"].Length > 0)
            {
                options.Add($"PASSWORD = {S(t["password"])}");
            }

            if (t["default_schema"].Length > 0 && (row is null || Changed(t, "default_schema")))
            {
                options.Add($"DEFAULT_SCHEMA = {Q(t["default_schema"])}");
            }

            return options.Count == 0 ? [] : [$"{(row is null ? "CREATE" : "ALTER")} APPLICATION ROLE {Q(row?.Name ?? t["name"])} WITH {string.Join(", ", options)};"];
        },
        [
            Text("name", "DataSource.Name", row?.Name ?? string.Empty),
            Secret("password", "PASSWORD"),
            Choice("default_schema", "DEFAULT_SCHEMA", ["", .. schemas], row?["default_schema"] ?? "dbo"),
        ]);
    }

    private static async Task<MsTask> SchemaOwner(MsAdminViewModel vm, MsRow? row)
    {
        var owners = await vm.NamesAsync("SELECT name FROM sys.database_principals WHERE type IN ('S','U','G','E','X','R','A') AND name NOT IN ('public', 'guest', 'INFORMATION_SCHEMA', 'sys') ORDER BY name").ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
            row is null
                ? t["name"].Length == 0 ? [] : [$"CREATE SCHEMA {Q(t["name"])} AUTHORIZATION {Q(t["owner"])};"]
                : [$"ALTER AUTHORIZATION ON SCHEMA::{Q(row.Name)} TO {Q(t["owner"])};"],
        [
            Text("name", "DataSource.Name").When(_ => row is null),
            Choice("owner", "AUTHORIZATION", owners, row?["owner"] ?? "dbo"),
        ]);
    }

    // ---- Certificates and keys -------------------------------------------------------------------------------------

    private static MsTask Certificate(MsAdminViewModel vm) =>
        new(string.Empty, vm.Database, t =>
        {
            if (t["name"].Length == 0 || (t["source"] == "FROM FILE" && t["file"].Length == 0))
            {
                return [];
            }

            var password = t["password"].Length > 0 ? $" ENCRYPTION BY PASSWORD = {S(t["password"])}" : string.Empty;
            if (t["source"] == "FROM FILE")
            {
                var key = t["key_file"].Length > 0
                    ? $" WITH PRIVATE KEY (FILE = {S(t["key_file"])}, DECRYPTION BY PASSWORD = {S(t["key_password"])}{(password.Length > 0 ? "," + password : string.Empty)})"
                    : string.Empty;
                return [$"CREATE CERTIFICATE {Q(t["name"])} FROM FILE = {S(t["file"])}{key};"];
            }

            var expiry = t["expiry"].Length > 0 ? $", EXPIRY_DATE = {S(t["expiry"])}" : string.Empty;
            return [$"CREATE CERTIFICATE {Q(t["name"])}{password} WITH SUBJECT = {S(t["subject"])}{expiry};"];
        },
        [
            Text("name", "DataSource.Name"),
            Choice("source", "Ms.F.CertificateSource", ["WITH SUBJECT", "FROM FILE"]),
            Text("subject", "SUBJECT", "DUDE").When(t => t["source"] == "WITH SUBJECT"),
            Text("expiry", "EXPIRY_DATE", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).When(t => t["source"] == "WITH SUBJECT"),
            Text("file", "FILE").When(t => t["source"] == "FROM FILE"),
            Text("key_file", "PRIVATE KEY FILE").When(t => t["source"] == "FROM FILE"),
            Secret("key_password", "DECRYPTION BY PASSWORD").When(t => t["source"] == "FROM FILE"),
            Secret("password", "ENCRYPTION BY PASSWORD"),
        ]);

    private static MsTask BackupCertificate(MsAdminViewModel vm, string name) =>
        new(string.Empty, vm.Database, t =>
        {
            if (t["file"].Length == 0)
            {
                return [];
            }

            var key = t["key_file"].Length > 0 && t["password"].Length > 0 ? $" WITH PRIVATE KEY (FILE = {S(t["key_file"])}, ENCRYPTION BY PASSWORD = {S(t["password"])})" : string.Empty;
            return [$"BACKUP CERTIFICATE {Q(name)} TO FILE = {S(t["file"])}{key};"];
        },
        [Text("file", "FILE"), Text("key_file", "PRIVATE KEY FILE"), Secret("password", "ENCRYPTION BY PASSWORD")]);

    private static MsTask BackupMasterKey(MsAdminViewModel vm) =>
        new(string.Empty, vm.Database, t => t["file"].Length == 0 || t["password"].Length == 0 ? []
            : [$"BACKUP MASTER KEY TO FILE = {S(t["file"])} ENCRYPTION BY PASSWORD = {S(t["password"])};"],
        [Text("file", "FILE"), Secret("password", "ENCRYPTION BY PASSWORD")]);

    private static async Task<MsTask> Key(MsAdminViewModel vm)
    {
        var certificates = await vm.NamesAsync("SELECT name FROM sys.certificates WHERE name NOT LIKE '##%' ORDER BY name").ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            var by = t["by"] == "CERTIFICATE" ? $"ENCRYPTION BY CERTIFICATE {Q(t["certificate"])}" : $"ENCRYPTION BY PASSWORD = {S(t["password"])}";
            return t["kind"] switch
            {
                _ when t["kind"] != "MASTER KEY" && t["name"].Length == 0 => [],
                _ when t["by"] == "PASSWORD" && t["password"].Length == 0 && t["kind"] != "ASYMMETRIC KEY" => [],
                "MASTER KEY" => [$"CREATE MASTER KEY ENCRYPTION BY PASSWORD = {S(t["password"])};"],
                "SYMMETRIC KEY" => [$"CREATE SYMMETRIC KEY {Q(t["name"])} WITH ALGORITHM = {t["algorithm"]} {by};"],
                _ => [$"CREATE ASYMMETRIC KEY {Q(t["name"])} WITH ALGORITHM = {t["rsa"]}{(t["password"].Length > 0 ? $" ENCRYPTION BY PASSWORD = {S(t["password"])}" : string.Empty)};"],
            };
        },
        [
            Choice("kind", "Properties.Kind", ["SYMMETRIC KEY", "ASYMMETRIC KEY", "MASTER KEY"]),
            Text("name", "DataSource.Name").When(t => t["kind"] != "MASTER KEY"),
            Choice("algorithm", "ALGORITHM", ["AES_256", "AES_192", "AES_128"]).When(t => t["kind"] == "SYMMETRIC KEY"),
            Choice("rsa", "ALGORITHM", ["RSA_2048", "RSA_3072", "RSA_4096"]).When(t => t["kind"] == "ASYMMETRIC KEY"),
            Choice("by", "ENCRYPTION BY", ["PASSWORD", "CERTIFICATE"]).When(t => t["kind"] == "SYMMETRIC KEY"),
            Choice("certificate", "CERTIFICATE", certificates).When(t => t["kind"] == "SYMMETRIC KEY" && t["by"] == "CERTIFICATE"),
            Secret("password", "PASSWORD").When(t => t["kind"] != "SYMMETRIC KEY" || t["by"] == "PASSWORD"),
        ]);
    }

    // ---- Row-level security, masking, classification ---------------------------------------------------------------

    private static async Task<MsTask> SecurityPolicy(MsAdminViewModel vm)
    {
        var functions = await vm.NamesAsync("SELECT CONCAT(SCHEMA_NAME(schema_id), '.', name) FROM sys.objects WHERE type = 'IF' ORDER BY 1").ConfigureAwait(true);
        var tables = await vm.NamesAsync(Tables).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            if (t["name"].Length == 0 || t["function"].Length == 0 || t["table"].Length == 0)
            {
                return [];
            }

            var operation = t["kind"] == "BLOCK" && t["operation"].Length > 0 ? " " + t["operation"] : string.Empty;
            return [$"CREATE SECURITY POLICY {Qualified(t["name"])} ADD {t["kind"]} PREDICATE {Qualified(t["function"])}({t["arguments"]}) ON {Qualified(t["table"])}{operation} WITH (STATE = {OnOff(t.On("state"))}, SCHEMABINDING = {OnOff(t.On("schemabinding"))});"];
        },
        [
            Text("name", "DataSource.Name", "dbo.policy"),
            Choice("kind", "Properties.Kind", ["FILTER", "BLOCK"]),
            Choice("operation", "Ms.F.BlockOperation", ["", "AFTER INSERT", "AFTER UPDATE", "BEFORE UPDATE", "BEFORE DELETE"]).When(t => t["kind"] == "BLOCK"),
            Choice("function", "Design.Field.function", functions),
            Text("arguments", "Design.Field.arguments"),
            Choice("table", "Import.Table", tables),
            Check("state", "STATE = ON", true),
            Check("schemabinding", "SCHEMABINDING = ON", true),
        ]);
    }

    private static async Task<string> PolicyScript(MsAdminViewModel vm, MsRow row)
    {
        var predicates = await vm.TableAsync($"""
            SELECT sp.predicate_type_desc, sp.predicate_definition, CONCAT(QUOTENAME(OBJECT_SCHEMA_NAME(sp.target_object_id)), '.', QUOTENAME(OBJECT_NAME(sp.target_object_id))),
              ISNULL(sp.operation_desc, ''), p.is_enabled, p.is_schema_bound
            FROM sys.security_predicates sp JOIN sys.security_policies p ON p.object_id = sp.object_id WHERE p.object_id = OBJECT_ID({S(Qualified(row.Name))})
            """).ConfigureAwait(true);
        var adds = predicates.Rows.Select(p => $"  ADD {p[0]} PREDICATE {Unwrapped(p[1])} ON {p[2]}{(p[3].Length > 0 ? " " + p[3].Replace('_', ' ') : string.Empty)}");
        var first = predicates.Rows[0];
        return $"CREATE SECURITY POLICY {Qualified(row.Name)}\n{string.Join(",\n", adds)}\n  WITH (STATE = {OnOff(first[4] == "True")}, SCHEMABINDING = {OnOff(first[5] == "True")});";
    }

    /// <summary>A predicate as the catalog keeps it, "(f(c))", without the outer parentheses CREATE SECURITY POLICY does not take.</summary>
    internal static string Unwrapped(string definition) => definition.StartsWith('(') && definition.EndsWith(')') ? definition[1..^1] : definition;

    private static async Task<MsTask> Mask(MsAdminViewModel vm)
    {
        var columns = await vm.NamesAsync("SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name, '.', c.name) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE t.is_ms_shipped = 0 ORDER BY 1").ConfigureAwait(true);
        string[] functions = ["default()", "email()", "partial(1, \"XXXX\", 1)", "random(1, 100)", .. vm.Major >= 16 ? new[] { "datetime(\"Y\")" } : []];
        return new MsTask(string.Empty, vm.Database, t => t["column"].Length == 0 ? []
            : [$"ALTER TABLE {ColumnTable(t["column"])} ALTER COLUMN {Q(ColumnName(t["column"]))} ADD MASKED WITH (FUNCTION = '{(t["custom"].Length > 0 ? t["custom"] : t["function"]).Replace("'", "''", StringComparison.Ordinal)}');"],
        [
            Choice("column", "Table.Column", columns),
            Choice("function", "MASKED WITH (FUNCTION)", functions),
            Text("custom", "Ms.F.CustomFunction"),
        ]);
    }

    private static async Task<MsTask> Unmask(MsAdminViewModel vm, MsRow row)
    {
        var users = await vm.NamesAsync(Users).ConfigureAwait(true);
        return new MsTask(string.Empty, vm.Database, t => [$"{(t.On("revoke") ? "REVOKE" : "GRANT")} UNMASK TO {Q(t["user"])};"],
            [Choice("user", "DataSource.User", users), Check("revoke", "REVOKE")]);
    }

    private static async Task<MsTask> Classify(MsAdminViewModel vm, MsRow? row)
    {
        var columns = row is null
            ? await vm.NamesAsync("SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name, '.', c.name) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id WHERE t.is_ms_shipped = 0 ORDER BY 1").ConfigureAwait(true)
            : [row.Name];
        return new MsTask(string.Empty, vm.Database, t => t["column"].Length == 0 ? []
            : [$"ADD SENSITIVITY CLASSIFICATION TO {ColumnTable(t["column"])}.{Q(ColumnName(t["column"]))} WITH (LABEL = {S(t["label"])}, INFORMATION_TYPE = {S(t["type"])}, RANK = {t["rank"]});"],
        [
            Choice("column", "Table.Column", columns),
            Choice("label", "LABEL", Labels, row?["label"] ?? "Confidential"),
            Choice("type", "INFORMATION_TYPE", InformationTypes, row?["information_type"] ?? "Other"),
            Choice("rank", "RANK", ["NONE", "LOW", "MEDIUM", "HIGH", "CRITICAL"], row?["rank"] ?? "MEDIUM"),
        ]);
    }

    /// <summary>Columns whose names suggest sensitive data and that are not classified yet.</summary>
    internal static string RecommendQuery()
    {
        var cases = string.Concat(Recommendations.Select(r => $" WHEN LOWER(c.name) LIKE '{r.Pattern}' THEN '{r.Type}'"));
        return $"""
            SELECT CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name, '.', c.name) AS [column], x.information_type
            FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
            CROSS APPLY (SELECT CASE{cases} END AS information_type) x
            WHERE t.is_ms_shipped = 0 AND x.information_type IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM sys.sensitivity_classifications sc WHERE sc.major_id = c.object_id AND sc.minor_id = c.column_id)
            ORDER BY 1
            """;
    }

    private const string ClassificationReport = """
        SELECT ISNULL(label, '') AS label, ISNULL(information_type, '') AS information_type, COUNT(*) AS columns,
          COUNT(DISTINCT major_id) AS tables, STRING_AGG(CONCAT(OBJECT_SCHEMA_NAME(major_id), '.', OBJECT_NAME(major_id), '.', COL_NAME(major_id, minor_id)), ', ') AS [list]
        FROM sys.sensitivity_classifications GROUP BY label, information_type ORDER BY 1, 2
        """;

    // ---- Tables, indexes, statistics -------------------------------------------------------------------------------

    private static MsTask Compression(MsAdminViewModel vm, MsRow row, bool estimate)
    {
        var schema = row.Name[..row.Name.IndexOf('.', StringComparison.Ordinal)];
        var table = row.Name[(row.Name.IndexOf('.', StringComparison.Ordinal) + 1)..];
        return new MsTask(string.Empty, vm.Database, t => estimate
            ? [$"EXEC sp_estimate_data_compression_savings {S(schema)}, {S(table)}, NULL, NULL, {S(t["compression"])};"]
            : [$"ALTER TABLE {Qualified(row.Name)} REBUILD PARTITION = ALL WITH (DATA_COMPRESSION = {t["compression"]}{(t.On("online") ? ", ONLINE = ON" : string.Empty)});",
               .. t.On("indexes") ? new[] { $"ALTER INDEX ALL ON {Qualified(row.Name)} REBUILD WITH (DATA_COMPRESSION = {t["compression"]});" } : []],
        [
            Choice("compression", "DATA_COMPRESSION", ["PAGE", "ROW", "NONE"]),
            Check("online", "ONLINE = ON").When(_ => !estimate),
            Check("indexes", "ALTER INDEX ALL").When(_ => !estimate),
        ])
        { IsQuery = estimate };
    }

    private static async Task<MsTask> Partition(MsAdminViewModel vm, MsRow row)
    {
        var columns = await vm.TableAsync($"""
            SELECT c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale FROM sys.columns c
            WHERE c.object_id = OBJECT_ID({S(Qualified(row.Name))}) AND c.is_computed = 0 ORDER BY c.column_id
            """).ConfigureAwait(true);
        var clustered = await vm.TableAsync($"""
            SELECT i.name, i.is_primary_key, (SELECT STRING_AGG(QUOTENAME(c.name), ', ') WITHIN GROUP (ORDER BY ic.key_ordinal) FROM sys.index_columns ic
              JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0)
            FROM sys.indexes i WHERE i.object_id = OBJECT_ID({S(Qualified(row.Name))}) AND i.index_id = 1
            """).ConfigureAwait(true);
        var filegroups = await vm.NamesAsync("SELECT name FROM sys.filegroups WHERE type = 'FG' ORDER BY data_space_id").ConfigureAwait(true);
        var table = Qualified(row.Name);
        return new MsTask(string.Empty, vm.Database, t =>
        {
            var column = columns.Rows.FirstOrDefault(c => c[0] == t["column"]);
            if (column is null || t["values"].Length == 0 || t["function"].Length == 0 || t["scheme"].Length == 0)
            {
                return [];
            }

            var on = $"{Q(t["scheme"])}({Q(column[0])})";
            List<string> statements =
            [
                $"CREATE PARTITION FUNCTION {Q(t["function"])}({TypeOf(column)}) AS RANGE {t["range"]} FOR VALUES ({t["values"]});",
                $"CREATE PARTITION SCHEME {Q(t["scheme"])} AS PARTITION {Q(t["function"])} ALL TO ({Q(t["filegroup"])});",
            ];
            if (clustered.Rows is not [var index, ..])
            {
                statements.Add($"CREATE CLUSTERED INDEX {Q("cx_" + row.Name.Replace('.', '_') + "_" + column[0])} ON {table} ({Q(column[0])}) ON {on};");
            }
            else if (index[1] == "True")
            {
                var keys = index[2].Contains(Q(column[0]), StringComparison.Ordinal) ? index[2] : $"{index[2]}, {Q(column[0])}";
                statements.Add($"ALTER TABLE {table} DROP CONSTRAINT {Q(index[0])};");
                statements.Add($"ALTER TABLE {table} ADD CONSTRAINT {Q(index[0])} PRIMARY KEY CLUSTERED ({keys}) ON {on};");
            }
            else
            {
                statements.Add($"CREATE CLUSTERED INDEX {Q(index[0])} ON {table} ({index[2]}) WITH (DROP_EXISTING = ON) ON {on};");
            }

            return statements;
        },
        [
            Choice("column", "Table.Column", columns.Rows.Select(c => c[0])),
            Text("function", "PARTITION FUNCTION", $"pf_{row.Name.Replace('.', '_')}"),
            Choice("range", "RANGE", ["RIGHT", "LEFT"]),
            Text("values", "FOR VALUES"),
            Text("scheme", "PARTITION SCHEME", $"ps_{row.Name.Replace('.', '_')}"),
            Choice("filegroup", "ALL TO", filegroups, "PRIMARY"),
        ]);
    }

    /// <summary>A column's type as a partition function takes it ("int", "nvarchar(20)", "decimal(10, 2)", "datetime2(3)").</summary>
    internal static string TypeOf(string[] column)
    {
        var (type, length, precision, scale) = (column[1], Number(column[2], 0), column[3], column[4]);
        var size = length < 0 ? "max" : (UnicodeTypes.Contains(type) ? length / 2 : length).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return SizedTypes.Contains(type) || UnicodeTypes.Contains(type) ? $"{type}({size})"
            : ExactTypes.Contains(type) ? $"{type}({precision}, {scale})"
            : ScaledTypes.Contains(type) ? $"{type}({scale})"
            : type;
    }

    private static readonly string[] SizedTypes = ["varchar", "char", "varbinary", "binary"];

    /// <summary>Types whose length the catalog gives in bytes, two a character.</summary>
    private static readonly string[] UnicodeTypes = ["nvarchar", "nchar"];

    private static readonly string[] ExactTypes = ["decimal", "numeric"];

    private static readonly string[] ScaledTypes = ["datetime2", "time", "datetimeoffset"];

    private static readonly string[] IndexKinds = ["NONCLUSTERED", "CLUSTERED", "NONCLUSTERED COLUMNSTORE", "CLUSTERED COLUMNSTORE", "PRIMARY XML", "XML", "SPATIAL", "JSON", "VECTOR"];

    private static async Task<MsTask> NewIndex(MsAdminViewModel vm, string? table)
    {
        var tables = table is null ? await vm.NamesAsync(Tables).ConfigureAwait(true) : [table];
        var kinds = IndexKinds.Where(k => vm.Major >= 17 || k is not ("JSON" or "VECTOR"));
        return new MsTask(string.Empty, vm.Database, t => IndexScript(t), [
            Choice("table", "Import.Table", tables),
            Text("name", "DataSource.Name"),
            Choice("kind", "Properties.Kind", kinds),
            Check("unique", "UNIQUE").When(t => t["kind"] is "NONCLUSTERED" or "CLUSTERED"),
            Text("columns", "Explorer.Columns").When(t => t["kind"] != "CLUSTERED COLUMNSTORE"),
            Text("include", "INCLUDE").When(t => t["kind"] == "NONCLUSTERED"),
            Text("where", "WHERE").When(t => t["kind"] is "NONCLUSTERED" or "NONCLUSTERED COLUMNSTORE"),
            Text("using", "USING XML INDEX … FOR").When(t => t["kind"] == "XML"),
            Choice("grid", "USING", ["GEOGRAPHY_AUTO_GRID", "GEOMETRY_AUTO_GRID"]).When(t => t["kind"] == "SPATIAL"),
            Text("bounding_box", "BOUNDING_BOX").When(t => t["kind"] == "SPATIAL" && t["grid"] == "GEOMETRY_AUTO_GRID"),
            Text("paths", "FOR (paths)").When(t => t["kind"] == "JSON"),
            Choice("metric", "METRIC", ["cosine", "euclidean", "dot"]).When(t => t["kind"] == "VECTOR"),
            Text("fill_factor", "FILLFACTOR").When(t => t["kind"] is "NONCLUSTERED" or "CLUSTERED"),
            Check("online", "ONLINE = ON").When(t => t["kind"] is "NONCLUSTERED" or "CLUSTERED"),
            Choice("compression", "DATA_COMPRESSION", ["", "NONE", "ROW", "PAGE"]).When(t => t["kind"] is "NONCLUSTERED" or "CLUSTERED"),
        ]);
    }

    internal static IEnumerable<string> IndexScript(MsTask t)
    {
        var kind = t["kind"];
        if (t["table"].Length == 0 || t["name"].Length == 0 || (kind != "CLUSTERED COLUMNSTORE" && t["columns"].Length == 0))
        {
            return [];
        }

        var on = $"{Q(t["name"])} ON {Qualified(t["table"])}";
        var columns = $" ({t["columns"]})";
        var where = t["where"].Length > 0 ? $" WHERE {t["where"]}" : string.Empty;
        List<string> options = [];
        if (Number(t["fill_factor"], 0) > 0)
        {
            options.Add($"FILLFACTOR = {Number(t["fill_factor"], 0)}");
        }

        if (t.On("online"))
        {
            options.Add("ONLINE = ON");
        }

        if (t["compression"].Length > 0)
        {
            options.Add($"DATA_COMPRESSION = {t["compression"]}");
        }

        var with = options.Count > 0 ? $" WITH ({string.Join(", ", options)})" : string.Empty;
        if (kind is "NONCLUSTERED" or "CLUSTERED")
        {
            return [$"CREATE {(t.On("unique") ? "UNIQUE " : string.Empty)}{kind} INDEX {on}{columns}{(t["include"].Length > 0 && kind == "NONCLUSTERED" ? $" INCLUDE ({t["include"]})" : string.Empty)}{(kind == "NONCLUSTERED" ? where : string.Empty)}{with};"];
        }

        if (kind == "CLUSTERED COLUMNSTORE")
        {
            return [$"CREATE CLUSTERED COLUMNSTORE INDEX {on};"];
        }

        if (kind == "NONCLUSTERED COLUMNSTORE")
        {
            return [$"CREATE NONCLUSTERED COLUMNSTORE INDEX {on}{columns}{where};"];
        }

        if (kind == "PRIMARY XML")
        {
            return [$"CREATE PRIMARY XML INDEX {on}{columns};"];
        }

        if (kind == "XML")
        {
            return [$"CREATE XML INDEX {on}{columns} USING XML INDEX {t["using"]};"];
        }

        if (kind == "SPATIAL")
        {
            return [$"CREATE SPATIAL INDEX {on}{columns} USING {t["grid"]}{(t["grid"] == "GEOMETRY_AUTO_GRID" ? $" WITH (BOUNDING_BOX = ({t["bounding_box"]}))" : string.Empty)};"];
        }

        return kind == "JSON"
            ? [$"CREATE JSON INDEX {on}{columns}{(t["paths"].Length > 0 ? $" FOR ({t["paths"]})" : string.Empty)};"]
            : [$"CREATE VECTOR INDEX {on}{columns} WITH (METRIC = '{t["metric"]}', TYPE = 'DiskANN');"];
    }

    private static MsTask Rebuild(MsAdminViewModel vm, MsRow row) =>
        new(string.Empty, vm.Database, t =>
        {
            List<string> options = [];
            if (Number(t["fill_factor"], 0) > 0)
            {
                options.Add($"FILLFACTOR = {Number(t["fill_factor"], 0)}");
            }

            if (t.On("online"))
            {
                options.Add("ONLINE = ON");
            }

            if (t.On("sort_in_tempdb"))
            {
                options.Add("SORT_IN_TEMPDB = ON");
            }

            if (t["compression"].Length > 0)
            {
                options.Add($"DATA_COMPRESSION = {t["compression"]}");
            }

            return [$"ALTER INDEX {Q(ColumnName(row.Name))} ON {ColumnTable(row.Name)} REBUILD{(options.Count > 0 ? $" WITH ({string.Join(", ", options)})" : string.Empty)};"];
        },
        [
            Text("fill_factor", "FILLFACTOR"),
            Check("online", "ONLINE = ON"),
            Check("sort_in_tempdb", "SORT_IN_TEMPDB = ON"),
            Choice("compression", "DATA_COMPRESSION", ["", "NONE", "ROW", "PAGE"]),
        ]);

    private static async Task<MsTask> NewStatistics(MsAdminViewModel vm, string? table)
    {
        var tables = table is null ? await vm.NamesAsync(Tables).ConfigureAwait(true) : [table];
        return new MsTask(string.Empty, vm.Database, t =>
        {
            if (t["table"].Length == 0 || t["name"].Length == 0 || t["columns"].Length == 0)
            {
                return [];
            }

            var where = t["where"].Length > 0 ? $" WHERE {t["where"]}" : string.Empty;
            return [$"CREATE STATISTICS {Q(t["name"])} ON {Qualified(t["table"])} ({t["columns"]}){where} WITH {Sample(t)}{(t.On("norecompute") ? ", NORECOMPUTE" : string.Empty)};"];
        },
        [
            Choice("table", "Import.Table", tables),
            Text("name", "DataSource.Name"),
            Text("columns", "Explorer.Columns"),
            Text("where", "WHERE"),
            Choice("sample", "Ms.F.Sample", ["FULLSCAN", "SAMPLE"]),
            Text("percent", "PERCENT", "50").When(t => t["sample"] == "SAMPLE"),
            Check("norecompute", "NORECOMPUTE"),
        ]);
    }

    private static string Sample(MsTask t) => t["sample"] switch
    {
        "SAMPLE" => $"SAMPLE {Number(t["percent"], 50)} PERCENT",
        var other => other,
    };

    private static MsTask UpdateStatistics(MsAdminViewModel vm, string name) =>
        new(string.Empty, vm.Database, t => [$"UPDATE STATISTICS {ColumnTable(name)} {Q(ColumnName(name))} WITH {Sample(t)};"],
        [
            Choice("sample", "Ms.F.Sample", ["FULLSCAN", "SAMPLE", "RESAMPLE"]),
            Text("percent", "PERCENT", "50").When(t => t["sample"] == "SAMPLE"),
        ]);

    /// <summary>Verifies the ledger against a digest made now; verification reads under snapshot isolation, which the form can turn on.</summary>
    private static async Task<MsTask> VerifyLedger(MsAdminViewModel vm)
    {
        var snapshot = await vm.ValueAsync("SELECT snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID()").ConfigureAwait(true) == "1";
        return new MsTask(string.Empty, vm.Database, t =>
        [
            .. t.On("snapshot") ? new[] { "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;" } : [],
            "DECLARE @d TABLE (digest nvarchar(max)); INSERT @d EXEC sys.sp_generate_database_ledger_digest; DECLARE @json nvarchar(max) = (SELECT TOP (1) digest FROM @d);",
            "EXEC sys.sp_verify_database_ledger @json; SELECT N'OK' AS verification;",
        ],
        [Check("snapshot", "ALLOW_SNAPSHOT_ISOLATION ON", !snapshot).When(_ => !snapshot)])
        { IsQuery = true };
    }

    private static MsTask LedgerTable(MsAdminViewModel vm) =>
        new(string.Empty, vm.Database, t => t["name"].Length == 0 || t["columns"].Length == 0 ? []
            : [$"CREATE TABLE {Qualified(t["name"])} (\n{t["columns"]}\n) WITH ({(t["kind"] == "APPEND_ONLY" ? "LEDGER = ON (APPEND_ONLY = ON)" : "SYSTEM_VERSIONING = ON, LEDGER = ON")});"],
        [
            Text("name", "DataSource.Name", "dbo."),
            Choice("kind", "LEDGER", ["UPDATABLE", "APPEND_ONLY"]),
            Lines("columns", "Explorer.Columns", "id int NOT NULL PRIMARY KEY,\nnote nvarchar(100) NULL"),
        ]);
}
