using System.Diagnostics;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using Npgsql;

namespace Dude.Drivers.PostgreSql.Tests;

[Collection(PostgresCollection.Name)]
public class SessionTests(PostgresFixture pg)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Feature("CONN-0019")]
    public async Task Aurora_is_told_by_its_version_function()
    {
        await using (var admin = await pg.OpenAsync())
        {
            await PostgresFixture.OkAsync(admin, "DROP DATABASE IF EXISTS probe_flavors");
            await PostgresFixture.OkAsync(admin, "CREATE DATABASE probe_flavors");
        }

        try
        {
            var builder = PostgresDriver.ConnectionString(pg.Settings with { Database = "probe_flavors" });
            builder.Pooling = false;
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(Ct);

            async Task<string?> FlavorAfter(string sql)
            {
                await using (var command = new NpgsqlCommand(sql, connection))
                {
                    await command.ExecuteNonQueryAsync(Ct);
                }

                return (await ServerProbe.ReadAsync(connection, Ct)).Flavor;
            }

            (await FlavorAfter("SELECT 1")).ShouldBeNull();
            (await FlavorAfter("CREATE FUNCTION aurora_version() RETURNS text AS $$ SELECT '1'::text $$ LANGUAGE sql")).ShouldBe("Amazon Aurora PostgreSQL");
        }
        finally
        {
            await using var admin = await pg.OpenAsync();
            await PostgresFixture.OkAsync(admin, "DROP DATABASE probe_flavors");
        }
    }

    [Fact]
    [Feature("EXEC-0067")]
    public async Task An_empty_search_path_has_no_current_schema_and_idle_commits_do_nothing()
    {
        await using var session = await pg.OpenAsync();
        // The path names only a schema that is then dropped: none of it exists (9.1 refuses '' and unknown schemas).
        await PostgresFixture.OkAsync(session, "CREATE SCHEMA covlib_gone; SET search_path = covlib_gone; DROP SCHEMA covlib_gone");
        session.CurrentSchema.ShouldBeNull();
        await session.CommitAsync(Ct);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
    }

    [Fact]
    public async Task Ping_answers_while_a_request_runs()
    {
        await using var session = await pg.OpenAsync();
        var run = PostgresFixture.RunAsync(session, "SELECT pg_sleep(1)");
        await Task.Delay(200, Ct);
        (await session.PingAsync(Ct)).ShouldBeTrue("busy means alive");
        await run;
    }

    [Fact]
    [Feature("DBUG-0012")]
    public async Task A_server_without_pldebugger_cannot_debug()
    {
        await using var session = await pg.OpenAsync();
        await PostgresFixture.OkAsync(session, "CREATE OR REPLACE FUNCTION public.no_debug() RETURNS int LANGUAGE plpgsql AS $f$ BEGIN RETURN 1; END $f$");
        var oid = (await PostgresFixture.RowsAsync(session, "SELECT 'public.no_debug'::regproc::oid"))[0][0]!.ToString();
        var routine = new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Schema, "public")
            .Add(new Dude.Sdk.Metadata.DbObject(Dude.Sdk.Metadata.ObjectKind.Function, "no_debug") { Id = oid, Routine = new Dude.Sdk.Metadata.RoutineDetails(string.Empty, "int") { Language = "plpgsql" } });
        var error = await Should.ThrowAsync<NotSupportedException>(() => PostgresDebugger.Instance.StartAsync(pg.Settings, routine, [], Ct));
        error.Message.ShouldStartWith("The server has no PL/pgSQL debugger");
        await PostgresFixture.OkAsync(session, "DROP FUNCTION public.no_debug()");
    }

    [Fact]
    [Feature("GRID-0031")]
    public async Task Edits_rows_with_typed_text_through_positional_parameters()
    {
        await using var session = await pg.OpenAsync();
        var builder = PostgresDriver.Instance.CreateDmlBuilder();
        builder.ParameterMarker(2).ShouldBe("$2");
        await PostgresFixture.OkAsync(session, "DROP TABLE IF EXISTS public.edit_pg; CREATE TABLE public.edit_pg (id int PRIMARY KEY, amount numeric, note text)");
        var table = new TableRef("public", "edit_pg");
        var insert = builder.Build(new RowChange(ChangeKind.Insert, table) { Values = [new CellAssignment("id", 1), new CellAssignment("amount", "150"), new CellAssignment("note", null)] });
        insert.Parameters.Select(p => p.TypeName).ShouldBe([null, "unknown", null], "only text goes untyped, for the server to convert");
        await PostgresFixture.OkAsync(session, insert.Sql, new ExecutionOptions { Parameters = insert.Parameters });
        (await PostgresFixture.RowsAsync(session, "SELECT amount + 1 FROM public.edit_pg"))[0][0].ShouldBe(151m);

        // Parameters may also be named, null, or typed by name.
        var named = await PostgresFixture.OkAsync(session, "SELECT @n::text IS NULL", new ExecutionOptions { Parameters = [new QueryParameter("n", null)] });
        named.OfType<RowsChunk>().Single().Rows[0][0].ShouldBe(true);
        var typed = await PostgresFixture.OkAsync(session, "SELECT pg_typeof($1)::text, $2::text IS NULL", new ExecutionOptions { Parameters = [new QueryParameter(null, 5L, "bigint"), new QueryParameter(null, null)] });
        typed.OfType<RowsChunk>().Single().Rows[0].ShouldBe(["bigint", true]);
        await PostgresFixture.OkAsync(session, "DROP TABLE public.edit_pg");
    }

    [Fact]
    [Feature("CONN-0019")]
    public async Task Connects_and_profiles_the_server()
    {
        await using var session = await pg.OpenAsync();
        session.IsOpen.ShouldBeTrue();
        session.Server.Product.ShouldBe("PostgreSQL");
        var expected = PostgresFixture.ImageVersion;
        session.Server.Version.Major.ShouldBe(expected.Major);
        if (expected.Major < 10)
        {
            session.Server.Version.Minor.ShouldBe(expected.Minor);
        }

        session.Server.Supports("identity-columns").ShouldBe(expected.Major >= 10);
        session.Server.Supports("procedures").ShouldBe(expected.Major >= 11);
        session.Server.Settings["server_encoding"].ShouldBe("UTF8");
        session.Server.Supports("extension:plpgsql").ShouldBeTrue();
        session.Server.Flavor.ShouldBeNull();
        session.CurrentDatabase.ShouldBe("shop");
        session.CurrentSchema.ShouldBe("public");
        int.Parse(session.SessionId, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        (await session.PingAsync(Ct)).ShouldBeTrue();
        session.Settings.Database.ShouldBe("shop");
    }

    [Fact]
    public async Task Wrong_password_fails_with_the_server_message()
    {
        var e = await Should.ThrowAsync<Npgsql.PostgresException>(() => pg.OpenAsync(pg.Settings with { Password = "wrong" }));
        e.SqlState.ShouldBe("28P01");
    }

    [Fact]
    [Feature("EXEC-0118", "EXEC-0008")]
    public async Task Streams_several_result_sets_with_their_columns_and_counts()
    {
        await using var session = await pg.OpenAsync();
        var events = await PostgresFixture.OkAsync(session,
            "CREATE TEMP TABLE t(id int primary key, name text); INSERT INTO t VALUES (1,'a'),(2,'b'); SELECT id, name FROM t ORDER BY id; SELECT 42 AS answer, now()::date AS today");
        var started = events.OfType<ResultSetStarted>().ToList();
        started.Count.ShouldBe(2);
        started[0].Columns.Select(c => c.Name).ShouldBe(["id", "name"]);
        started[0].Columns[0].TypeName.ShouldBe("integer");
        started[0].Columns[0].ClrType.ShouldBe(typeof(int));
        if (session.Server.AtLeast(9, 3))
        {
            started[0].Columns[1].Source!.Table.ShouldBe("t");
            started[0].Columns[1].Source!.Column.ShouldBe("name");
            started[0].Columns[0].IsKey.ShouldBeTrue("id is the primary key, so result rows can be edited");
            started[0].Columns[1].IsKey.ShouldBeFalse();
        }
        else
        {
            started[0].Columns[1].Source.ShouldBeNull("column sources need pg_column_is_updatable (9.3+)");
        }

        started[1].Columns[0].Source.ShouldBeNull();
        var rows = events.OfType<RowsChunk>().Where(c => c.ResultIndex == 0).SelectMany(c => c.Rows).ToList();
        rows.Select(r => r[1]).ShouldBe(["a", (object)"b"]);
        events.OfType<RowsChunk>().Single(c => c.ResultIndex == 1).Rows[0][0].ShouldBe(42);
        events.OfType<ResultSetCompleted>().Select(c => c.RowCount).ShouldBe([2L, 1L]);
        events.OfType<RowsAffected>().ShouldContain(a => a.Count == 2 && a.CommandTag == "INSERT 0 2");
        events[^1].ShouldBeOfType<RequestCompleted>().Succeeded.ShouldBeTrue();
    }

    [Fact]
    [Feature("GRID-0019")]
    public async Task Limits_rows_chunks_them_and_truncates_large_values()
    {
        await using var session = await pg.OpenAsync();
        var events = await PostgresFixture.OkAsync(session,
            "SELECT g, repeat('x', 100) AS big, decode(repeat('ab', 50), 'hex') AS bin FROM generate_series(1, 1000) g",
            new ExecutionOptions { ChunkSize = 100, MaxRows = 250, MaxValueLength = 10 });
        var chunks = events.OfType<RowsChunk>().ToList();
        chunks.Select(c => c.Rows.Count).ShouldBe([100, 100, 50]);
        var done = events.OfType<ResultSetCompleted>().Single();
        done.RowCount.ShouldBe(250);
        done.Truncated.ShouldBeTrue();
        var first = chunks[0].Rows[0];
        first[1].ShouldBeOfType<TruncatedValue>().Length.ShouldBe(100);
        ((string)((TruncatedValue)first[1]!).Preview).Length.ShouldBe(10);
        first[2].ShouldBeOfType<TruncatedValue>().Length.ShouldBe(50);
    }

    [Fact]
    public async Task Reads_user_defined_enum_and_generated_columns()
    {
        await using var session = await pg.OpenAsync();
        await using var other = await pg.OpenAsync(); // opened before the type exists
        // Generated columns arrived in PostgreSQL 12; older servers get a plain column with the same value.
        var doubled = PostgresFixture.ImageVersion >= new Version(12, 0) ? "numeric GENERATED ALWAYS AS (price * 2) STORED" : "numeric DEFAULT 4";
        var events = await PostgresFixture.OkAsync(session, $"""
            DROP TABLE IF EXISTS read_enum; DROP TYPE IF EXISTS read_mood;
            CREATE TYPE read_mood AS ENUM ('sad', 'happy');
            CREATE TABLE read_enum (id int PRIMARY KEY, mood read_mood, price numeric, doubled {doubled});
            INSERT INTO read_enum (id, mood, price) VALUES (1, 'happy', 2);
            """);
        var rows = await PostgresFixture.RowsAsync(session, "SELECT * FROM read_enum");
        rows.Single().ShouldBe([1, "happy", 2m, 4m]);
        events.OfType<RequestCompleted>().Single().Error.ShouldBeNull();

        // Another session does not know the new type yet: the first read still returns the row (the enum cell is
        // unreadable, with a reason), and the session reloads its types so the next read is complete.
        var first = await PostgresFixture.RowsAsync(other, "SELECT * FROM read_enum");
        first.Single()[0].ShouldBe(1);
        first.Single()[1].ShouldBeOfType<UnreadableValue>();
        (await PostgresFixture.RowsAsync(other, "SELECT * FROM read_enum")).Single().ShouldBe([1, "happy", 2m, 4m]);
        await PostgresFixture.OkAsync(session, "DROP TABLE read_enum; DROP TYPE read_mood");
    }

    [Fact]
    [Feature("EXEC-0121")]
    public async Task Binds_positional_parameters()
    {
        await using var session = await pg.OpenAsync();
        var rows = new List<object?[]>();
        await foreach (var e in session.ExecuteAsync("SELECT $1::int + 1, $2::text, $3::text IS NULL", new ExecutionOptions { Parameters = [new(null, 41), new(null, "hi"), new(null, null)] }, Ct))
        {
            if (e is RowsChunk chunk)
            {
                rows.AddRange(chunk.Rows);
            }
        }

        rows.Single().ShouldBe([42, "hi", true]);
    }

    [Fact]
    public async Task Reports_errors_with_code_position_and_hint()
    {
        await using var session = await pg.OpenAsync();
        var events = await PostgresFixture.RunAsync(session, "SELECT * FROM missing_table");
        var error = events.OfType<RequestCompleted>().Single().Error!;
        error.Code.ShouldBe("42P01");
        error.Position.ShouldBe(15);
        error.Text.ShouldContain("missing_table");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
    }

    [Fact]
    public async Task Reports_the_command_tag_of_each_kind_of_statement()
    {
        await using var session = await pg.OpenAsync();
        var file = "/tmp/dude_copy_" + Guid.NewGuid().ToString("N") + ".txt";
        var sql = "CREATE TEMP TABLE tags AS SELECT 1 AS id; UPDATE tags SET id = 1; DELETE FROM tags WHERE id = 2; INSERT INTO tags VALUES (1); SELECT NULL AS nothing; " +
            $"COPY (SELECT 1) TO '{file}'; " +
            "BEGIN; DECLARE c CURSOR FOR SELECT g FROM generate_series(1, 5) g; FETCH 2 FROM c; MOVE 1 IN c; COMMIT; " +
            (session.Server.AtLeast(15) ? "MERGE INTO tags t USING (SELECT 1 AS id) s ON t.id = s.id WHEN MATCHED THEN UPDATE SET id = 1; " : string.Empty) +
            (session.Server.AtLeast(11) ? "CREATE PROCEDURE pg_temp.p() LANGUAGE sql AS 'SELECT 1'; CALL pg_temp.p();" : string.Empty);
        var tags = (await PostgresFixture.OkAsync(session, sql)).OfType<RowsAffected>().Select(r => r.CommandTag).ToList();
        tags.ShouldContain("UPDATE 1");
        tags.ShouldContain("DELETE 0");
        tags.ShouldContain("COPY 1");
        tags.ShouldContain("FETCH 2");
        tags.ShouldContain("MOVE 1");
        if (session.Server.AtLeast(15))
        {
            tags.ShouldContain("MERGE 2");
        }

        if (session.Server.AtLeast(11))
        {
            tags.ShouldContain("CALL");
        }

        (await PostgresFixture.OkAsync(session, "BEGIN; DECLARE d CURSOR FOR SELECT 1; FETCH 1 FROM d; COMMIT")).OfType<ResultSetStarted>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Messages_outside_a_request_go_to_the_listeners_if_any_and_an_idle_session_ignores_cancel()
    {
        await using var session = await pg.OpenAsync();
        await session.CancelAsync();
        await PostgresFixture.OkAsync(session, "SET client_min_messages = debug5");
        (await session.PingAsync(Ct)).ShouldBeTrue(); // its debug messages reach nobody
        var received = new List<ServerMessage>();
        session.MessageReceived += (_, m) => received.Add(m);
        (await session.PingAsync(Ct)).ShouldBeTrue();
        received.ShouldContain(m => m.Severity == MessageSeverity.Debug);
    }

    [Fact]
    public async Task Forwards_notices_raised_during_a_request()
    {
        await using var session = await pg.OpenAsync();
        var events = await PostgresFixture.OkAsync(session, "DO $$ BEGIN RAISE NOTICE 'hello %', 7; RAISE WARNING 'careful'; END $$");
        var messages = events.OfType<MessageEvent>().Select(m => m.Message).ToList();
        messages.ShouldContain(m => m.Severity == MessageSeverity.Notice && m.Text == "hello 7");
        messages.ShouldContain(m => m.Severity == MessageSeverity.Warning && m.Text == "careful");
    }

    [Fact]
    public async Task Delivers_notifications_between_requests()
    {
        await using var listener = await pg.OpenAsync();
        await using var sender = await pg.OpenAsync();
        var received = new TaskCompletionSource<ServerMessage>();
        listener.MessageReceived += (_, m) => received.TrySetResult(m);
        await PostgresFixture.OkAsync(listener, "LISTEN jobs");
        await PostgresFixture.OkAsync(sender, "NOTIFY jobs, 'job 1 done'");
        await PostgresFixture.OkAsync(listener, "SELECT 1"); // notifications arrive with the next exchange
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        message.Channel.ShouldBe("jobs");
        message.Text.ShouldBe("job 1 done");

        // A session nobody listens to drops its notifications.
        await using var unheard = await pg.OpenAsync();
        await PostgresFixture.OkAsync(unheard, "LISTEN jobs");
        await PostgresFixture.OkAsync(sender, "NOTIFY jobs, 'job 2 done'");
        (await PostgresFixture.OkAsync(unheard, "SELECT 1")).OfType<RequestCompleted>().Single().Error.ShouldBeNull();
    }

    [Fact]
    [Feature("EXEC-0067", "EXEC-0010")]
    public async Task Tracks_transactions_the_user_types()
    {
        await using var session = await pg.OpenAsync();
        var begin = await PostgresFixture.OkAsync(session, "BEGIN");
        begin.OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Active);
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await PostgresFixture.OkAsync(session, "CREATE TEMP TABLE tx(id int)");
        await PostgresFixture.RunAsync(session, "SELECT 1/0");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active, "the savepoint kept the transaction usable");
        await PostgresFixture.OkAsync(session, "ROLLBACK");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await PostgresFixture.RunAsync(session, "SELECT * FROM tx")).OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("42P01");
    }

    [Fact]
    [Feature("EXEC-0066")]
    public async Task Savepoints_keep_a_manual_transaction_alive_after_an_error()
    {
        await using var session = await pg.OpenAsync();
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await PostgresFixture.OkAsync(session, "CREATE TEMP TABLE m(id int primary key)");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await PostgresFixture.OkAsync(session, "INSERT INTO m VALUES (1)");
        var failed = await PostgresFixture.RunAsync(session, "INSERT INTO m VALUES (1)");
        failed.OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("23505");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await PostgresFixture.OkAsync(session, "INSERT INTO m VALUES (2)");
        await session.CommitAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await PostgresFixture.RowsAsync(session, "SELECT count(*) FROM m"))[0][0].ShouldBe(2L);

        // Without savepoints a failure poisons the transaction until it is rolled back.
        await PostgresFixture.OkAsync(session, "INSERT INTO m VALUES (3)");
        await PostgresFixture.RunAsync(session, "INSERT INTO m VALUES (3)", new ExecutionOptions { SavepointOnError = false });
        session.TransactionStatus.ShouldBe(TransactionStatus.Failed);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await PostgresFixture.RowsAsync(session, "SELECT count(*) FROM m"))[0][0].ShouldBe(2L);
    }

    [Fact]
    [Feature("EXEC-0011")]
    public async Task Smart_mode_opens_a_transaction_only_for_changes()
    {
        await using var session = await pg.OpenAsync();
        await PostgresFixture.OkAsync(session, "CREATE TABLE IF NOT EXISTS smart(id int)");
        await session.SetTransactionModeAsync(TransactionMode.Smart, Ct);
        await PostgresFixture.OkAsync(session, "SELECT * FROM smart");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await PostgresFixture.OkAsync(session, "INSERT INTO smart VALUES (1)");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle, "back to auto-commit after the transaction ends");
        (await PostgresFixture.RowsAsync(session, "SELECT count(*) FROM smart"))[0][0].ShouldBe(0L);
        await PostgresFixture.OkAsync(session, "DROP TABLE smart");
        await session.CommitAsync(Ct);
    }

    [Fact]
    public async Task Manual_mode_leaves_vacuum_outside_the_transaction_and_auto_commits_on_switch()
    {
        await using var session = await pg.OpenAsync();
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await PostgresFixture.OkAsync(session, "VACUUM");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await PostgresFixture.OkAsync(session, "CREATE TABLE switch_commit(id int)");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await using var other = await pg.OpenAsync();
        (await PostgresFixture.RowsAsync(other, "SELECT count(*) FROM switch_commit"))[0][0].ShouldBe(0L);
        await PostgresFixture.OkAsync(other, "DROP TABLE switch_commit");
    }

    [Fact]
    [Feature("EXEC-0040")]
    public async Task Applies_the_isolation_level()
    {
        await using var session = await pg.OpenAsync();
        await session.SetIsolationLevelAsync(IsolationLevel.Serializable, Ct);
        (await PostgresFixture.RowsAsync(session, "SHOW transaction_isolation"))[0][0].ShouldBe("serializable");
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await session.SetIsolationLevelAsync(IsolationLevel.RepeatableRead, Ct);
        (await PostgresFixture.RowsAsync(session, "SHOW transaction_isolation"))[0][0].ShouldBe("repeatable read");
        await session.RollbackAsync(Ct);
        await session.SetIsolationLevelAsync(IsolationLevel.Default, Ct);
        (await PostgresFixture.RowsAsync(session, "SHOW transaction_isolation"))[0][0].ShouldBe("read committed");
        PostgresSession.IsolationClause(IsolationLevel.ReadUncommitted).ShouldContain("READ UNCOMMITTED");
        PostgresSession.IsolationClause(IsolationLevel.ReadCommitted).ShouldContain("READ COMMITTED");
        PostgresSession.IsolationClause(IsolationLevel.Snapshot).ShouldContain("SERIALIZABLE");
    }

    [Fact]
    [Feature("CONN-0321")]
    public async Task Cancels_a_running_statement_on_the_server()
    {
        await using var session = await pg.OpenAsync();
        var run = PostgresFixture.RunAsync(session, "SELECT pg_sleep(30)");
        await Task.Delay(500, Ct);
        await session.CancelAsync();
        var events = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var done = events.OfType<RequestCompleted>().Single();
        done.Cancelled.ShouldBeTrue();
        done.Error!.Code.ShouldBe("57014");
        (await PostgresFixture.RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1);

        var timedOut = await PostgresFixture.RunAsync(session, "SELECT pg_sleep(5)", new ExecutionOptions { TimeoutSeconds = 1 });
        var late = timedOut.OfType<RequestCompleted>().Single();
        (late.Succeeded, late.Cancelled, late.Error!.Code).ShouldBe((false, false, "57014"));
        late.Error.Text.ShouldContain("1 s");
        (await PostgresFixture.RowsAsync(session, "SELECT 'still usable'"))[0][0].ShouldBe("still usable");
    }

    [Fact]
    public async Task Closing_stops_a_running_request_before_it_closes_the_connection()
    {
        var session = await pg.OpenAsync();
        var run = PostgresFixture.RunAsync(session, "SELECT pg_sleep(30)");
        await Task.Delay(500, Ct);
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var events = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        events.OfType<RequestCompleted>().Single().Succeeded.ShouldBeFalse();
        session.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task Closing_does_not_wait_forever_for_a_request_nobody_reads()
    {
        var session = await pg.OpenAsync();
        session.CloseTimeout = TimeSpan.FromMilliseconds(200);
        var rows = session.ExecuteAsync("SELECT g FROM generate_series(1, 5000000) g", new ExecutionOptions { ChunkSize = 10 }, Ct).GetAsyncEnumerator(Ct);
        while (await rows.MoveNextAsync() && rows.Current is not RowsChunk)
        {
        }

        rows.Current.ShouldBeOfType<RowsChunk>();

        // The caller stops reading without ending the request: closing still finishes.
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        session.IsOpen.ShouldBeFalse();
        await rows.DisposeAsync();
    }

    [Fact]
    public async Task Stopping_the_enumeration_early_stops_the_query()
    {
        await using var session = await pg.OpenAsync();
        await foreach (var e in session.ExecuteAsync("SELECT g FROM generate_series(1, 5000000) g", new ExecutionOptions { ChunkSize = 10 }, Ct))
        {
            if (e is RowsChunk)
            {
                break;
            }
        }

        (await PostgresFixture.RowsAsync(session, "SELECT 'still usable'"))[0][0].ShouldBe("still usable");
    }

    [Fact]
    public async Task Leaving_while_the_batch_still_runs_stops_the_rest_of_it()
    {
        await using var session = await pg.OpenAsync();
        // The server sends results once its output buffer fills, so the first statement returns many rows.
        const string Batch = "SELECT g FROM generate_series(1, 200000) g; SELECT pg_sleep(30); SELECT 2";
        var left = Stopwatch.StartNew();
        await foreach (var e in session.ExecuteAsync(Batch, new ExecutionOptions { ChunkSize = 10 }, Ct))
        {
            if (e is ResultSetStarted)
            {
                await Task.Delay(500, Ct); // the next events wait unread meanwhile
                break;
            }
        }

        left.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20), "the rest of the batch is stopped, not waited for");
        (await PostgresFixture.RowsAsync(session, "SELECT 'still usable'"))[0][0].ShouldBe("still usable");
    }

    [Fact]
    public async Task Switches_schema_and_follows_typed_search_path_changes()
    {
        await using var session = await pg.OpenAsync();
        await PostgresFixture.OkAsync(session, "DROP SCHEMA IF EXISTS \"Sales\"; CREATE SCHEMA \"Sales\"");
        await session.SetCurrentSchemaAsync("Sales", Ct);
        session.CurrentSchema.ShouldBe("Sales");
        await PostgresFixture.OkAsync(session, "SET search_path TO public");
        session.CurrentSchema.ShouldBe("public");
        await session.SetCurrentSchemaAsync("public", Ct);
        session.CurrentSchema.ShouldBe("public");
    }

    [Fact]
    public async Task Disposed_sessions_report_closed()
    {
        var session = await pg.OpenAsync();
        await session.DisposeAsync();
        await session.DisposeAsync();
        session.IsOpen.ShouldBeFalse();
        (await session.PingAsync(Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Connects_with_a_url()
    {
        var url = $"postgresql://dude:{PostgresFixture.Password}@{pg.Settings.Host}:{pg.Settings.Port}/shop?sslmode=disable&application_name=dude-url-test";
        await using var session = (PostgresSession)await PostgresDriver.Instance.OpenAsync(PostgresDriver.Instance.ParseUrl(url), Ct);
        (await PostgresFixture.RowsAsync(session, "SELECT current_setting('application_name')"))[0][0].ShouldBe("dude-url-test");
    }

    [Fact]
    [Feature("EXEC-0010")]
    public async Task The_token_of_the_call_and_of_the_enumerator_both_reach_the_request()
    {
        await using var session = await pg.OpenAsync();
        using var enumeration = new CancellationTokenSource();
        var events = new List<ExecutionEvent>();
        await foreach (var e in session.ExecuteAsync("SELECT 1", null, Ct).WithCancellation(enumeration.Token))
        {
            events.Add(e);
        }

        events.OfType<RequestCompleted>().Single().Error.ShouldBeNull();

        // Either token cancels: the enumerator's stops the request before it starts.
        await enumeration.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (var e in session.ExecuteAsync("SELECT 1", null, Ct).WithCancellation(enumeration.Token))
            {
                events.Add(e);
            }
        });
        (await PostgresFixture.RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1, "the session is free again");
    }

    [Fact]
    [Feature("EXEC-0010")]
    public async Task A_parameter_value_the_library_cannot_send_fails_the_request()
    {
        await using var session = await pg.OpenAsync();
        await Should.ThrowAsync<InvalidCastException>(() => PostgresFixture.RunAsync(session, "SELECT $1", new ExecutionOptions { Parameters = [new QueryParameter(null, new Uri("https://x"))] }));
        (await PostgresFixture.RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1, "the session is free again");
    }

    [Fact]
    [Feature("CONN-0225")]
    public async Task A_connection_that_drops_fails_its_request_and_the_requests_after_it()
    {
        await using var relay = new Dude.Testing.TcpRelay(pg.Settings.Host!, pg.Settings.Port!.Value);
        await using var session = await pg.OpenAsync(pg.Settings with { Host = "127.0.0.1", Port = relay.Port });
        var run = PostgresFixture.RunAsync(session, "SELECT pg_sleep(10)");
        await Task.Delay(500, Ct);
        relay.Cut();
        (await run).OfType<RequestCompleted>().Single().Error.ShouldNotBeNull("the network failure is the request's error");
        session.IsOpen.ShouldBeFalse();
        (await PostgresFixture.RunAsync(session, "SELECT 1")).OfType<RequestCompleted>().Single().Error!.Text.ShouldContain("open");
    }

    [Fact]
    [Feature("CONN-0225")]
    public async Task A_connection_that_drops_right_after_the_request_is_reported_closed()
    {
        // The relay drops the connection when the transaction probe that follows the failed request goes out.
        await using var relay = new Dude.Testing.TcpRelay(pg.Settings.Host!, pg.Settings.Port!.Value);
        await using var session = await pg.OpenAsync(pg.Settings with { Host = "127.0.0.1", Port = relay.Port });
        relay.CutOnText(session.Server.Version >= new Version(9, 2) ? "dude.transaction_probe" : "extra_float_digits", utf16: false); // the probe before 9.2
        var done = (await PostgresFixture.RunAsync(session, "SELECT 1 / 0")).OfType<RequestCompleted>().Single();
        done.Error!.Code.ShouldBe("22012");
        session.IsOpen.ShouldBeFalse();
    }

    [Fact]
    [Feature("EXEC-0066")]
    public async Task A_statement_that_ends_the_transaction_itself_leaves_no_savepoint_to_roll_back_to()
    {
        await using var session = await pg.OpenAsync();
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await PostgresFixture.OkAsync(session, "SELECT 1");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        var done = (await PostgresFixture.RunAsync(session, "SELECT 1; COMMIT; SELECT 1 / 0")).OfType<RequestCompleted>().Single();
        done.Error!.Code.ShouldBe("22012");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle, "the COMMIT inside the request ended the transaction");
        (await PostgresFixture.RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1);
    }

    [Fact]
    [Feature("CONN-0225")]
    public async Task Servers_before_9_2_have_their_transaction_state_read_through_a_built_in_setting()
    {
        await using var session = await pg.OpenAsync();
        session.Server = session.Server with { Version = new Version(9, 1) };
        var digits = (await PostgresFixture.RowsAsync(session, "SHOW extra_float_digits"))[0][0]; // 1 from 12, 0 before
        await PostgresFixture.OkAsync(session, "BEGIN");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await PostgresFixture.RowsAsync(session, "SHOW extra_float_digits"))[0][0].ShouldBe(digits, "the probe puts the setting back");
        await PostgresFixture.RunAsync(session, "SELECT 1 / 0", new ExecutionOptions { SavepointOnError = false });
        session.TransactionStatus.ShouldBe(TransactionStatus.Failed);
        await PostgresFixture.OkAsync(session, "ROLLBACK");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

        // A setting that already holds the probe's mark gets another one.
        await PostgresFixture.OkAsync(session, "SET extra_float_digits = -13");
        await PostgresFixture.OkAsync(session, "BEGIN");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await PostgresFixture.RowsAsync(session, "SHOW extra_float_digits"))[0][0].ShouldBe("-13");
        await PostgresFixture.OkAsync(session, "ROLLBACK");

        // Before 9.3 results come without their source columns, and a type another session created is read once its list is reloaded.
        await using var other = await pg.OpenAsync();
        await PostgresFixture.OkAsync(other, "DROP TYPE IF EXISTS covlib_mood; CREATE TYPE covlib_mood AS ENUM ('calm')");
        try
        {
            var events = await PostgresFixture.OkAsync(session, "SELECT 'calm'::covlib_mood AS mood");
            events.OfType<ResultSetStarted>().Single().Columns.Single().Source.ShouldBeNull();
            (await PostgresFixture.RowsAsync(session, "SELECT 'calm'::covlib_mood"))[0][0].ShouldBe("calm");
        }
        finally
        {
            await PostgresFixture.OkAsync(other, "DROP TYPE covlib_mood");
        }
    }

    [Fact]
    [Feature("MONI-0025")]
    public async Task A_session_waiting_for_a_lock_names_the_session_that_holds_it()
    {
        await using var holder = await pg.OpenAsync();
        await using var waiter = await pg.OpenAsync();
        await using var monitor = await pg.OpenAsync();
        await PostgresFixture.OkAsync(holder, "DROP TABLE IF EXISTS covlib_block; CREATE TABLE covlib_block (id int PRIMARY KEY); INSERT INTO covlib_block VALUES (1)");
        try
        {
            await holder.SetTransactionModeAsync(TransactionMode.Manual, Ct);
            await PostgresFixture.OkAsync(holder, "UPDATE covlib_block SET id = 1");
            var waiting = PostgresFixture.RunAsync(waiter, "UPDATE covlib_block SET id = 1");
            try
            {
                // pg_blocking_pids arrived in 9.6: older servers name no blocker.
                var named = holder.Server.Version >= new Version(9, 6);
                await Task.Delay(300, Ct);
                var blockers = (await monitor.ListSessionsAsync(Ct)).Single(s => s.Id == waiter.SessionId).BlockedBy;
                for (var i = 0; i < 100 && named && blockers.Count == 0; i++)
                {
                    await Task.Delay(100, Ct);
                    blockers = (await monitor.ListSessionsAsync(Ct)).Single(s => s.Id == waiter.SessionId).BlockedBy;
                }

                blockers.ShouldBe(named ? [holder.SessionId] : []);
            }
            finally
            {
                // The lock is let go whatever happened, so the waiter and the cleanup never wait for it.
                await holder.RollbackAsync(Ct);
                (await waiting).OfType<RequestCompleted>().Single().Error.ShouldBeNull();
            }
        }
        finally
        {
            await PostgresFixture.OkAsync(monitor, "DROP TABLE IF EXISTS covlib_block");
        }
    }
}
