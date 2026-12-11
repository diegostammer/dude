using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Tools.SqlServer;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// Forms of the SQL Server administration tab on scripted servers, for what the test containers cannot show: an older
/// version, a managed instance or Azure, Windows paths, objects the containers do not have, and each choice of a form.
/// Two servers answer: SQL Server 2022 on Linux without a database master key, and SQL Server 2019 on Windows with one.
/// </summary>
public sealed class SqlServerAdminFormsScriptedTests
{
    private const string AutoCloseOff = "<Operator><TypeClass>Bool</TypeClass><OpType>EQ</OpType><Count>2</Count><Attribute><TypeClass>Bool</TypeClass><Name>AutoClose</Name></Attribute><Constant><TypeClass>Bool</TypeClass><ObjType>System.Boolean</ObjType><Value>False</Value></Constant></Operator>";

    private const string UnknownProperty = "<Operator><TypeClass>Bool</TypeClass><OpType>EQ</OpType><Count>2</Count><Attribute><TypeClass>Bool</TypeClass><Name>Nope</Name></Attribute><Constant><TypeClass>Bool</TypeClass><ObjType>System.Boolean</ObjType><Value>False</Value></Constant></Operator>";

    /// <summary>
    /// A scripted server: on Windows (SQL Server 2019, a master key, Windows paths, or SQL Server 2014 when asked) or on
    /// Linux (2022, none).
    /// </summary>
    private static ScriptedSqlServerDriver Server(bool windows, int? version = null)
    {
        var (major, folder, file, master) = windows ? (version ?? 15, @"C:\Data\", @"C:\Data\shop.mdf", "1") : (16, "/var/opt/mssql/data", "/var/opt/mssql/data/shop.mdf", "0");
        object?[] databaseRow = windows
            ? ["sa", "FULL", "150", "CHECKSUM", "MULTI_USER", "False", "False", "True", "True", "False", "True", "0", "False", "False", "0", ""]
            : ["sa", "FULL", "160", "CHECKSUM", "MULTI_USER", "False", "False", "True", "True", "False", "False", "0", "False", "False", "0", "0"];
        return new ScriptedSqlServerDriver(windows ? $"sqlserver-windows{version}" : "sqlserver")
            .Answer("ProductMajorVersion", ["major", "edition"], [major, 3])
            .Answer("source_database_id IS NULL AND state = 0", ["name"], ["master"], ["shop"])

            // Server forms.
            .Answer("SELECT COALESCE(CAST(SERVERPROPERTY('InstanceDefaultBackupPath')", ["folder"], [folder])
            .Answer("FROM sys.database_files WHERE type = 0", ["name", "physical_name"], ["shop", file])
            .Answer("dm_database_encryption_keys", ["count"], ["0"])
            .Answer("COUNT(*) FROM sys.symmetric_keys", ["count"], [master])
            .Answer("pvt_key_encryption_type = 'MK'", ["name"], ["tde_cert"])
            .Answer("FROM sys.configurations WHERE name IN", ["name", "value"], ["max server memory (MB)", "2048"], ["backup compression default", "0"], ["remote admin connections", "1"])
            .Answer("FROM sys.dm_os_sys_info", ["integrated", "cpus", "ram", "data", "log", "backup"], [windows ? "1" : "0", "8", "16384", folder, folder, folder])
            .Answer("FROM sys.databases d WHERE name = ", [.. Enumerable.Range(0, 16).Select(i => $"c{i}")], databaseRow)
            .Answer("WHERE name = 'TIME_ZONE'", ["zone"], [windows ? "UTC" : string.Empty])
            .Answer("FROM sys.time_zone_info", ["name"], ["Pacific Standard Time"], ["UTC"])
            .Answer("FROM sys.database_query_store_options", ["state"], [windows ? "READ_ONLY" : "READ_WRITE"])
            .Answer("AND name NOT LIKE '##%' ORDER BY name", ["name"], ["ann"], ["sa"])

            // Availability groups.
            .Answer("SERVERPROPERTY('MachineName')", ["name", "machine", "folder", "endpoints", "keys"], ["SQL1", "sql1", folder, windows ? "1" : "0", master])
            .Answer("d.replica_id IS NULL ORDER BY d.name", ["name"], ["shop"])
            .Answer("AND replica_id IS NULL ORDER BY name", ["name"], ["shop"])
            .Answer("WHERE g.name = N'ag' ORDER BY 1", ["name"], ["shop"])
            .Answer("WHERE ag.name = N'ag' ORDER BY ar.replica_server_name", ["replica", "role", "cluster"], ["SQL0", "SECONDARY", "WSFC"], ["SQL1", "PRIMARY", "WSFC"])

            // Policies.
            .Answer("WHERE p.name = N'server'", ["id", "facet", "expression"], ["1", "Server", AutoCloseOff])
            .Answer("WHERE p.name = N'broken'", ["id", "facet", "expression"], ["2", "Database", "<broken"])
            .Answer("WHERE p.name = N'unknown'", ["id", "facet", "expression"], ["3", "Database", UnknownProperty])
            .Answer("WHERE p.name = N'closed'", ["id", "facet", "expression"], ["4", "Database", AutoCloseOff])
            .Answer("SELECT d.name FROM sys.databases d ORDER BY 1", ["name"], ["shop"])
            .Answer("AS result FROM sys.databases d", ["target", "value", "result"], ["shop", "AutoClose = 1", "FAIL"], ["master", "AutoClose = 0", "PASS"])
            .Answer("c.facet = N'Database' ORDER BY p.name", ["name"], ["closed"], ["unknown"])
            .Answer("SELECT p.name, CAST(c.expression", ["name", "expression"], ["closed", AutoCloseOff], ["unknown", UnknownProperty])

            // Database forms.
            .Answer("is_fixed_role = 0 AND name <> 'public'", ["name"], ["ann"], ["readers"])
            .Answer("FROM sys.schemas WHERE schema_id < 16384", ["name"], ["dbo"], ["sales"])
            .Answer("CONCAT(SCHEMA_NAME(t.schema_id), '.', t.name, '.', c.name)", ["name"], ["dbo.t.c"])
            .Answer("AND c.is_computed = 0 ORDER BY c.column_id", ["name", "type", "length", "precision", "scale"], ["id", "int", "4", "10", "0"], ["day", "date", "3", "10", "0"])
            .Answer("AND i.index_id = 1", ["name", "pk", "keys"], ["pk_orders", "True", "[id]"])
            .Answer("snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID()", ["state"], ["0"])

            // Always Encrypted: a master key in a certificate file DUDE can use, another one, and one in a vault.
            .Answer("FROM sys.column_master_keys ORDER BY name", ["name", "provider", "path"],
                ["cmk_file", CertificateFileKeyStoreProvider.Name, "/nowhere/a.pfx"], ["cmk_file2", CertificateFileKeyStoreProvider.Name, "/nowhere/b.pfx"], ["cmk_vault", "AZURE_KEY_VAULT", "https://vault/keys/k"])
            .Answer("FROM sys.column_encryption_keys ORDER BY name", ["name"], ["CEK"])
            .Answer("END AS reason", ["table", "column", "type", "encryption", "reason"],
                ["dbo.fk", "a", "int", "", "FOREIGN KEY"], ["dbo.tr", "a", "int", "", "TRIGGER"], ["dbo.ix", "a", "int", "", "INDEX"], ["dbo.ck", "a", "int", "", "CONSTRAINT"],
                ["dbo.tt", "a", "int", "", "TEMPORAL"], ["dbo.cc", "a", "int", "", "COMPUTED"], ["dbo.people", "ssn", "varchar", "DETERMINISTIC", "ENCRYPTED"])
            .Answer("AS pk_columns", ["schema", "table", "column", "type", "nullable", "identity", "collation", "key", "encryption", "pk", "clustered", "pk_columns"],
                ["dbo", "people", "ssn", "varchar(11)", "1", "", "Latin1_General_BIN2", "CEK", "DETERMINISTIC", "", "0", ""])

            // Maintenance plans, Service Broker, replication.
            .Answer("WHERE j.name = N'Plan.Sub' ORDER BY s.step_id", ["step", "command", "on_fail"],
                ["CHECKDB", "-- databases: shop\nDBCC CHECKDB;", "2"], ["REBUILD", "-- databases: shop\nALTER INDEX ALL;", "1"])
            .Answer("WHERE j.name = N'Plan.Two' ORDER BY s.step_id", ["step", "command", "on_fail"], ["CHECKDB", "-- databases: shop\nDBCC CHECKDB;", "2"])
            .Answer("WHERE name <> N'tempdb' AND state = 0", ["name"], ["shop"])
            .Answer("FROM sys.services WHERE name", ["name"], ["svc"])
            .Answer("dbo.syspublications", ["name"], ["pub"])
            .Answer("is_distributor = 0", ["name"], ["shop"]);
    }

    /// <summary>The administration tab loaded from a scripted server, on the logins with database <c>shop</c> chosen.</summary>
    private static async Task<MsAdminViewModel> Admin(Harness h, ScriptedSqlServerDriver driver)
    {
        var admin = new MsAdminViewModel(h.Services, driver.Source(h));
        admin.EnsureStarted();
        await Until(() => admin.Major > 0 && !admin.IsBusy, "the tab");
        admin.Category = Category("logins");
        await Until(() => !admin.IsBusy, "the logins");
        admin.Database = "shop";
        return admin;
    }

    /// <summary>A harness with both scripted servers, and the tab of each.</summary>
    private static async Task<(Harness H, MsAdminViewModel Linux, MsAdminViewModel Windows)> Both()
    {
        var linux = Server(windows: false);
        var windows = Server(windows: true);
        var h = new Harness(s =>
        {
            s.Drivers.Register(linux);
            s.Drivers.Register(windows);
        });
        return (h, await Admin(h, linux), await Admin(h, windows));
    }

    private static MsCategory Category(string key) => MsCategories.All.First(c => c.Key == key);

    private static MsAction Action(string category, string label) => Category(category).Actions.First(a => a.Label == label);

    private static MsRow Row(params (string Column, string Value)[] cells) => new([.. cells.Select(c => c.Column)], [.. cells.Select(c => c.Value)]);

    /// <summary>Sets fields as a user fills them (text, choice or check box) and gives the statements the form makes then.</summary>
    private static IReadOnlyList<string> Fill(MsTask task, params (string Key, object Value)[] values)
    {
        foreach (var (key, value) in values)
        {
            var field = task.Field(key);
            switch (value)
            {
                case bool on:
                    field.IsChecked = on;
                    break;
                case string text when field.IsChoice:
                    field.Choice = text;
                    break;
                default:
                    field.Text = (string)value;
                    break;
            }
        }

        return task.Statements;
    }

    /// <summary>Ticks every item of a list field.</summary>
    private static void Tick(MsTask task, string key)
    {
        foreach (var item in task.Field(key).Items)
        {
            item.IsChecked = true;
        }
    }

    [AvaloniaFact]
    public async Task Server_forms_write_what_each_choice_asks_for()
    {
        var (h, admin, other) = await Both();
        using var _ = h;

        // Workload groups: the internal and default ones cannot be dropped.
        var drop = Category("workload-groups").Actions.Single(a => a.Run is not null);
        drop.When!(Row(("name", "internal"))).ShouldBeFalse();
        drop.When!(Row(("name", "default"))).ShouldBeFalse();
        drop.When!(Row(("name", "reports"))).ShouldBeTrue();
        drop.Run!(admin, Row(("name", "reports"))).ShouldContain("DROP WORKLOAD GROUP [reports];");

        // A classifier: no function switches it off; rules by login or application name, malformed lines left out.
        foreach (var group in new[] { "internal", "default" })
        {
            (await Action("workload-groups", "Ms.A.Classifier").Form!(admin, Row(("name", group)))).Field("rules").Text.ShouldBeEmpty();
        }

        var classifier = await Action("workload-groups", "Ms.A.Classifier").Form!(admin, Row(("name", "reports")));
        Fill(classifier, ("function", string.Empty)).ShouldContain("ALTER RESOURCE GOVERNOR WITH (CLASSIFIER_FUNCTION = NULL);");
        Fill(classifier, ("function", "dbo.classify"), ("match", "APP_NAME()"), ("rules", "app = reports\nno rule here\n= reports\napp2 =\n"))
            .ShouldContain(s => s.Contains("CASE WHEN APP_NAME() = N'app' THEN N'reports' ELSE", StringComparison.Ordinal));
        Fill(classifier, ("match", "SUSER_SNAME()")).ShouldContain(s => s.Contains("WHEN SUSER_SNAME() = N'app'", StringComparison.Ordinal));

        // A new SQL login: CHECK_EXPIRATION on when asked, or when the password must change.
        var login = await Category("logins").New!(admin);
        Fill(login, ("name", "ann"), ("kind", "WITH PASSWORD"), ("password", "pw"), ("check_expiration", true)).ShouldContain(s => s.Contains("CHECK_EXPIRATION = ON", StringComparison.Ordinal));
        Fill(login, ("check_expiration", false), ("must_change", true)).ShouldContain(s => s.Contains("CHECK_EXPIRATION = ON", StringComparison.Ordinal));
        Fill(login, ("must_change", false)).ShouldContain(s => s.Contains("CHECK_EXPIRATION = OFF", StringComparison.Ordinal));

        // An audit to a file or to a log.
        var audit = await Category("audits").New!(admin);
        Fill(audit, ("name", "a"), ("to", "FILE"), ("path", "/tmp")).ShouldContain(s => s.Contains("TO FILE", StringComparison.Ordinal));
        Fill(audit, ("to", "APPLICATION_LOG")).ShouldContain(s => s.Contains("TO APPLICATION_LOG", StringComparison.Ordinal));

        // A linked server: another SQL Server, or through a provider with or without a catalog and provider string.
        var linked = await Category("linked-servers").New!(admin);
        Fill(linked, ("name", "far"), ("type", "SQL Server"), ("data_access", true)).ShouldContain(s => s.Contains("@srvproduct = N'SQL Server'", StringComparison.Ordinal));
        Fill(linked, ("type", "OLE DB"), ("data_source", "h"), ("catalog", "c"), ("provider_string", "x"), ("data_access", false))
            .ShouldContain(s => s.Contains("@catalog = N'c', @provstr = N'x'", StringComparison.Ordinal));
        Fill(linked, ("catalog", string.Empty), ("provider_string", string.Empty)).ShouldNotContain(s => s.Contains("@catalog", StringComparison.Ordinal));

        // A backup device in the default folder of either system.
        (await Category("backup-devices").New!(admin)).Field("path").Text.ShouldBe("/var/opt/mssql/data/");
        (await Category("backup-devices").New!(other)).Field("path").Text.ShouldBe(@"C:\Data\");

        // Database Mail: a public profile, default or not.
        var mail = await Category("mail-profiles").New!(admin);
        Fill(mail, ("profile", "p"), ("account", "a"), ("email", "a@b.c"), ("smtp", "smtp"), ("public", true), ("default", true)).ShouldContain(s => s.Contains("@is_default = 1", StringComparison.Ordinal));
        Fill(mail, ("default", false)).ShouldContain(s => s.Contains("@is_default = 0", StringComparison.Ordinal));

        // A new database, partially contained or not.
        var database = await Category("databases").New!(admin);
        Fill(database, ("name", "db"), ("containment", "PARTIAL")).ShouldContain(s => s.Contains("CONTAINMENT = PARTIAL", StringComparison.Ordinal));
        Fill(database, ("containment", "NONE")).ShouldNotContain(s => s.Contains("CONTAINMENT", StringComparison.Ordinal));

        // A snapshot next to the database's files, on either system.
        var shop = Row(("name", "shop"), ("state", "ONLINE"), ("tde", string.Empty));
        (await Action("databases", "Ms.A.Snapshot").Form!(admin, shop)).Field("folder").Text.ShouldBe("/var/opt/mssql/data");
        (await Action("databases", "Ms.A.Snapshot").Form!(other, shop)).Field("folder").Text.ShouldBe(@"C:\Data");

        // Encryption: a certificate needed; a new one needs a master key password where the server has no master key.
        var tde = await Action("databases", "Ms.A.Encryption").Form!(admin, shop);
        Fill(tde, ("encrypt", true), ("certificate", "tde_cert")).ShouldContain(s => s.Contains("SERVER CERTIFICATE [tde_cert]", StringComparison.Ordinal));
        Fill(tde, ("certificate", "+"), ("new_certificate", string.Empty)).ShouldBeEmpty();
        Fill(tde, ("new_certificate", "dude_tde"), ("master_password", string.Empty)).ShouldBeEmpty();
        Fill(tde, ("master_password", "pw")).ShouldContain(s => s.StartsWith("CREATE MASTER KEY", StringComparison.Ordinal));
        var keyed = await Action("databases", "Ms.A.Encryption").Form!(other, shop);
        Fill(keyed, ("encrypt", true), ("certificate", "+"), ("new_certificate", "dude_tde")).ShouldNotContain(s => s.StartsWith("CREATE MASTER KEY", StringComparison.Ordinal));

        // Attaching, with the log made again or not.
        var attach = await Category("databases").Tools.First(t => t.Label == "Ms.A.Attach").Form!(admin);
        Fill(attach, ("name", "old"), ("files", "/data/old.mdf"), ("rebuild_log", true)).ShouldContain(s => s.Contains("FOR ATTACH_REBUILD_LOG", StringComparison.Ordinal));
        Fill(attach, ("rebuild_log", false)).ShouldContain(s => s.EndsWith("FOR ATTACH;", StringComparison.Ordinal));

        // A configuration option: nothing without a new value.
        var option = Row(("name", "max degree of parallelism"), ("value", "0"), ("in_use", "0"), ("minimum", "0"), ("maximum", "32767"), ("advanced", "ADVANCED"), ("applies", "RECONFIGURE"));
        var configure = await Action("configuration", "Ms.A.SetValue").Form!(admin, option);
        Fill(configure, ("value", string.Empty)).ShouldBeEmpty();
        Fill(configure, ("value", "0")).ShouldBeEmpty();
        Fill(configure, ("value", "4")).ShouldContain(s => s.Contains("'max degree of parallelism', 4", StringComparison.Ordinal));
        var basic = await Action("configuration", "Ms.A.SetValue").Form!(admin, Row(("name", "user options"), ("value", "0"), ("in_use", "0"), ("minimum", "0"), ("maximum", "32767"), ("advanced", string.Empty), ("applies", "RECONFIGURE")));
        Fill(basic, ("value", "8")).ShouldBe(["EXEC sp_configure N'user options', 8; RECONFIGURE;"]);

        // The server's settings: only those the server has, each written when changed; the security mode in the hint.
        var properties = Category("configuration").Tools.First(t => t.Label == "Ms.A.ServerProperties").Form!;
        var settings = await properties(admin);
        settings.Fields.Select(f => f.Key).ShouldBe(["max_memory", "backup_compression", "remote_admin"]);
        settings.Hint.ShouldStartWith("SQL Server + Windows");
        Fill(settings).ShouldBeEmpty();
        var written = Fill(settings, ("max_memory", "4096"), ("backup_compression", true), ("remote_admin", false));
        written.ShouldContain("EXEC sp_configure N'max server memory (MB)', 4096;");
        written.ShouldContain("EXEC sp_configure N'backup compression default', 1;");
        written.ShouldContain("EXEC sp_configure N'remote admin connections', 0;");
        (await properties(other)).Hint.ShouldStartWith("Windows");

        // An action that opens another tab: for the row, or for a name of its own (none: the row's), in a database or not.
        var opened = new List<(string Kind, string? Database, string Name)>();
        admin.Category = Category("credentials");
        await Until(() => !admin.IsBusy, "the credentials");
        admin.Selected = Row(("name", "ann"));
        await admin.Act(new MsAction("Properties.Title") { Opens = "permissions" }); // nobody to open it
        admin.OpenRequested += (_, request) => opened.Add(request);
        await admin.Act(new MsAction("Properties.Title") { Opens = "permissions" });
        admin.Category = Category("users");
        await Until(() => !admin.IsBusy, "the users");
        admin.Selected = Row(("name", "ann"));
        await admin.Act(new MsAction("Properties.Title") { Opens = "permissions", OpensName = _ => null! });
        await admin.Act(new MsAction("Properties.Title") { Opens = "permissions", OpensName = r => r.Name + "!" });
        opened.ShouldBe([("permissions", null, "ann"), ("permissions", "shop", "ann"), ("permissions", "shop", "ann!")]);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Database_forms_write_what_each_choice_asks_for()
    {
        var (h, admin, older) = await Both();
        using var _ = h;

        // Keys: the master key drops as such; an asymmetric key with or without a password.
        var dropKey = Category("keys").Actions.Single(a => a.Run is not null).Run!;
        dropKey(admin, Row(("name", "##MS_DatabaseMasterKey##"), ("kind", "SYMMETRIC KEY"))).ShouldBe(["DROP MASTER KEY;"]);
        dropKey(admin, Row(("name", "k"), ("kind", "SYMMETRIC KEY"))).ShouldBe(["DROP SYMMETRIC KEY [k];"]);
        var key = await Category("keys").New!(admin);
        Fill(key, ("kind", "ASYMMETRIC KEY"), ("name", "ak"), ("password", "pw")).ShouldContain(s => s.Contains("ENCRYPTION BY PASSWORD", StringComparison.Ordinal));
        Fill(key, ("password", string.Empty)).ShouldContain(s => !s.Contains("PASSWORD", StringComparison.Ordinal));

        // A database role new or existing: its members are the other principals.
        (await Category("database-roles").New!(admin)).Field("members").Items.Select(i => i.Name).ShouldBe(["ann", "readers"]);
        (await Action("database-roles", "Properties.Title").Form!(admin, Row(("name", "readers")))).Field("members").Items.Select(i => i.Name).ShouldBe(["ann"]);

        // An application role: its default schema written when new, or when changed; not when cleared.
        var created = await Category("application-roles").New!(admin);
        Fill(created, ("name", "app"), ("password", "pw"), ("default_schema", "dbo")).ShouldContain(s => s.Contains("DEFAULT_SCHEMA = [dbo]", StringComparison.Ordinal));
        Fill(created, ("default_schema", string.Empty)).ShouldContain(s => !s.Contains("DEFAULT_SCHEMA", StringComparison.Ordinal));
        var appRole = await Action("application-roles", "Properties.Title").Form!(admin, Row(("name", "app"), ("default_schema", "dbo"), ("created", "2026-01-01")));
        Fill(appRole, ("password", "pw2")).ShouldContain(s => !s.Contains("DEFAULT_SCHEMA", StringComparison.Ordinal));
        Fill(appRole, ("default_schema", "sales")).ShouldContain(s => s.Contains("DEFAULT_SCHEMA = [sales]", StringComparison.Ordinal));

        // Masks: datetime() from SQL Server 2022; a column is needed, a custom function wins.
        (await Category("masked-columns").New!(older)).Field("function").Options.ShouldNotContain("datetime(\"Y\")");
        var mask = await Category("masked-columns").New!(admin);
        mask.Field("function").Options.ShouldContain("datetime(\"Y\")");
        Fill(mask, ("column", string.Empty)).ShouldBeEmpty();
        Fill(mask, ("column", "dbo.t.c"), ("custom", "partial(0, \"X\", 0)")).ShouldContain(s => s.Contains("partial(0", StringComparison.Ordinal));
        Fill(mask, ("custom", string.Empty), ("function", "email()")).ShouldContain(s => s.Contains("email()", StringComparison.Ordinal));

        // Compression estimated, or applied online with the indexes or not.
        var orders = Row(("name", "dbo.orders"));
        (await Action("tables", "Ms.A.Estimate").Form!(admin, orders)).Statements.ShouldHaveSingleItem().ShouldStartWith("EXEC sp_estimate_data_compression_savings");
        var compress = await Action("tables", "Ms.A.Compress").Form!(admin, orders);
        Fill(compress, ("online", true), ("indexes", true)).Count.ShouldBe(2);
        Fill(compress, ("online", false), ("indexes", false)).ShouldHaveSingleItem();

        // Partitioning on a primary key without the column (added to its keys), then with it.
        var partition = await Action("tables", "Ms.A.Partition").Form!(admin, orders);
        Fill(partition, ("column", "day"), ("values", "'2026-01-01'")).ShouldContain(s => s.Contains("PRIMARY KEY CLUSTERED ([id], [day])", StringComparison.Ordinal));
        Fill(partition, ("column", "id"), ("values", "100")).ShouldContain(s => s.Contains("PRIMARY KEY CLUSTERED ([id])", StringComparison.Ordinal));

        // A spatial index's bounding box is asked for geometry only.
        var index = await Category("indexes").New!(admin);
        Fill(index, ("kind", "SPATIAL"), ("grid", "GEOMETRY_AUTO_GRID"));
        index.Field("bounding_box").IsShown.ShouldBeTrue();
        Fill(index, ("grid", "GEOGRAPHY_AUTO_GRID"));
        index.Field("bounding_box").IsShown.ShouldBeFalse();
        Fill(index, ("kind", "NONCLUSTERED"));
        index.Field("bounding_box").IsShown.ShouldBeFalse();

        // Verifying the ledger, snapshot isolation turned on first or not.
        var verify = await Category("ledger").Tools.First(t => t.Label == "Audit.Verify").Form!(admin);
        Fill(verify, ("snapshot", true)).Count.ShouldBe(3);
        Fill(verify, ("snapshot", false)).Count.ShouldBe(2);

        // Files and filegroups: a file in the database's folder or a path of its own; a filegroup of a kind or plain.
        var file = await Category("files").New!(admin);
        Fill(file, ("name", string.Empty)).ShouldBeEmpty();
        Fill(file, ("name", "more"), ("type", "LOG")).ShouldContain(s => s.Contains("_more.ldf", StringComparison.Ordinal));
        Fill(file, ("type", "ROWS"), ("path", "/elsewhere/more.ndf")).ShouldContain(s => s.Contains("/elsewhere/more.ndf", StringComparison.Ordinal));
        var filegroup = await Category("filegroups").New!(admin);
        Fill(filegroup, ("name", string.Empty)).ShouldBeEmpty();
        Fill(filegroup, ("name", "fs"), ("contains", "FILESTREAM")).ShouldContain(s => s.EndsWith("CONTAINS FILESTREAM;", StringComparison.Ordinal));
        Fill(filegroup, ("contains", string.Empty)).ShouldContain(s => s.EndsWith("ADD FILEGROUP [fs];", StringComparison.Ordinal));
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Database_options_follow_the_edition_the_version_compaction_and_the_time_zone()
    {
        var (h, admin, other) = await Both();
        using var _ = h;
        var oldest = Server(windows: true, version: 12);
        h.Services.Drivers.Register(oldest);
        var shop = Row(("name", "shop"));

        // A server with automatic index compaction and no time zone: the owner, the Query Store and compaction written
        // when changed, read-only set; no owner chosen, nothing.
        var options = await MsCategories.DatabaseOptions(admin, shop);
        options.Field("compaction").IsShown.ShouldBeTrue();
        options.Field("time_zone").IsShown.ShouldBeFalse();
        options.Field("query_store").IsChecked.ShouldBeTrue();
        Fill(options).ShouldBeEmpty();
        Fill(options, ("owner", string.Empty)).ShouldBeEmpty();
        Fill(options, ("owner", "ann"), ("query_store", false), ("compaction", true), ("read_only", true)).ShouldBe(
        [
            "ALTER AUTHORIZATION ON DATABASE::[shop] TO [ann];",
            "ALTER DATABASE [shop] SET QUERY_STORE = OFF;",
            "ALTER DATABASE [shop] SET AUTOMATIC_INDEX_COMPACTION = ON;",
            "ALTER DATABASE [shop] SET READ_ONLY WITH ROLLBACK IMMEDIATE;",
        ]);

        // SQL Server 2014 has no Query Store.
        var before2016 = await MsCategories.DatabaseOptions(await Admin(h, oldest), shop);
        before2016.Field("query_store").IsShown.ShouldBeFalse();
        Fill(before2016, ("query_store", true)).ShouldBeEmpty();

        // Azure SQL Database or a managed instance: a time zone, LOCAL when the database has none.
        foreach (var edition in new[] { 5, 8 })
        {
            admin.EngineEdition = edition;
            var azure = await MsCategories.DatabaseOptions(admin, shop);
            azure.Field("time_zone").Choice.ShouldBe("LOCAL");
            Fill(azure, ("time_zone", "UTC")).ShouldContain("USE [shop]; ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = N'UTC';");
        }

        // A server before 2025 with a database time zone: back to LOCAL; a read-only database made writable.
        var older = await MsCategories.DatabaseOptions(other, shop);
        older.Field("compaction").IsShown.ShouldBeFalse();
        older.Field("time_zone").Choice.ShouldBe("UTC");
        older.Field("query_store").IsChecked.ShouldBeTrue(); // read only: on
        Fill(older, ("time_zone", "LOCAL"), ("read_only", false)).ShouldBe(
        [
            "USE [shop]; ALTER DATABASE SCOPED CONFIGURATION SET TIME_ZONE = LOCAL;",
            "ALTER DATABASE [shop] SET READ_WRITE WITH ROLLBACK IMMEDIATE;",
        ]);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Policies_are_evaluated_and_applied_only_when_dude_can_read_their_facet_and_condition()
    {
        var (h, admin, _) = await Both();
        using var __ = h;
        var evaluate = Action("policies", "Ms.A.Evaluate").Form!;
        var apply = Action("policies", "Ms.A.Apply").Form!;

        // A facet DUDE does not evaluate, a condition it cannot read, a property it does not know: nothing to run.
        foreach (var policy in new[] { "server", "broken", "unknown" })
        {
            var form = await evaluate(admin, Row(("name", policy)));
            form.Statements.ShouldBeEmpty();
            form.Hint.ShouldBe(Loc.Instance[policy == "unknown" ? "Ms.H.Evaluate" : "Ms.H.NotEvaluated"]);
            (await apply(admin, Row(("name", policy)))).Field("targets").Items.ShouldBeEmpty();
        }

        // A policy DUDE reads: against every database or the one chosen, written to the history or not.
        var closed = await evaluate(admin, Row(("name", "closed")));
        var all = Fill(closed, ("log", false)).ShouldHaveSingleItem();
        Fill(closed, ("target", "shop"), ("log", true)).ShouldHaveSingleItem().ShouldNotBe(all);
        var fixes = await apply(admin, Row(("name", "closed")));
        fixes.Field("targets").Items.Select(i => i.Name).ShouldBe(["shop"]);
        fixes.Statements.ShouldHaveSingleItem().ShouldContain("AUTO_CLOSE OFF");

        // From a database: a policy DUDE reads, one it cannot evaluate, and one not there.
        var fromDatabase = await Action("databases", "Ms.A.EvaluatePolicies").Form!(admin, Row(("name", "shop"), ("state", "ONLINE")));
        Fill(fromDatabase, ("policy", "closed")).ShouldHaveSingleItem();
        Fill(fromDatabase, ("policy", "unknown")).ShouldBeEmpty();
        Fill(fromDatabase, ("policy", "gone")).ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Availability_group_forms_cover_keys_replicas_listeners_databases_and_failover()
    {
        var (h, admin, other) = await Both();
        using var _ = h;
        MsCategories.ClusterTypes(windows: true)[0].ShouldBe("WSFC");
        MsCategories.ClusterTypes(windows: false)[0].ShouldBe("NONE");

        // No master key: one is made when a password is given; the endpoint switched off asks for none.
        var group = await Category("availability-groups").New!(admin);
        Tick(group, "databases");
        Fill(group, ("name", "ag"), ("endpoint", true), ("master_key", string.Empty)).ShouldNotContain(s => s.StartsWith("CREATE MASTER KEY", StringComparison.Ordinal));
        Fill(group, ("master_key", "pw")).ShouldContain(s => s.StartsWith("CREATE MASTER KEY", StringComparison.Ordinal));
        group.Field("master_key").IsShown.ShouldBeTrue();
        Fill(group, ("endpoint", false));
        group.Field("master_key").IsShown.ShouldBeFalse();

        // Replicas with or without their URL; a listener on an address with a mask and one without.
        var create = Fill(group, ("replicas", "SQL2\nSQL3 tcp://sql3:5023"), ("listener", "agl"), ("listener_ip", "10.0.0.1 255.0.0.0\n10.0.0.2"))[^1];
        create.ShouldContain("N'SQL2' WITH (ENDPOINT_URL = N'tcp://SQL2:5022'");
        create.ShouldContain("N'SQL3' WITH (ENDPOINT_URL = N'tcp://sql3:5023'");
        create.ShouldContain("WITH IP ((N'10.0.0.1', N'255.0.0.0'), (N'10.0.0.2'))");

        // A master key there: none made.
        var keyed = await Category("availability-groups").New!(other);
        Tick(keyed, "databases");
        Fill(keyed, ("name", "ag"), ("endpoint", true), ("master_key", "pw")).ShouldNotContain(s => s.StartsWith("CREATE MASTER KEY", StringComparison.Ordinal));
        keyed.Field("master_key").IsShown.ShouldBeFalse();

        // Databases added (prepared or not) or removed.
        var ag = Row(("name", "ag"));
        var add = await Action("availability-groups", "Ms.A.AddDatabase").Form!(admin, ag);
        Tick(add, "databases");
        Fill(add, ("prepare", true)).Count.ShouldBe(3);
        Fill(add, ("prepare", false)).ShouldBe(["ALTER AVAILABILITY GROUP [ag] ADD DATABASE [shop];"]);
        var remove = await Action("availability-groups", "Ms.A.RemoveDatabase").Form!(admin, ag);
        Tick(remove, "databases");
        remove.Statements.ShouldBe(["ALTER AVAILABILITY GROUP [ag] REMOVE DATABASE [shop];"]);

        // A failover planned or forced, then of a group the server knows nothing about.
        var failover = await Action("availability-groups", "Ms.A.Failover").Form!(admin, ag);
        failover.Field("target").Options.ShouldBe(["SQL0"]);
        var planned = failover.Script;
        Fill(failover, ("kind", "FORCE_FAILOVER_ALLOW_DATA_LOSS")).ShouldNotBeEmpty();
        failover.Script.ShouldNotBe(planned);
        (await Action("availability-groups", "Ms.A.Failover").Form!(admin, Row(("name", "lonely")))).Field("target").Options.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Always_encrypted_forms_use_only_master_keys_dude_can_open()
    {
        var (h, admin, _) = await Both();
        using var __ = h;

        // A new column encryption key: a value pasted for a key in another store, none for DUDE's or an unknown one.
        var key = await Category("column-encryption-keys").New!(admin);
        key.Field("value").IsShown.ShouldBeFalse();
        Fill(key, ("master", "cmk_vault"));
        key.Field("value").IsShown.ShouldBeTrue();
        Fill(key, ("master", "gone"));
        key.Field("value").IsShown.ShouldBeFalse();
        key.Statements.ShouldBeEmpty();

        // Rotating: to another master key DUDE can open (no keys wrapped: nothing), or to one not there.
        var rotate = await Action("column-master-keys", "Ms.A.Rotate").Form!(admin, Row(("name", "cmk_file"), ("provider", CertificateFileKeyStoreProvider.Name), ("key_path", "/nowhere/a.pfx")));
        rotate.Field("target").Options.ShouldBe(["cmk_file2"]);
        rotate.Statements.ShouldBeEmpty();
        Fill(rotate, ("target", "gone")).ShouldBeEmpty();

        // The tables the wizard cannot rebuild are left out; a column of a table left out cannot be decrypted.
        (await Category("encrypted-columns").New!(admin)).Field("columns").Items.ShouldBeEmpty(); // the free table's column is encrypted
        var decrypt = Action("encrypted-columns", "Ms.A.Decrypt").Form!;
        (await decrypt(admin, Row(("name", "dbo.people.ssn")))).Statements.ShouldNotBeEmpty();
        (await decrypt(admin, Row(("name", "dbo.fk.a")))).Statements.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    public async Task Agent_maintenance_broker_and_replication_forms_write_only_what_changed()
    {
        var (h, admin, _) = await Both();
        using var __ = h;

        // The Agent's properties: the error log levels and the mail profile, each written when changed.
        string[] columns = ["errorlogging_level", "jobhistory_max_rows", "sqlserver_restart", "monitor_autostart", "errorlog_file", "jobhistory_max_rows_per_job", "cpu_poller_enabled", "idle_cpu_percent", "idle_cpu_duration", "login_timeout",
            "oem_errorlog", "error_recipient", "job_shutdown_timeout", "alert_replace_runtime_tokens", "local_host_server"];
        var properties = new TextTable(columns, [["7", "1000", "1", "1", "/var/opt/mssql/log/SQLAGENT.OUT", "100", "0", "10", "600", "30", "0", string.Empty, "15", "0", string.Empty]]);
        var alerts = new TextTable(["AlertNotificationMethod", "AlertFailSafeOperator", "AlertForwardingServer", "AlertForwardingSeverity", "AlertPagerToTemplate", "AlertPagerCCTemplate", "AlertPagerSubjectTemplate", "AlertPagerSendSubjectOnly", "AlertForwardAlways"],
            [["0", string.Empty, string.Empty, "131", string.Empty, string.Empty, string.Empty, "0", "0"]]);
        var agent = MsCategories.AgentForm(properties, alerts, ["mail"], [], string.Empty, linux: false);
        Fill(agent).ShouldBeEmpty();
        foreach (var level in new[] { "log_errors", "log_warnings", "log_information" })
        {
            Fill(agent, (level, false)).ShouldHaveSingleItem().ShouldContain("@errorlogging_level");
            Fill(agent, (level, true)).ShouldBeEmpty();
        }

        Fill(agent, ("mail_profile", "mail")).ShouldHaveSingleItem().ShouldContain("@use_databasemail = 1");
        var withMail = MsCategories.AgentForm(properties, alerts, ["mail"], [], "mail", linux: false);
        Fill(withMail, ("mail_profile", string.Empty)).ShouldHaveSingleItem().ShouldContain("@use_databasemail = 0");

        // Subplans: a new plan, one added to a plan, one changed (renamed: its old job goes), one without steps.
        Action("maintenance-subplans", "Agent.Start").Run!(admin, Row(("name", "Plan.Sub"))).ShouldBe(["EXEC msdb.dbo.sp_start_job @job_name = N'Plan.Sub';"]);
        var plan = await Category("maintenance-plans").New!(admin);
        Tick(plan, "databases");
        Tick(plan, "tasks");
        Fill(plan, ("plan", "Plan")).ShouldNotBeEmpty();
        (await Action("maintenance-plans", "Ms.A.AddSubplan").Form!(admin, Row(("name", "Plan")))).Field("subplan").Text.ShouldBe("Subplan_1");
        string[] subplanColumns = ["name", "plan", "flow", "schedule", "report", "operator", "targets"];
        MsRow Subplan(string name) => new(subplanColumns, [$"Plan.{name}", "Plan", "LIST", "ON DEMAND", $"/var/log/r/Plan.{name}.txt", string.Empty, string.Empty]);
        var edit = Action("maintenance-subplans", "Ms.A.EditSubplan").Form!;
        var changed = await edit(admin, Subplan("Sub"));
        changed.Field("on_failure").Choice.ShouldBe("STOP");
        changed.Statements.Count(s => s == MaintenancePlans.Drop("Plan.Sub")).ShouldBe(1); // made again in place
        Fill(changed, ("subplan", "Renamed")).Take(2).ShouldBe([MaintenancePlans.Drop("Plan.Sub"), MaintenancePlans.Drop("Plan.Renamed")]);
        (await edit(admin, Subplan("Two"))).Field("on_failure").Choice.ShouldBe("CONTINUE");
        (await edit(admin, Subplan("None"))).Field("order").Text.ShouldBe(string.Join('\n', MaintenancePlans.Tasks));

        // Service Broker: a message needs a service to go to; a route with a broker instance or not.
        var send = await Action("broker-services", "Ms.A.SendMessage").Form!(admin, Row(("name", "svc")));
        send.Statements.ShouldHaveSingleItem();
        Fill(send, ("to", string.Empty)).ShouldBeEmpty();
        var route = await Category("broker-routes").New!(admin);
        Fill(route, ("name", "r"), ("instance", "guid")).ShouldHaveSingleItem().ShouldContain("BROKER_INSTANCE = N'guid'");
        Fill(route, ("instance", string.Empty)).ShouldHaveSingleItem().ShouldNotContain("BROKER_INSTANCE");

        // A subscription needs a publication and a database.
        var subscription = await Category("subscriptions").New!(admin);
        Fill(subscription, ("publication", string.Empty)).ShouldBeEmpty();
        Fill(subscription, ("publication", "pub"), ("database", string.Empty)).ShouldBeEmpty();
        Fill(subscription, ("database", "shop")).ShouldNotBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }
}
