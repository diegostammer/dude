using Dude.Sdk.Metadata;
using S = Dude.Drivers.SqlServer.SqlServerSession;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Catalog rows into explorer nodes, for the object kinds and options a test server does not have (CLR, external, Windows principals, …).</summary>
public sealed class InspectorUnitTests
{
    /// <summary>A sys.objects row of LoadSchemaContentsAsync: id, schema, name, type, then the table facts, description, determinism, ledger view.</summary>
    private static object?[] ObjectRow(string type, Action<object?[]>? set = null)
    {
        var r = new object?[22];
        r[0] = 7;
        r[1] = "dbo";
        r[2] = "thing";
        r[3] = type + " ";
        r[4] = false;
        set?.Invoke(r);
        return r;
    }

    [Theory]
    [InlineData("AF", ObjectKind.Aggregate, "clr")]
    [InlineData("PC", ObjectKind.Procedure, "clr")]
    [InlineData("X", ObjectKind.Procedure, "extended")]
    [InlineData("RF", ObjectKind.Procedure, "replication-filter")]
    [InlineData("P", ObjectKind.Procedure, null)]
    [InlineData("FS", ObjectKind.Function, "clr")]
    [InlineData("FT", ObjectKind.Function, "clr")]
    [InlineData("FN", ObjectKind.Function, "scalar")]
    [InlineData("ET", ObjectKind.Table, "external")]
    [InlineData("SN", ObjectKind.Synonym, null)]
    [InlineData("SO", ObjectKind.Sequence, null)]
    [InlineData("V", ObjectKind.View, null)]
    public void Object_types_become_kinds_and_subtypes(string type, ObjectKind kind, string? subtype)
    {
        var node = S.ObjectNode(ObjectRow(type), IntrospectionLevel.Full, []);
        node.Kind.ShouldBe(kind);
        node.Subtype.ShouldBe(subtype);
        node.Properties["type"].ShouldBe(type);
    }

    [Fact]
    public void Sizes_go_on_tables_only_and_an_object_read_after_the_tables_is_left_out()
    {
        var table = new DbObject(ObjectKind.Table, "t");
        var view = new DbObject(ObjectKind.View, "v");
        S.Sizes(new Dictionary<int, DbObject> { [1] = table, [2] = view }, [[1, 10L, 8192L, 1], [2, 5L, 8192L, 1], [3, 1L, 8192L, 1]]);
        (table.Properties["rows"], table.Properties["size_bytes"], table.Properties["partitions"]).ShouldBe(("10", "8192", "1"));
        view.Properties.ShouldNotContainKey("rows");
    }

    [Fact]
    public void Routines_get_their_language_and_tables_their_variant()
    {
        S.ObjectNode(ObjectRow("PC"), IntrospectionLevel.Full, []).Routine!.Language.ShouldBe("CLR");
        S.ObjectNode(ObjectRow("AF"), IntrospectionLevel.Full, []).Routine!.ReturnType.ShouldBeNull();
        S.ObjectNode(ObjectRow("P"), IntrospectionLevel.NamesOnly, null).Routine.ShouldBeNull();
        S.ObjectNode(ObjectRow("U", r => r[13] = "HISTORY_TABLE"), IntrospectionLevel.Full, null).Subtype.ShouldBe("ledger-history");
        S.ObjectNode(ObjectRow("U", r => r[14] = true), IntrospectionLevel.Full, null).Subtype.ShouldBe("external");
        S.ObjectNode(ObjectRow("V", r => r[20] = true), IntrospectionLevel.Full, null).Subtype.ShouldBe("ledger-view");
        var table = S.ObjectNode(ObjectRow("U", r =>
        {
            r[5] = new DateTime(2024, 1, 2, 3, 4, 5);
            r[7] = "NON_TEMPORAL_TABLE";
            r[13] = "NON_LEDGER_TABLE";
            r[15] = "TABLE";
            r[16] = "FG";
            r[17] = "PRIMARY";
            r[18] = "described";
        }), IntrospectionLevel.Full, null);
        table.Subtype.ShouldBeNull();
        table.Comment.ShouldBe("described");
        table.Properties["created"].ShouldBe("2024-01-02 03:04:05");
        table.Properties.ShouldNotContainKey("temporal_type");
        table.Properties.ShouldNotContainKey("ledger_type");
        table.Properties["lock_escalation"].ShouldBe("TABLE");
        table.Properties["filegroup"].ShouldBe("PRIMARY");
        S.KindOf("TT").ShouldBeNull();
        S.KindOf("IT").ShouldBeNull();
    }

    [Theory]
    [InlineData(1, "dbo", false)]
    [InlineData(2, "guest", true)]
    [InlineData(4, "sys", true)]
    [InlineData(5, "sales", false)]
    [InlineData(5, "INFORMATION_SCHEMA", true)]
    [InlineData(16384, "db_owner", true)]
    public void System_schemas(int id, string name, bool system) => S.IsSystemSchema(id, name).ShouldBe(system);

    /// <summary>A sys.columns row of LoadColumnsAsync (28 values).</summary>
    private static object?[] ColumnRow(Action<object?[]>? set = null)
    {
        var r = new object?[28];
        r[0] = 7;
        r[1] = "c";
        r[2] = 3;
        r[3] = "int";
        r[4] = "sys";
        r[5] = false;
        r[6] = 4;
        r[7] = 10;
        r[8] = 0;
        r[9] = true;
        set?.Invoke(r);
        return r;
    }

    [Fact]
    public void Columns_carry_their_t_sql_options()
    {
        var column = S.ColumnNode(ColumnRow(r =>
        {
            r[10] = "Latin1_General_CI_AS";
            r[17] = true;
            r[18] = true;
            r[20] = true;
            r[22] = "NOT_APPLICABLE";
            r[23] = "DETERMINISTIC";
        }), "Latin1_General_CI_AS");
        column.Column!.Collation.ShouldBeNull("the database's own collation is not repeated");
        column.Column.Position.ShouldBe(3);
        column.Properties["sparse"].ShouldBe("true");
        column.Properties["column_set"].ShouldBe("true");
        column.Properties["filestream"].ShouldBe("true");
        column.Properties["encryption"].ShouldBe("DETERMINISTIC");
        column.Properties.ShouldNotContainKey("generated_always");
        column.Properties.ShouldNotContainKey("persisted");
        S.ColumnNode(ColumnRow(r => r[16] = true), null).Properties.ShouldNotContainKey("persisted");
    }

    [Theory]
    [InlineData("nvarchar", -1, 0, 0, "nvarchar(max)")]
    [InlineData("nchar", 20, 0, 0, "nchar(10)")]
    [InlineData("varbinary", -1, 0, 0, "varbinary(max)")]
    [InlineData("binary", 16, 0, 0, "binary(16)")]
    [InlineData("numeric", 9, 18, 4, "numeric(18, 4)")]
    [InlineData("time", 5, 16, 7, "time(7)")]
    [InlineData("datetimeoffset", 10, 34, 7, "datetimeoffset(7)")]
    [InlineData("float", 8, 53, 0, "float")]
    [InlineData("vector", 6152, 0, 0, "vector(1536)")]
    [InlineData("xml", -1, 0, 0, "xml")]
    public void Types_are_written_as_t_sql_declares_them(string type, int length, int precision, int scale, string text) =>
        S.TypeText(type, "sys", false, length, precision, scale).ShouldBe(text);

    /// <summary>A sys.indexes row of LoadIndexesAsync (17 values) for one column.</summary>
    private static object?[] IndexRow(string type, string? column, Action<object?[]>? set = null)
    {
        var r = new object?[17];
        r[0] = 7;
        r[1] = 2;
        r[2] = "ix";
        r[3] = type;
        r[4] = false;
        r[5] = false;
        r[6] = false;
        r[7] = false;
        r[8] = 0;
        r[10] = 1;
        r[11] = false;
        r[12] = false;
        r[13] = column;
        r[16] = false;
        set?.Invoke(r);
        return r;
    }

    [Fact]
    public void Indexes_of_every_kind()
    {
        var table = new DbObject(ObjectKind.Schema, "dbo").Add(new DbObject(ObjectKind.Table, "t"));
        var unique = S.IndexNode(table, [IndexRow("CLUSTERED", "a", r => { r[4] = true; r[7] = true; r[16] = true; r[14] = "PRIMARY"; })]);
        unique.Source.ShouldBe("CREATE UNIQUE CLUSTERED INDEX ix ON dbo.t (a)");
        unique.Properties["disabled"].ShouldBe("true");
        unique.Properties["ignore_dup_key"].ShouldBe("true");
        unique.Properties["data_space"].ShouldBe("PRIMARY");
        unique.Properties.ShouldNotContainKey("fill_factor");
        S.IndexNode(table, [IndexRow("XML", "doc")]).Source.ShouldBeNull("XML indexes need their primary index named: not generated");
        S.IndexNode(table, [IndexRow("SPATIAL", "shape")]).Source.ShouldBeNull();
        S.IndexNode(table, [IndexRow("NONCLUSTERED_HASH", "a")]).Source.ShouldBeNull("hash indexes are declared inside CREATE TABLE");
        var columnstore = S.IndexNode(table, [IndexRow("CLUSTERED_COLUMNSTORE", "a", r => { r[10] = 0; r[11] = true; })]);
        columnstore.Source.ShouldBe("CREATE CLUSTERED COLUMNSTORE INDEX ix ON dbo.t");
        columnstore.Index!.Columns.ShouldBe(["a"]);
        S.IndexNode(table, [IndexRow("HEAP", null)]).Source.ShouldBe("CREATE HEAP INDEX ix ON dbo.t");
        S.IndexNode(table, [IndexRow("NONCLUSTERED", "a", r => r[6] = true)]).Source.ShouldBeNull("unique constraints are written as constraints");
        var partitioned = S.IndexNode(table, [IndexRow("NONCLUSTERED", "a"), IndexRow("NONCLUSTERED", "p", r => { r[10] = 0; r[15] = 1; }), IndexRow("NONCLUSTERED", "q", r => r[10] = null)]);
        partitioned.Index!.Columns.ShouldBe(["a"], "a column without a key ordinal (the partitioning one) is neither a key nor an included column");
        partitioned.Properties.ShouldNotContainKey("include");
        var key = S.KeyNode([IndexRow("NONCLUSTERED", "a", r => r[6] = true), IndexRow("NONCLUSTERED", "b", r => r[11] = true)]);
        key.Kind.ShouldBe(ObjectKind.UniqueKey);
        key.Source.ShouldBe("UNIQUE NONCLUSTERED (a)");
        key.Properties["clustered"].ShouldBe("false");
    }

    [Fact]
    public void Foreign_keys_without_actions_and_for_replication()
    {
        object?[] Row(string column, string referenced) => [7, "fk", column, "dbo", "parent", referenced, "NO_ACTION", null, false, false, true];
        var node = S.ForeignKeyNode([Row("a", "x"), Row("b", "y")]);
        node.Key!.Columns.ShouldBe(["a", "b"]);
        node.Key.OnDelete.ShouldBeNull();
        node.Key.OnUpdate.ShouldBeNull();
        node.Source.ShouldBe("FOREIGN KEY (a, b) REFERENCES dbo.parent (x, y) NOT FOR REPLICATION");
        node.Properties.ShouldNotContainKey("disabled");
        node.Properties["not_for_replication"].ShouldBe("true");
        S.Action("SET_DEFAULT").ShouldBe("SET DEFAULT");
    }

    [Fact]
    public void Routine_signatures()
    {
        object?[] Parameter(int id, string? name, string type, bool output = false, bool hasDefault = false) =>
            [7, id, name, type, "sys", false, 4, 10, 0, output, hasDefault, false];
        var clr = S.Routine(ObjectKind.Function, "clr", 1, [Parameter(0, null, "int"), Parameter(1, "@a", "int", hasDefault: true)]);
        clr.Arguments.ShouldBe("@a int = default");
        clr.ReturnType.ShouldBe("int");
        clr.Language.ShouldBe("CLR");
        clr.Volatility.ShouldBe("deterministic");
        var noResult = S.Routine(ObjectKind.Function, "scalar", null, []);
        noResult.ReturnType.ShouldBeNull();
        noResult.Volatility.ShouldBeNull();
        S.Routine(ObjectKind.Procedure, null, 1, [Parameter(1, "@o", "int", output: true)]).Volatility.ShouldBeNull();
    }

    [Fact]
    public void User_types_and_principals()
    {
        var clrType = S.TypeNode([300, "dbo", "Point", false, true, "varbinary", 8000, 0, 0, true]);
        clrType.Subtype.ShouldBe("clr");
        clrType.Properties.ShouldBeEmpty();
        S.TypeNode([301, "dbo", "code", false, false, "varchar", 10, 0, 0, true]).Properties["nullable"].ShouldBe("true");

        object?[] Principal(int id, string type, bool fixedRole = false, string? authentication = "INSTANCE") =>
            [id, "p" + id, type, "", "dbo", fixedRole, new DateTime(2024, 1, 1), null, authentication];
        S.PrincipalNode(Principal(1, "S")).IsSystem.ShouldBeTrue();
        S.PrincipalNode(Principal(16384, "R", fixedRole: true)).IsSystem.ShouldBeTrue();
        var expected = new Dictionary<string, string>
        {
            ["R"] = "role",
            ["A"] = "application-role",
            ["G"] = "windows-group",
            ["U"] = "windows-user",
            ["E"] = "external-user",
            ["X"] = "external-group",
            ["C"] = "certificate-user",
            ["K"] = "key-user",
            ["S"] = "user",
        };
        foreach (var (type, subtype) in expected)
        {
            var node = S.PrincipalNode(Principal(10, type));
            node.Subtype.ShouldBe(subtype);
            node.IsSystem.ShouldBeFalse();
        }

        S.PrincipalNode(Principal(10, "S")).Properties["authentication"].ShouldBe("INSTANCE");
        S.PrincipalNode(Principal(10, "S", authentication: "NONE")).Properties.ShouldNotContainKey("authentication");

        var trigger = S.DdlTriggerNode([[5, "audit_logins", true, "LOGON", "CREATE TRIGGER audit_logins ON ALL SERVER ..."], [5, "audit_logins", true, null, null]], "server");
        trigger.Properties["event"].ShouldBe("LOGON");
        trigger.Properties["disabled"].ShouldBe("true");
        trigger.Subtype.ShouldBe("server");
    }

    [Fact]
    public void Values_as_text_and_flags()
    {
        S.Text(null).ShouldBeNull();
        S.Text(true).ShouldBe("true");
        S.Text(false).ShouldBe("false");
        S.Text(1.5m).ShouldBe("1.5");
        S.Text(new byte[] { 1, 0xAB }).ShouldBe("0x01AB");
        S.Text(Guid.Empty).ShouldBe("00000000-0000-0000-0000-000000000000");
        S.Text(new Uri("http://x/")).ShouldBe("http://x/");
        S.Text(new List<int>()).ShouldBe("System.Collections.Generic.List`1[System.Int32]");
        S.Str(5).ShouldBe("5");
        S.Int(null).ShouldBeNull();
        S.Int((short)3).ShouldBe(3);
        S.Flag(null).ShouldBeFalse();
        S.Flag((byte)1).ShouldBeTrue();
        S.Flag(0L).ShouldBeFalse();
        S.Flag(true).ShouldBeTrue();
    }

    [Theory]
    [InlineData(229, true)]
    [InlineData(208, true)]
    [InlineData(4060, true)]
    [InlineData(2812, true)]
    [InlineData(102, false)]
    public void Missing_permissions_and_objects(int number, bool tolerated) => S.IsMissingPermission(number).ShouldBe(tolerated);

    [Fact]
    public void Filters_and_names()
    {
        var all = S.Filter("s.name", ["a", "b"], "o.name", null);
        all.Sql.ShouldBe("s.name IN (@p0, @p1)");
        all.Parameters.ShouldBe(["a", "b"]);
        var (sql, parameters) = S.Filter("s.name", ["a"], "o.name", "t");
        sql.ShouldBe("s.name IN (@p0) AND o.name = @p1");
        parameters.ShouldBe(["a", "t"]);
        S.QualifiedName(new DbObject(ObjectKind.Table, "loose")).ShouldBe("loose");
    }

    [Theory]
    [InlineData("U", ObjectKind.Table)]
    [InlineData("ET", ObjectKind.Table)]
    [InlineData("V", ObjectKind.View)]
    [InlineData("P", ObjectKind.Procedure)]
    [InlineData("PC", ObjectKind.Procedure)]
    [InlineData("X", ObjectKind.Procedure)]
    [InlineData("RF", ObjectKind.Procedure)]
    [InlineData("FN", ObjectKind.Function)]
    [InlineData("IF", ObjectKind.Function)]
    [InlineData("TF", ObjectKind.Function)]
    [InlineData("FS", ObjectKind.Function)]
    [InlineData("FT", ObjectKind.Function)]
    [InlineData("AF", ObjectKind.Aggregate)]
    [InlineData("SN", ObjectKind.Synonym)]
    [InlineData("SO", ObjectKind.Sequence)]
    [InlineData("TR", null)]
    [InlineData("PK", null)]
    public void Every_object_type_has_its_kind(string type, ObjectKind? kind) => S.KindOf(type + " ").ShouldBe(kind);

    [Theory]
    [InlineData(229)]
    [InlineData(230)]
    [InlineData(297)]
    [InlineData(300)]
    [InlineData(15151)]
    [InlineData(15247)]
    [InlineData(916)]
    [InlineData(4060)]
    [InlineData(208)]
    [InlineData(207)]
    [InlineData(2812)]
    public void Every_tolerated_error(int number) => S.IsMissingPermission(number).ShouldBeTrue();

    [Fact]
    public void Floats_with_a_smaller_mantissa() => S.TypeText("float", "sys", false, 4, 24, 0).ShouldBe("float(24)");
}
