using System.Data;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlTypes;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Schema-table rows into result columns, value truncation, sign-in methods and connection-string parts.</summary>
public sealed class ValuesUnitTests
{
    private static DataTable SchemaTable()
    {
        var table = new DataTable();
        foreach (var (name, type) in new (string, Type)[]
        {
            ("ColumnName", typeof(string)), ("DataTypeName", typeof(string)), ("DataType", typeof(Type)), ("AllowDBNull", typeof(bool)),
            ("BaseSchemaName", typeof(string)), ("BaseTableName", typeof(string)), ("BaseColumnName", typeof(string)), ("IsKey", typeof(bool)),
            ("IsReadOnly", typeof(bool)), ("IsAutoIncrement", typeof(bool)), ("IsIdentity", typeof(bool)), ("ColumnSize", typeof(int)),
            ("NumericPrecision", typeof(short)), ("NumericScale", typeof(short)), ("IsHidden", typeof(bool)),
        })
        {
            table.Columns.Add(name, type);
        }

        return table;
    }

    [Fact]
    public void Schema_rows_become_columns_and_hidden_key_columns_are_left_out()
    {
        var table = SchemaTable();
        table.Rows.Add("id", "int", typeof(int), false, "dbo", "t", "id", true, true, false, true, 4, (short)10, (short)255, false);
        table.Rows.Add("doc", "nvarchar", typeof(string), true, null, null, null, false, true, false, false, int.MaxValue, (short)255, (short)255, false);
        table.Rows.Add("n", "decimal", typeof(decimal), true, "dbo", "t", null, false, false, true, false, 17, (short)18, (short)-1, false);
        table.Rows.Add("key", "int", typeof(int), false, "dbo", "t", "key", true, false, false, false, 0, (short)0, (short)0, true);
        var shape = SqlServerValues.Shape(table);
        shape.Ordinals.ShouldBe([0, 1, 2]);
        var id = shape.Columns[0];
        id.Source.ShouldBe(new ColumnSource("dbo", "t", "id"));
        id.IsGenerated.ShouldBeTrue();
        id.IsAutoIncrement.ShouldBeTrue();
        id.Precision.ShouldBe((short)10);
        id.Scale.ShouldBeNull("255 means the type has no scale");
        var doc = shape.Columns[1];
        doc.Length.ShouldBeNull("max types report int.MaxValue");
        doc.Source.ShouldBeNull();
        doc.IsGenerated.ShouldBeFalse("only a table's read-only columns are generated");
        var n = shape.Columns[2];
        n.Source.ShouldBeNull("a computed expression has a table but no column");
        n.IsAutoIncrement.ShouldBeTrue();
        n.Scale.ShouldBeNull();

        var bare = new DataTable();
        bare.Columns.Add("Other", typeof(string));
        bare.Rows.Add("x");
        var column = SqlServerValues.Shape(bare).Columns.Single();
        column.Name.ShouldBeEmpty();
        column.TypeName.ShouldBe("unknown");
        column.ClrType.ShouldBe(typeof(object));
        SqlServerValues.Shape(null).Columns.ShouldBeEmpty();
    }

    [Fact]
    public void Long_values_are_cut_to_the_limit()
    {
        SqlServerValues.Truncate("abcdef", 0).ShouldBe("abcdef");
        SqlServerValues.Truncate("abcdef", 3).ShouldBeOfType<TruncatedValue>().Length.ShouldBe(6);
        SqlServerValues.Truncate("abc", 3).ShouldBe("abc");
        SqlServerValues.Truncate(new byte[] { 1, 2, 3, 4 }, 2).ShouldBeOfType<TruncatedValue>().Length.ShouldBe(4);
        SqlServerValues.Truncate(new byte[] { 1 }, 2).ShouldBe(new byte[] { 1 });
        SqlServerValues.Truncate(5, 2).ShouldBe(5);
        SqlServerValues.TypeName("shop.sys.geography").ShouldBe("geography");
    }

    [Fact]
    [Feature("DATA-0081")]
    public void Vectors_are_shown_and_edited_as_json_arrays()
    {
        SqlServerValues.Plain(new SqlVector<float>(new float[] { 1, 2.5f, -3, 0.1f })).ShouldBe("[1,2.5,-3,0.1]");
        SqlServerValues.Plain(5).ShouldBe(5);
        var table = SchemaTable();
        table.Rows.Add("v", "vector", typeof(byte[]), true, "dbo", "t", "v", false, false, false, false, 20, (short)255, (short)255, false);
        SqlServerValues.Shape(table).Columns.Single().ClrType.ShouldBe(typeof(string));
    }

    [Fact]
    public void Clr_type_objects_read_as_the_text_of_their_bytes_when_the_types_library_is_loaded()
    {
        SqlServerValues.Plain(new Microsoft.SqlServer.Types.SqlGeography(Hex("E6100000010C0000000000C047400000000000905EC0"))).ShouldBe("POINT (-122.25 47.5)");
        SqlServerValues.Plain(new Microsoft.SqlServer.Types.SqlHierarchyId([0x0F])).ShouldBe(new byte[] { 0x0F }, "bytes that read as no path stay bytes");
        SqlServerValues.Plain(new Microsoft.SqlServer.Types.SqlGeometry()).ShouldBeOfType<Microsoft.SqlServer.Types.SqlGeometry>("an object that cannot write itself stays as it is");
        SqlServerValues.ClrTypeName(typeof(Microsoft.SqlServer.Types.SqlGeometry)).ShouldBe("geometry");
        SqlServerValues.ClrTypeName(typeof(Microsoft.SqlServer.Types.SqlOther)).ShouldBeNull();
        SqlServerValues.ClrTypeName(typeof(string)).ShouldBeNull();
    }

    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    [Theory]
#pragma warning disable CS0618 // the deprecated password flow is still offered
    [InlineData(SqlServerAuth.EntraPassword, SqlAuthenticationMethod.ActiveDirectoryPassword)]
#pragma warning restore CS0618
    [InlineData(SqlServerAuth.EntraInteractive, SqlAuthenticationMethod.ActiveDirectoryInteractive)]
    [InlineData(SqlServerAuth.EntraDeviceCode, SqlAuthenticationMethod.ActiveDirectoryDeviceCodeFlow)]
    [InlineData(SqlServerAuth.EntraServicePrincipal, SqlAuthenticationMethod.ActiveDirectoryServicePrincipal)]
    [InlineData(SqlServerAuth.EntraManagedIdentity, SqlAuthenticationMethod.ActiveDirectoryManagedIdentity)]
    [InlineData(SqlServerAuth.EntraDefault, SqlAuthenticationMethod.ActiveDirectoryDefault)]
    [InlineData(SqlServerAuth.EntraIntegrated, SqlAuthenticationMethod.ActiveDirectoryIntegrated)]
    [InlineData(SqlServerAuth.EntraWorkloadIdentity, SqlAuthenticationMethod.ActiveDirectoryWorkloadIdentity)]
    [InlineData(SqlServerAuth.Sql, null)]
    [InlineData(SqlServerAuth.Windows, null)]
    [InlineData(SqlServerAuth.EntraToken, null)]
    public void Every_sign_in_method_maps_to_sql_client(string name, SqlAuthenticationMethod? method)
    {
        SqlServerAuth.Method(name).ShouldBe(method);
        SqlServerAuth.All.ShouldContain(name);
    }

    [Fact]
    public void Unknown_sign_in_methods_are_refused() => Should.Throw<ArgumentException>(() => SqlServerAuth.Method("kerberos-ticket"));

    [Fact]
    public void Jdbc_values_in_braces_may_end_the_url()
    {
        SqlServerUrl.JdbcParts("databaseName=x;password={a}}b}").ShouldBe(["databaseName=x", "password=a}b"]);
        SqlServerUrl.JdbcParts("password={a}").ShouldBe(["password=a"]);
    }

    [Fact]
    public void A_server_that_reports_no_version()
    {
        var profile = SqlServerProbe.Build(new ServerFacts(new Dictionary<string, string>(), new HashSet<string>()));
        profile.Version.ShouldBe(new Version(0, 0));
    }
}
