using Dude.Sdk.Design;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>SQL Server's object designer: the forms of each kind and the T-SQL they make; actions and templates.</summary>
public sealed class DesignerUnitTests
{
    private static SqlServerDesigner Designer => SqlServerDesigner.Instance;

    private static string Build(DesignForm form, params (string Id, string Value)[] changes)
    {
        var values = form.Values();
        foreach (var (id, value) in changes)
        {
            values[id] = value;
        }

        return Designer.BuildSql(form, values);
    }

    private static (DbObject Database, DbObject Schema, DbObject Table) Tree()
    {
        var database = new DbObject(ObjectKind.Database, "shop");
        var schema = database.Add(new DbObject(ObjectKind.Schema, "sales") { Owner = "dbo" });
        var table = schema.Add(new DbObject(ObjectKind.Table, "orders"));
        table.Add(new DbObject(ObjectKind.Column, "order id"));
        return (database, schema, table);
    }

    [Fact]
    public void What_can_be_created_where()
    {
        var (database, schema, table) = Tree();
        Designer.CreatableIn(null).ShouldBe(["database", "schema"]);
        Designer.CreatableIn(database).ShouldBe(["database", "schema"]);
        Designer.CreatableIn(schema).ShouldBe(["table", "view", "procedure", "function", "sequence", "synonym"]);
        Designer.CreatableIn(table).ShouldBe(["trigger", "index"]);
        Designer.CreatableIn(table.Children[0]).ShouldBeEmpty();
        Should.Throw<ArgumentException>(() => Designer.NewForm("event", schema)).Message.ShouldStartWith("SQL Server cannot design a event.");
    }

    [Fact]
    public void Tables_have_a_name_form_the_app_replaces_with_its_table_designer()
    {
        var (_, schema, table) = Tree();
        Build(Designer.NewForm("table", schema), ("name", "lines")).ShouldBe("CREATE TABLE sales.lines (id int NOT NULL PRIMARY KEY);");
        var edit = Designer.EditForm(table)!;
        (edit.Kind, edit.Target, edit.Context).ShouldBe(("table", table, schema));
        Build(edit).ShouldBeEmpty();
        Build(edit, ("name", "order's")).ShouldBe("EXEC sp_rename N'sales.orders', N'order''s';");
    }

    [Fact]
    public void Databases_and_schemas()
    {
        var (database, schema, _) = Tree();
        var newDatabase = Designer.NewForm("database", null);
        Build(newDatabase).ShouldBeEmpty();
        Build(newDatabase, ("name", "crm")).ShouldBe("CREATE DATABASE [crm];");
        Build(newDatabase, ("name", "crm"), ("collation", "Latin1_General_100_CI_AS")).ShouldBe("CREATE DATABASE [crm] COLLATE Latin1_General_100_CI_AS;");

        var editDatabase = Designer.EditForm(database)!;
        editDatabase.Values()["collation"].ShouldBeEmpty();
        Build(editDatabase).ShouldBeEmpty();
        Build(editDatabase, ("name", "shop2"), ("collation", "Latin1_General_BIN2"))
            .ShouldBe("ALTER DATABASE [shop] COLLATE Latin1_General_BIN2;\nALTER DATABASE [shop] MODIFY NAME = [shop2];\n");
        database.Properties["collation"] = "Latin1_General_BIN2";
        Build(Designer.EditForm(database)!).ShouldBeEmpty();

        var newSchema = Designer.NewForm("schema", database);
        Build(newSchema, ("name", "crm")).ShouldBe("CREATE SCHEMA [crm];\n");
        Build(newSchema, ("name", "crm"), ("owner", "app")).ShouldBe("CREATE SCHEMA [crm] AUTHORIZATION [app];\n");
        var editSchema = Designer.EditForm(schema)!;
        editSchema.Values()["owner"].ShouldBe("dbo");
        Build(editSchema).ShouldBeEmpty();
        Build(editSchema, ("owner", string.Empty)).ShouldBeEmpty();
        Build(editSchema, ("owner", "app")).ShouldBe("ALTER AUTHORIZATION ON SCHEMA::[sales] TO [app];\n");

        // A new name: a new schema, its objects moved there, the old one dropped.
        schema.Add(new DbObject(ObjectKind.View, "big"));
        schema.Add(new DbObject(ObjectKind.Procedure, "p"));
        schema.Add(new DbObject(ObjectKind.Function, "f"));
        schema.Add(new DbObject(ObjectKind.Sequence, "s"));
        schema.Add(new DbObject(ObjectKind.Synonym, "syn"));
        schema.Add(new DbObject(ObjectKind.Type, "t"));
        foreach (var kind in new[] { ObjectKind.Database, ObjectKind.MaterializedView, ObjectKind.Aggregate, ObjectKind.Operator, ObjectKind.Job })
        {
            schema.Add(new DbObject(kind, "not_moved")); // what ALTER SCHEMA cannot transfer
        }

        Build(editSchema, ("name", "sales2")).ShouldBe("""
            CREATE SCHEMA [sales2] AUTHORIZATION [dbo];
            GO
            ALTER SCHEMA [sales2] TRANSFER sales.orders;
            ALTER SCHEMA [sales2] TRANSFER sales.big;
            ALTER SCHEMA [sales2] TRANSFER sales.p;
            ALTER SCHEMA [sales2] TRANSFER sales.f;
            ALTER SCHEMA [sales2] TRANSFER sales.s;
            ALTER SCHEMA [sales2] TRANSFER sales.syn;
            DROP SCHEMA [sales];

            """.ReplaceLineEndings("\n"));
        Designer.EditForm(new DbObject(ObjectKind.Schema, "x"))!.Values()["owner"].ShouldBeEmpty();
    }

    [Fact]
    public void Views_routines_and_triggers()
    {
        var (_, schema, table) = Tree();
        var view = Designer.NewForm("view", schema);
        Build(view, ("name", "big")).ShouldBe("CREATE VIEW sales.big AS\nSELECT 1 AS id;");
        Build(view, ("name", "big"), ("schemaBinding", "true"), ("checkOption", "true"), ("query", "SELECT id FROM sales.orders;"))
            .ShouldBe("CREATE VIEW sales.big WITH SCHEMABINDING AS\nSELECT id FROM sales.orders\nWITH CHECK OPTION;");

        var procedure = Designer.NewForm("procedure", schema);
        Build(procedure, ("name", "p")).ShouldBe("CREATE PROCEDURE sales.p\nAS\nBEGIN\n    SET NOCOUNT ON;\nEND");
        Build(procedure, ("name", "p"), ("arguments", "@n int"), ("security", "OWNER"), ("body", "SELECT @n;"))
            .ShouldBe("CREATE PROCEDURE sales.p @n int\nWITH EXECUTE AS OWNER\nAS\nSELECT @n;");
        Build(procedure, ("name", "p"), ("security", string.Empty)).ShouldStartWith("CREATE PROCEDURE sales.p\nAS\n");

        var function = Designer.NewForm("function", schema);
        Build(function, ("name", "f"), ("arguments", "@n int"), ("security", "SELF"))
            .ShouldBe("CREATE FUNCTION sales.f (@n int)\nRETURNS int\nWITH EXECUTE AS SELF\nAS\nBEGIN\n    RETURN 1;\nEND");
        Build(function, ("name", "f"), ("returns", string.Empty)).ShouldBeEmpty();

        var trigger = Designer.NewForm("trigger", table);
        Build(trigger, ("name", "t"), ("timing", "INSTEAD OF"), ("event", "INSERT, UPDATE"))
            .ShouldBe("CREATE TRIGGER sales.t ON sales.orders\nINSTEAD OF INSERT, UPDATE\nAS\nBEGIN\n    SET NOCOUNT ON;\nEND");

        // Changed as their text, CREATE becoming CREATE OR ALTER.
        foreach (var (kind, word, form) in new[] { (ObjectKind.View, "VIEW", "view"), (ObjectKind.Procedure, "PROC", "procedure"), (ObjectKind.Function, "FUNCTION", "function") })
        {
            var item = schema.Add(new DbObject(kind, "x") { Source = $"\n-- made by hand: create\ncreate {word} sales.x AS SELECT 1\n" });
            var edit = Designer.EditForm(item)!;
            edit.Kind.ShouldBe(form);
            edit.Values()["definition"].ShouldBe($"-- made by hand: create\nCREATE OR ALTER {word} sales.x AS SELECT 1");
            Build(edit, ("definition", " CREATE OR ALTER VIEW v AS SELECT 2 ")).ShouldBe("CREATE OR ALTER VIEW v AS SELECT 2");
            Build(edit, ("definition", string.Empty)).ShouldBeEmpty();
        }

        var existing = table.Add(new DbObject(ObjectKind.Trigger, "t") { Source = "CREATE TRIGGER sales.t ON sales.orders AFTER INSERT AS SET NOCOUNT ON" });
        Designer.EditForm(existing)!.Kind.ShouldBe("trigger");
        Designer.EditForm(new DbObject(ObjectKind.View, "v") { Source = string.Empty }).ShouldBeNull();
        Designer.EditForm(new DbObject(ObjectKind.Procedure, "p")).ShouldBeNull();
        Designer.EditForm(table)!.Kind.ShouldBe("table");
    }

    [Fact]
    public void Indexes_sequences_and_synonyms()
    {
        var (_, schema, table) = Tree();
        var index = Designer.NewForm("index", table);
        index.Values()["indexColumns"].ShouldBe("[order id]");
        Designer.NewForm("index", null).Values()["indexColumns"].ShouldBeEmpty();
        Designer.NewForm("index", new DbObject(ObjectKind.Table, "bare")).Values()["indexColumns"].ShouldBeEmpty("a table without columns");
        Build(index, ("name", "ix")).ShouldBe("CREATE NONCLUSTERED INDEX ix ON sales.orders ([order id]);");
        Build(index, ("name", "ix"), ("include", "total"), ("condition", "total > 0"), ("online", "true"))
            .ShouldBe("CREATE NONCLUSTERED INDEX ix ON sales.orders ([order id]) INCLUDE (total) WHERE total > 0 WITH (ONLINE = ON);");
        Build(index, ("name", "ix"), ("indexKind", "CLUSTERED"), ("include", "total"), ("condition", "total > 0"))
            .ShouldBe("CREATE CLUSTERED INDEX ix ON sales.orders ([order id]);");
        Build(index, ("name", "cs"), ("indexKind", "CLUSTERED COLUMNSTORE"), ("indexColumns", string.Empty)).ShouldBe("CREATE CLUSTERED COLUMNSTORE INDEX cs ON sales.orders;");
        Build(index, ("name", "ix"), ("indexColumns", string.Empty)).ShouldBeEmpty();

        // An index is changed by dropping it and creating it again.
        var existing = table.Add(new DbObject(ObjectKind.Index, "ix")
        {
            Index = new IndexDetails(["qty"], false),
            Source = "CREATE UNIQUE NONCLUSTERED INDEX ix ON sales.orders (qty DESC) INCLUDE (id) WHERE ([qty]>(0))",
        });
        var edit = Designer.EditForm(existing)!;
        edit.Values().Where(v => v.Key is "indexKind" or "indexColumns" or "include" or "condition").Select(v => (v.Key, v.Value)).ShouldBe(
            [("indexKind", "UNIQUE NONCLUSTERED"), ("indexColumns", "qty DESC"), ("include", "id"), ("condition", "([qty]>(0))")]);
        Build(edit).ShouldBe("DROP INDEX ix ON sales.orders;\nCREATE UNIQUE NONCLUSTERED INDEX ix ON sales.orders (qty DESC) INCLUDE (id) WHERE ([qty]>(0));");
        var odd = table.Add(new DbObject(ObjectKind.Index, "odd") { Source = "CREATE CLUSTERED COLUMNSTORE INDEX odd ON [sales].[my orders]" });
        Designer.EditForm(odd)!.Values()["indexColumns"].ShouldBeEmpty();
        var strange = table.Add(new DbObject(ObjectKind.Index, "s") { Source = "CREATE ODD INDEX s ON t (a)" });
        Designer.EditForm(strange)!.Fields.Single(f => f.Id == "indexKind").Choices[0].ShouldBe("ODD");
        Designer.EditForm(table.Add(new DbObject(ObjectKind.Index, "hash"))).ShouldBeNull();
        Designer.EditForm(new DbObject(ObjectKind.Index, "loose") { Source = "CREATE NONCLUSTERED INDEX loose ON t (a)" }).ShouldBeNull();
        Designer.EditForm(table.Add(new DbObject(ObjectKind.Index, "pk") { Source = "PRIMARY KEY CLUSTERED (id)" })).ShouldBeNull();

        var sequence = Designer.NewForm("sequence", schema);
        Build(sequence, ("name", "n")).ShouldBe("CREATE SEQUENCE sales.n START WITH 1 INCREMENT BY 1 NO CYCLE;");
        Build(sequence, ("name", "n"), ("start", string.Empty), ("increment", string.Empty), ("minValue", "0"), ("maxValue", "9"), ("cache", "5"), ("cycle", "true"))
            .ShouldBe("CREATE SEQUENCE sales.n MINVALUE 0 MAXVALUE 9 CACHE 5 CYCLE;");

        var synonym = Designer.NewForm("synonym", schema);
        Build(synonym, ("name", "all_orders")).ShouldBeEmpty();
        Build(synonym, ("name", "all_orders"), ("synonymFor", "sales.orders")).ShouldBe("CREATE SYNONYM sales.all_orders FOR sales.orders;");
        Build(Designer.NewForm("synonym", null), ("name", "s"), ("synonymFor", "x")).ShouldBe("CREATE SYNONYM s FOR x;");
    }

    [Fact]
    public void Actions_on_objects()
    {
        var (database, schema, table) = Tree();
        Designer.Actions(table).Select(a => (a.Id, a.Sql, a.Destructive)).ShouldBe(
        [
            ("rebuild", "ALTER INDEX ALL ON sales.orders REBUILD;", false), ("reorganize", "ALTER INDEX ALL ON sales.orders REORGANIZE;", false),
            ("updateStatistics", "UPDATE STATISTICS sales.orders;", false), ("check", "DBCC CHECKTABLE (N'sales.orders');", false),
            ("truncate", "TRUNCATE TABLE sales.orders;", true), ("drop", "DROP TABLE sales.orders;", true),
        ]);
        var index = table.Add(new DbObject(ObjectKind.Index, "ix") { Index = new IndexDetails(["qty"], false) });
        Designer.Actions(index).Select(a => a.Sql).ShouldBe(
            ["ALTER INDEX ix ON sales.orders REBUILD;", "ALTER INDEX ix ON sales.orders REORGANIZE;", "ALTER INDEX ix ON sales.orders DISABLE;", "DROP INDEX ix ON sales.orders;"]);
        index.Properties["disabled"] = "true";
        Designer.Actions(index)[2].ShouldBe(new DesignAction("enable", "ALTER INDEX ix ON sales.orders REBUILD;"));
        Designer.Actions(table.Add(new DbObject(ObjectKind.Index, "pk") { Index = new IndexDetails(["id"], true) { IsPrimary = true } })).ShouldBeEmpty();
        Designer.Actions(new DbObject(ObjectKind.Index, "loose")).ShouldBeEmpty();

        var trigger = table.Add(new DbObject(ObjectKind.Trigger, "t"));
        Designer.Actions(trigger).Select(a => a.Sql).ShouldBe(["DISABLE TRIGGER sales.t ON sales.orders;", "DROP TRIGGER sales.t;"]);
        trigger.Properties["disabled"] = "true";
        Designer.Actions(trigger)[0].Sql.ShouldBe("ENABLE TRIGGER sales.t ON sales.orders;");
        Designer.Actions(new DbObject(ObjectKind.Trigger, "loose")).Select(a => a.Sql).ShouldBe(["DROP TRIGGER loose;"]);

        Designer.Actions(database).Select(a => a.Sql).ShouldBe(["DBCC CHECKDB (N'shop');", "DROP DATABASE [shop];"]);
        Designer.Actions(schema).Select(a => a.Sql).ShouldBe(["DROP SCHEMA [sales];"]);
        foreach (var (kind, word) in new[] { (ObjectKind.View, "VIEW"), (ObjectKind.Procedure, "PROCEDURE"), (ObjectKind.Function, "FUNCTION"), (ObjectKind.Sequence, "SEQUENCE"), (ObjectKind.Synonym, "SYNONYM"), (ObjectKind.Type, "TYPE") })
        {
            Designer.Actions(schema.Add(new DbObject(kind, "x"))).Single().Sql.ShouldBe($"DROP {word} sales.x;");
        }

        Designer.Actions(table.Children[0]).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Designer.Actions(null!));
        Should.Throw<ArgumentNullException>(() => Designer.EditForm(null!));
        Should.Throw<ArgumentNullException>(() => Designer.BuildSql(null!, new Dictionary<string, string>()));
        Should.Throw<ArgumentNullException>(() => Designer.BuildSql(Designer.NewForm("schema", null), null!));
    }

    [Fact]
    public void Templates_name_the_selection()
    {
        var (database, schema, table) = Tree();
        var view = schema.Add(new DbObject(ObjectKind.View, "big"));
        Designer.Templates(database).Single(t => t.Id == "table").Sql.ShouldStartWith("CREATE TABLE dbo.table_name");
        SqlServerDriver.Instance.Designer.ShouldBeSameAs(Designer);
        Designer.Templates(null).Select(t => t.Id).ShouldBe(["table", "view", "index", "procedure", "function", "trigger", "sequence", "type", "schema", "database", "user"]);
        Designer.Templates(null).Single(t => t.Id == "view").Sql.ShouldContain("FROM dbo.table_name");
        Designer.Templates(schema).Single(t => t.Id == "table").Sql.ShouldStartWith("CREATE TABLE sales.table_name");
        Designer.Templates(table).Single(t => t.Id == "trigger").Sql.ShouldContain("ON sales.orders\nAFTER INSERT, UPDATE");
        Designer.Templates(view).Single(t => t.Id == "index").Sql.ShouldContain("ON sales.big (column_name)");
        Designer.Templates(table.Children[0]).Single(t => t.Id == "index").Sql.ShouldContain("ON sales.table_name");
    }
}
