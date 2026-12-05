using Dude.Drivers.PostgreSql;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Dude.Tools.Editing;

namespace Dude.Integration.Tests;

/// <summary>The data editor's model against a real server: typed text, keyless rows, conflicts, transactions.</summary>
[Collection(NetworkCollection.Name)]
public class DataEditorTests(NetworkFixture net)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<IDbSession> OpenAsync() => PostgresDriver.Instance.OpenAsync(new ConnectionSettings
    {
        DriverId = "postgresql",
        Host = net.Db.Hostname,
        Port = net.Db.GetMappedPublicPort(5432),
        Database = "shop",
        User = "dude",
        Password = NetworkFixture.DbPassword,
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    }, Ct);

    private static async Task<(IReadOnlyList<ColumnInfo> Columns, List<object?[]> Rows)> ReadAsync(IDbSession session, string sql)
    {
        IReadOnlyList<ColumnInfo> columns = [];
        var rows = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync(sql, null, Ct))
        {
            switch (e)
            {
                case ResultSetStarted started:
                    columns = started.Columns;
                    break;
                case RowsChunk chunk:
                    rows.AddRange(chunk.Rows);
                    break;
                case RequestCompleted { Error: { } error }:
                    throw new InvalidOperationException(error.Text);
            }
        }

        return (columns, rows);
    }

    /// <summary>Opens a table in an edit buffer the way the data editor does.</summary>
    private static async Task<EditBuffer> OpenTableAsync(IDbSession session, string name, TableDataRequest? request = null)
    {
        var model = await ((ISchemaInspector)session).InspectAsync(new InspectionScope { Schemas = ["public"] }, Ct);
        var table = model.Descendants().First(o => o.Name == name && o.Kind == ObjectKind.Table);
        var identity = RowIdentity.Choose(table, PostgresDialect.Instance);
        var target = new TableRef("public", name);
        var (columns, rows) = await ReadAsync(session, TableDataSql.Select((request ?? new TableDataRequest(target) { Order = [new SortKey("name")] }) with { IncludeRowId = identity.UsesRowId }, PostgresDialect.Instance));
        var buffer = new EditBuffer(target, EditBuffer.MarkGenerated(columns, table), identity);
        buffer.Load(rows);
        return buffer;
    }

    private static int Column(EditBuffer buffer, string name) => buffer.Columns.ToList().FindIndex(c => c.Name == name);

    [Fact]
    [Feature("DATA-0003", "DATA-0045", "DATA-0060", "DATA-0016", "DATA-0022", "GRID-0032", "GRID-0036")]
    public async Task Edits_typed_as_text_are_converted_by_the_server_and_submitted_together()
    {
        await using var session = await OpenAsync();
        await ReadAsync(session, """
            DROP TABLE IF EXISTS editor_items;
            DROP TYPE IF EXISTS editor_mood;
            CREATE TYPE editor_mood AS ENUM ('sad', 'ok', 'happy');
            CREATE TABLE editor_items (
                id serial PRIMARY KEY,
                name text NOT NULL,
                price numeric(8,2),
                mood editor_mood,
                added date DEFAULT DATE '2026-01-01',
                doubled numeric GENERATED ALWAYS AS (price * 2) STORED);
            INSERT INTO editor_items (name, price, mood) VALUES ('lamp', 10, 'ok'), ('desk', 99.5, 'sad'), ('chair', NULL, NULL);
            """);

        var buffer = await OpenTableAsync(session, "editor_items");
        buffer.Identity.Columns.ShouldBe(["id"]);
        buffer.Rows.Select(r => r.Values[Column(buffer, "name")]).ShouldBe(["chair", "desk", "lamp"]);
        buffer.IsReadOnly(Column(buffer, "doubled")).ShouldBeTrue();

        var chair = buffer.Rows[0];
        buffer.SetValue(chair, Column(buffer, "price"), "12.30");            // text into numeric
        buffer.SetValue(chair, Column(buffer, "mood"), "happy");             // text into an enum
        buffer.Delete([buffer.Rows[1]]);
        var added = buffer.AddRow();
        buffer.SetValue(added, Column(buffer, "name"), "shelf");
        buffer.SetExpression(added, Column(buffer, "price"), "1 + 1");
        var builder = PostgresDriver.Instance.CreateDmlBuilder();
        buffer.Preview(builder).Select(s => s.Preview).ShouldBe([
            $"DELETE FROM public.editor_items WHERE id = {buffer.Rows[1].Original[0]}",
            $"UPDATE public.editor_items SET price = '12.30', mood = 'happy' WHERE id = {chair.Original[0]}",
            "INSERT INTO public.editor_items (name, price) VALUES ('shelf', 1 + 1)",
        ]);

        var result = await ChangeSubmitter.SubmitAsync(session, builder, [.. buffer.Changes().Select(c => c.Change)], cancellationToken: Ct);
        result.Succeeded.ShouldBeTrue(result.Error);
        result.RowsAffected.ShouldBe(3);
        session.TransactionMode.ShouldBe(TransactionMode.Auto);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

        var (_, rows) = await ReadAsync(session, "SELECT name, price, mood::text, added, doubled FROM editor_items ORDER BY name");
        rows.Select(r => r[0]).ShouldBe(["chair", "lamp", "shelf"]);
        rows[0][1].ShouldBe(12.30m);
        rows[0][2].ShouldBe("happy");
        rows[0][4].ShouldBe(24.60m);
        rows[2][1].ShouldBe(2m);
        rows[2][3].ShouldBe(new DateOnly(2026, 1, 1)); // left unset: the column default

        // Count and paging with a server-side filter.
        var page = new TableDataRequest(new TableRef("public", "editor_items")) { Where = "price > 1", Order = [new SortKey("price", Descending: true)], PageSize = 1, Offset = 1 };
        (await ReadAsync(session, TableDataSql.Count(page, PostgresDialect.Instance))).Rows.Single()[0].ShouldBe(3L);
        (await ReadAsync(session, TableDataSql.Select(page, PostgresDialect.Instance))).Rows.Single()[1].ShouldBe("lamp"); // chair 12.30, lamp 10, shelf 2
    }

    [Fact]
    [Feature("DATA-0087", "DATA-0036", "DATA-0044")]
    public async Task Tables_without_keys_are_edited_through_their_row_id()
    {
        await using var session = await OpenAsync();
        await ReadAsync(session, """
            DROP TABLE IF EXISTS editor_loose;
            CREATE TABLE editor_loose (name text, qty int);
            INSERT INTO editor_loose VALUES ('twin', 1), ('twin', 1), ('solo', 5);
            """);
        var buffer = await OpenTableAsync(session, "editor_loose");
        buffer.Identity.UsesRowId.ShouldBeTrue();
        buffer.RowIdOrdinal.ShouldBe(0);
        buffer.Columns[0].Name.ShouldBe(TableDataSql.RowIdAlias);

        // Two identical rows: only the edited one changes.
        var twin = buffer.Rows.First(r => (string?)r.Values[1] == "twin");
        buffer.SetValue(twin, 2, "2");
        var builder = PostgresDriver.Instance.CreateDmlBuilder();
        (await ChangeSubmitter.SubmitAsync(session, builder, [.. buffer.Changes().Select(c => c.Change)], cancellationToken: Ct)).Succeeded.ShouldBeTrue();
        var (_, rows) = await ReadAsync(session, "SELECT qty FROM editor_loose WHERE name = 'twin' ORDER BY qty");
        rows.Select(r => r[0]).ShouldBe([1, 2]);
    }

    [Fact]
    [Feature("DATA-0024", "DATA-0062")]
    public async Task A_row_changed_meanwhile_stops_the_submit_and_nothing_is_applied()
    {
        await using var session = await OpenAsync();
        await using var other = await OpenAsync();
        await ReadAsync(session, """
            DROP TABLE IF EXISTS editor_conflict;
            CREATE TABLE editor_conflict (id int PRIMARY KEY, name text NOT NULL);
            INSERT INTO editor_conflict VALUES (1, 'a'), (2, 'b');
            """);
        var buffer = await OpenTableAsync(session, "editor_conflict");
        buffer.SetValue(buffer.Rows[0], 1, "a2");
        buffer.SetValue(buffer.Rows[1], 1, "b2");
        await ReadAsync(other, "DELETE FROM editor_conflict WHERE id = 2"); // someone else deletes row 2

        var builder = PostgresDriver.Instance.CreateDmlBuilder();
        var result = await ChangeSubmitter.SubmitAsync(session, builder, [.. buffer.Changes().Select(c => c.Change)], cancellationToken: Ct);
        result.Failure.ShouldBe(SubmitFailure.RowNotFound);
        result.FailedIndex.ShouldBe(1);
        (await ReadAsync(session, "SELECT name FROM editor_conflict")).Rows.Single()[0].ShouldBe("a"); // row 1's update was rolled back

        // In a manual transaction the changes join it and wait for the user's commit.
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        buffer.Revert([buffer.Rows[1]]);
        result = await ChangeSubmitter.SubmitAsync(session, builder, [.. buffer.Changes().Select(c => c.Change)], cancellationToken: Ct);
        result.Succeeded.ShouldBeTrue();
        (await ReadAsync(other, "SELECT name FROM editor_conflict")).Rows.Single()[0].ShouldBe("a"); // not committed yet
        await session.CommitAsync(Ct);
        (await ReadAsync(other, "SELECT name FROM editor_conflict")).Rows.Single()[0].ShouldBe("a2");
    }
}
