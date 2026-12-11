using Dude.Sdk.Metadata;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Servers;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>
/// The catalog queries for servers without the newer catalog columns (SQL Server 2008 R2 and Azure warehouses), run
/// against the test server with a profile that claims none of them: they must still work and leave those facts out.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OldServerTests(SqlServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<SqlServerSession> OpenOldAsync(string database = "shop")
    {
        var session = await server.OpenAsync(server.Settings with { Database = database });
        session.Server = new ServerProfile { Product = "SQL Server", Version = new Version(10, 50, 6000), Features = new HashSet<string>() };
        return session;
    }

    [Fact]
    public async Task Introspection_leaves_out_what_an_old_catalog_lacks()
    {
        await InspectorTests.EnsureSchemaAsync(server);
        await using var session = await OpenOldAsync(InspectorTests.Database);
        var root = await session.InspectAsync(new InspectionScope { Schemas = ["inv"] }, Ct);
        var inv = root.ChildrenOf(ObjectKind.Schema).Single();
        inv.Find(ObjectKind.Table, "prices")!.Subtype.ShouldBeNull("without temporal columns the table is plain");
        inv.Find(ObjectKind.Table, "people")!.Subtype.ShouldBeNull();
        inv.Find(ObjectKind.Sequence, "numbers")!.Properties.ShouldNotContainKey("start");
        var customers = inv.Find(ObjectKind.Table, "customers")!;
        customers.ChildrenOf(ObjectKind.Column).Single(c => c.Name == "secret").Properties.ShouldNotContainKey("masked");
        customers.ChildrenOf(ObjectKind.Index).Single(i => i.Name == "ix_customers_joined").Index!.Predicate.ShouldBeNull();
        root.Children.ShouldNotContain(c => c.Subtype == "assembly" || c.Subtype == "partition-function");
        root.Children.ShouldContain(c => c.Kind == ObjectKind.Tablespace);
        var databases = await session.ListDatabasesAsync(Ct);
        databases.Single(d => d.Name == "master").Properties.ShouldNotContainKey("containment");
    }

    [Fact]
    public async Task Monitoring_reads_what_an_old_server_has()
    {
        await using var session = await OpenOldAsync();
        var sessions = await session.ListSessionsAsync(Ct);
        sessions.Single(s => s.IsCurrent).Database.ShouldBe("shop", "the running request names the database");
        var settings = await session.ListVariablesAsync(VariableKind.Settings, Ct);
        settings.ShouldNotContain(v => v.Scope == "database");
        settings.ShouldContain(v => v.Scope == "session");
    }

    [Fact]
    public async Task Values_the_client_cannot_read_fall_back_to_bytes_text_or_a_placeholder()
    {
        await using var connection = new SqlConnection(server.AdminConnectionString("shop"));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand("SELECT 5, CAST(0x0102 AS varbinary(2)), CAST(12345678901234567890123456789.5 AS decimal(38, 1))", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        await reader.ReadAsync(Ct);
        var failure = new InvalidCastException("cannot");
        SqlServerValues.Fallback(reader, 0, "int", failure).ShouldBeOfType<UnreadableValue>().Reason.ShouldBe("cannot");
        SqlServerValues.Fallback(reader, 1, "geography", failure).ShouldBe(new byte[] { 1, 2 });
        SqlServerValues.Fallback(reader, 1, "hierarchyid", failure).ShouldBe(new byte[] { 1, 2 });
        SqlServerValues.Fallback(reader, 2, "numeric", failure).ShouldBe("12345678901234567890123456789.5");
    }
}
