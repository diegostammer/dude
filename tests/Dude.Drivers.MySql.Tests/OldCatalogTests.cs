using Dude.Sdk.Metadata;
using Dude.Sdk.Plans;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>
/// The fallbacks for servers without the newer catalog: the profile is stripped of every probed feature, so a live
/// modern server answers the queries written for MySQL 5.5 and MariaDB 5.5 (the version matrix runs the real ones).
/// </summary>
public abstract class OldCatalogTests(ServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<MySqlSession> StrippedAsync()
    {
        var session = await server.OpenAsync();
        session.Server = session.Server with { Features = new HashSet<string>(), Settings = new Dictionary<string, string>() };
        return session;
    }

    [Fact]
    public async Task Introspects_with_the_oldest_catalog_columns()
    {
        await using var session = await StrippedAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS old_t");
        await OkAsync(session, "CREATE TABLE old_t (id int PRIMARY KEY, v int, KEY v_ix (v) COMMENT 'c')");
        await OkAsync(session, "CREATE TRIGGER old_tr BEFORE INSERT ON old_t FOR EACH ROW SET NEW.v = 1");
        await RunAsync(session, "DROP PROCEDURE old_p");
        await OkAsync(session, "CREATE PROCEDURE old_p(IN a int) SELECT a");
        var catalog = await session.InspectAsync(InspectionScope.Of("shop"), Ct);
        catalog.Properties["character_set"].ShouldBeEmpty();
        var table = catalog.Find(ObjectKind.Schema, "shop")!.Find(ObjectKind.Table, "old_t")!;
        table.Find(ObjectKind.Column, "v")!.Column!.GeneratedExpression.ShouldBeNull();
        var index = table.Find(ObjectKind.Index, "v_ix")!;
        index.Comment.ShouldBeNull("INDEX_COMMENT is not read");
        index.Properties.ShouldNotContainKey("visible");
        table.Find(ObjectKind.Trigger, "old_tr")!.Properties.ShouldNotContainKey("order");
        table.ChildrenOf(ObjectKind.CheckConstraint).ShouldBeEmpty();
        catalog.Find(ObjectKind.Schema, "shop")!.Find(ObjectKind.Procedure, "old_p")!.Routine!.Arguments.ShouldBeEmpty("no PARAMETERS table");
        catalog.ChildrenOf(ObjectKind.Role).ShouldContain(r => r.Properties["member_of"] == string.Empty);
        (await session.ListDatabasesAsync(Ct)).Single().Properties["collation"].ShouldBeEmpty();
        var root = catalog.ChildrenOf(ObjectKind.Role).First(r => r.Properties["user"] == "root");
        (await session.GetDefinitionAsync(root, Ct))!.ShouldStartWith("GRANT ", Case.Sensitive, "no SHOW CREATE USER before MySQL 5.7.6");
        await OkAsync(session, "DROP TABLE old_t");
        await OkAsync(session, "DROP PROCEDURE old_p");
    }

    [Fact]
    public async Task Check_constraints_load_without_their_level_on_mariadb_before_10_5()
    {
        await using var session = await server.OpenAsync();
        if (!session.Server.Supports("check-constraint-levels"))
        {
            return; // the real thing: the matrix runs this server's own catalog
        }

        session.Server = session.Server with { Features = session.Server.Features.Where(f => f != "check-constraint-levels").ToHashSet() };
        await OkAsync(session, "DROP TABLE IF EXISTS old_ck");
        await OkAsync(session, "CREATE TABLE old_ck (v int CHECK (v > 0), w int, CONSTRAINT w_ck CHECK (w < 9))");
        var catalog = await session.InspectAsync(InspectionScope.Of("shop"), Ct);
        catalog.Find(ObjectKind.Schema, "shop")!.Find(ObjectKind.Table, "old_ck")!.ChildrenOf(ObjectKind.CheckConstraint)
            .Select(c => c.Name).ShouldContain("w_ck", "every check reads as a table check");
        await OkAsync(session, "DROP TABLE old_ck");
    }

    [Fact]
    public async Task Monitors_and_explains_with_the_oldest_catalog()
    {
        await using var session = await StrippedAsync();
        var sessions = await session.ListSessionsAsync(Ct);
        sessions.Single(s => s.IsCurrent).Application.ShouldBeNull("no performance_schema");
        sessions.ShouldAllBe(s => s.BlockedBy.Count == 0);
        (await session.ListLocksAsync(Ct)).ShouldBeEmpty("no lock tables to read");
        var plan = await session.ExplainAsync("SELECT 1", new ExplainOptions(), Ct);
        plan.RawFormat.ShouldBe("text", "the traditional table without the JSON format");

        // The isolation level is read from tx_isolation, which MySQL 8.0 removed (MariaDB keeps it as an alias).
        MySqlSession.IsolationVariable(session.Server).ShouldBe("tx_isolation");
        if (session.Server.Product == "MariaDB")
        {
            await session.SetIsolationLevelAsync(Dude.Sdk.Sessions.IsolationLevel.Default, Ct);
            (await RowsAsync(session, "SELECT @@SESSION.tx_isolation"))[0][0].ShouldBe("REPEATABLE-READ");
        }
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlOldCatalogTests(MySqlFixture server) : OldCatalogTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbOldCatalogTests(MariaDbFixture server) : OldCatalogTests(server);
