using System.Text.RegularExpressions;
using Dude.Sdk.Metadata;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Object definitions: the DDL of every object of the test schema rebuilds it in an empty database.</summary>
[Collection(SqlServerCollection.Name)]
public sealed partial class DefinitionTests(SqlServerFixture server)
{
    private const string Copy = "inventory_copy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The order objects are created in: what others depend on first.</summary>
    private static readonly string[] Order =
    [
        "customers", "orders", "facts", "heap", "parts", "prices_history", "prices", "people", "knows", "sessions", "audit",
        "rich", "twice", "now_ish", "orders_of", "numbers_to", "add_order", "buyers",
    ];

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline)]
    private static partial Regex Go();

    private async Task RunAsync(string ddl, string database)
    {
        foreach (var batch in Go().Split(ddl).Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await server.AdminAsync(batch, database);
        }
    }

    private async Task<DbObject> InspectAsync(string database)
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        return await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
    }

    private async Task<Dictionary<string, string?>> DefinitionsAsync(string database)
    {
        var root = await InspectAsync(database);
        await using var session = await server.OpenAsync(server.Settings with { Database = database });
        var definitions = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var node in root.Children.Where(c => !c.IsSystem && c.Kind != ObjectKind.Schema).Concat(root.ChildrenOf(ObjectKind.Schema).SelectMany(s => s.Children.Prepend(s))))
        {
            definitions[$"{node.Kind} {node.Name}"] = await session.GetDefinitionAsync(node, Ct);
        }

        return definitions;
    }

    [Fact]
    public async Task The_definitions_of_a_schema_rebuild_it_in_an_empty_database()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        var original = await DefinitionsAsync(InspectorTests.Database);
        await server.AdminAsync($"IF DB_ID('{Copy}') IS NOT NULL BEGIN ALTER DATABASE {Copy} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Copy}; END; CREATE DATABASE {Copy}");

        // Filegroups come from their DDL; their files are the server's business.
        original["Tablespace PRIMARY"].ShouldBeNull();
        await RunAsync(original["Tablespace inv_fg"]!, Copy);
        await RunAsync(original["Tablespace inv_mem"]!, Copy);
        await server.AdminAsync($"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_fg', FILENAME = '/var/opt/mssql/data/{Copy}_fg.ndf') TO FILEGROUP inv_fg; " +
            $"ALTER DATABASE {Copy} ADD FILE (NAME = 'copy_mem', FILENAME = '/var/opt/mssql/data/{Copy}_mem') TO FILEGROUP inv_mem");
        foreach (var key in new[] { "Schema inv", "Type code", "Type lines", "Sequence numbers", "Sequence plain", "Other inv_pf", "Other inv_pfd", "Other inv_ps" })
        {
            await RunAsync(original[key]!, Copy);
        }

        foreach (var name in Order)
        {
            if (original.Keys.SingleOrDefault(k => k.EndsWith(" " + name, StringComparison.Ordinal)) is { } key)
            {
                await RunAsync(original[key]!, Copy);
            }
        }

        foreach (var key in new[] { "Role inv_user", "Role inv_readers", "Role inv_login_user", "EventTrigger inv_ddl" })
        {
            await RunAsync(original[key]!, Copy);
        }

        // Keys and certificates under a master key of the copy's own.
        await server.AdminAsync("CREATE MASTER KEY ENCRYPTION BY PASSWORD = 'Dude-key-2026!'", Copy);
        foreach (var key in new[] { "Other inv_ftc", "Other inv_cert", "Other inv_sym", "Other inv_asym" })
        {
            await RunAsync(original[key]!, Copy);
        }

        var copy = await DefinitionsAsync(Copy);
        copy.Keys.Order().ShouldBe(original.Keys.Order());
        foreach (var (key, definition) in original)
        {
            copy[key].ShouldBe(definition, key);
        }

        original["Table customers"]!.ShouldContain("secret varchar(20) MASKED WITH (FUNCTION = 'default()') NULL");
        original["Table orders"]!.ShouldContain("ALTER TABLE inv.orders NOCHECK CONSTRAINT fk_orders_customer;");
        original["Table customers"]!.ShouldContain("DISABLE TRIGGER inv.rich_insert ON inv.customers;");
        original["Table people"]!.ShouldNotContain("GRAPH_UNIQUE_INDEX");
        original["Table prices"]!.ShouldContain("valid_from datetime2(7) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL");
        if (original.TryGetValue("Table audit", out var audit))
        {
            audit!.ShouldContain("GENERATED ALWAYS AS TRANSACTION_ID START HIDDEN");
        }

        await server.AdminAsync($"ALTER DATABASE {Copy} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Copy}");
    }

    [Fact]
    public async Task Definitions_of_single_objects()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        var root = await InspectAsync(InspectorTests.Database);
        var inv = root.ChildrenOf(ObjectKind.Schema).Single();
        await using var session = await server.OpenAsync(server.Settings with { Database = InspectorTests.Database });
        var customers = inv.Find(ObjectKind.Table, "customers")!;
        (await session.GetDefinitionAsync(customers.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "ix_customers_joined"), Ct))
            .ShouldBe("CREATE NONCLUSTERED INDEX ix_customers_joined ON inv.customers (joined DESC, name) INCLUDE (email) WHERE ([joined] IS NOT NULL)\n");
        (await session.GetDefinitionAsync(customers.ChildrenOf(ObjectKind.PrimaryKey).Single(), Ct))
            .ShouldBe("ALTER TABLE inv.customers ADD CONSTRAINT pk_customers PRIMARY KEY CLUSTERED (id);\n");
        (await session.GetDefinitionAsync(customers.ChildrenOf(ObjectKind.CheckConstraint).Single(), Ct))
            .ShouldBe("ALTER TABLE inv.customers ADD CONSTRAINT ck_customers_balance CHECK ([balance]>=(0));\n");
        (await session.GetDefinitionAsync(customers.ChildrenOf(ObjectKind.Trigger).Single(), Ct))
            .ShouldBe("CREATE TRIGGER inv.rich_insert ON inv.customers INSTEAD OF DELETE AS SET NOCOUNT ON\n");
        (await session.GetDefinitionAsync(root, Ct))!.ShouldStartWith($"CREATE DATABASE [{InspectorTests.Database}] COLLATE ");

        // A table not loaded yet is read first; one that is gone has no definition.
        var bare = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.Table, "heap"));
        (await session.GetDefinitionAsync(bare, Ct))!.ShouldContain("ON [inv_fg]");
        var gone = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.Table, "gone"));
        (await session.GetDefinitionAsync(gone, Ct)).ShouldBeNull();
        var missingView = new DbObject(ObjectKind.Schema, "inv").Add(new DbObject(ObjectKind.View, "gone"));
        (await session.GetDefinitionAsync(missingView, Ct)).ShouldBeNull();
        (await session.GetDefinitionAsync(new DbObject(ObjectKind.Type, "geography") { Subtype = "clr" }, Ct))
            .ShouldBe("CREATE TYPE geography EXTERNAL NAME [Microsoft.SqlServer.Types].[Microsoft.SqlServer.Types.SqlGeography];\n");
        (await session.GetDefinitionAsync(new DbObject(ObjectKind.Type, "nope") { Subtype = "clr" }, Ct)).ShouldBeNull();
        (await session.GetDefinitionAsync(new DbObject(ObjectKind.Column, "id"), Ct)).ShouldBeNull();

        // A database without a known collation, and a table known without its schema.
        (await session.GetDefinitionAsync(new DbObject(ObjectKind.Database, "plain"), Ct)).ShouldBe("CREATE DATABASE [plain];\n");
        var loose = new DbObject(ObjectKind.Table, "loose");
        loose.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        (await session.GetDefinitionAsync(loose, Ct))!.ShouldContain("CREATE TABLE ");
    }
}
