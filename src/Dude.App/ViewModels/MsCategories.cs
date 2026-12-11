using Dude.Tools.SqlServer;
using static Dude.App.ViewModels.MsSql;

namespace Dude.App.ViewModels;

/// <summary>
/// The server-level categories of the SQL Server administration tab: logins, server roles, credentials, audits, linked
/// servers, backup devices, Resource Governor, Database Mail, server triggers, databases and snapshots.
/// </summary>
public static partial class MsCategories
{
    internal const string Databases = "SELECT name FROM sys.databases WHERE source_database_id IS NULL AND state = 0 ORDER BY name";

    internal const string Logins = "SELECT name FROM sys.server_principals WHERE type IN ('S','U','G','E','X') AND name NOT LIKE '##%' ORDER BY name";

    internal static readonly MsAction Drop = new("Design.Action.drop");

    private static readonly string[] LoginKinds = ["WITH PASSWORD", "FROM WINDOWS", "FROM EXTERNAL PROVIDER", "FROM CERTIFICATE", "FROM ASYMMETRIC KEY"];

    /// <summary>
    /// The logins a managed instance makes: SQL logins, Windows accounts (through their Microsoft Entra identity, the
    /// instance's stand-in for Active Directory) and Microsoft Entra principals.
    /// </summary>
    private static readonly string[] ManagedInstanceLoginKinds = ["WITH PASSWORD", "FROM WINDOWS", "FROM EXTERNAL PROVIDER"];

    /// <summary>Every category, server ones first.</summary>
    public static IReadOnlyList<MsCategory> All { get; } = [.. Server(), .. ServerProperties(), .. Availability(), .. Policies(), .. Replication(), .. Maintenance(), .. Multiserver(), .. LogShipping(), .. InDatabase(), .. FullTextCategories(), .. Encryption(), .. DatabaseProperties(), .. Broker(), .. MachineLearningCategories(), .. VirtualizationCategories()];

    private static MsField Text(string key, string label, string text = "") => new(key, MsFieldKind.Text, label, text);

    private static MsField Secret(string key, string label) => new(key, MsFieldKind.Secret, label);

    private static MsField Lines(string key, string label, string text = "") => new(key, MsFieldKind.Lines, label, text);

    private static MsField Check(string key, string label, bool value = false) => new MsField(key, MsFieldKind.Check, label).Checked(value);

    private static MsField Choice(string key, string label, IEnumerable<string> options, string value = "") => new(key, MsFieldKind.Choice, label, value, options);

    private static MsField Items(string key, string label, IEnumerable<string> names, IEnumerable<string>? ticked = null) => new MsField(key, MsFieldKind.Items, label).With(names, ticked);

    private static bool Is(MsRow row, string column, string value) => string.Equals(row[column], value, StringComparison.OrdinalIgnoreCase);

    /// <summary>An online database that is not a system database.</summary>
    private static bool OnlineUserDatabase(MsRow row) => Is(row, "state", "ONLINE") && !IsSystem(row.Name);

    private static IEnumerable<MsCategory> Server() =>
    [
        new("logins", false, """
            SELECT p.name, p.type_desc AS type, CASE p.is_disabled WHEN 1 THEN 'DISABLED' ELSE 'ENABLED' END AS state,
              CASE WHEN LOGINPROPERTY(p.name, 'IsLocked') = 1 THEN 'LOCKED' ELSE '' END AS locked,
              p.default_database_name AS default_database, ISNULL(p.default_language_name, '') AS default_language
            FROM sys.server_principals p WHERE p.type IN ('S','U','G','E','X','C','K') AND p.name NOT LIKE '##%' ORDER BY p.name
            """)
        {
            New = vm => Login(vm, null),
            Actions =
            [
                new("Properties.Title") { Form = Login },
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER LOGIN {Q(r.Name)} ENABLE;"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER LOGIN {Q(r.Name)} DISABLE;"] },
                new("Ms.A.Unlock") { When = r => Is(r, "type", "SQL_LOGIN"), Form = (_, r) => Task.FromResult(Unlock(r.Name)) },
                new("Settings.Page.Permissions") { Opens = "permissions" },
                Drop with { Run = (_, r) => [$"DROP LOGIN {Q(r.Name)};"] },
            ],
        },
        new("server-roles", false, """
            SELECT r.name, CASE r.is_fixed_role WHEN 1 THEN 'FIXED' ELSE '' END AS fixed,
              (SELECT COUNT(*) FROM sys.server_role_members m WHERE m.role_principal_id = r.principal_id) AS members
            FROM sys.server_principals r WHERE r.type = 'R' ORDER BY r.name
            """)
        {
            New = vm => ServerRole(vm, null),
            Actions =
            [
                new("Properties.Title") { Form = ServerRole },
                new("Settings.Page.Permissions") { Opens = "permissions", When = r => !Is(r, "fixed", "FIXED") },
                Drop with { When = r => !Is(r, "fixed", "FIXED") && r.Name != "public", Run = (_, r) => [$"DROP SERVER ROLE {Q(r.Name)};"] },
            ],
        },
        new("credentials", false, "SELECT name, credential_identity AS [identity], CONVERT(varchar(19), create_date, 120) AS created FROM sys.credentials ORDER BY name")
        {
            New = _ => Task.FromResult(Credential(null)),
            Actions =
            [
                new("Properties.Title") { Form = (_, r) => Task.FromResult(Credential(r)) },
                Drop with { Run = (_, r) => [$"DROP CREDENTIAL {Q(r.Name)};"] },
            ],
        },
        new("audits", false, """
            SELECT a.name, a.type_desc AS target, CASE a.is_state_enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              ISNULL(f.log_file_path, '') AS path, a.on_failure_desc AS on_failure
            FROM sys.server_audits a LEFT JOIN sys.server_file_audits f ON f.audit_id = a.audit_id ORDER BY a.name
            """)
        {
            New = Audit,
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER SERVER AUDIT {Q(r.Name)} WITH (STATE = ON);"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER SERVER AUDIT {Q(r.Name)} WITH (STATE = OFF);"] },
                new("Ms.A.ViewLog") { Opens = "audit-log", When = r => Is(r, "target", "FILE") },
                Drop with { Run = (_, r) => [$"ALTER SERVER AUDIT {Q(r.Name)} WITH (STATE = OFF);", $"DROP SERVER AUDIT {Q(r.Name)};"] },
            ],
        },
        new("server-audit-specs", false, """
            SELECT s.name, a.name AS audit, CASE s.is_state_enabled WHEN 1 THEN 'ENABLED' ELSE 'DISABLED' END AS state,
              ISNULL((SELECT STRING_AGG(d.audit_action_name, ', ') FROM sys.server_audit_specification_details d WHERE d.server_specification_id = s.server_specification_id), '') AS groups
            FROM sys.server_audit_specifications s JOIN sys.server_audits a ON a.audit_guid = s.audit_guid ORDER BY s.name
            """)
        {
            New = vm => AuditSpecification(vm, false),
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ALTER SERVER AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = ON);"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"ALTER SERVER AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = OFF);"] },
                Drop with { Run = (_, r) => [$"ALTER SERVER AUDIT SPECIFICATION {Q(r.Name)} WITH (STATE = OFF);", $"DROP SERVER AUDIT SPECIFICATION {Q(r.Name)};"] },
            ],
        },
        new("linked-servers", false, """
            SELECT name, product, provider, ISNULL(data_source, '') AS data_source, ISNULL(catalog, '') AS catalog,
              CASE is_rpc_out_enabled WHEN 1 THEN 'RPC OUT' ELSE '' END AS rpc
            FROM sys.servers WHERE is_linked = 1 ORDER BY name
            """)
        {
            New = vm => Task.FromResult(LinkedServer(vm.Major)),
            Actions =
            [
                new("DataSource.Test") { Query = (_, r) => $"EXEC sp_testlinkedserver {S(r.Name)}; SELECT {S(r.Name)} AS linked_server, 'OK' AS result;" },
                new("Ms.A.Catalogs") { Query = (_, r) => $"EXEC sp_catalogs {S(r.Name)};" },
                Drop with { Run = (_, r) => [$"EXEC master.dbo.sp_dropserver @server = {S(r.Name)}, @droplogins = 'droplogins';"] },
            ],
        },
        new("backup-devices", false, "SELECT name, type_desc AS type, physical_name AS path FROM sys.backup_devices ORDER BY name")
        {
            New = vm => BackupDevice(vm),
            Actions =
            [
                new("Ms.A.Contents") { Query = (_, r) => $"RESTORE HEADERONLY FROM {Q(r.Name)};" },
                Drop with { Run = (_, r) => [$"EXEC sp_dropdevice {S(r.Name)};"] },
            ],
        },
        new("resource-pools", false, """
            SELECT name, min_cpu_percent, max_cpu_percent, cap_cpu_percent, min_memory_percent, max_memory_percent,
              (SELECT CASE is_enabled WHEN 1 THEN 'GOVERNOR ON' ELSE 'GOVERNOR OFF' END FROM sys.resource_governor_configuration) AS governor
            FROM sys.resource_governor_resource_pools ORDER BY name
            """)
        {
            New = _ => Task.FromResult(Pool(null)),
            Actions =
            [
                new("Properties.Title") { Form = (_, r) => Task.FromResult(Pool(r)), When = r => r.Name is not ("internal" or "default") },
                new("Ms.A.Reconfigure") { Run = (_, _) => ["ALTER RESOURCE GOVERNOR RECONFIGURE;"] },
                new("Ms.A.GovernorOff") { When = r => Is(r, "governor", "GOVERNOR ON"), Run = (_, _) => ["ALTER RESOURCE GOVERNOR DISABLE;"] },
                Drop with { When = r => r.Name is not ("internal" or "default"), Run = (_, r) => [$"DROP RESOURCE POOL {Q(r.Name)};", "ALTER RESOURCE GOVERNOR RECONFIGURE;"] },
            ],
        },
        new("workload-groups", false, """
            SELECT g.name, p.name AS pool, g.importance, g.request_max_memory_grant_percent AS max_memory_grant, g.max_dop,
              ISNULL((SELECT CONCAT(OBJECT_SCHEMA_NAME(classifier_function_id), '.', OBJECT_NAME(classifier_function_id)) FROM sys.resource_governor_configuration WHERE classifier_function_id <> 0), '') AS classifier
            FROM sys.resource_governor_workload_groups g JOIN sys.resource_governor_resource_pools p ON p.pool_id = g.pool_id ORDER BY g.name
            """)
        {
            New = vm => WorkloadGroup(vm),
            Actions =
            [
                new("Ms.A.Classifier") { Form = Classifier },
                Drop with { When = r => r.Name is not ("internal" or "default"), Run = (_, r) => [$"DROP WORKLOAD GROUP {Q(r.Name)};", "ALTER RESOURCE GOVERNOR RECONFIGURE;"] },
            ],
        },
        new("mail-profiles", false, """
            SELECT p.name, ISNULL(p.description, '') AS description,
              ISNULL((SELECT STRING_AGG(a.name, ', ') FROM msdb.dbo.sysmail_profileaccount pa JOIN msdb.dbo.sysmail_account a ON a.account_id = pa.account_id WHERE pa.profile_id = p.profile_id), '') AS accounts,
              CASE WHEN EXISTS (SELECT 1 FROM msdb.dbo.sysmail_principalprofile pp WHERE pp.profile_id = p.profile_id AND pp.is_default = 1) THEN 'DEFAULT' ELSE '' END AS is_default
            FROM msdb.dbo.sysmail_profile p ORDER BY p.name
            """)
        {
            New = MailSetup,
            Actions =
            [
                new("Ms.A.SendTest") { Form = (_, r) => Task.FromResult(TestMail(r.Name)) },
                new("Ms.A.MailLog") { Opens = "mail-log" },
                Drop with { Run = (_, r) => [$"EXEC msdb.dbo.sysmail_delete_profile_sp @profile_name = {S(r.Name)};"] },
            ],
        },
        new("mail-accounts", false, """
            SELECT a.name, a.email_address AS email, s.servername AS smtp_server, s.port, CASE s.enable_ssl WHEN 1 THEN 'SSL' ELSE '' END AS ssl
            FROM msdb.dbo.sysmail_account a JOIN msdb.dbo.sysmail_server s ON s.account_id = a.account_id ORDER BY a.name
            """)
        {
            New = MailSetup,
            Actions = [Drop with { Run = (_, r) => [$"EXEC msdb.dbo.sysmail_delete_account_sp @account_name = {S(r.Name)};"] }],
        },
        new("server-triggers", false, """
            SELECT t.name, CASE t.is_disabled WHEN 1 THEN 'DISABLED' ELSE 'ENABLED' END AS state,
              ISNULL((SELECT STRING_AGG(e.type_desc, ', ') FROM sys.server_trigger_events e WHERE e.object_id = t.object_id), '') AS events
            FROM sys.server_triggers t ORDER BY t.name
            """)
        {
            New = _ => Task.FromResult(Trigger(true)),
            Actions =
            [
                new("Design.Action.enable") { When = r => Is(r, "state", "DISABLED"), Run = (_, r) => [$"ENABLE TRIGGER {Q(r.Name)} ON ALL SERVER;"] },
                new("Design.Action.disable") { When = r => Is(r, "state", "ENABLED"), Run = (_, r) => [$"DISABLE TRIGGER {Q(r.Name)} ON ALL SERVER;"] },
                Drop with { Run = (_, r) => [$"DROP TRIGGER {Q(r.Name)} ON ALL SERVER;"] },
            ],
        },
        new("databases", false, """
            SELECT d.name, d.state_desc AS state, d.recovery_model_desc AS recovery, CONCAT('LEVEL ', d.compatibility_level) AS compatibility,
              CASE d.is_encrypted WHEN 1 THEN 'ENCRYPTED' ELSE '' END AS tde, d.user_access_desc AS access, d.containment_desc AS containment
            FROM sys.databases d WHERE d.source_database_id IS NULL ORDER BY d.name
            """)
        {
            New = NewDatabase,
            Actions =
            [
                new("Properties.Title") { Form = DatabaseOptions, When = r => Is(r, "state", "ONLINE") },
                new("Explorer.BackUp") { Opens = "backup", When = r => Is(r, "state", "ONLINE") && r.Name != "tempdb" },
                new("Explorer.Restore") { Opens = "restore", When = r => r.Name != "tempdb" },
                new("Ms.A.Offline") { When = OnlineUserDatabase, Run = (_, r) => [$"ALTER DATABASE {Q(r.Name)} SET OFFLINE WITH ROLLBACK IMMEDIATE;"] },
                new("Ms.A.Online") { When = r => Is(r, "state", "OFFLINE"), Run = (_, r) => [$"ALTER DATABASE {Q(r.Name)} SET ONLINE;"] },
                new("Ms.A.Shrink") { When = r => Is(r, "state", "ONLINE"), Form = Shrink },
                new("Ms.A.Snapshot") { When = OnlineUserDatabase, Form = Snapshot },
                new("Ms.A.Encryption") { When = OnlineUserDatabase, Form = Encryption },
                new("Ms.A.EvaluatePolicies") { When = r => Is(r, "state", "ONLINE"), Form = EvaluateDatabase },
                new("Ms.A.Detach") { When = r => !IsSystem(r.Name), Form = (_, r) => Task.FromResult(Detach(r.Name)) },
                new("Ms.A.LogShipping") { When = OnlineUserDatabase, Form = LogShippingForm },
                Drop with { When = r => !IsSystem(r.Name), Run = (_, r) => [$"IF DATABASEPROPERTYEX({S(r.Name)}, 'Status') = 'ONLINE' ALTER DATABASE {Q(r.Name)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;", $"DROP DATABASE {Q(r.Name)};"] },
            ],
            Tools = [new MsTool("Ms.A.Attach") { Form = Attach }],
        },
        new("snapshots", false, """
            SELECT d.name, s.name AS source, CONVERT(varchar(19), d.create_date, 120) AS created
            FROM sys.databases d JOIN sys.databases s ON s.database_id = d.source_database_id ORDER BY d.name
            """)
        {
            Actions =
            [
                new("Ms.A.Revert") { Run = (_, r) => [$"ALTER DATABASE {Q(r["source"])} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;", $"RESTORE DATABASE {Q(r["source"])} FROM DATABASE_SNAPSHOT = {S(r.Name)};", $"ALTER DATABASE {Q(r["source"])} SET MULTI_USER;"] },
                Drop with { Run = (_, r) => [$"DROP DATABASE {Q(r.Name)};"] },
            ],
        },
    ];

    internal static bool IsSystem(string database) => database is "master" or "model" or "msdb" or "tempdb";

    // ---- Logins ----------------------------------------------------------------------------------------------------

    private static string MappedDatabases(string login) => $"""
        DECLARE @sid varbinary(85) = SUSER_SID({S(login)}), @sql nvarchar(max) = N'';
        SELECT @sql += CONCAT(N'SELECT ', QUOTENAME(name, ''''), N' AS name WHERE EXISTS (SELECT 1 FROM ', QUOTENAME(name), N'.sys.database_principals WHERE sid = @sid) UNION ALL ')
        FROM sys.databases WHERE state = 0 AND source_database_id IS NULL AND HAS_DBACCESS(name) = 1;
        SET @sql += N'SELECT NULL WHERE 1 = 0';
        EXEC sp_executesql @sql, N'@sid varbinary(85)', @sid;
        """;

    internal static async Task<MsTask> Login(MsAdminViewModel vm, MsRow? row)
    {
        var databases = await vm.NamesAsync(Databases, "master").ConfigureAwait(true);
        var languages = await vm.NamesAsync("SELECT name FROM sys.syslanguages ORDER BY name", "master").ConfigureAwait(true);
        var roles = await vm.NamesAsync("SELECT name FROM sys.server_principals WHERE type = 'R' AND name <> 'public' AND name NOT LIKE '##%' ORDER BY name", "master").ConfigureAwait(true);
        var credentials = await vm.NamesAsync("SELECT name FROM sys.credentials ORDER BY name", "master").ConfigureAwait(true);
        var certificates = await vm.NamesAsync("SELECT name FROM sys.certificates WHERE name NOT LIKE '##%' ORDER BY name", "master").ConfigureAwait(true);
        var keys = await vm.NamesAsync("SELECT name FROM sys.asymmetric_keys WHERE name NOT LIKE '##%' ORDER BY name", "master").ConfigureAwait(true);
        var original = row?.Name;
        List<string> memberOf = [], mapped = [];
        bool policy = true, expiration = false;
        var credential = string.Empty;
        if (original is not null)
        {
            memberOf = await vm.NamesAsync($"""
                SELECT r.name FROM sys.server_role_members m JOIN sys.server_principals r ON r.principal_id = m.role_principal_id
                JOIN sys.server_principals p ON p.principal_id = m.member_principal_id WHERE p.name = {S(original)}
                """, "master").ConfigureAwait(true);
            var flags = await vm.TableAsync($"SELECT is_policy_checked, is_expiration_checked FROM sys.sql_logins WHERE name = {S(original)}", "master").ConfigureAwait(true);
            if (flags.Rows is [var f, ..])
            {
                policy = f[0] == "True";
                expiration = f[1] == "True";
            }

            credential = await vm.ValueAsync($"SELECT c.name FROM sys.server_principals p JOIN sys.credentials c ON c.credential_id = p.credential_id WHERE p.name = {S(original)}", "master").ConfigureAwait(true);
            mapped = await vm.NamesAsync(MappedDatabases(original), "master").ConfigureAwait(true);
        }

        var isNew = original is null;
        bool HasPassword(MsTask t) => isNew ? t["kind"] == "WITH PASSWORD" : row!["type"] == "SQL_LOGIN";
        var mi = vm.EngineEdition == 8;

        // A login mapped to a certificate or an asymmetric key has no default database or language (the server refuses them).
        bool HasDefaults(MsTask t) => isNew ? t["kind"] is not ("FROM CERTIFICATE" or "FROM ASYMMETRIC KEY") : row!["type"] is not ("CERTIFICATE_MAPPED_LOGIN" or "ASYMMETRIC_KEY_MAPPED_LOGIN");
        return new MsTask(string.Empty, "master", t => isNew ? CreateLogin(t, mi) : AlterLogin(t, row!), [
            Text("name", "DataSource.Name", original ?? string.Empty),
            Choice("kind", "Accounts.Plugin", mi ? ManagedInstanceLoginKinds : LoginKinds).When(_ => isNew),
            Text("entra_name", "Ms.F.EntraName").When(t => isNew && mi && t["kind"] == "FROM WINDOWS"),
            Text("object_id", "OBJECT_ID").When(t => isNew && mi && t["kind"] == "FROM EXTERNAL PROVIDER"),
            Secret("password", "PASSWORD").When(HasPassword),
            Check("must_change", "MUST_CHANGE").When(t => isNew && HasPassword(t)),
            Check("check_policy", "CHECK_POLICY", policy).When(HasPassword),
            Check("check_expiration", "CHECK_EXPIRATION", expiration).When(HasPassword),
            Choice("certificate", "CERTIFICATE", certificates).When(t => isNew && t["kind"] == "FROM CERTIFICATE"),
            Choice("asymmetric_key", "ASYMMETRIC KEY", keys).When(t => isNew && t["kind"] == "FROM ASYMMETRIC KEY"),
            Choice("default_database", "DEFAULT_DATABASE", databases, row?["default_database"] ?? "master").When(HasDefaults),
            Choice("default_language", "DEFAULT_LANGUAGE", ["", .. languages], row?["default_language"] ?? string.Empty).When(HasDefaults),
            Choice("credential", "CREDENTIAL", ["", .. credentials], credential),
            Items("roles", "Ms.F.ServerRoles", roles, memberOf),
            Items("mappings", "Ms.F.UserMappings", databases, mapped),
        ]);
    }

    private static IEnumerable<string> CreateLogin(MsTask t, bool mi)
    {
        var windowsOnMi = mi && t["kind"] == "FROM WINDOWS";
        if (t["name"].Length == 0 || (t["kind"] == "WITH PASSWORD" && t["password"].Length == 0) || (windowsOnMi && t["entra_name"].Length == 0))
        {
            yield break;
        }

        // On a managed instance a Windows account logs in as its Microsoft Entra identity: the login takes that name,
        // and the database users migrated with the account are mapped to it.
        var name = Q(windowsOnMi ? t["entra_name"] : t["name"]);
        var options = new List<string>();
        if (t["kind"] is "WITH PASSWORD" or "FROM WINDOWS" || (mi && t["kind"] == "FROM EXTERNAL PROVIDER"))
        {
            options.Add($"DEFAULT_DATABASE = {Q(t["default_database"])}");
            if (t["default_language"].Length > 0)
            {
                options.Add($"DEFAULT_LANGUAGE = {Q(t["default_language"])}");
            }
        }

        if (t["kind"] == "WITH PASSWORD")
        {
            options.Add($"CHECK_EXPIRATION = {OnOff(t.On("check_expiration") || t.On("must_change"))}");
            options.Add($"CHECK_POLICY = {OnOff(t.On("check_policy") || t.On("must_change"))}");
            if (t["credential"].Length > 0)
            {
                options.Add($"CREDENTIAL = {Q(t["credential"])}");
            }
        }

        if (mi && t["kind"] == "FROM EXTERNAL PROVIDER" && t["object_id"].Length > 0)
        {
            options.Insert(0, $"OBJECT_ID = '{t["object_id"].Replace("'", "''", StringComparison.Ordinal)}'");
        }

        yield return t["kind"] switch
        {
            "WITH PASSWORD" => $"CREATE LOGIN {name} WITH PASSWORD = {S(t["password"])}{(t.On("must_change") ? " MUST_CHANGE" : string.Empty)}, {string.Join(", ", options)};",
            "FROM WINDOWS" when mi => $"CREATE LOGIN {name} FROM EXTERNAL PROVIDER WITH {string.Join(", ", options)};",
            "FROM WINDOWS" => $"CREATE LOGIN {name} FROM WINDOWS WITH {string.Join(", ", options)};",
            "FROM CERTIFICATE" => $"CREATE LOGIN {name} FROM CERTIFICATE {Q(t["certificate"])};",
            "FROM ASYMMETRIC KEY" => $"CREATE LOGIN {name} FROM ASYMMETRIC KEY {Q(t["asymmetric_key"])};",
            _ when mi => $"CREATE LOGIN {name} FROM EXTERNAL PROVIDER WITH {string.Join(", ", options)};",
            _ => $"CREATE LOGIN {name} FROM EXTERNAL PROVIDER;",
        };
        if (t["kind"] != "WITH PASSWORD" && t["credential"].Length > 0)
        {
            yield return $"ALTER LOGIN {name} WITH CREDENTIAL = {Q(t["credential"])};";
        }

        foreach (var role in t.Ticked("roles"))
        {
            yield return $"ALTER SERVER ROLE {Q(role.Name)} ADD MEMBER {name};";
        }

        foreach (var database in t.Ticked("mappings"))
        {
            yield return windowsOnMi
                ? $"USE {Q(database.Name)}; ALTER USER {Q(t["name"])} WITH LOGIN = {name};"
                : $"USE {Q(database.Name)}; CREATE USER {name} FOR LOGIN {name};";
        }
    }

    private static IEnumerable<string> AlterLogin(MsTask t, MsRow row)
    {
        if (t["name"].Length == 0)
        {
            yield break;
        }

        var name = Q(t["name"]);
        if (t["name"] != row.Name)
        {
            yield return $"ALTER LOGIN {Q(row.Name)} WITH NAME = {name};";
        }

        if (row["type"] == "SQL_LOGIN")
        {
            if (t["password"].Length > 0)
            {
                yield return $"ALTER LOGIN {name} WITH PASSWORD = {S(t["password"])};";
            }

            if (Changed(t, "check_policy") || Changed(t, "check_expiration"))
            {
                yield return $"ALTER LOGIN {name} WITH CHECK_POLICY = {OnOff(t.On("check_policy"))}, CHECK_EXPIRATION = {OnOff(t.On("check_expiration"))};";
            }
        }

        if (t["default_database"] != row["default_database"])
        {
            yield return $"ALTER LOGIN {name} WITH DEFAULT_DATABASE = {Q(t["default_database"])};";
        }

        if (t["default_language"] != row["default_language"] && t["default_language"].Length > 0)
        {
            yield return $"ALTER LOGIN {name} WITH DEFAULT_LANGUAGE = {Q(t["default_language"])};";
        }

        if (Changed(t, "credential"))
        {
            yield return t["credential"].Length > 0 ? $"ALTER LOGIN {name} WITH CREDENTIAL = {Q(t["credential"])};" : $"ALTER LOGIN {name} WITH NO CREDENTIAL;";
        }

        var (addedRoles, removedRoles) = t.Changes("roles");
        foreach (var role in addedRoles)
        {
            yield return $"ALTER SERVER ROLE {Q(role)} ADD MEMBER {name};";
        }

        foreach (var role in removedRoles)
        {
            yield return $"ALTER SERVER ROLE {Q(role)} DROP MEMBER {name};";
        }

        var (added, removed) = t.Changes("mappings");
        foreach (var database in added)
        {
            yield return $"USE {Q(database)}; CREATE USER {name} FOR LOGIN {name};";
        }

        foreach (var database in removed)
        {
            yield return $"USE {Q(database)}; DECLARE @drop nvarchar(300) = (SELECT N'DROP USER ' + QUOTENAME(name) FROM sys.database_principals WHERE sid = SUSER_SID({S(t["name"])})); EXEC (@drop);";
        }
    }

    /// <summary>Whether a field differs from the value the form opened with.</summary>
    private static bool Changed(MsTask t, string key) => t.Initial(key) != (t.Field(key).Kind == MsFieldKind.Check ? t.On(key).ToString() : t[key]);

    private static MsTask Unlock(string login) =>
        new(string.Empty, "master", t => t["password"].Length == 0 ? [] : [$"ALTER LOGIN {Q(login)} WITH PASSWORD = {S(t["password"])} UNLOCK;"],
            [Secret("password", "PASSWORD")]);

    // ---- Server roles, credentials ---------------------------------------------------------------------------------

    private static async Task<MsTask> ServerRole(MsAdminViewModel vm, MsRow? row)
    {
        var logins = await vm.NamesAsync("SELECT name FROM sys.server_principals WHERE type IN ('S','U','G','E','X','R') AND name NOT LIKE '##%' AND name <> 'public' ORDER BY name", "master").ConfigureAwait(true);
        var members = row is null ? [] : await vm.NamesAsync($"""
            SELECT p.name FROM sys.server_role_members m JOIN sys.server_principals r ON r.principal_id = m.role_principal_id
            JOIN sys.server_principals p ON p.principal_id = m.member_principal_id WHERE r.name = {S(row.Name)}
            """, "master").ConfigureAwait(true);
        List<string> owners = row is null ? ["", .. logins.Where(l => !l.Contains('\\', StringComparison.Ordinal))] : [];
        return new MsTask(string.Empty, "master", t => RoleScript(t, row?.Name, "SERVER ROLE"), [
            Text("name", "DataSource.Name", row?.Name ?? string.Empty).When(_ => row is null),
            Choice("owner", "AUTHORIZATION", owners).When(_ => row is null),
            Items("members", "Ms.F.Members", logins.Where(l => l != row?.Name), members),
        ]);
    }

    /// <summary>CREATE ROLE (server or database) and the members added or dropped.</summary>
    internal static IEnumerable<string> RoleScript(MsTask t, string? existing, string kind)
    {
        var name = existing ?? t["name"];
        if (name.Length == 0)
        {
            yield break;
        }

        if (existing is null)
        {
            yield return $"CREATE {kind} {Q(name)}{(t["owner"].Length > 0 ? $" AUTHORIZATION {Q(t["owner"])}" : string.Empty)};";
        }

        var (added, removed) = t.Changes("members");
        foreach (var member in added)
        {
            yield return $"ALTER {kind} {Q(name)} ADD MEMBER {Q(member)};";
        }

        foreach (var member in removed)
        {
            yield return $"ALTER {kind} {Q(name)} DROP MEMBER {Q(member)};";
        }
    }

    private static MsTask Credential(MsRow? row) =>
        new(string.Empty, "master", t =>
        {
            if (t["name"].Length == 0 || t["identity"].Length == 0)
            {
                return [];
            }

            var secret = t["secret"].Length > 0 ? $", SECRET = {S(t["secret"])}" : string.Empty;
            return [$"{(row is null ? "CREATE" : "ALTER")} CREDENTIAL {Q(t["name"])} WITH IDENTITY = {S(t["identity"])}{secret};"];
        },
        [
            Text("name", "DataSource.Name", row?.Name ?? string.Empty).When(_ => row is null),
            Text("identity", "IDENTITY", row?["identity"] ?? string.Empty),
            Secret("secret", "SECRET"),
        ]);

    // ---- Audits ----------------------------------------------------------------------------------------------------

    private static async Task<MsTask> Audit(MsAdminViewModel vm)
    {
        var folder = await vm.ValueAsync("SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var to = t["to"] == "FILE"
                ? $"TO FILE (FILEPATH = {S(t["path"])}, MAXSIZE = {Number(t["maxsize"], 10)} MB, MAX_ROLLOVER_FILES = {Number(t["rollover"], 5)})"
                : $"TO {t["to"]}";
            var where = t["where"].Length > 0 ? $" WHERE {t["where"]}" : string.Empty;
            return [$"CREATE SERVER AUDIT {Q(t["name"])} {to} WITH (QUEUE_DELAY = {Number(t["delay"], 1000)}, ON_FAILURE = {t["on_failure"]}){where};"];
        },
        [
            Text("name", "DataSource.Name"),
            Choice("to", "TO", ["FILE", "APPLICATION_LOG", "SECURITY_LOG"]),
            Text("path", "FILEPATH", folder).When(t => t["to"] == "FILE"),
            Text("maxsize", "MAXSIZE (MB)", "10").When(t => t["to"] == "FILE"),
            Text("rollover", "MAX_ROLLOVER_FILES", "5").When(t => t["to"] == "FILE"),
            Text("delay", "QUEUE_DELAY", "1000"),
            Choice("on_failure", "ON_FAILURE", ["CONTINUE", "FAIL_OPERATION", "SHUTDOWN"]),
            Text("where", "WHERE"),
        ]);
    }

    internal static async Task<MsTask> AuditSpecification(MsAdminViewModel vm, bool database)
    {
        var audits = await vm.NamesAsync("SELECT name FROM sys.server_audits ORDER BY name", "master").ConfigureAwait(true);
        var groups = await vm.NamesAsync($"SELECT DISTINCT name FROM sys.dm_audit_actions WHERE class_desc = '{(database ? "DATABASE" : "SERVER")}' AND configuration_level = 'Group' ORDER BY name", "master").ConfigureAwait(true);
        var kind = database ? "DATABASE AUDIT SPECIFICATION" : "SERVER AUDIT SPECIFICATION";
        return new MsTask(string.Empty, database ? vm.Database : "master", t =>
        {
            var actions = t.Ticked("groups").Select(g => g.Name).Concat(t["actions"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
            return t["name"].Length == 0 || t["audit"].Length == 0 || actions.Count == 0 ? []
                : [$"CREATE {kind} {Q(t["name"])} FOR SERVER AUDIT {Q(t["audit"])} {string.Join(", ", actions.Select(a => $"ADD ({a})"))} WITH (STATE = {OnOff(t.On("state"))});"];
        },
        [
            Text("name", "DataSource.Name"),
            Choice("audit", "FOR SERVER AUDIT", audits),
            Items("groups", "Ms.F.ActionGroups", groups),
            Lines("actions", "Ms.F.AuditActions").When(_ => database),
            Check("state", "STATE = ON", true),
        ]);
    }

    // ---- Linked servers, devices ----------------------------------------------------------------------------------

    /// <summary>
    /// A new linked server; SQL Server 2017 on Linux links only through the SQL Server Native Client, later versions
    /// through the OLE DB driver too.
    /// </summary>
    internal static MsTask LinkedServer(int major) =>
        new(string.Empty, "master", t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var name = S(t["name"]);
            var sqlServer = t["type"] == "SQL Server";
            List<string> statements = [sqlServer
                ? $"EXEC master.dbo.sp_addlinkedserver @server = {name}, @srvproduct = N'SQL Server';"
                : $"EXEC master.dbo.sp_addlinkedserver @server = {name}, @srvproduct = {S(t["product"])}, @provider = {S(t["provider"])}, @datasrc = {S(t["data_source"])}"
                    + (t["catalog"].Length > 0 ? $", @catalog = {S(t["catalog"])}" : string.Empty)
                    + (t["provider_string"].Length > 0 ? $", @provstr = {S(t["provider_string"])}" : string.Empty) + ";"];
            statements.Add(t["security"] switch
            {
                "@useself = TRUE" => $"EXEC master.dbo.sp_addlinkedsrvlogin @rmtsrvname = {name}, @useself = N'True';",
                "@rmtuser" => $"EXEC master.dbo.sp_addlinkedsrvlogin @rmtsrvname = {name}, @useself = N'False', @locallogin = NULL, @rmtuser = {S(t["remote_user"])}, @rmtpassword = {S(t["remote_password"])};",
                _ => $"EXEC master.dbo.sp_droplinkedsrvlogin @rmtsrvname = {name}, @locallogin = NULL;",
            });
            statements.Add($"EXEC master.dbo.sp_serveroption @server = {name}, @optname = N'rpc out', @optvalue = N'{(t.On("rpc_out") ? "true" : "false")}';");
            statements.Add($"EXEC master.dbo.sp_serveroption @server = {name}, @optname = N'data access', @optvalue = N'{(t.On("data_access") ? "true" : "false")}';");
            return statements;
        },
        [
            Text("name", "DataSource.Name"),
            Choice("type", "@srvproduct", ["SQL Server", "OLE DB"]),
            Text("product", "@srvproduct", "SQL").When(t => t["type"] != "SQL Server"),
            Choice("provider", "@provider", major >= 15 ? ["MSOLEDBSQL", "MSOLEDBSQL19", "SQLNCLI11"] : ["SQLNCLI11"]).When(t => t["type"] != "SQL Server"),
            Text("data_source", "@datasrc").When(t => t["type"] != "SQL Server"),
            Text("catalog", "@catalog").When(t => t["type"] != "SQL Server"),
            Text("provider_string", "@provstr", "Encrypt=no;TrustServerCertificate=yes").When(t => t["type"] != "SQL Server"),
            Choice("security", "Ms.F.LinkedSecurity", ["@useself = TRUE", "@rmtuser", "NONE"]),
            Text("remote_user", "@rmtuser").When(t => t["security"] == "@rmtuser"),
            Secret("remote_password", "@rmtpassword").When(t => t["security"] == "@rmtuser"),
            Check("rpc_out", "RPC OUT", true),
            Check("data_access", "DATA ACCESS", true),
        ]);

    private static async Task<MsTask> BackupDevice(MsAdminViewModel vm)
    {
        var folder = await vm.ValueAsync("SELECT COALESCE(CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000)), CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000)))", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master",
            t => t["name"].Length == 0 || t["path"].Length == 0 ? [] : [$"EXEC sp_addumpdevice N'disk', {S(t["name"])}, {S(t["path"])};"],
            [Text("name", "DataSource.Name"), Text("path", "Backup.File", folder.TrimEnd('/', '\\') + (folder.Contains('\\', StringComparison.Ordinal) ? "\\" : "/"))]);
    }

    // ---- Resource Governor -----------------------------------------------------------------------------------------

    private static MsTask Pool(MsRow? row)
    {
        string[] settings = ["min_cpu_percent", "max_cpu_percent", "cap_cpu_percent", "min_memory_percent", "max_memory_percent"];
        string[] defaults = ["0", "100", "100", "0", "100"];
        return new MsTask(string.Empty, "master", t => t["name"].Length == 0 ? [] :
            [
                $"{(row is null ? "CREATE" : "ALTER")} RESOURCE POOL {Q(t["name"])} WITH ({string.Join(", ", settings.Select(s => $"{s.ToUpperInvariant()} = {Number(t[s], 0)}"))});",
                "ALTER RESOURCE GOVERNOR RECONFIGURE;",
            ],
            [Text("name", "DataSource.Name", row?.Name ?? string.Empty).When(_ => row is null), .. settings.Select((s, i) => Text(s, s.ToUpperInvariant(), row?[s] ?? defaults[i]))]);
    }

    private static async Task<MsTask> WorkloadGroup(MsAdminViewModel vm)
    {
        var pools = await vm.NamesAsync("SELECT name FROM sys.resource_governor_resource_pools WHERE name <> 'internal' ORDER BY name", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t => t["name"].Length == 0 ? [] :
            [
                $"CREATE WORKLOAD GROUP {Q(t["name"])} WITH (IMPORTANCE = {t["importance"]}, REQUEST_MAX_MEMORY_GRANT_PERCENT = {Number(t["grant"], 25)}, MAX_DOP = {Number(t["max_dop"], 0)}) USING {Q(t["pool"])};",
                "ALTER RESOURCE GOVERNOR RECONFIGURE;",
            ],
            [
                Text("name", "DataSource.Name"),
                Choice("pool", "USING", pools, "default"),
                Choice("importance", "IMPORTANCE", ["MEDIUM", "LOW", "HIGH"]),
                Text("grant", "REQUEST_MAX_MEMORY_GRANT_PERCENT", "25"),
                Text("max_dop", "MAX_DOP", "0"),
            ]);
    }

    /// <summary>A classifier function written from rules ("login name = group" or "app name = group"), made the server's classifier.</summary>
    private static async Task<MsTask> Classifier(MsAdminViewModel vm, MsRow row)
    {
        var groups = await vm.NamesAsync("SELECT name FROM sys.resource_governor_workload_groups WHERE name <> 'internal' ORDER BY name", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            var rules = t["rules"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split('=', 2, StringSplitOptions.TrimEntries)).Where(p => p.Length == 2 && p[0].Length > 0 && p[1].Length > 0).ToList();
            if (t["function"].Length == 0)
            {
                return ["ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = NULL);", "ALTER RESOURCE GOVERNOR RECONFIGURE;"];
            }

            var test = t["match"] == "APP_NAME()" ? "APP_NAME()" : "SUSER_SNAME()";
            var cases = string.Concat(rules.Select(r => $" WHEN {test} = {S(r[0])} THEN {S(r[1])}"));
            var function = Qualified(t["function"]);
            return
            [
                "ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = NULL);",
                "ALTER RESOURCE GOVERNOR RECONFIGURE;",
                $"CREATE OR ALTER FUNCTION {function}() RETURNS sysname WITH SCHEMABINDING AS BEGIN RETURN CASE{cases} ELSE N'default' END; END;",
                $"ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = {function});",
                "ALTER RESOURCE GOVERNOR RECONFIGURE;",
            ];
        },
        [
            Text("function", "CLASSIFIER_FUNCTION", "dbo.dude_classifier"),
            Choice("match", "Ms.F.ClassifyBy", ["SUSER_SNAME()", "APP_NAME()"]),
            Lines("rules", "Ms.F.ClassifierRules", row.Name is "internal" or "default" ? string.Empty : $"name = {row.Name}"),
        ])
        { Hint = string.Join(", ", groups) };
    }

    // ---- Database Mail ---------------------------------------------------------------------------------------------

    private static async Task<MsTask> MailSetup(MsAdminViewModel vm)
    {
        var enabled = await vm.ValueAsync("SELECT CAST(value_in_use AS int) FROM sys.configurations WHERE name = 'Database Mail XPs'", "master").ConfigureAwait(true) == "1";
        var profiles = await vm.NamesAsync("SELECT name FROM msdb.dbo.sysmail_profile ORDER BY name", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            if (t["account"].Length == 0 || t["email"].Length == 0 || t["smtp"].Length == 0 || t["profile"].Length == 0)
            {
                return [];
            }

            List<string> statements = [];
            if (t.On("enable"))
            {
                statements.Add("EXEC sp_configure 'show advanced options', 1; RECONFIGURE; EXEC sp_configure 'Database Mail XPs', 1; RECONFIGURE;");
            }

            var login = t["user"].Length > 0 ? $", @username = {S(t["user"])}, @password = {S(t["password"])}" : string.Empty;
            statements.Add($"EXEC msdb.dbo.sysmail_add_account_sp @account_name = {S(t["account"])}, @email_address = {S(t["email"])}, @display_name = {S(t["display"])}, "
                + $"@replyto_address = {S(t["reply_to"])}, @mailserver_name = {S(t["smtp"])}, @port = {Number(t["port"], 25)}, @enable_ssl = {(t.On("ssl") ? 1 : 0)}{login};");
            var profile = S(t["profile"]);
            statements.Add($"IF NOT EXISTS (SELECT 1 FROM msdb.dbo.sysmail_profile WHERE name = {profile}) EXEC msdb.dbo.sysmail_add_profile_sp @profile_name = {profile};");
            statements.Add($"EXEC msdb.dbo.sysmail_add_profileaccount_sp @profile_name = {profile}, @account_name = {S(t["account"])}, @sequence_number = {Number(t["sequence"], 1)};");
            if (t.On("public"))
            {
                statements.Add($"EXEC msdb.dbo.sysmail_add_principalprofile_sp @profile_name = {profile}, @principal_name = N'public', @is_default = {(t.On("default") ? 1 : 0)};");
            }

            statements.Add($"EXEC msdb.dbo.sysmail_configure_sp @parameter_name = N'AccountRetryAttempts', @parameter_value = {S(Number(t["retries"], 1).ToString(System.Globalization.CultureInfo.InvariantCulture))};");
            statements.Add($"EXEC msdb.dbo.sysmail_configure_sp @parameter_name = N'MaxFileSize', @parameter_value = {S(Number(t["max_file"], 1000000).ToString(System.Globalization.CultureInfo.InvariantCulture))};");
            return statements;
        },
        [
            Check("enable", "Database Mail XPs", !enabled).When(_ => !enabled),
            Text("profile", "Ms.F.Profile", profiles.FirstOrDefault() ?? string.Empty),
            Check("public", "Ms.F.PublicProfile", true),
            Check("default", "Ms.F.DefaultProfile", true).When(t => t.On("public")),
            Text("account", "Ms.F.Account"),
            Text("sequence", "@sequence_number", "1"),
            Text("email", "@email_address"),
            Text("display", "@display_name", "DUDE"),
            Text("reply_to", "@replyto_address"),
            Text("smtp", "@mailserver_name"),
            Text("port", "@port", "25"),
            Check("ssl", "@enable_ssl"),
            Text("user", "@username"),
            Secret("password", "@password").When(t => t["user"].Length > 0),
            Text("retries", "AccountRetryAttempts", "1"),
            Text("max_file", "MaxFileSize", "1000000"),
        ]);
    }

    private static MsTask TestMail(string profile) =>
        new(string.Empty, "msdb", t => t["recipients"].Length == 0 ? [] :
            [$"EXEC msdb.dbo.sp_send_dbmail @profile_name = {S(profile)}, @recipients = {S(t["recipients"])}, @subject = {S(t["subject"])}, @body = {S(t["body"])};"],
            [
                Text("recipients", "@recipients"),
                Text("subject", "@subject", Localization.Loc.Instance["Ms.TestMailSubject"]),
                Lines("body", "@body", Localization.Loc.Instance["Ms.TestMailBody"]),
            ]);

    // ---- Triggers --------------------------------------------------------------------------------------------------

    internal static MsTask Trigger(bool server, string? database = null)
    {
        string[] events = server
            ? ["CREATE_DATABASE", "ALTER_DATABASE", "DROP_DATABASE", "CREATE_LOGIN", "ALTER_LOGIN", "DROP_LOGIN", "DDL_SERVER_LEVEL_EVENTS", "LOGON"]
            : ["CREATE_TABLE", "ALTER_TABLE", "DROP_TABLE", "CREATE_VIEW", "CREATE_PROCEDURE", "ALTER_PROCEDURE", "DROP_PROCEDURE", "DDL_DATABASE_LEVEL_EVENTS"];
        return new MsTask(string.Empty, database ?? "master", t =>
        {
            var ticked = t.Ticked("events").Select(e => e.Name).ToList();
            return t["name"].Length == 0 || ticked.Count == 0 || t["body"].Length == 0 ? []
                : [$"CREATE TRIGGER {Q(t["name"])} ON {(server ? "ALL SERVER" : "DATABASE")} FOR {string.Join(", ", ticked)} AS\nBEGIN\n{t["body"]}\nEND;"];
        },
        [
            Text("name", "DataSource.Name"),
            Items("events", "Explorer.Events", events),
            Lines("body", "Design.Field.body", "SET NOCOUNT ON;\nDECLARE @event nvarchar(100) = EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'nvarchar(100)');\nPRINT @event;"),
        ]);
    }

    // ---- Databases -------------------------------------------------------------------------------------------------

    private static async Task<MsTask> NewDatabase(MsAdminViewModel vm)
    {
        var data = await vm.ValueAsync("SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))", "master").ConfigureAwait(true);
        var log = await vm.ValueAsync("SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(4000))", "master").ConfigureAwait(true);
        var logins = await vm.NamesAsync(Logins, "master").ConfigureAwait(true);
        var engine = vm.EngineEdition;
        string[] levels = [.. new[] { 100, 110, 120, 130, 140, 150, 160, 170 }.Where(l => l <= vm.Major * 10).Reverse().Select(l => l.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        var azure = engine == 5;
        var pool = azure ? await vm.ValueAsync(AzureSqlDatabase.PoolsQuery, "master").ConfigureAwait(true) : string.Empty;
        return new MsTask(string.Empty, "master", t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var name = Q(t["name"]);
            var collate = t["collation"].Length > 0 ? $" COLLATE {t["collation"]}" : string.Empty;
            if (azure)
            {
                return [AzureSqlDatabase.Create(new AzureDatabasePlan
                {
                    Name = t["name"],
                    Collation = t["collation"],
                    Edition = t["edition"],
                    Objective = t["objective"],
                    MaxSizeGb = Number(t["max_gb"], 0),
                    ElasticPool = t.On("in_pool") ? t["pool"] : string.Empty,
                    BackupRedundancy = t["redundancy"],
                })];
            }

            var file = Separator(data);
            var logFile = Separator(log);
            List<string> statements =
            [
                $"CREATE DATABASE {name}{(t["containment"] == "PARTIAL" ? " CONTAINMENT = PARTIAL" : string.Empty)}"
                    + $" ON PRIMARY (NAME = {S(t["name"])}, FILENAME = {S(t["data_path"].TrimEnd('/', '\\') + file + t["name"] + ".mdf")}, SIZE = {Number(t["size"], 8)}MB, FILEGROWTH = {Number(t["growth"], 64)}MB)"
                    + $" LOG ON (NAME = {S(t["name"] + "_log")}, FILENAME = {S(t["log_path"].TrimEnd('/', '\\') + logFile + t["name"] + "_log.ldf")}, SIZE = {Number(t["log_size"], 8)}MB, FILEGROWTH = {Number(t["log_growth"], 64)}MB){collate};",
                $"ALTER DATABASE {name} SET RECOVERY {t["recovery"]};",
                $"ALTER DATABASE {name} SET COMPATIBILITY_LEVEL = {t["level"]};",
            ];
            if (t["owner"].Length > 0)
            {
                statements.Add($"ALTER AUTHORIZATION ON DATABASE::{name} TO {Q(t["owner"])};");
            }

            return statements;
        },
        [
            Text("name", "DataSource.Name"),
            Choice("owner", "AUTHORIZATION", ["", .. logins]).When(_ => !azure),
            Text("collation", "COLLATE"),
            Choice("edition", "Ms.F.ServiceTier", AzureSqlDatabase.Editions).When(_ => azure),
            Check("in_pool", "Ms.F.InElasticPool").When(_ => azure),
            Text("pool", "Ms.F.ElasticPool", pool).When(t => azure && t.On("in_pool")),
            Choice("objective", "Ms.F.ComputeSize", AzureSqlDatabase.Objectives("GeneralPurpose"), "GP_Gen5_2")
                .OptionsFrom(t => AzureSqlDatabase.Objectives(t["edition"])).When(t => azure && !t.On("in_pool")),
            Choice("max_gb", "Ms.F.MaxSizeGb", [.. AzureSqlDatabase.MaxSizes("GeneralPurpose").Select(Invariant)], "32")
                .OptionsFrom(t => [.. AzureSqlDatabase.MaxSizes(t["edition"]).Select(Invariant)]).When(t => azure && AzureSqlDatabase.MaxSizes(t["edition"]).Count > 0),
            Choice("redundancy", "Ms.F.BackupRedundancy", AzureSqlDatabase.Redundancies).When(_ => azure),
            Choice("recovery", "RECOVERY", ["FULL", "SIMPLE", "BULK_LOGGED"]).When(_ => !azure),
            Choice("level", "COMPATIBILITY_LEVEL", levels).When(_ => !azure),
            Choice("containment", "CONTAINMENT", ["NONE", "PARTIAL"]).When(_ => !azure),
            Text("data_path", "Ms.F.DataFolder", data).When(_ => !azure),
            Text("size", "SIZE (MB)", "8").When(_ => !azure),
            Text("growth", "FILEGROWTH (MB)", "64").When(_ => !azure),
            Text("log_path", "Ms.F.LogFolder", log).When(_ => !azure),
            Text("log_size", "LOG SIZE (MB)", "8").When(_ => !azure),
            Text("log_growth", "LOG FILEGROWTH (MB)", "64").When(_ => !azure),
        ]);
    }

    private static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The separator of a server folder: a backslash on Windows paths, a slash otherwise.</summary>
    internal static string Separator(string folder) => folder.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";

    private static async Task<MsTask> Shrink(MsAdminViewModel vm, MsRow row)
    {
        var files = await vm.NamesAsync("SELECT name FROM sys.database_files ORDER BY file_id", row.Name).ConfigureAwait(true);
        const string Whole = "DBCC SHRINKDATABASE";
        return new MsTask(string.Empty, row.Name, t =>
        {
            var option = t["option"].Length > 0 ? $", {t["option"]}" : string.Empty;
            return t["file"] == Whole
                ? [$"DBCC SHRINKDATABASE ({Q(row.Name)}, {Number(t["percent"], 10)}{option});"]
                : [$"DBCC SHRINKFILE ({Q(t["file"])}{(t["option"] == "TRUNCATEONLY" ? string.Empty : $", {Number(t["target"], 0)}")}{option});"];
        },
        [
            Choice("file", "Backup.File", [Whole, .. files]),
            Text("percent", "target_percent", "10").When(t => t["file"] == Whole),
            Text("target", "target_size (MB)", "0").When(t => t["file"] != Whole),
            Choice("option", "Ms.F.ShrinkOption", ["", "NOTRUNCATE", "TRUNCATEONLY"]),
        ]);
    }

    private static async Task<MsTask> Snapshot(MsAdminViewModel vm, MsRow row)
    {
        var files = await vm.TableAsync("SELECT name, physical_name FROM sys.database_files WHERE type = 0 ORDER BY file_id", row.Name).ConfigureAwait(true);
        var folder = Path.GetDirectoryName(files.Rows[0][1].Replace('\\', '/'))!;
        var separator = Separator(files.Rows[0][1]);
        return new MsTask(string.Empty, "master", t =>
        {
            if (t["name"].Length == 0)
            {
                return [];
            }

            var target = t["folder"].TrimEnd('/', '\\') + separator;
            var on = files.Rows.Select(f => $"(NAME = {S(f[0])}, FILENAME = {S(target + t["name"] + "_" + f[0] + ".ss")})");
            return [$"CREATE DATABASE {Q(t["name"])} ON {string.Join(", ", on)} AS SNAPSHOT OF {Q(row.Name)};"];
        },
        [
            Text("name", "DataSource.Name", $"{row.Name}_snapshot_{DateTime.Now:yyyyMMdd_HHmm}"),
            Text("folder", "Ms.F.DataFolder", separator == "\\" ? folder.Replace('/', '\\') : folder),
        ]);
    }

    private static async Task<MsTask> Encryption(MsAdminViewModel vm, MsRow row)
    {
        var certificates = await vm.NamesAsync("SELECT name FROM sys.certificates WHERE name NOT LIKE '##%' AND pvt_key_encryption_type = 'MK' ORDER BY name", "master").ConfigureAwait(true);
        var hasKey = await vm.ValueAsync("SELECT COUNT(*) FROM sys.dm_database_encryption_keys WHERE database_id = DB_ID()", row.Name).ConfigureAwait(true) != "0";
        var hasMaster = await vm.ValueAsync("SELECT COUNT(*) FROM sys.symmetric_keys WHERE name = '##MS_DatabaseMasterKey##'", "master").ConfigureAwait(true) != "0";
        const string New = "+";
        return new MsTask(string.Empty, "master", t =>
        {
            List<string> statements = [];
            var certificate = t["certificate"] == New ? t["new_certificate"] : t["certificate"];
            if (!hasKey && t.On("encrypt"))
            {
                if (certificate.Length == 0 || (t["certificate"] == New && !hasMaster && t["master_password"].Length == 0))
                {
                    return [];
                }

                if (t["certificate"] == New)
                {
                    if (!hasMaster)
                    {
                        statements.Add($"CREATE MASTER KEY ENCRYPTION BY PASSWORD = {S(t["master_password"])};");
                    }

                    statements.Add($"CREATE CERTIFICATE {Q(certificate)} WITH SUBJECT = {S("TDE " + row.Name)};");
                }

                statements.Add($"USE {Q(row.Name)}; CREATE DATABASE ENCRYPTION KEY WITH ALGORITHM = {t["algorithm"]} ENCRYPTION BY SERVER CERTIFICATE {Q(certificate)};");
            }

            statements.Add($"USE master; ALTER DATABASE {Q(row.Name)} SET ENCRYPTION {OnOff(t.On("encrypt"))};");
            return statements;
        },
        [
            Check("encrypt", "ENCRYPTION ON", row["tde"] != "ENCRYPTED"),
            Choice("algorithm", "ALGORITHM", ["AES_256", "AES_192", "AES_128"]).When(t => !hasKey && t.On("encrypt")),
            Choice("certificate", "ENCRYPTION BY SERVER CERTIFICATE", [.. certificates, New]).When(t => !hasKey && t.On("encrypt")),
            Text("new_certificate", "CREATE CERTIFICATE", "dude_tde").When(t => !hasKey && t.On("encrypt") && t["certificate"] == New),
            Secret("master_password", "CREATE MASTER KEY … PASSWORD").When(t => !hasKey && !hasMaster && t.On("encrypt") && t["certificate"] == New),
        ]);
    }

    private static MsTask Detach(string database) =>
        new(string.Empty, "master", t =>
        {
            List<string> statements = [];
            if (t.On("drop_connections"))
            {
                statements.Add($"ALTER DATABASE {Q(database)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;");
            }

            statements.Add($"EXEC sp_detach_db @dbname = {S(database)}, @skipchecks = '{(t.On("update_statistics") ? "false" : "true")}';");
            return statements;
        },
        [Check("drop_connections", "Ms.F.DropConnections", true), Check("update_statistics", "UPDATE STATISTICS")]);

    private static async Task<MsTask> Attach(MsAdminViewModel vm)
    {
        var data = await vm.ValueAsync("SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000))", "master").ConfigureAwait(true);
        return new MsTask(string.Empty, "master", t =>
        {
            var files = t["files"].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (t["name"].Length == 0 || files.Length == 0)
            {
                return [];
            }

            var attach = t.On("rebuild_log") ? "FOR ATTACH_REBUILD_LOG" : "FOR ATTACH";
            return [$"CREATE DATABASE {Q(t["name"])} ON {string.Join(", ", files.Select(f => $"(FILENAME = {S(f)})"))} {attach};"];
        },
        [
            Text("name", "DataSource.Name"),
            Lines("files", "DataSource.Files", data),
            Check("rebuild_log", "ATTACH_REBUILD_LOG"),
        ]);
    }
}
