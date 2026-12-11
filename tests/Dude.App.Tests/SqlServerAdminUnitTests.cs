using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Drivers.MySql;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The pieces of the SQL Server administration, backup, restore, scripting and diagram tabs that the E2E tests reach
/// only on some paths: script builders, value literals, the restore plan's options, and commands with nobody listening.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerAdminUnitTests(SqlServerUi ms)
{
    private static MsTask IndexTask(string kind, string columns = "a", bool unique = false, string include = "", string where = "", string fill = "", bool online = false,
        string compression = "", string grid = "GEOGRAPHY_AUTO_GRID", string paths = "")
    {
        MsField Text(string key, string value) => new(key, MsFieldKind.Text, key, value);
        return new MsTask(string.Empty, null, _ => [],
            Text("table", "dbo.t"), Text("name", "ix"), Text("kind", kind), new MsField("unique", MsFieldKind.Check, "u").Checked(unique), Text("columns", columns),
            Text("include", include), Text("where", where), Text("using", "PATH"), Text("grid", grid), Text("bounding_box", "0, 0, 10, 10"), Text("paths", paths),
            Text("metric", "cosine"), Text("fill_factor", fill), new MsField("online", MsFieldKind.Check, "o").Checked(online), Text("compression", compression));
    }

    [Fact]
    public void Partition_types_and_index_scripts_follow_the_kind_of_index()
    {
        MsCategories.TypeOf(["c", "varchar", "-1", "0", "0"]).ShouldBe("varchar(max)");
        MsCategories.TypeOf(["c", "binary", "8", "0", "0"]).ShouldBe("binary(8)");
        MsCategories.TypeOf(["c", "nvarchar", "-1", "0", "0"]).ShouldBe("nvarchar(max)");
        MsCategories.TypeOf(["c", "nchar", "20", "0", "0"]).ShouldBe("nchar(10)");
        MsCategories.TypeOf(["c", "decimal", "9", "10", "2"]).ShouldBe("decimal(10, 2)");
        MsCategories.TypeOf(["c", "datetime2", "8", "27", "3"]).ShouldBe("datetime2(3)");
        MsCategories.TypeOf(["c", "int", "4", "10", "0"]).ShouldBe("int");
        MsCategories.TypeOf(["c", "char", "3", "0", "0"]).ShouldBe("char(3)");
        MsCategories.TypeOf(["c", "varbinary", "-1", "0", "0"]).ShouldBe("varbinary(max)");
        MsCategories.TypeOf(["c", "numeric", "9", "8", "1"]).ShouldBe("numeric(8, 1)");
        MsCategories.TypeOf(["c", "time", "5", "16", "7"]).ShouldBe("time(7)");
        MsCategories.TypeOf(["c", "datetimeoffset", "10", "34", "7"]).ShouldBe("datetimeoffset(7)");
        string[] cases = ["varchar", "char", "varbinary", "binary", "nvarchar", "nchar", "decimal", "numeric", "datetime2", "time", "datetimeoffset"];
        foreach (var other in cases.SelectMany(c => new[] { "#" + c[1..], c[..^1] + "#", c[..(c.Length / 2)] + "#" + c[(c.Length / 2 + 1)..] }))
        {
            MsCategories.TypeOf(["c", other, "4", "0", "0"]).ShouldBe(other);
        }

        MsCategories.Unwrapped("(1)").ShouldBe("1");
        MsCategories.Unwrapped("(1").ShouldBe("(1");
        MsSql.Qualified("t").ShouldBe("[dbo].[t]");
        MsCategories.IndexScript(IndexTask("NONCLUSTERED", columns: "")).ShouldBeEmpty();
        MsCategories.IndexScript(IndexTask("NONCLUSTERED", unique: true, include: "b", where: "a > 1", fill: "80", online: true, compression: "PAGE"))
            .ShouldBe(["CREATE UNIQUE NONCLUSTERED INDEX [ix] ON [dbo].[t] (a) INCLUDE (b) WHERE a > 1 WITH (FILLFACTOR = 80, ONLINE = ON, DATA_COMPRESSION = PAGE);"]);
        MsCategories.IndexScript(IndexTask("CLUSTERED", include: "b", where: "a > 1")).ShouldBe(["CREATE CLUSTERED INDEX [ix] ON [dbo].[t] (a);"]);
        MsCategories.IndexScript(IndexTask("CLUSTERED COLUMNSTORE", columns: "")).ShouldBe(["CREATE CLUSTERED COLUMNSTORE INDEX [ix] ON [dbo].[t];"]);
        MsCategories.IndexScript(IndexTask("NONCLUSTERED COLUMNSTORE", where: "a > 1")).ShouldBe(["CREATE NONCLUSTERED COLUMNSTORE INDEX [ix] ON [dbo].[t] (a) WHERE a > 1;"]);
        MsCategories.IndexScript(IndexTask("PRIMARY XML")).ShouldBe(["CREATE PRIMARY XML INDEX [ix] ON [dbo].[t] (a);"]);
        MsCategories.IndexScript(IndexTask("XML")).ShouldBe(["CREATE XML INDEX [ix] ON [dbo].[t] (a) USING XML INDEX PATH;"]);
        MsCategories.IndexScript(IndexTask("SPATIAL")).ShouldBe(["CREATE SPATIAL INDEX [ix] ON [dbo].[t] (a) USING GEOGRAPHY_AUTO_GRID;"]);
        MsCategories.IndexScript(IndexTask("SPATIAL", grid: "GEOMETRY_AUTO_GRID")).ShouldBe(["CREATE SPATIAL INDEX [ix] ON [dbo].[t] (a) USING GEOMETRY_AUTO_GRID WITH (BOUNDING_BOX = (0, 0, 10, 10));"]);
        MsCategories.IndexScript(IndexTask("JSON")).ShouldBe(["CREATE JSON INDEX [ix] ON [dbo].[t] (a);"]);
        MsCategories.IndexScript(IndexTask("JSON", paths: "'$.a'")).ShouldBe(["CREATE JSON INDEX [ix] ON [dbo].[t] (a) FOR ('$.a');"]);
        MsCategories.IndexScript(IndexTask("VECTOR")).ShouldBe(["CREATE VECTOR INDEX [ix] ON [dbo].[t] (a) WITH (METRIC = 'cosine', TYPE = 'DiskANN');"]);
        string[] kinds = ["NONCLUSTERED", "CLUSTERED", "CLUSTERED COLUMNSTORE", "NONCLUSTERED COLUMNSTORE", "PRIMARY XML", "XML", "SPATIAL", "JSON"];
        foreach (var other in kinds.SelectMany(k => new[] { "#" + k[1..], k[..^1] + "#", k[..(k.Length / 2)] + "#" + k[(k.Length / 2 + 1)..] }))
        {
            MsCategories.IndexScript(IndexTask(other)).ShouldHaveSingleItem().ShouldStartWith("CREATE VECTOR INDEX");
        }

        MsCategories.Separator(@"C:\data\").ShouldBe("\\");
        MsCategories.Separator("/var/opt/").ShouldBe("/");
        MsCategories.LinkedServer(14).Field("provider").Options.ShouldBe(["SQLNCLI11"]);
        MsCategories.LinkedServer(16).Field("provider").Options.ShouldContain("MSOLEDBSQL");
        MsCategories.ScopedValue("12").ShouldBe("12");
        MsCategories.ScopedValue("when_supported").ShouldBe("WHEN_SUPPORTED");
        MsCategories.ScopedValue("fail_unsupported").ShouldBe("FAIL_UNSUPPORTED");
        MsCategories.ScopedValue("primary").ShouldBe("PRIMARY");
        MsCategories.ScopedValue("on").ShouldBe("ON");
        MsCategories.ScopedValue("off").ShouldBe("OFF");
        MsCategories.ScopedValue("Basic").ShouldBe("N'Basic'");
        MsRestoreViewModel.Lsn("12345678901234567890").ShouldBe(12345678901234567890m);
        MsRestoreViewModel.Lsn("").ShouldBe(0);
        MsScriptsViewModel.EncodingOf("UTF-8").GetPreamble().ShouldBeEmpty();
        MsScriptsViewModel.EncodingOf("UTF-8 BOM").GetPreamble().Length.ShouldBe(3);
        MsScriptsViewModel.EncodingOf("UTF-16").ShouldBe(System.Text.Encoding.Unicode);
        new MsTask(string.Empty, null, _ => [], new MsField("k", MsFieldKind.Choice, "k"))["k"].ShouldBeEmpty();
    }

    [Fact]
    public void Values_become_t_sql_literals()
    {
        MsScriptsViewModel.Literal(null).ShouldBe("NULL");
        MsScriptsViewModel.Literal(DBNull.Value).ShouldBe("NULL");
        MsScriptsViewModel.Literal("it's").ShouldBe("N'it''s'");
        MsScriptsViewModel.Literal(true).ShouldBe("1");
        MsScriptsViewModel.Literal(false).ShouldBe("0");
        MsScriptsViewModel.Literal(new byte[] { 1, 0xAB }).ShouldBe("0x01AB");
        MsScriptsViewModel.Literal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified)).ShouldBe("'2026-01-02T03:04:05.0000000'");
        MsScriptsViewModel.Literal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))).ShouldBe("'2026-01-02T03:04:05.0000000+02:00'");
        MsScriptsViewModel.Literal(TimeSpan.FromMinutes(90)).ShouldBe("'01:30:00'");
        MsScriptsViewModel.Literal(Guid.Empty).ShouldBe("'00000000-0000-0000-0000-000000000000'");
        MsScriptsViewModel.Literal(12.5m).ShouldBe("12.5");
        MsScriptsViewModel.Literal(new object()).ShouldBe("N'System.Object'");
    }

    [AvaloniaFact]
    public void Drops_follow_the_target_version_and_commands_without_listeners_do_nothing()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");
        var scripts = new MsScriptsViewModel(h.Services, source, "master", [], [], _ => Task.FromResult<string?>(null));
        var schema = new DbObject(ObjectKind.Schema, "s");
        var type = schema.Add(new DbObject(ObjectKind.Type, "phone"));
        var lone = new DbObject(ObjectKind.View, "v");
        scripts.DropOf(new DbObject(ObjectKind.Column, "c")).ShouldBeNull();
        scripts.DropOf(new DbObject(ObjectKind.Schema, "s")).ShouldBeNull();
        scripts.DropOf(lone).ShouldBe("DROP VIEW IF EXISTS [v];");
        scripts.TargetVersion = MsScriptsViewModel.Versions.Single(v => v.Value == 12);
        scripts.DropOf(type).ShouldBe("IF TYPE_ID(N'[s].[phone]') IS NOT NULL DROP TYPE [s].[phone];");
        scripts.ToConsole();
        scripts.ToClipboard();
        scripts.Status.ShouldBe(Localization.Loc.Instance["Generate.Copied"]);
        var node = new ObjectNode(new DataSourceNode(h.ViewModel.Factory.Explorer, source), "master", new DbObject(ObjectKind.Table, "t"));
        new MsScriptItem(node, true).Schema.ShouldBeEmpty();

        var backup = new MsBackupViewModel(h.Services, source);
        backup.CopyScript();
        backup.OpenScript();
        var log = new MsLogViewModel(h.Services, source);
        log.Copy();
        log.Audit = "unknown";
        log.Audit = null;
        var admin = new MsAdminViewModel(h.Services, source);
        admin.CopyScript();
        admin.OpenScript();
        var permissions = new MsPermissionsViewModel(h.Services, source);
        permissions.Scope.ShouldBe(MsPermissionsViewModel.ServerScope);
        permissions.Scope = null;
        permissions.Scope.ShouldBe(MsPermissionsViewModel.ServerScope);
        permissions.CopyScript();
        var restore = new MsRestoreViewModel(h.Services, source, null);
        restore.TargetDatabase.ShouldBeEmpty();
        restore.CopyScript();
        restore.OpenScript();
    }

    [AvaloniaFact]
    public void A_restore_replaces_keeps_replication_and_restricts_access_only_when_recovering()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");
        var restore = new MsRestoreViewModel(h.Services, source, "shop");
        var set = new MsBackupSet { Media = "DISK = N'/b/full.bak'", Position = 1, Type = "FULL", Start = new DateTime(2026, 1, 1), Finish = new DateTime(2026, 1, 1, 0, 0, 5), Name = "full", IsChecked = true };
        set.ToString().ShouldBe("FULL · 2026-01-01 00:00:05 · full");
        restore.Sets.Add(set);
        var file = new MsRestoreFile("shop", "D", "PRIMARY", "/data/shop.mdf");
        (file.Type, file.FileGroup).ShouldBe(("D", "PRIMARY"));
        restore.RestoreFiles.Add(file);
        restore.CloseConnections = false;
        restore.Replace = true;
        restore.KeepReplication = true;
        restore.RestrictedUser = true;
        restore.Statements.ShouldBe(["USE master;", "RESTORE DATABASE [shop] FROM DISK = N'/b/full.bak' WITH FILE = 1, REPLACE, RECOVERY, RESTRICTED_USER, KEEP_REPLICATION;"]);
        restore.Recovery = "NORECOVERY";
        restore.Statements.ShouldBe(["USE master;", "RESTORE DATABASE [shop] FROM DISK = N'/b/full.bak' WITH FILE = 1, REPLACE, NORECOVERY;"]);
    }

    [AvaloniaFact]
    public async Task Tables_are_read_from_the_catalog_when_the_engine_has_no_parser_and_a_diagram_without_a_database_adds_nothing()
    {
        var schema = new DbObject(ObjectKind.Schema, "app");
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "id"));
        var model = new DataModel { Name = "m", Engine = "mysql", Schemas = [] };
        var read = await ModelDocumentViewModel.ReadTablesAsync(MySqlModelSql.Instance, null!, [table], model);
        read.AllTables().ShouldHaveSingleItem().Table.Name.ShouldBe("t");

        using var h = new Harness();
        var document = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "m.dudemodel"));
        (await document.ShowTablesAsync(["dbo.t"], related: false)).ShouldBe(0);
        await document.SaveToDatabase();
        document.IsLive.ShouldBeFalse();
    }

    [AvaloniaFact]
    public void The_tabs_start_only_with_a_document()
    {
        foreach (var view in new UserControl[] { new MsAdminView(), new MsBackupView(), new MsLogView(), new MsPermissionsView(), new MsRestoreView(), new MsScriptsView() })
        {
            var window = new Window { Content = view };
            window.Show();
            Harness.Pump();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Explorer_commands_without_a_loaded_sql_server_database_or_a_listener_do_nothing()
    {
        using var h = new Harness();
        var main = h.ViewModel.Factory.Explorer;
        main.IsSqlServerSource.ShouldBeFalse();
        main.OpenSqlServerAdmin();

        var explorer = new ExplorerToolViewModel(h.Services);
        var model = new DbObject(ObjectKind.Database, "shop");
        var schema = model.Add(new DbObject(ObjectKind.Schema, "dbo"));
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        var view = schema.Add(new DbObject(ObjectKind.View, "v"));
        var lone = new DbObject(ObjectKind.Table, "lone");
        ExplorerNode Under(DataSource source, Func<DataSourceNode, ExplorerNode> node)
        {
            var parent = new DataSourceNode(explorer, source);
            var child = node(parent);
            parent.Children.Add(child);
            explorer.Selected = child;
            return child;
        }

        void All()
        {
            explorer.OpenSqlServerAdmin();
            explorer.GenerateSqlServerScripts();
            explorer.OpenSqlServerDiagram();
        }

        var sqlServer = ms.Add(h, database: "shop");
        All();
        Under(sqlServer, s => new DatabaseNode(s, new DbObject(ObjectKind.Database, "shop")));
        explorer.IsSqlServerSource.ShouldBeTrue();
        All();
        explorer.Selected = explorer.SelectedSource;
        All();
        Under(sqlServer, s => new DatabaseNode(s, new DbObject(ObjectKind.Database, "shop"), model));
        All();
        Under(sqlServer, s => new ObjectNode(s, "shop", view));
        All();
        Under(sqlServer, s => new ObjectNode(s, "shop", lone));
        All();
        Under(sqlServer with { Database = null }, s => new ObjectNode(s, null, table));
        All();
        var mysql = h.Services.DataSources.Save(new DataSource { Name = "My", DriverId = "mysql", Host = "localhost", Database = "shop" });
        Under(mysql, s => new DatabaseNode(s, new DbObject(ObjectKind.Database, "shop"), model));
        All();
        Under(mysql, s => new ObjectNode(s, "shop", table));
        All();

        var asked = new List<string>();
        explorer.AdminRequested += (_, request) => asked.Add(request.Kind);
        explorer.MsScriptsRequested += (_, request) => asked.Add(request.Database);
        explorer.MsDiagramRequested += (_, request) => asked.Add(string.Join(",", request.Tables));
        Under(sqlServer, s => new ObjectNode(s, "shop", lone));
        All();
        asked.ShouldBe([MsAdminViewModel.KindName, "shop", ".lone"]);

        // A whole database: its tables, one of them in no schema.
        model.Add(new DbObject(ObjectKind.Table, "top"));
        asked.Clear();
        Under(sqlServer, s => new DatabaseNode(s, new DbObject(ObjectKind.Database, "shop"), model));
        explorer.OpenSqlServerDiagram();
        asked.ShouldBe(["dbo.t,.top"]);
    }

    [AvaloniaFact]
    public void Scoped_configurations_switch_or_take_a_number()
    {
        using var h = new Harness();
        var admin = new MsAdminViewModel(h.Services, ms.Add(h, database: "master"), null, "users");
        admin.Use().ShouldBe("USE [master];");
        admin.Use("shop").ShouldBe("USE [shop];");
        new MsAdminViewModel(h.Services, ms.Add(h, database: "master"), "shop", "users").Use().ShouldBe("USE [shop];");
        new MsAdminViewModel(h.Services, ms.Add(h, database: "master")).Use().ShouldBe("USE [master];");
        string[] columns = ["name", "value"];
        var maxdop = MsCategories.Scoped(admin, new MsRow(columns, ["MAXDOP", "1"]));
        maxdop.Fields[0].Kind.ShouldBe(MsFieldKind.Text);
        maxdop.Script.ShouldBe("ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 1;");
        var on = MsCategories.Scoped(admin, new MsRow(columns, ["LEGACY_CARDINALITY_ESTIMATION", "1"]));
        on.Fields[0].Choice.ShouldBe("ON");
        var off = MsCategories.Scoped(admin, new MsRow(columns, ["LEGACY_CARDINALITY_ESTIMATION", "0"]));
        off.Fields[0].Choice.ShouldBe("OFF");
        off["value"].ShouldBe("OFF");
        MsCategories.Scoped(admin, new MsRow(columns, ["OPTIMIZE_FOR_AD_HOC_WORKLOADS", "x"])).Fields[0].Kind.ShouldBe(MsFieldKind.Text);
    }

    [AvaloniaFact]
    public void Permissions_are_revoked_denied_and_granted_with_or_without_the_grant_option()
    {
        using var h = new Harness();
        var grid = new MsPermissionsViewModel(h.Services, ms.Add(h, database: "master"), "shop", "clerk", "OBJECT::[dbo].[t]");
        grid.Permissions.Add(new MsPermission("SELECT", "W") { Grant = false });
        grid.Permissions.Add(new MsPermission("INSERT", "W") { Deny = true });
        grid.Permissions.Add(new MsPermission("UPDATE", "W") { WithGrant = false });
        grid.Permissions.Add(new MsPermission("DELETE", string.Empty) { Grant = true });
        grid.Permissions.Add(new MsPermission("ALTER", "G") { Grant = false });
        grid.Permissions.Add(new MsPermission("CONTROL", "D") { Deny = false });
        grid.Permissions.Add(new MsPermission("REFERENCES", "D") { WithGrant = true });
        grid.Permissions.Add(new MsPermission("EXECUTE", "G"));
        grid.Permissions.Add(new MsPermission("VIEW DEFINITION", "G") { Deny = true });
        grid.Statements.ShouldBe([
            "REVOKE SELECT ON OBJECT::[dbo].[t] FROM [clerk] CASCADE;",
            "DENY INSERT ON OBJECT::[dbo].[t] TO [clerk] CASCADE;",
            "REVOKE GRANT OPTION FOR UPDATE ON OBJECT::[dbo].[t] FROM [clerk] CASCADE;",
            "GRANT DELETE ON OBJECT::[dbo].[t] TO [clerk];",
            "REVOKE ALTER ON OBJECT::[dbo].[t] FROM [clerk];",
            "REVOKE CONTROL ON OBJECT::[dbo].[t] FROM [clerk];",
            "GRANT REFERENCES ON OBJECT::[dbo].[t] TO [clerk] WITH GRANT OPTION;",
            "DENY VIEW DEFINITION ON OBJECT::[dbo].[t] TO [clerk];",
        ]);
    }

    [AvaloniaFact]
    public void Backups_to_a_url_take_their_credential_and_need_a_target()
    {
        using var h = new Harness();
        var backup = new MsBackupViewModel(h.Services, ms.Add(h, database: "master"));
        backup.Statements.ShouldBeEmpty();
        backup.BackupType = "DIFFERENTIAL";
        backup.Database = "shop";
        backup.Database = null;
        backup.Database = "shop";
        backup.BackupType = "LOG";
        backup.Destination = "DEVICE";
        backup.Target.ShouldBeEmpty();
        backup.Statements.ShouldBeEmpty();
        backup.Destination = "URL";
        backup.Url = "https://account.blob.core.windows.net/b/shop.trn";
        backup.Credential = "blob";
        backup.Verify = true;
        backup.Checksum = false;
        backup.LogOption = string.Empty;
        backup.Statements[0].ShouldBe("BACKUP LOG [shop] TO URL = N'https://account.blob.core.windows.net/b/shop.trn' WITH NO_CHECKSUM, CREDENTIAL = N'blob', STATS = 10;", "a blob is written whole: no NOINIT/INIT for URLs");
        backup.Statements[1].ShouldEndWith("RESTORE VERIFYONLY FROM URL = N'https://account.blob.core.windows.net/b/shop.trn' WITH FILE = @position, CREDENTIAL = N'blob';");
        backup.Credential = null;
        backup.Checksum = true;
        backup.Statements[1].ShouldEndWith("WITH FILE = @position, CHECKSUM;");
    }

    [AvaloniaFact]
    public async Task A_restore_plans_its_log_chain_relocates_files_and_ends_with_the_tail_log()
    {
        var start = new DateTime(2026, 1, 1);
        MsBackupSet Set(string type, decimal first, decimal last, int minutes) =>
            new() { Media = $"DISK = N'/b/{type}{minutes}'", Position = 1, Type = type, Start = start.AddMinutes(minutes), Finish = start.AddMinutes(minutes), FirstLsn = first, LastLsn = last };
        var full = Set("FULL", 1, 10, 0);
        var plan = MsRestoreViewModel.Plan([full, Set("LOG", 5, 8, 1), Set("LOG", 20, 30, 2), Set("LOG", 10, 15, 3)], null);
        plan.Select(s => s.Media).ShouldBe(["DISK = N'/b/FULL0'", "DISK = N'/b/LOG3'"]);

        using var h = new Harness();
        var restore = new MsRestoreViewModel(h.Services, ms.Add(h, database: "master"), "dude_restore_none");
        restore.RestoreFiles.Add(new MsRestoreFile("data", "D", "PRIMARY", "data.mdf"));
        restore.TargetDatabase = "copy";
        restore.RestoreFiles[0].Target.ShouldBe("/var/opt/mssql/data/copy_data.mdf");
        restore.TargetDatabase = "dude_restore_none";
        restore.RestoreFiles.Clear();
        await restore.RefreshAsync();
        restore.Sets.Clear();
        restore.TargetDatabase = "dude_restore_none";
        restore.Sets.Add(Set("FULL", 1, 10, 0));
        restore.Timeline = 500;
        restore.Timeline.ShouldBe(1000, "a single moment fills the timeline");
        restore.TailLog = true;
        restore.TailFile = "/b/tail.trn";
        restore.PointInTime = true;
        restore.StopAt = "2026-01-01 00:05:00";
        restore.Statements[^2].ShouldStartWith("RESTORE LOG [dude_restore_none] FROM DISK = N'/b/tail.trn' WITH STOPAT = N'2026-01-01 00:05:00.000', RECOVERY");

        restore.SourceDatabase = null;
        restore.Mode = "FILE";
        await Until(() => !restore.IsBusy, "the reload");
        restore.Mode = "DATABASE";
        await Until(() => !restore.IsBusy, "the reload");
        restore.SourceDatabase = "master";
        restore.Mode = "PAGE";
        await Until(() => !restore.IsBusy && restore.TargetDatabase == "master", "the reload");
        restore.Mode = "DATABASE";
        await Until(() => !restore.IsBusy, "the reload");
        restore.SourceDatabase = "master";
        await Until(() => !restore.IsBusy && restore.TargetDatabase == "master", "the reload");
    }

    [AvaloniaFact]
    public async Task Sql_server_tabs_reopen_for_their_data_source_only_and_other_kinds_list_objects()
    {
        using var h = new Harness();
        var source = ms.Add(h, database: "master");
        foreach (var kind in new[] { MsAdminViewModel.KindName, MsLogViewModel.KindName, MsBackupViewModel.KindName, MsRestoreViewModel.KindName, MsPermissionsViewModel.KindName })
        {
            h.ViewModel.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}").ShouldBeNull(kind);
            h.ViewModel.CreateDocument(kind, $"{kind}:{source.Id:N}").ShouldNotBeNull(kind).Id.ShouldBe($"{kind}:{source.Id:N}");
        }

        var explorer = h.ViewModel.Factory.Explorer;
        explorer.Selected = null;
        var node = new DataSourceNode(explorer, source);
        h.ViewModel.OpenAdmin("objects", node).ShouldBeOfType<ObjectListViewModel>();
        h.ViewModel.OpenAdmin(MsLogViewModel.KindName, node).ShouldBeOfType<MsLogViewModel>();

        // A window with no clipboard to put an image on does nothing with it.
        await new MainWindowViewModel(h.Services).CopyImageToClipboard([1, 2, 3]);
    }
}
