using Dude.Sdk.Metadata;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>DDL built from the metadata tree for every kind of table, constraint, view, schema, type and role.</summary>
public class DdlTests
{
    private static DbObject Schema() => new DbObject(ObjectKind.Database, "db").Add(new DbObject(ObjectKind.Schema, "s"));

    [Fact]
    public void Tables_of_every_kind_with_their_options_and_constraints()
    {
        var schema = Schema();
        var temporary = schema.Add(new DbObject(ObjectKind.Table, "t") { Subtype = "temporary" });
        temporary.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        temporary.Properties["tablespace"] = "fast space";
        PostgresDdl.TableBody(temporary).ShouldBe("CREATE TEMPORARY TABLE s.t (\n    id int NOT NULL\n)\nTABLESPACE \"fast space\";\n");
        var unlogged = schema.Add(new DbObject(ObjectKind.Table, "u") { Subtype = "unlogged", Owner = "me" });
        PostgresDdl.TableBody(unlogged, owner: false).ShouldStartWith("CREATE UNLOGGED TABLE s.u");
        var foreign = schema.Add(new DbObject(ObjectKind.ForeignTable, "f") { Comment = "remote" });
        PostgresDdl.TableBody(foreign).ShouldStartWith("CREATE FOREIGN TABLE s.f");
        PostgresDdl.TableExtras(foreign).ShouldBe("\nCOMMENT ON FOREIGN TABLE s.f IS 'remote';\n");

        var keyed = schema.Add(new DbObject(ObjectKind.Table, "k"));
        keyed.Add(new DbObject(ObjectKind.UniqueKey, "uq") { Key = new KeyDetails(["a", "b"]) });
        keyed.Add(new DbObject(ObjectKind.ForeignKey, "fk1") { Key = new KeyDetails(["a"]) { ReferencedSchema = "s", ReferencedTable = "t", ReferencedColumns = ["id"] } });
        keyed.Add(new DbObject(ObjectKind.ForeignKey, "fk2") { Key = new KeyDetails(["b"]) { ReferencedTable = "t", ReferencedColumns = ["id"], OnDelete = "CASCADE", OnUpdate = "SET NULL" } });
        keyed.Add(new DbObject(ObjectKind.CheckConstraint, "ck") { Key = new KeyDetails([]) { Expression = "CHECK (a > 0)" } });
        keyed.Add(new DbObject(ObjectKind.ExclusionConstraint, "ex") { Key = new KeyDetails([]) });
        PostgresDdl.TableBody(keyed).ShouldBe(
            "CREATE TABLE s.k (\n" +
            "    CONSTRAINT uq UNIQUE (a, b),\n" +
            "    CONSTRAINT fk1 FOREIGN KEY (a) REFERENCES s.t (id),\n" +
            "    CONSTRAINT fk2 FOREIGN KEY (b) REFERENCES t (id) ON DELETE CASCADE ON UPDATE SET NULL,\n" +
            "    CONSTRAINT ck CHECK (a > 0),\n" +
            "    CONSTRAINT ex \n" +
            ");\n");
    }

    [Fact]
    public void Views_schemas_types_and_roles()
    {
        var schema = Schema();
        var view = schema.Add(new DbObject(ObjectKind.MaterializedView, "mv") { Source = "SELECT 1;" });
        view.Add(new DbObject(ObjectKind.Index, "mv_i") { Source = "CREATE INDEX mv_i ON s.mv (x)" });
        PostgresDdl.View(view).ShouldBe("CREATE MATERIALIZED VIEW s.mv AS\nSELECT 1;\n\nCREATE INDEX mv_i ON s.mv (x);\n");
        PostgresDdl.View(schema.Add(new DbObject(ObjectKind.View, "empty"))).ShouldBe("CREATE OR REPLACE VIEW s.empty AS\n;\n");

        PostgresDdl.Schema(new DbObject(ObjectKind.Schema, "plain")).ShouldBe("CREATE SCHEMA plain;\n");
        PostgresDdl.Schema(new DbObject(ObjectKind.Schema, "app") { Owner = "me", Comment = "it's" })
            .ShouldBe("CREATE SCHEMA app AUTHORIZATION me;\nCOMMENT ON SCHEMA app IS 'it''s';\n");

        var domain = schema.Add(new DbObject(ObjectKind.Domain, "d"));
        domain.Properties["base_type"] = "int";
        domain.Properties["checks"] = "CHECK (VALUE > 0)";
        PostgresDdl.Type(domain).ShouldBe("CREATE DOMAIN s.d AS int CHECK (VALUE > 0);\n");
        domain.Properties["checks"] = string.Empty;
        PostgresDdl.Type(domain).ShouldBe("CREATE DOMAIN s.d AS int;\n");
        PostgresDdl.Type(schema.Add(new DbObject(ObjectKind.Type, "e") { Subtype = "enum" })).ShouldBe("CREATE TYPE s.e AS ENUM ();\n");
        PostgresDdl.Type(schema.Add(new DbObject(ObjectKind.Type, "b"))).ShouldBe("-- base type s.b: use the type's own definition script\n");

        var role = new DbObject(ObjectKind.Role, "app");
        role.Properties["login"] = "true";
        role.Properties["connection_limit"] = "5";
        role.Properties["valid_until"] = "2030-01-01";
        role.Properties["member_of"] = "readers, writers";
        PostgresDdl.Role(role).ShouldStartWith(
            "CREATE ROLE app WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION CONNECTION LIMIT 5 VALID UNTIL '2030-01-01';\n" +
            "GRANT readers TO app;\nGRANT writers TO app;\n");
        role.Properties["connection_limit"] = "-1";
        PostgresDdl.Role(role).ShouldNotContain("CONNECTION LIMIT");
        PostgresDdl.Role(new DbObject(ObjectKind.Role, "bare")).ShouldBe("CREATE ROLE bare WITH NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION;\n");
        var plain = schema.Add(new DbObject(ObjectKind.Domain, "p"));
        plain.Properties["base_type"] = "text";
        plain.Properties["not_null"] = "true";
        PostgresDdl.Type(plain).ShouldBe("CREATE DOMAIN s.p AS text NOT NULL;\n");
    }

    [Fact]
    public void Catalog_codes_and_values_become_text()
    {
        new[] { "c", "n", "d", "r", "a" }.Select(PostgresSession.ReferentialAction).ShouldBe(["CASCADE", "SET NULL", "SET DEFAULT", "RESTRICT", null]);
        PostgresSession.Text(null).ShouldBe(string.Empty);
        PostgresSession.Text(true).ShouldBe("true");
        PostgresSession.Text(false).ShouldBe("false");
        PostgresSession.Text(1.5m).ShouldBe("1.5");
        PostgresSession.Text("x").ShouldBe("x");
    }
}
