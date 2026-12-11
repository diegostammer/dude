using Dude.Sdk.Metadata;
using S = Dude.Drivers.SqlServer.SqlServerSession;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>DDL built from nodes, for options the live round trip does not reach (FILESTREAM, updatable ledgers, application roles, …).</summary>
public sealed class DefinitionUnitTests
{
    private static DbObject Node(ObjectKind kind, string name, string? subtype = null, params (string Key, string Value)[] properties)
    {
        var node = new DbObject(kind, name) { Subtype = subtype };
        foreach (var (key, value) in properties)
        {
            node.Properties[key] = value;
        }

        return node;
    }

    [Fact]
    public void Schemas_sequences_partitioning_and_filegroups()
    {
        S.ObjectDdl(new DbObject(ObjectKind.Schema, "sales")).ShouldBe("CREATE SCHEMA [sales];\n");
        var sequence = new DbObject(ObjectKind.Schema, "dbo").Add(Node(ObjectKind.Sequence, "n", null,
            ("data_type", "int"), ("start", "1"), ("increment", "1"), ("minimum", "1"), ("maximum", "10"), ("cycle", "false"), ("cache", "default")));
        S.ObjectDdl(sequence).ShouldBe("CREATE SEQUENCE dbo.n AS int START WITH 1 INCREMENT BY 1 MINVALUE 1 MAXVALUE 10 NO CYCLE;\n");
        sequence.Properties.Remove("cache");
        S.ObjectDdl(sequence)!.ShouldEndWith("NO CYCLE;\n");
        S.ObjectDdl(Node(ObjectKind.Other, "pf", "partition-function", ("data_type", "datetime2"), ("range", "LEFT"), ("boundaries", "2024-01-01 00:00:00.0000000")))
            .ShouldBe("CREATE PARTITION FUNCTION [pf] (datetime2) AS RANGE LEFT FOR VALUES (N'2024-01-01 00:00:00.0000000');\n");
        S.ObjectDdl(Node(ObjectKind.Other, "pf", "partition-function", ("data_type", "int"), ("range", "RIGHT")))
            .ShouldBe("CREATE PARTITION FUNCTION [pf] (int) AS RANGE RIGHT FOR VALUES ();\n");
        S.ObjectDdl(Node(ObjectKind.Other, "ps", "partition-scheme", ("function", "pf"))).ShouldBe("CREATE PARTITION SCHEME [ps] AS PARTITION [pf] TO ([PRIMARY]);\n");
        S.ObjectDdl(Node(ObjectKind.Other, "lib", "assembly")).ShouldBeNull();
        S.ObjectDdl(Node(ObjectKind.Tablespace, "docs", "filestream data filegroup")).ShouldBe("ALTER DATABASE CURRENT ADD FILEGROUP [docs] CONTAINS FILESTREAM;\n");
        S.ObjectDdl(Node(ObjectKind.Tablespace, "data", "rows filegroup")).ShouldBe("ALTER DATABASE CURRENT ADD FILEGROUP [data];\n");
        S.ObjectDdl(Node(ObjectKind.Column, "c")).ShouldBeNull();
    }

    [Fact]
    public void Full_text_catalogs_certificates_and_keys()
    {
        S.ObjectDdl(Node(ObjectKind.Other, "docs", "fulltext-catalog")).ShouldBe("CREATE FULLTEXT CATALOG [docs];\n");
        S.ObjectDdl(Node(ObjectKind.Other, "docs", "fulltext-catalog", ("default", "true"), ("accent_sensitive", "true")))
            .ShouldBe("CREATE FULLTEXT CATALOG [docs] WITH ACCENT_SENSITIVITY = ON AS DEFAULT;\n");
        S.ObjectDdl(Node(ObjectKind.Other, "signer", "certificate")).ShouldBe("CREATE CERTIFICATE [signer] WITH SUBJECT = N'signer';\n");
        S.ObjectDdl(Node(ObjectKind.Other, "signer", "certificate", ("subject", "Sign it"), ("expiry", "2040-01-01T00:00:00")))
            .ShouldBe("CREATE CERTIFICATE [signer] WITH SUBJECT = N'Sign it', EXPIRY_DATE = '2040-01-01';\n");
        S.ObjectDdl(Node(ObjectKind.Other, "k", "symmetric-key", ("algorithm", "AES_128")))
            .ShouldBe("CREATE SYMMETRIC KEY [k] WITH ALGORITHM = AES_128 ENCRYPTION BY PASSWORD = N'<password>';\n");
        S.ObjectDdl(Node(ObjectKind.Other, "k", "symmetric-key", ("algorithm", "AES_256"), ("encrypted_by", "CERTIFICATE [signer]")))
            .ShouldBe("CREATE SYMMETRIC KEY [k] WITH ALGORITHM = AES_256 ENCRYPTION BY CERTIFICATE [signer];\n");
        S.ObjectDdl(Node(ObjectKind.Other, "a", "asymmetric-key", ("algorithm", "RSA_2048"))).ShouldBe("CREATE ASYMMETRIC KEY [a] WITH ALGORITHM = RSA_2048;\n");
    }

    [Theory]
    [InlineData("int", "5", "5")]
    [InlineData("bigint", "5", "5")]
    [InlineData("smallint", "5", "5")]
    [InlineData("tinyint", "5", "5")]
    [InlineData("numeric", "1.5", "1.5")]
    [InlineData("float", "1.5", "1.5")]
    [InlineData("real", "1.5", "1.5")]
    [InlineData("smallmoney", "2.00", "2.00")]
    [InlineData("decimal", "1.5", "1.5")]
    [InlineData("money", "2.00", "2.00")]
    [InlineData("bit", "1", "1")]
    [InlineData("nvarchar", "M", "N'M'")]
    [InlineData("date", "2024-01-01", "N'2024-01-01'")]
    public void Partition_boundaries_are_typed_literals(string type, string value, string literal) => S.BoundaryLiteral(type, value).ShouldBe(literal);

    [Fact]
    public void Constraints_need_their_table_and_source()
    {
        S.ConstraintDdl(new DbObject(ObjectKind.CheckConstraint, "ck") { Source = "CHECK (a > 0)" }).ShouldBeNull();
        var table = new DbObject(ObjectKind.Table, "t");
        S.ConstraintDdl(table.Add(new DbObject(ObjectKind.CheckConstraint, "ck"))).ShouldBeNull();
        S.ConstraintDdl(table.Add(new DbObject(ObjectKind.CheckConstraint, "ck2") { Source = "CHECK (a > 0)" })).ShouldBe("ALTER TABLE t ADD CONSTRAINT ck2 CHECK (a > 0);\n");
    }

    [Fact]
    public void Tables_with_filestream_updatable_ledger_and_partitioning_without_a_column()
    {
        var table = Node(ObjectKind.Table, "docs", "ledger", ("ledger_type", "UPDATABLE_LEDGER_TABLE"), ("partition_scheme", "ps"));
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("uniqueidentifier", false, 1) }).Properties["rowguidcol"] = "true";
        table.Add(new DbObject(ObjectKind.Column, "body") { Column = new ColumnDetails("varbinary(max)", true, 2) }).Properties["filestream"] = "true";
        var ddl = S.TableDdl(table, "dbo", new Dictionary<string, long?>());
        ddl.ShouldBe("CREATE TABLE dbo.docs (\n    id uniqueidentifier ROWGUIDCOL NOT NULL,\n    body varbinary(max) FILESTREAM NULL\n) WITH (LEDGER = ON);\n", "without its partition column (not loaded) the scheme cannot be written");
    }

    [Fact]
    public void Memory_optimized_tables_declare_their_indexes_inline()
    {
        var table = Node(ObjectKind.Table, "hot", "memory-optimized", ("memory_optimized", "true"), ("temporal_type", "SYSTEM_VERSIONED_TEMPORAL_TABLE"));
        table.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        table.Add(new DbObject(ObjectKind.Index, "ix_hash") { Index = new IndexDetails(["id"], false) { Method = "nonclustered hash" } });
        table.Add(new DbObject(ObjectKind.Index, "ix_range") { Index = new IndexDetails(["id"], false) { Method = "nonclustered" } });
        table.Add(new DbObject(ObjectKind.Index, "uq") { Index = new IndexDetails(["id"], true) { Method = "nonclustered" } });
        table.Add(new DbObject(ObjectKind.UniqueKey, "uq") { Source = "UNIQUE NONCLUSTERED (id)" });
        var ddl = S.TableDdl(table, null, new Dictionary<string, long?> { ["ix_hash"] = null });
        ddl.ShouldBe("CREATE TABLE hot (\n    id int NOT NULL,\n    CONSTRAINT uq UNIQUE NONCLUSTERED (id),\n    INDEX ix_hash HASH (id),\n    INDEX ix_range NONCLUSTERED (id)\n) " +
            "WITH (MEMORY_OPTIMIZED = ON, DURABILITY = SCHEMA_AND_DATA, SYSTEM_VERSIONING = ON);\n");
    }

    [Fact]
    public void Users_and_application_roles()
    {
        DbObject Principal(string subtype, params (string, string)[] properties) => Node(ObjectKind.Role, "p", subtype, properties);
        S.UserDdl(Principal("application-role", ("default_schema", "app"))).ShouldBe("CREATE APPLICATION ROLE [p] WITH PASSWORD = N'<password>', DEFAULT_SCHEMA = [app];\n");
        S.UserDdl(Principal("application-role")).ShouldBe("CREATE APPLICATION ROLE [p] WITH PASSWORD = N'<password>';\n");
        S.UserDdl(Principal("external-user")).ShouldBe("CREATE USER [p] FROM EXTERNAL PROVIDER;\n");
        S.UserDdl(Principal("external-group", ("default_schema", "dbo"))).ShouldBe("CREATE USER [p] FROM EXTERNAL PROVIDER WITH DEFAULT_SCHEMA = [dbo];\n");
        S.UserDdl(Principal("windows-user", ("login", @"CORP\ana"))).ShouldBe(@"CREATE USER [p] FOR LOGIN [CORP\ana];" + "\n");
        S.UserDdl(Principal("user")).ShouldBe("CREATE USER [p] WITHOUT LOGIN;\n");
        S.Long(null).ShouldBeNull();
        S.Long(5).ShouldBe(5L);
    }
}
