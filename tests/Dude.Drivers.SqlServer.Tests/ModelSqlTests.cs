using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// Models on a live server: a database read into a model and created again from its script; tables changed in place
/// and rebuilt with their rows kept.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed partial class ModelSqlTests(SqlServerFixture server)
{
    private const string Copy = "model_copy";
    private const string Work = "model_work";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModelSql Sql => SqlServerModelSql.Instance;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        WriteIndented = true,
    };

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex Go();

    [GeneratedRegex(@"\s*""id"": ""[0-9a-f]{12}"",?")]
    private static partial Regex Ids();

    /// <summary>A model as JSON without its ids (they are new on every read).</summary>
    private static string Text(DataModel model) => Ids().Replace(JsonSerializer.Serialize(model, Json), string.Empty);

    private async Task RunAsync(string script, string database)
    {
        foreach (var batch in Go().Split(script).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await server.AdminAsync(batch, database);
        }
    }

    private async Task FreshAsync(string database, params string[] setup)
    {
        await server.AdminAsync(
            $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE {database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {database}; END; CREATE DATABASE {database}");
        foreach (var statement in setup)
        {
            await server.AdminAsync(statement, database);
        }
    }

    /// <summary>The objects of schema inv a model keeps, read through their definitions.</summary>
    private async Task<DataModel> ReadAsync(string database)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        var root = await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
        var objects = root.Descendants()
            .Where(o => o.Kind is ObjectKind.Table or ObjectKind.View or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Sequence or ObjectKind.Synonym or ObjectKind.Type
                && !o.IsSystem && o.Ancestor(ObjectKind.Schema)?.Name == "inv")
            .ToList();
        var model = (await Sql.ReadObjectsAsync(session, objects, Ct))!;
        model.Options.TargetVersion = SqlServerFixture.Major switch { 14 => "2017", 15 => "2019", 17 => "2025", _ => "2022" };
        return model;
    }

    [Fact]
    [Feature("MODL-0102")]
    public async Task Objects_that_are_gone_are_left_out_and_one_without_a_schema_goes_to_dbo()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        await using var session = await server.OpenAsync(server.Settings with { Database = InspectorTests.Database });
        (await Sql.ReadTableAsync(session, "inv", "gone", Ct)).ShouldBeNull();
        var gone = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.Table, "gone"));
        var loose = new DbObject(ObjectKind.Table, "loose");
        loose.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        var model = (await Sql.ReadObjectsAsync(session, [gone, loose], Ct))!;
        model.Schemas.Single().Name.ShouldBe("dbo");
        model.Schemas.Single().Tables.Single().Name.ShouldBe("loose");
    }

    [Fact]
    [Feature("MODL-0102", "MODL-0092", "MODL-0113")]
    public async Task A_database_read_into_a_model_is_created_again_by_the_models_script()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        var model = await ReadAsync(InspectorTests.Database);
        var inv = model.Schemas.Single();
        inv.Name.ShouldBe("inv");
        inv.Tables.Select(t => t.Name).ShouldNotContain("prices_history");
        inv.Sequences.Select(s => s.Name).ShouldBe(["numbers", "plain"], ignoreOrder: true);
        inv.Synonyms.Single().Name.ShouldBe("buyers");
        model.DataTypes.Select(t => t.Name).ShouldBe(["inv.code", "inv.lines"], ignoreOrder: true);
        var customers = inv.Table("customers")!;
        customers.Comment.ShouldBe("People who buy");
        customers.Column("name")!.Comment.ShouldBe("Shown name");
        customers.Column("id")!.IdentitySeed.ShouldBe("10");
        customers.Column("notes")!.Sparse.ShouldBeTrue();
        customers.Column("doubled")!.Stored.ShouldBeTrue();
        customers.Indexes.Single(i => i.Name == "ix_customers_joined").Included.ShouldBe(["email"]);
        inv.Table("prices")!.SystemVersioned.ShouldBeTrue();
        inv.Table("sessions")!.MemoryOptimized.ShouldBeTrue();
        inv.Table("people")!.Graph.ShouldBe("node");
        inv.Table("parts")!.Partitioning!.Scheme.ShouldBe("inv_ps");
        inv.Table("heap")!.Filegroup.ShouldBe("inv_fg");

        // The copy has the filegroups and the partition scheme the tables are stored on.
        await FreshAsync(Copy,
            $"ALTER DATABASE {Copy} ADD FILEGROUP inv_mem CONTAINS MEMORY_OPTIMIZED_DATA",
            $"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_mem', FILENAME = '/var/opt/mssql/data/{Copy}_mem') TO FILEGROUP inv_mem",
            $"ALTER DATABASE {Copy} ADD FILEGROUP inv_fg",
            $"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_fg', FILENAME = '/var/opt/mssql/data/{Copy}_fg.ndf') TO FILEGROUP inv_fg",
            "CREATE PARTITION FUNCTION inv_pf (int) AS RANGE RIGHT FOR VALUES (100, 200)",
            "CREATE PARTITION SCHEME inv_ps AS PARTITION inv_pf TO ([PRIMARY], inv_fg, [PRIMARY])");
        var script = Sql.CreateScript(model, new ForwardOptions());
        await RunAsync(script, Copy);
        var again = await ReadAsync(Copy);
        Text(again).ShouldBe(Text(model));
    }

    private static ModelTable Copied(ModelTable table)
    {
        var copy = JsonSerializer.Deserialize<ModelTable>(JsonSerializer.Serialize(table, Json), Json)!;
        copy.Columns.ForEach(c => c.OldName = c.Name);
        return copy;
    }

    private async Task<ModelTable> TableAsync(string name)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = Work });
        return (await Sql.ReadTableAsync(session, "dbo", name, Ct))!;
    }

    private async Task<List<object?[]>> RowsAsync(string sql)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = Work });
        return await SqlServerFixture.RowsAsync(session, sql);
    }

    private static ModelTable Items() => new()
    {
        Name = "items",
        Columns =
        [
            new ModelColumn { Name = "id", Type = "INT", AutoIncrement = true, NotNull = true },
            new ModelColumn { Name = "name", Type = "NVARCHAR(50)", NotNull = true, Default = "N'x'" },
            new ModelColumn { Name = "qty", Type = "INT" },
            new ModelColumn { Name = "note", Type = "NVARCHAR(100)" },
            new ModelColumn { Name = "grp", Type = "INT" },
        ],
        Indexes =
        [
            new ModelIndex { Name = "PK_items", Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] },
            new ModelIndex { Name = "ix_items_qty", Columns = [new ModelIndexColumn { Column = "qty" }] },
        ],
        Checks = [new ModelCheck { Name = "ck_items_qty", Expression = "qty >= 0" }],
        Triggers = [new ModelTrigger { Name = "tr_items", Timing = "AFTER", Event = "INSERT", Body = "SET NOCOUNT ON" }],
    };

    [Fact]
    [Feature("DSGN-0001", "DSGN-0005", "DSGN-0006", "DSGN-0113")]
    public async Task A_table_changes_in_place_and_keeps_its_rows()
    {
        await FreshAsync(Work, "CREATE TABLE dbo.groups (id INT NOT NULL CONSTRAINT PK_groups PRIMARY KEY)", "INSERT INTO dbo.groups VALUES (1), (2)");
        await RunAsync(Sql.AlterScript("dbo", null, Items(), new AlterOptions()), Work);
        await server.AdminAsync("INSERT INTO dbo.items (name, qty, note, grp) VALUES (N'a', 1, N'n', 1), (N'b', 2, NULL, 2)", Work);

        var before = await TableAsync("items");
        before.Column("id")!.AutoIncrement.ShouldBeTrue();
        before.Column("name")!.Default.ShouldBe("N'x'");
        before.Triggers.Single().Body.ShouldBe("SET NOCOUNT ON");
        Sql.AlterScript("dbo", before, Copied(before), new AlterOptions()).ShouldBeEmpty();

        var after = Copied(before);
        after.Column("name")!.Name = "title";
        after.Column("title")!.Default = "N'untitled'";
        after.Column("qty")!.Type = "BIGINT";
        after.Columns.Remove(after.Column("note")!);
        after.Columns.Add(new ModelColumn { Name = "created", Type = "DATETIME2(3)", NotNull = true, Default = "SYSUTCDATETIME()", Comment = "When it came" });
        after.Columns.Add(new ModelColumn { Name = "valid_from", Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW START", Hidden = true, Default = "SYSUTCDATETIME()" });
        after.Columns.Add(new ModelColumn { Name = "valid_to", Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW END", Hidden = true, Default = "CONVERT(DATETIME2, '9999-12-31 23:59:59.9999999')" });
        after.SystemVersioned = true;
        after.HistoryTable = "dbo.items_log";
        after.Indexes.Add(new ModelIndex { Name = "ix_items_title", Columns = [new ModelIndexColumn { Column = "title", Descending = true }], Included = ["qty"], Filter = "qty > 0" });
        after.Checks[0].Expression = "qty >= 0 AND qty < 1000";
        after.ForeignKeys.Add(new ModelForeignKey { Name = "fk_items_groups", Columns = ["grp"], ReferencedTable = "groups", ReferencedColumns = ["id"], OnDelete = "SET NULL" });
        after.Triggers[0].Body = "SET NOCOUNT ON;\nSELECT 1 WHERE 1 = 0;";
        after.Comment = "Things";
        after.Compression = "PAGE";

        Sql.Risks(before, after, new AlterOptions()).Select(r => r.Code + " " + r.Subject).ShouldBe(["DropColumn note", "ChangeType qty"]);
        var script = Sql.AlterScript("dbo", before, after, new AlterOptions());
        script.ShouldNotContain("rebuilt");
        await RunAsync(script, Work);

        var changed = await TableAsync("items");
        changed.Columns.Select(c => c.Name).ShouldBe(["id", "title", "qty", "grp", "created", "valid_from", "valid_to"]);
        changed.Column("title")!.Default.ShouldBe("N'untitled'");
        changed.Column("qty")!.Type.ShouldBe("BIGINT");
        changed.SystemVersioned.ShouldBeTrue();
        changed.HistoryTable.ShouldBe("dbo.items_log");
        changed.Compression.ShouldBe("PAGE");
        changed.Indexes.Single(i => i.Name == "ix_items_title").Included.ShouldBe(["qty"]);
        changed.ForeignKeys.Single().OnDelete.ShouldBe("SET NULL");
        changed.Triggers.Single().Body.ShouldContain("SELECT 1");
        (await RowsAsync("SELECT id, title, qty, grp FROM dbo.items ORDER BY id")).Select(r => $"{r[0]} {r[1]} {r[2]} {r[3]}").ShouldBe(["1 a 1 1", "2 b 2 2"]);

        // What the server reports again is what was asked for: nothing is left to change.
        var asked = Copied(changed);
        Sql.AlterScript("dbo", changed, asked, new AlterOptions()).ShouldBeEmpty();

        // System versioning off again, its columns dropped.
        var plain = Copied(changed);
        plain.SystemVersioned = false;
        plain.Columns.RemoveAll(c => c.GeneratedAlways is not null);
        plain.Comment = null;
        plain.Columns.ForEach(c => c.Comment = null);
        await RunAsync(Sql.AlterScript("dbo", changed, plain, new AlterOptions()), Work);
        var unversioned = await TableAsync("items");
        unversioned.SystemVersioned.ShouldBeFalse();
        unversioned.Columns.Count.ShouldBe(5);
    }

    [Fact]
    [Feature("DSGN-0001", "DSGN-0005", "DSGN-0115")]
    public async Task A_change_SQL_Server_cannot_make_in_place_rebuilds_the_table_with_its_rows()
    {
        await FreshAsync(Work, "CREATE TABLE dbo.groups (id INT NOT NULL CONSTRAINT PK_groups PRIMARY KEY)", "INSERT INTO dbo.groups VALUES (1), (2)");
        var items = Items();
        items.ForeignKeys.Add(new ModelForeignKey { Name = "fk_items_groups", Columns = ["grp"], ReferencedTable = "groups", ReferencedColumns = ["id"] });
        items.Columns[0].IdentitySeed = "100";
        items.Columns.Add(new ModelColumn { Name = "twice", Generated = "qty * 2" });
        await RunAsync(Sql.AlterScript("dbo", null, items, new AlterOptions()), Work);
        await server.AdminAsync("INSERT INTO dbo.items (name, qty, note, grp) VALUES (N'a', 1, N'n', 1), (N'b', 2, NULL, 2)", Work);
        var before = await TableAsync("items");
        before.Column("twice")!.Generated.ShouldBe("[qty]*(2)");

        // Columns in a new order, a new step for the identity, another computed expression, compressed rows.
        var after = Copied(before);
        after.Columns.Reverse();
        after.Column("id")!.IdentityIncrement = "10";
        after.Column("twice")!.Generated = "qty * 3";
        after.Column("twice")!.Stored = true;
        (SqlServerModelSql.RebuildReason(before, after)).ShouldNotBeNull();
        Sql.Risks(before, after, new AlterOptions()).Select(r => r.Code).ShouldBe(["Rebuild"]);
        Sql.Risks(before, after, new AlterOptions(AllowRebuild: false)).Select(r => r.Code).ShouldBe(["RebuildBlocked"]);
        Sql.AlterScript("dbo", before, after, new AlterOptions(AllowRebuild: false)).ShouldBeEmpty();

        var script = Sql.AlterScript("dbo", before, after, new AlterOptions());
        script.ShouldContain("is rebuilt");
        await RunAsync(script, Work);
        var rebuilt = await TableAsync("items");
        rebuilt.Columns.Select(c => c.Name).ShouldBe(["twice", "grp", "note", "qty", "name", "id"]);
        rebuilt.Column("id")!.IdentityIncrement.ShouldBe("10");
        rebuilt.Triggers.ShouldHaveSingleItem();
        rebuilt.ForeignKeys.ShouldHaveSingleItem();
        rebuilt.Indexes.Select(i => i.Name).ShouldBe(["PK_items", "ix_items_qty"], ignoreOrder: true);
        (await RowsAsync("SELECT id, name, twice FROM dbo.items ORDER BY id")).Select(r => $"{r[0]} {r[1]} {r[2]}").ShouldBe(["100 a 3", "101 b 6"]);
        await server.AdminAsync("INSERT INTO dbo.items (name) VALUES (N'c')", Work);
        (await RowsAsync("SELECT MAX(id) FROM dbo.items"))[0][0].ShouldBe(111);

        // Another table's foreign key to it stops the rebuild before anything changes.
        await server.AdminAsync("CREATE TABLE dbo.lines (item INT NULL CONSTRAINT fk_lines_items REFERENCES dbo.items (id))", Work);
        var again = Copied(rebuilt);
        again.Columns.Reverse();
        await Should.ThrowAsync<Microsoft.Data.SqlClient.SqlException>(() => RunAsync(Sql.AlterScript("dbo", rebuilt, again, new AlterOptions()), Work));
        (await TableAsync("items")).Columns.Select(c => c.Name).ShouldBe(["twice", "grp", "note", "qty", "name", "id"]);
    }
}
