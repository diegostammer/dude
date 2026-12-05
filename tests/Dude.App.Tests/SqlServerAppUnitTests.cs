using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Drivers.SqlServer;
using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL Server parts of the app's view models that the user-level tests reach only in part: object statements for
/// every kind, Script As kinds, explorer folders and icons, the console's SET options, showplans and client statistics.
/// </summary>
public sealed class SqlServerAppUnitTests
{
    private static readonly SqlDialect Ms = SqlServerDialect.Instance;

    private static DbObject Schema(string name = "dbo") => new DbObject(ObjectKind.Database, "db").Add(new DbObject(ObjectKind.Schema, name));

    private static DbObject In(DbObject parent, DbObject child) => parent.Add(child);

    [Fact]
    public void First_rows_use_top_on_sql_server_and_limit_elsewhere()
    {
        ObjectSql.FirstRows("dbo.t", 5, Ms).ShouldBe("SELECT TOP (5) * FROM dbo.t");
        ObjectSql.FirstRows("t", 5, TSqlDialect.Instance, "a, b").ShouldBe("SELECT TOP (5) a, b FROM t");
        ObjectSql.FirstRows("t", 5, null).ShouldBe("SELECT * FROM t LIMIT 5");
        ObjectSql.IsSqlServer(null).ShouldBeFalse();
    }

    [Fact]
    public void Every_kind_has_its_drop_keyword_or_none()
    {
        ObjectSql.SqlServerKeyword(ObjectKind.Sequence).ShouldBe("SEQUENCE");
        ObjectSql.SqlServerKeyword(ObjectKind.Aggregate).ShouldBe("AGGREGATE");
        ObjectSql.SqlServerKeyword(ObjectKind.Synonym).ShouldBe("SYNONYM");
        ObjectSql.SqlServerKeyword(ObjectKind.Type).ShouldBe("TYPE");
        ObjectSql.SqlServerKeyword(ObjectKind.Role).ShouldBe("ROLE");
        ObjectSql.SqlServerKeyword(ObjectKind.CheckConstraint).ShouldBe("CONSTRAINT");
        ObjectSql.SqlServerKeyword(ObjectKind.Extension).ShouldBeNull();
        ObjectKind[] all = [ObjectKind.Table, ObjectKind.View, ObjectKind.Schema, ObjectKind.Function, ObjectKind.Procedure, ObjectKind.Trigger, ObjectKind.Index, ObjectKind.Column];
        all.Select(ObjectSql.SqlServerKeyword).ShouldBe(["TABLE", "VIEW", "SCHEMA", "FUNCTION", "PROCEDURE", "TRIGGER", "INDEX", "COLUMN"]);
        new[] { ObjectKind.PrimaryKey, ObjectKind.UniqueKey, ObjectKind.ForeignKey }.Select(ObjectSql.SqlServerKeyword).ShouldAllBe(k => k == "CONSTRAINT");
    }

    [Fact]
    public void What_each_engine_renames_drops_and_describes()
    {
        var kinds = Enum.GetValues<ObjectKind>();
        kinds.Select(ObjectSql.SqlServerKeyword).Count(k => k is not null).ShouldBe(17, "every kind SQL Server drops");
        foreach (var dialect in new SqlDialect?[] { Ms, Dude.Drivers.MySql.MySqlDialect.Instance, Dude.Drivers.PostgreSql.PostgresDialect.Instance, null })
        {
            var objects = kinds.Select(k => In(Schema(), new DbObject(k, "x"))).ToList();
            objects.Count(o => ObjectSql.CanRename(o, dialect)).ShouldBeGreaterThan(0);
            objects.Count(o => ObjectSql.CanDrop(o, dialect)).ShouldBeGreaterThan(0);
            objects.Count(o => ObjectSql.CanComment(o, dialect)).ShouldBeGreaterThan(0);
        }

        var pg = Dude.Drivers.PostgreSql.PostgresDialect.Instance;
        var routine = In(Schema(), new DbObject(ObjectKind.Function, "f") { Routine = new RoutineDetails("a int", "int") });
        ObjectSql.Name(routine, pg).ShouldBe("dbo.f(a int)");
        ObjectSql.Name(routine, Dude.Drivers.MySql.MySqlDialect.Instance).ShouldBe("dbo.f");
        ObjectSql.Call(routine, "1", pg).ShouldBe("SELECT * FROM dbo.f(1);");
        ObjectSql.Rename(routine, "g", pg).ShouldContain("RENAME TO g");
        ObjectSql.Drop(routine, pg).ShouldStartWith("DROP FUNCTION");
        ObjectSql.Comment(routine, "x", pg).ShouldStartWith("COMMENT ON FUNCTION");
    }

    [Fact]
    public void Renames_drops_and_descriptions_are_written_in_t_sql()
    {
        var dbo = Schema();
        var table = In(dbo, new DbObject(ObjectKind.Table, "orders"));
        var view = In(dbo, new DbObject(ObjectKind.View, "totals"));
        var column = In(table, new DbObject(ObjectKind.Column, "total"));
        var viewColumn = In(view, new DbObject(ObjectKind.Column, "sum"));
        var index = In(table, new DbObject(ObjectKind.Index, "ix_total"));
        var trigger = In(table, new DbObject(ObjectKind.Trigger, "stamp"));
        var check = In(table, new DbObject(ObjectKind.CheckConstraint, "positive"));
        var user = In(dbo.Parent!, new DbObject(ObjectKind.Role, "app") { Subtype = "user" });
        var appRole = In(dbo.Parent!, new DbObject(ObjectKind.Role, "tool") { Subtype = "application-role" });
        var role = In(dbo.Parent!, new DbObject(ObjectKind.Role, "readers") { Subtype = "role" });
        var type = In(dbo, new DbObject(ObjectKind.Type, "phone"));

        ObjectSql.CanRename(type, Ms).ShouldBeFalse();
        ObjectSql.CanRename(index, Ms).ShouldBeTrue();
        ObjectSql.CanDrop(column, Ms).ShouldBeFalse();
        ObjectSql.CanComment(role, Ms).ShouldBeFalse();
        ObjectSql.CanComment(view, Ms).ShouldBeTrue();
        ObjectSql.Rename(index, "ix_sum", Ms).ShouldBe("EXEC sp_rename N'dbo.orders.[ix_total]', N'ix_sum', 'INDEX';");
        ObjectSql.Rename(view, "sums", Ms).ShouldBe("EXEC sp_rename N'dbo.totals', N'sums';");

        ObjectSql.Drop(column, Ms).ShouldBe("ALTER TABLE dbo.orders DROP COLUMN total;");
        ObjectSql.Drop(user, Ms).ShouldBe("DROP USER app;");
        ObjectSql.Drop(appRole, Ms).ShouldBe("DROP APPLICATION ROLE tool;");
        ObjectSql.Drop(role, Ms).ShouldBe("DROP ROLE readers;");
        ObjectSql.Drop(check, Ms).ShouldBe("ALTER TABLE dbo.orders DROP CONSTRAINT positive;");
        ObjectSql.Drop(type, Ms).ShouldBe("DROP TYPE dbo.phone;");

        ObjectSql.Comment(dbo, "main", Ms).ShouldContain("@level0type = N'SCHEMA', @level0name = N'dbo'; ");
        ObjectSql.Comment(dbo, "main", Ms).ShouldContain("AND minor_id = 0 AND class = 3)");
        ObjectSql.Comment(viewColumn, "the sum", Ms).ShouldContain("@level1type = N'VIEW', @level1name = N'totals', @level2type = N'COLUMN', @level2name = N'sum'");
        ObjectSql.Comment(index, "by total", Ms).ShouldContain("(SELECT index_id FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.orders') AND name = N'ix_total')");
        ObjectSql.Comment(trigger, "stamps", Ms).ShouldContain("@level2type = N'TRIGGER', @level2name = N'stamp'");
        ObjectSql.Comment(check, "x", Ms).ShouldContain("@level2type = N'CONSTRAINT'");
        ObjectSql.Comment(view, null, Ms).ShouldBe("EXEC sys.sp_dropextendedproperty @name = N'MS_Description', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'VIEW', @level1name = N'totals';");
        ObjectSql.Comment(new DbObject(ObjectKind.Sequence, "loose"), "x", Ms).ShouldContain("@level0name = N'dbo'");
    }

    [Fact]
    public void Routines_are_executed_or_selected_from()
    {
        var dbo = Schema();
        var procedure = In(dbo, new DbObject(ObjectKind.Procedure, "tidy") { Routine = new RoutineDetails("@before date", null) });
        var tableFunction = In(dbo, new DbObject(ObjectKind.Function, "recent") { Subtype = "inline-table", Routine = new RoutineDetails("@n int", "TABLE") });
        var multiFunction = In(dbo, new DbObject(ObjectKind.Function, "listed") { Subtype = "table", Routine = new RoutineDetails(string.Empty, "TABLE") });
        ObjectSql.Name(procedure, Ms).ShouldBe("dbo.tidy");
        ObjectSql.Call(procedure, string.Empty, Ms).ShouldBe("EXEC dbo.tidy;");
        ObjectSql.Call(tableFunction, "5", Ms).ShouldBe("SELECT * FROM dbo.recent(5);");
        SqlGenerator.Statement(GeneratedStatement.Call, multiFunction, Ms).ShouldBe("SELECT * FROM dbo.listed();");
        SqlGenerator.Statement(GeneratedStatement.Call, procedure, Ms).ShouldBe("EXEC dbo.tidy @before = :before;");
        SqlGenerator.Statement(GeneratedStatement.Call, In(dbo, new DbObject(ObjectKind.Procedure, "bare")), Ms).ShouldBe("EXEC dbo.bare;");
        SqlGenerator.Statement(GeneratedStatement.Drop, procedure, Ms).ShouldBe("DROP PROCEDURE dbo.tidy;");
    }

    [Fact]
    public void Script_as_offers_alter_and_drop_on_sql_server_only()
    {
        var dbo = Schema();
        var trigger = In(In(dbo, new DbObject(ObjectKind.Table, "t")), new DbObject(ObjectKind.Trigger, "stamp"));
        SqlGenerator.KindsFor(trigger, Ms).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Alter, GeneratedStatement.Drop, GeneratedStatement.DropAndCreate]);
        SqlGenerator.KindsFor(In(dbo, new DbObject(ObjectKind.Synonym, "s")), Ms).ShouldBe([GeneratedStatement.Ddl, GeneratedStatement.Drop, GeneratedStatement.DropAndCreate]);
        SqlGenerator.KindsFor(new DbObject(ObjectKind.Extension, "x"), Ms).ShouldBe([GeneratedStatement.Ddl]);
        SqlGenerator.KindsFor(trigger).ShouldBe([GeneratedStatement.Ddl]);
        SqlGenerator.AlterOf("-- note\nCREATE OR ALTER VIEW v AS SELECT 1").ShouldBe("-- note\nALTER VIEW v AS SELECT 1");
        SqlGenerator.AlterOf("SELECT 1").ShouldBe("SELECT 1");
        SqlGenerator.SplitArguments("@a numeric(9, 2), , @b int").ShouldBe(["@a numeric(9, 2)", "@b int"]);

        // INSERT and UPDATE leave identity, computed and rowversion columns to the server.
        var table = In(dbo, new DbObject(ObjectKind.Table, "items"));
        In(table, new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) { IsIdentity = true } });
        In(table, new DbObject(ObjectKind.Column, "price") { Column = new ColumnDetails("money", true, 2) });
        In(table, new DbObject(ObjectKind.Column, "twice") { Column = new ColumnDetails("money", true, 3) { GeneratedExpression = "price * 2" } });
        In(table, new DbObject(ObjectKind.Column, "rv") { Column = new ColumnDetails("rowversion", false, 4) });
        In(table, new DbObject(ObjectKind.Column, "note"));
        SqlGenerator.Statement(GeneratedStatement.Insert, table, Ms).ShouldBe("INSERT INTO dbo.items (price, note)\nVALUES (:price, :note);");
        SqlGenerator.Statement(GeneratedStatement.Insert, table, Dude.Drivers.PostgreSql.PostgresDialect.Instance).ShouldContain("(id, price, twice, rv, note)");
    }

    [AvaloniaFact]
    public void Sql_server_objects_go_in_their_sections_and_folders_with_their_icons()
    {
        using var h = new Harness();
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Pg", DriverId = "postgresql", Host = "localhost" });
        Harness.Pump();
        var ms = h.SourceNode("Ms");
        var pg = h.SourceNode("Pg");
        var expected = new (DbObject Item, string? Section, string Folder, string Icon)[]
        {
            (new DbObject(ObjectKind.EventTrigger, "on_server") { Subtype = "server" }, "Explorer.ServerObjects", "Explorer.ServerTriggers", "Zap"),
            (new DbObject(ObjectKind.EventTrigger, "on_db") { Subtype = "database" }, "Explorer.Programmability", "Explorer.DatabaseTriggers", "Zap"),
            (new DbObject(ObjectKind.Other, "clr") { Subtype = "assembly" }, "Explorer.Programmability", "Explorer.Assemblies", "Package"),
            (new DbObject(ObjectKind.Tablespace, "PRIMARY"), "Explorer.Storage", "Explorer.Filegroups", "HardDrive"),
            (new DbObject(ObjectKind.Other, "pf") { Subtype = "partition-function" }, "Explorer.Storage", "Explorer.PartitionFunctions", "SquareFunction"),
            (new DbObject(ObjectKind.Other, "ps") { Subtype = "partition-scheme" }, "Explorer.Storage", "Explorer.PartitionSchemes", "Columns2"),
            (new DbObject(ObjectKind.Other, "docs") { Subtype = "fulltext-catalog" }, "Explorer.Storage", "Explorer.FullTextCatalogs", "TextSearch"),
            (new DbObject(ObjectKind.Role, "app") { Subtype = "user" }, "Explorer.Security", "Explorer.Users", "Users"),
            (new DbObject(ObjectKind.Role, "readers") { Subtype = "role" }, "Explorer.Security", "k", "i"),
            (new DbObject(ObjectKind.Other, "signer") { Subtype = "certificate" }, "Explorer.Security", "Explorer.Certificates", "ShieldCheck"),
            (new DbObject(ObjectKind.Other, "sym") { Subtype = "symmetric-key" }, "Explorer.Security", "Explorer.EncryptionKeys", "Key"),
            (new DbObject(ObjectKind.Other, "asym") { Subtype = "asymmetric-key" }, "Explorer.Security", "Explorer.EncryptionKeys", "Key"),
            (new DbObject(ObjectKind.Role, "tool") { Subtype = "application-role" }, "Explorer.Security", "k", "i"),
            (new DbObject(ObjectKind.Other, "odd") { Subtype = "odd" }, null, "k", "i"),
            (new DbObject(ObjectKind.Table, "t"), null, "k", "i"),
        };
        foreach (var (item, section, folder, icon) in expected)
        {
            ObjectNode.SqlServerSection(item).ShouldBe(section, item.Name);
            var (key, folderIcon) = ObjectNode.FolderOf(ms, item, "k", "i");
            key.ShouldBe(folder, item.Name);
            if (folder != "k")
            {
                folderIcon.ShouldBe(icon, item.Name);
            }

            ObjectNode.FolderOf(pg, item, "k", "i").Key.ShouldBe("k");
        }

        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "clr") { Subtype = "assembly" }).Icon.ShouldBe("Package");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "docs") { Subtype = "fulltext-catalog" }).Icon.ShouldBe("TextSearch");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "pf") { Subtype = "partition-function" }).Icon.ShouldBe("SquareFunction");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "ps") { Subtype = "partition-scheme" }).Icon.ShouldBe("Columns2");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "c") { Subtype = "certificate" }).Icon.ShouldBe("ShieldCheck");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "k") { Subtype = "asymmetric-key" }).Icon.ShouldBe("Key");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "k") { Subtype = "symmetric-key" }).Icon.ShouldBe("Key");
        new ObjectNode(ms, null, new DbObject(ObjectKind.Other, "k") { Subtype = "odd" }).Icon.ShouldBe("Shapes");
    }

    [AvaloniaFact]
    public void The_console_sends_its_set_options_and_reads_showplans_and_client_statistics()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        var console = h.ViewModel.OpenConsole(source);
        console.IsSqlServerConsole.ShouldBeTrue();
        console.DeadlockPriority = "bogus";
        console.LockTimeout = -9;
        console.SqlServerSets().ShouldBe(QueryConsoleViewModel.DefaultSqlServerSets, "a bad priority and timeout are the defaults");
        QueryConsoleViewModel.SqlServerSetChanges(console.SqlServerSets(), QueryConsoleViewModel.DefaultSqlServerSets).ShouldBeEmpty();
        console.SetNoCount = true;
        console.LockTimeout = 100;
        QueryConsoleViewModel.SqlServerSetChanges(console.SqlServerSets(), QueryConsoleViewModel.DefaultSqlServerSets).ShouldBe("SET NOCOUNT ON;\nSET LOCK_TIMEOUT 100;\n");
        console.SqlServerRunSets().ShouldBeEmpty();
        console.IncludeActualPlan = true;
        console.SetNoExec = true;
        console.SqlServerRunSets().ShouldBe("SET STATISTICS XML ON;SET NOEXEC ON;");

        // sqlcmd mode switches the console's T-SQL dialect.
        console.SqlCmdMode = false;
        console.Dialect.SqlCmdCommands.ShouldBeFalse();
        console.SqlCmdMode = true;
        console.Dialect.SqlCmdCommands.ShouldBeTrue();

        // A showplan result becomes a plan tab; text that is not a whole plan stays a grid.
        var column = new ColumnInfo { Ordinal = 0, Name = QueryConsoleViewModel.ShowplanColumn, TypeName = "xml" };
        QueryConsoleViewModel.IsShowplan([column]).ShouldBeTrue();
        QueryConsoleViewModel.IsShowplan([column, column]).ShouldBeFalse();
        var empty = new ResultTabViewModel("plan", [column], "SELECT 1");
        QueryConsoleViewModel.PlanTab(empty).ShouldBeNull();
        var cut = new ResultTabViewModel("plan", [column], "SELECT 1");
        cut.Rows.Add(["<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"><BatchSeq"]);
        QueryConsoleViewModel.PlanTab(cut).ShouldBeNull();
        var none = new ResultTabViewModel("plan", [column], "SELECT 1");
        none.Rows.Add(["<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\" />"]);
        QueryConsoleViewModel.PlanTab(none).ShouldBeNull();

        // Client statistics compare the last ten runs, numbered on.
        for (var i = 1; i <= 12; i++)
        {
            console.RecordClientStatistics(new ClientRunStatistics(DateTimeOffset.Now, 1, 1, i, 0, 0, 2.5));
        }

        console.ClientRuns.Count.ShouldBe(QueryConsoleViewModel.ClientStatisticsRuns);
        var tab = console.Results.Single(r => r.Title == T("Console.ClientStatistics"));
        tab.Columns[1].Name.ShouldStartWith(Dude.App.Localization.Loc.Instance.Format("Console.ClientRun", 12, "x")[..^4]);
        tab.Rows.Single(r => (string?)r[0] == T("Console.ClientRowsReturned"))[^1].ShouldBe(7.5);
    }

    [AvaloniaFact]
    public void Data_search_conditions_are_written_for_sql_server()
    {
        using var h = new Harness();
        var source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        var column = new DbObject(ObjectKind.Column, "body") { Column = new ColumnDetails("nvarchar", true, 1) };
        var find = new FindInDataViewModel(h.Services, source, () => null) { Text = "a_b", Mode = MatchMode.Regex };
        find.Condition(column).ShouldBe("REGEXP_LIKE(CAST(body AS nvarchar(max)), N'a_b', 'i')");
        find.CaseSensitive = true;
        find.Condition(column).ShouldBe("REGEXP_LIKE(CAST(body AS nvarchar(max)), N'a_b', 'c')");
        find.Mode = MatchMode.StartsWith;
        find.Condition(column).ShouldBe("CAST(body AS nvarchar(max)) COLLATE Latin1_General_100_CS_AS LIKE N'a\\_b%' ESCAPE '\\'");
    }

    [AvaloniaFact]
    public void Pasted_plans_designer_batches_edited_texts_and_searches_by_engine()
    {
        using var h = new Harness();
        var pg = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Pg", DriverId = "postgresql", Host = "localhost" });
        var my = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "My", DriverId = "mysql", Host = "localhost" });
        var ms = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        foreach (var source in new[] { pg, my, ms })
        {
            var console = h.ViewModel.OpenConsole(source, "not a plan");
            Should.NotThrow(console.VisualizePlan);
        }

        Should.NotThrow(h.ViewModel.OpenConsole(pg, "[{\"Plan\": {\"Node Type\": \"Result\", \"Actual Total Time\": 0.1}}]").VisualizePlan);

        // Live statistics without an estimate have no progress.
        var live = h.ViewModel.OpenConsole(ms, "SELECT 1");
        live.ShowLiveStatistics([[1, "Table Scan", 5L, 0L, 3L], [2, "Sort", 5L, 10L, 3L]]);
        live.Results.Single().Rows.Select(r => r[4]).ShouldBe([null, 50.0]);
        live.ShowLiveStatistics([[1, "Table Scan", 9L, 0L, 4L]]);
        live.Results.Single().Rows.Single()[2].ShouldBe(9L);
        QueryConsoleViewModel.LiveStatisticsQuery(52).ShouldContain("WHERE session_id = 52 GROUP BY node_id");

        // GO splits the designer's statements on SQL Server only.
        DesignDocumentViewModel.Batches("SELECT 1\nGO\nSELECT 2", h.Services.Drivers.DialectOf("sqlserver")).ShouldBe(["SELECT 1", "SELECT 2"]);
        DesignDocumentViewModel.Batches("SELECT 1;\nSELECT 2;", h.Services.Drivers.DialectOf("postgresql")).ShouldBe(["SELECT 1;\nSELECT 2;"]);

        // Views and procedures are read before editing on SQL Server; functions and triggers everywhere.
        Harness.Pump();
        var msNode = h.SourceNode("Ms");
        var pgNode = h.SourceNode("Pg");
        bool Loads(DataSourceNode node, ObjectKind kind) => ExplorerToolViewModel.LoadsSource(new ObjectNode(node, null, Schema().Add(new DbObject(kind, "x"))));
        (Loads(msNode, ObjectKind.View), Loads(msNode, ObjectKind.Procedure), Loads(msNode, ObjectKind.Table)).ShouldBe((true, true, false));
        (Loads(pgNode, ObjectKind.View), Loads(pgNode, ObjectKind.Function), Loads(pgNode, ObjectKind.Trigger)).ShouldBe((false, true, true));

        // Elsewhere a search counts plain rows.
        var table = Schema().Add(new DbObject(ObjectKind.Table, "t"));
        table.Add(new DbObject(ObjectKind.Column, "c") { Column = new ColumnDetails("text", true, 1) });
        new FindInDataViewModel(h.Services, pg, () => table.Ancestor(ObjectKind.Database)) { Text = "a" }.Preview.ShouldContain("SELECT 1 FROM dbo.t WHERE");
    }

    [AvaloniaFact]
    public void First_rows_commands_need_an_object_and_a_listener()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        explorer.SelectTopRows(); // nothing selected
        explorer.EditTopRows();
        var source = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "localhost" });
        explorer.Selected = new ObjectNode(new DataSourceNode(explorer, source), null, Schema().Add(new DbObject(ObjectKind.Table, "t")));
        explorer.IsTableLikeSelected.ShouldBeTrue();
        explorer.SelectTopRows(); // nobody listens
        explorer.EditTopRows();
    }

    [AvaloniaFact]
    public async Task Parse_and_first_rows_do_nothing_where_they_do_not_apply()
    {
        using var h = new Harness();
        var pg = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Pg", DriverId = "postgresql", Host = "localhost" });
        var ms = h.Services.DataSources.Save(new Dude.Core.Connections.DataSource { Name = "Ms", DriverId = "sqlserver", Host = "127.0.0.1", Port = 9 });
        var console = h.ViewModel.OpenConsole(pg, "SELECT 1");
        await console.ParseAsync();
        console.Output.ShouldBeEmpty();
        console.Dialect.ShouldBeSameAs(h.Services.Drivers.DialectOf("postgresql"));
        var empty = h.ViewModel.OpenConsole(ms, "  ");
        await empty.ParseAsync();
        empty.Output.ShouldBeEmpty();

        // First rows of something that is not a table or view: nothing opens.
        Harness.Pump();
        var node = h.SourceNode("Ms");
        var before = h.ViewModel.Factory.ActiveDocument;
        var routine = new ObjectNode(node, null, Schema().Add(new DbObject(ObjectKind.Function, "f")));
        h.ViewModel.SelectTop(routine);
        h.ViewModel.EditTop(routine);
        h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(before);

        // A table whose columns are not loaded: SELECT TOP (n) *.
        var table = new ObjectNode(node, null, new DbObject(ObjectKind.Table, "loose"));
        h.ViewModel.SelectTop(table);
        var first = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        first.Text.ShouldBe("SELECT TOP (1000) * FROM loose;");
        await Until(() => !first.IsRunning, "the run against no server");
        before = first;
        h.ViewModel.Factory.Explorer.Selected = null;
        h.ViewModel.Factory.Explorer.SelectTopRows();
        h.ViewModel.Factory.Explorer.EditTopRows();
        h.ViewModel.Factory.ActiveDocument.ShouldBeSameAs(before);
    }
}
