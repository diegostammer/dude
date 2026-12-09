using System.Diagnostics;
using System.Globalization;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Sessions;
using MySqlConnector;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Sessions against a live server: profile, results, values, messages, errors, cancel, transactions and edits.</summary>
public abstract class SessionTests(ServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long L(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    /// <summary>ST_GeomFromText arrived in MySQL 5.6; 5.5 knows only GeomFromText (which MySQL 8 removed).</summary>
    private static string GeomFromText(IDbSession session) => session.Server.Product == "MySQL" && !session.Server.AtLeast(5, 6) ? "GeomFromText" : "ST_GeomFromText";

    private static string AsText(IDbSession session) => session.Server.Product == "MySQL" && !session.Server.AtLeast(5, 6) ? "AsText" : "ST_AsText";

    [Fact]
    [Feature("CONN-0225")]
    public async Task Connects_and_profiles_the_server()
    {
        await using var session = await server.OpenAsync();
        session.IsOpen.ShouldBeTrue();
        var profile = session.Server;
        profile.Product.ShouldBe(server.Product);
        profile.Version.Major.ShouldBe(server.ImageVersion.Major);
        if (server.ImageVersion.Minor > 0)
        {
            profile.Version.Minor.ShouldBe(server.ImageVersion.Minor);
        }

        profile.Flavor.ShouldBeNull();
        profile.Edition.ShouldNotBeNullOrEmpty();
        profile.Settings["character_set_server"].ShouldBe("utf8mb4");
        profile.Settings["lower_case_table_names"].ShouldBe("0");
        profile.Settings.ShouldContainKey("sql_mode");
        var mariaDb = server.IsMariaDb;
        var version = profile.Version;
        profile.Supports("explain-json").ShouldBe(mariaDb ? version >= new Version(10, 1) : version >= new Version(5, 6, 5));
        profile.Supports("explain-tree").ShouldBe(!mariaDb && version >= new Version(8, 0, 16));
        profile.Supports("sequences").ShouldBe(mariaDb && version >= new Version(10, 3));
        profile.Supports("generated-columns").ShouldBe(mariaDb ? version >= new Version(10, 2) : version >= new Version(5, 7));
        profile.Supports("check-constraints").ShouldBe(mariaDb ? version >= new Version(10, 2, 22) : version >= new Version(8, 0, 16));
        profile.Supports("routine-parameters").ShouldBeTrue("information_schema.PARAMETERS exists from 5.5");
        profile.Supports("events").ShouldBeTrue();
        profile.Supports("data-locks").ShouldBe(!mariaDb && version >= new Version(8, 0));
        profile.DisplayName.ShouldStartWith(server.Product + " ");
        session.CurrentDatabase.ShouldBe(MySqlSession.Catalog);
        session.CurrentSchema.ShouldBe("shop");
        long.Parse(session.SessionId, CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        (await session.PingAsync(Ct)).ShouldBeTrue();
        session.Settings.Database.ShouldBe("shop");
        (await RowsAsync(session, "SELECT CONNECTION_ID()"))[0][0]!.ToString().ShouldBe(session.SessionId);
    }

    [Fact]
    public async Task Wrong_password_fails_with_the_server_error()
    {
        var wrong = server.Settings with { Password = "wrong" };
        var e = await Should.ThrowAsync<MySqlException>(() => server.OpenAsync(wrong));
        e.Number.ShouldBe(1045);
    }

    [Fact]
    public async Task Without_a_default_database_no_schema_is_current()
    {
        await using var session = await server.OpenAsync(server.Settings with { Database = null });
        session.CurrentSchema.ShouldBeNull();
        await session.SetCurrentSchemaAsync("shop", Ct);
        session.CurrentSchema.ShouldBe("shop");
    }

    [Fact]
    public async Task Streams_several_result_sets_with_their_columns_sources_and_counts()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS rs; CREATE TABLE rs (id int PRIMARY KEY, name varchar(20)) ENGINE=InnoDB");
        var insert = await OkAsync(session, "INSERT INTO rs VALUES (1, 'a'), (2, 'b')");
        insert.OfType<RowsAffected>().Single().ShouldBe(new RowsAffected(2, "INSERT 2"));
        var events = await OkAsync(session, "SELECT id, name FROM rs ORDER BY id; SELECT 42 AS answer");
        var started = events.OfType<ResultSetStarted>().ToList();
        started.Count.ShouldBe(2);
        started[0].Columns.Select(c => c.Name).ShouldBe(["id", "name"]);
        started[0].Columns[0].TypeName.ShouldBe("int");
        started[0].Columns[0].ClrType.ShouldBe(typeof(int));
        started[0].Columns[0].IsKey.ShouldBeTrue("id is the primary key, so result rows can be edited");
        started[0].Columns[1].IsKey.ShouldBeFalse();
        started[0].Columns[1].Source.ShouldBe(new ColumnSource("shop", "rs", "name"));
        started[0].Columns[1].Length.ShouldNotBeNull();
        started[1].Columns[0].Source.ShouldBeNull();
        events.OfType<RowsChunk>().Where(c => c.ResultIndex == 0).SelectMany(c => c.Rows).Select(r => r[1]).ShouldBe(["a", (object)"b"]);
        events.OfType<ResultSetCompleted>().Select(c => c.RowCount).ShouldBe([2L, 1L]);
        events.OfType<RowsAffected>().ShouldBeEmpty("queries change no rows");
        events[^1].ShouldBeOfType<RequestCompleted>().Succeeded.ShouldBeTrue();
        (await OkAsync(session, "UPDATE rs SET name = 'c'")).OfType<RowsAffected>().Single().ShouldBe(new RowsAffected(2, "UPDATE 2"));
        (await OkAsync(session, "DELETE FROM rs WHERE id = 1")).OfType<RowsAffected>().Single().CommandTag.ShouldBe("DELETE 1");
        (await OkAsync(session, "DROP TABLE rs")).OfType<RowsAffected>().Single().CommandTag.ShouldBeNull();
    }

    [Fact]
    public async Task Limits_rows_chunks_them_and_truncates_large_values()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS many; CREATE TABLE many (n int, t text)");
        await OkAsync(session, "INSERT INTO many VALUES " + string.Join(", ", Enumerable.Range(1, 25).Select(i => $"({i}, REPEAT('x', 50))")));
        var events = await OkAsync(session, "SELECT n, t, UNHEX(REPEAT('AB', 20)) FROM many ORDER BY n", new ExecutionOptions { ChunkSize = 10, MaxRows = 22, MaxValueLength = 8 });
        events.OfType<RowsChunk>().Select(c => c.Rows.Count).ShouldBe([10, 10, 2]);
        events.OfType<ResultSetCompleted>().Single().ShouldBe(new ResultSetCompleted(0, 22, true));
        var first = events.OfType<RowsChunk>().First().Rows[0];
        first[1].ShouldBeOfType<TruncatedValue>().Length.ShouldBe(50);
        first[2].ShouldBeOfType<TruncatedValue>().Length.ShouldBe(20);
        await OkAsync(session, "DROP TABLE many");
    }

    [Fact]
    public async Task Reads_unsigned_bit_enum_set_json_spatial_binary_and_zero_dates()
    {
        await using var session = await server.OpenAsync();
        var json = session.Server.Supports("json-type") || (server.IsMariaDb && session.Server.AtLeast(10, 2));
        await OkAsync(session, "SET SESSION sql_mode = ''");
        await OkAsync(session, "DROP TABLE IF EXISTS kinds");
        await OkAsync(session,
            "CREATE TABLE kinds (id int unsigned AUTO_INCREMENT PRIMARY KEY, big bigint unsigned, b bit(5), e enum('red','green'), s set('x','y','z'), " +
            $"j {(json ? "json" : "text")}, g geometry, bin binary(4), y year, tm time, d decimal(65,30), z date, zt datetime, tiny tinyint(1), u char(36)) ENGINE=InnoDB");
        await OkAsync(session,
            "INSERT INTO kinds (big, b, e, s, j, g, bin, y, tm, d, z, zt, tiny, u) VALUES (18446744073709551615, b'10101', 'green', 'x,z', '{\"a\": 1}', " +
            $"{GeomFromText(session)}('POINT(1 2)'), 0x01020304, 2024, '12:34:56', 12345678901234567890123456789012345.5, '0000-00-00', '0000-00-00 00:00:00', 5, " +
            "'6f9619ff-8b86-d011-b42d-00c04fc964ff')");
        var events = await OkAsync(session, "SELECT * FROM kinds");
        var columns = events.OfType<ResultSetStarted>().Single().Columns;
        columns.Single(c => c.Name == "id").TypeName.ShouldBe("int unsigned");
        columns.Single(c => c.Name == "bin").TypeName.ShouldBe("binary");
        var row = events.OfType<RowsChunk>().Single().Rows.Single();
        row[0].ShouldBe(1u);
        row[1].ShouldBe(ulong.MaxValue);
        row[2].ShouldBe(21UL);
        row[3].ShouldBe("green");
        row[4].ShouldBe("x,z");
        ((string)row[5]!).Replace(" ", string.Empty, StringComparison.Ordinal).ShouldBe("{\"a\":1}");
        var geometry = row[6].ShouldBeOfType<byte[]>();
        geometry.Length.ShouldBe(25, "SRID (4 bytes) + well-known binary of a point (21 bytes)");
        row[7].ShouldBe(new byte[] { 1, 2, 3, 4 });
        row[8].ShouldBe(2024);
        row[9].ShouldBe(new TimeSpan(12, 34, 56));
        row[10].ShouldBe("12345678901234567890123456789012345.500000000000000000000000000000", "beyond System.Decimal: the exact digits as text");
        row[11].ShouldBe("0000-00-00");
        row[12].ShouldBe("0000-00-00 00:00:00");
        row[13].ShouldBe((sbyte)5, "TINYINT(1) holds numbers, not only booleans");
        row[14].ShouldBe("6f9619ff-8b86-d011-b42d-00c04fc964ff", "CHAR(36) stays text");
        await OkAsync(session, "DROP TABLE kinds");
    }

    [Fact]
    public async Task Values_net_cannot_hold_are_shown_as_text_or_unreadable()
    {
        await using var session = await server.OpenAsync();
        await using var command = new MySqlCommand("SELECT CAST('12345678901234567890123456789012345.5' AS DECIMAL(65,30)), NULL", session.Connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        (await reader.ReadAsync(Ct)).ShouldBeTrue();
        MySqlValues.Read(reader, 0, "decimal", 0).ShouldBe("12345678901234567890123456789012345.500000000000000000000000000000");
        var unreadable = MySqlValues.Read(reader, 0, "mystery", 0).ShouldBeOfType<UnreadableValue>();
        unreadable.TypeName.ShouldBe("mystery");
        unreadable.Reason.ShouldNotBeNullOrEmpty();
        MySqlValues.Read(reader, 1, "null", 0).ShouldBeNull();
    }

    [Fact]
    public async Task Reads_valid_dates_as_date_times()
    {
        await using var session = await server.OpenAsync();
        var events = await OkAsync(session, "SELECT CAST('2024-02-03' AS DATE) AS d, CAST('2024-02-03 04:05:06' AS DATETIME) AS dt");
        events.OfType<ResultSetStarted>().Single().Columns[0].ClrType.ShouldBe(typeof(DateTime));
        var row = events.OfType<RowsChunk>().Single().Rows[0];
        row[0].ShouldBe(new DateTime(2024, 2, 3));
        row[1].ShouldBe(new DateTime(2024, 2, 3, 4, 5, 6));
    }

    [Fact]
    public async Task Messages_outside_a_request_go_to_the_event()
    {
        await using var session = await server.OpenAsync();
        var received = new List<ServerMessage>();
        session.MessageReceived += (_, m) => received.Add(m);
        await using (var command = new MySqlCommand("DO CAST('q' AS SIGNED)", session.Connection))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        received.Single().Code.ShouldBe("1292");
    }

    [Fact]
    public async Task Warnings_and_notes_arrive_as_server_messages()
    {
        await using var session = await server.OpenAsync();
        var query = await OkAsync(session, "SELECT CAST('abc' AS SIGNED) AS n");
        var warning = query.OfType<MessageEvent>().Single().Message;
        warning.Severity.ShouldBe(MessageSeverity.Warning);
        warning.Code.ShouldBe("1292");
        warning.Text.ShouldContain("abc");
        (await OkAsync(session, "SHOW WARNINGS")).OfType<MessageEvent>().ShouldBeEmpty("SHOW WARNINGS shows them as rows");
        var statement = await OkAsync(session, "DO CAST('xyz' AS SIGNED)");
        statement.OfType<MessageEvent>().Single().Message.Code.ShouldBe("1292");
        await OkAsync(session, "CREATE TABLE IF NOT EXISTS noted (id int)");
        var note = (await OkAsync(session, "CREATE TABLE IF NOT EXISTS noted (id int)")).OfType<MessageEvent>().Single().Message;
        note.Severity.ShouldBe(MessageSeverity.Notice);
        note.Code.ShouldBe("1050");
        (await OkAsync(session, "SELECT 1")).OfType<MessageEvent>().ShouldBeEmpty();
        await OkAsync(session, "DROP TABLE noted");
    }

    [Fact]
    public async Task Errors_carry_the_number_sqlstate_and_position_and_leave_the_session_usable()
    {
        await using var session = await server.OpenAsync();
        var syntax = (await RunAsync(session, "SELECT 1 FROM DUAL WHERE\nSELEC x")).OfType<RequestCompleted>().Single();
        syntax.Succeeded.ShouldBeFalse();
        syntax.Error!.Code.ShouldBe("1064");
        syntax.Error.Detail.ShouldBe("SQLSTATE 42000");
        syntax.Error.Position.ShouldBe(32, "MySQL names the text near the error (\"near 'x' at line 2\": SELEC parses as a column) and its line");
        var missing = (await RunAsync(session, "SELECT * FROM no_such_table")).OfType<RequestCompleted>().Single();
        missing.Error!.Code.ShouldBe("1146");
        missing.Error.Position.ShouldBeNull();
        L((await RowsAsync(session, "SELECT 7"))[0][0]).ShouldBe(7);
    }

    [Fact]
    public async Task Closing_stops_a_running_request_before_it_closes_the_connection()
    {
        var session = await server.OpenAsync();
        var run = RunAsync(session, "SELECT SLEEP(30)");
        await Task.Delay(700, Ct);
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var events = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        events.OfType<RequestCompleted>().Single().Cancelled.ShouldBeTrue();
        session.IsOpen.ShouldBeFalse();
        (await session.KillAsync()).ShouldBeFalse("a closed session has no data source to open a second connection from");
    }

    [Fact]
    public async Task Leaving_while_the_batch_still_runs_stops_the_rest_of_it()
    {
        await using var session = await server.OpenAsync();
        var batch = string.Join("; ", Enumerable.Range(1, 12).Select(i => $"SELECT {i} AS a")) + "; DO SLEEP(30); SELECT 2";
        var left = Stopwatch.StartNew();
        await foreach (var e in session.ExecuteAsync(batch, null, Ct))
        {
            if (e is ResultSetStarted)
            {
                await Task.Delay(500, Ct); // the next events wait unread meanwhile
                break;
            }
        }

        left.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20), "the rest of the batch is stopped, not waited for");
        L((await RowsAsync(session, "SELECT 7"))[0][0]).ShouldBe(7);
    }

    [Fact]
    public async Task Closing_does_not_wait_forever_for_a_request_nobody_reads()
    {
        var session = await server.OpenAsync();
        session.CloseTimeout = TimeSpan.FromMilliseconds(200);
        const string Many = "SELECT a.COLUMN_NAME FROM information_schema.COLUMNS a CROSS JOIN information_schema.COLUMNS b";
        var rows = session.ExecuteAsync(Many, new ExecutionOptions { ChunkSize = 10 }, Ct).GetAsyncEnumerator(Ct);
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
    [Feature("EXEC-0126")]
    public async Task Cancel_stops_the_statement_with_kill_query_and_the_session_stays_usable()
    {
        await using var session = await server.OpenAsync();
        var run = RunAsync(session, "SELECT SLEEP(30)");
        await Task.Delay(700, Ct);
        await session.CancelAsync();
        var done = (await run).OfType<RequestCompleted>().Single();
        done.Cancelled.ShouldBeTrue();
        done.Error!.Code.ShouldBe("1317");
        L((await RowsAsync(session, "SELECT 1"))[0][0]).ShouldBe(1);

        // Stopping the enumeration cancels as well.
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
        var events = new List<ExecutionEvent>();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (var e in session.ExecuteAsync("SELECT SLEEP(30)", null, stop.Token))
            {
                events.Add(e);
                stop.Token.ThrowIfCancellationRequested();
            }

            stop.Token.ThrowIfCancellationRequested();
        });
        L((await RowsAsync(session, "SELECT 2"))[0][0]).ShouldBe(2);
        await session.CancelAsync(); // nothing running: nothing to do
    }

    [Fact]
    [Feature("CONN-0241")]
    public async Task A_timeout_cancels_the_statement_and_says_so()
    {
        await using var session = await server.OpenAsync();
        var done = (await RunAsync(session, "SELECT SLEEP(20)", new ExecutionOptions { TimeoutSeconds = 1 })).OfType<RequestCompleted>().Single();
        done.Cancelled.ShouldBeFalse();
        done.Error!.Text.ShouldContain("longer than 1 s");
        await using var limited = await server.OpenAsync(server.Settings with { CommandTimeoutSeconds = 1 });
        (await RunAsync(limited, "SELECT SLEEP(20)")).OfType<RequestCompleted>().Single().Error!.Text.ShouldContain("longer than 1 s");
        L((await RowsAsync(limited, "SELECT 3"))[0][0]).ShouldBe(3);
    }

    [Fact]
    [Feature("EXEC-0041", "EXEC-0112")]
    public async Task Manual_and_smart_transactions_open_commit_and_roll_back()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS tx; CREATE TABLE tx (id int PRIMARY KEY) ENGINE=InnoDB");

        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        session.TransactionMode.ShouldBe(TransactionMode.Manual);
        (await OkAsync(session, "INSERT INTO tx VALUES (1)")).OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Active);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await RowsAsync(session, "SELECT COUNT(*) FROM tx"))[0][0].ShouldBe(0L);
        session.TransactionStatus.ShouldBe(TransactionStatus.Active, "manual mode opens a transaction for every statement");
        await OkAsync(session, "INSERT INTO tx VALUES (2)");
        await session.CommitAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await session.CommitAsync(Ct); // nothing open: nothing to do

        // A statement that fails inside a transaction rolls back only itself.
        await OkAsync(session, "INSERT INTO tx VALUES (3)");
        (await RunAsync(session, "INSERT INTO tx VALUES (3)")).OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("1062");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);

        // DDL commits implicitly; the session notices.
        (await OkAsync(session, "CREATE TABLE tx2 (id int)")).OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "DROP TABLE tx2");

        await session.SetTransactionModeAsync(TransactionMode.Smart, Ct);
        await OkAsync(session, "SELECT * FROM tx");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle, "smart mode opens a transaction only for changes");
        await OkAsync(session, "UPDATE tx SET id = id + 10 WHERE id = 2");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await OkAsync(session, "COMMIT")).OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Idle);

        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct);
        (await OkAsync(session, "START TRANSACTION")).OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Active);
        await OkAsync(session, "DELETE FROM tx");
        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct); // back to auto-commit commits
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "BEGIN");
        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);

        // SET autocommit = 0 makes every statement part of a transaction.
        await OkAsync(session, "SET autocommit = 0");
        await OkAsync(session, "INSERT INTO tx VALUES (5)");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await OkAsync(session, "ROLLBACK; SET autocommit = 1");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await RowsAsync(session, "SELECT COUNT(*) FROM tx"))[0][0].ShouldBe(0L);
        await OkAsync(session, "DROP TABLE tx");
    }

    [Fact]
    public async Task Isolation_levels_map_to_the_server_names()
    {
        await using var session = await server.OpenAsync();
        var variable = session.Server.Supports("transaction-isolation-variable") ? "transaction_isolation" : "tx_isolation";
        async Task<string> Level() => (string)(await RowsAsync(session, $"SELECT @@SESSION.{variable}"))[0][0]!;
        await session.SetIsolationLevelAsync(IsolationLevel.ReadCommitted, Ct);
        (await Level()).ShouldBe("READ-COMMITTED");
        await session.SetIsolationLevelAsync(IsolationLevel.ReadUncommitted, Ct);
        (await Level()).ShouldBe("READ-UNCOMMITTED");
        await session.SetIsolationLevelAsync(IsolationLevel.Serializable, Ct);
        (await Level()).ShouldBe("SERIALIZABLE");
        await session.SetIsolationLevelAsync(IsolationLevel.Snapshot, Ct);
        (await Level()).ShouldBe("REPEATABLE-READ");
        await session.SetIsolationLevelAsync(IsolationLevel.ReadCommitted, Ct);
        await session.SetIsolationLevelAsync(IsolationLevel.Default, Ct);
        (await Level()).ShouldBe("REPEATABLE-READ", "the server default");

        // The transaction probe repeats the session's level, also after the user changed it.
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await OkAsync(session, "SET SESSION TRANSACTION ISOLATION LEVEL READ COMMITTED");
        await OkAsync(session, "SELECT 1");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.RollbackAsync(Ct);
        (await Level()).ShouldBe("READ-COMMITTED");
    }

    [Fact]
    [Feature("EXPL-0154")]
    public async Task Use_changes_the_current_schema()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "CREATE DATABASE IF NOT EXISTS other_db");
        await session.SetCurrentSchemaAsync("other_db", Ct);
        session.CurrentSchema.ShouldBe("other_db");
        await OkAsync(session, "USE shop");
        session.CurrentSchema.ShouldBe("shop");
        await OkAsync(session, "USE other_db");
        await OkAsync(session, "DROP DATABASE other_db");
        session.CurrentSchema.ShouldBeNull();
        await Should.ThrowAsync<ArgumentException>(() => session.SetCurrentSchemaAsync(" ", Ct));
    }

    [Fact]
    public async Task Binds_positional_and_named_parameters()
    {
        await using var session = await server.OpenAsync();
        var events = await OkAsync(session, "SELECT ? + 1, CONCAT(?, '!')", new ExecutionOptions { Parameters = [new(null, 41), new(null, "hi")] });
        var row = events.OfType<RowsChunk>().Single().Rows[0];
        Convert.ToInt64(row[0], CultureInfo.InvariantCulture).ShouldBe(42);
        row[1].ShouldBe("hi!");
        var named = await OkAsync(session, "SELECT @who IS NULL, @who", new ExecutionOptions { Parameters = [new("@who", null)] });
        L(named.OfType<RowsChunk>().Single().Rows[0][0]).ShouldBe(1);
        await OkAsync(session, "SET @user_var = 5");
        (await RowsAsync(session, "SELECT @user_var"))[0][0].ShouldBe(5L, "@variables in user SQL are the server's");
    }

    [Fact]
    public async Task Edits_rows_with_and_without_a_key()
    {
        await using var session = await server.OpenAsync();
        var builder = MySqlDriver.Instance.CreateDmlBuilder();
        await OkAsync(session, "DROP TABLE IF EXISTS edit_k, edit_n");
        await OkAsync(session, "CREATE TABLE edit_k (id int AUTO_INCREMENT PRIMARY KEY, name varchar(20) DEFAULT 'x', b bit(4), e enum('a','b'), s set('p','q'), bin varbinary(4), g geometry)");
        await OkAsync(session, "CREATE TABLE edit_n (v int, w varchar(5))");
        var table = new TableRef("shop", "edit_k");

        async Task Apply(RowChange change)
        {
            var statement = builder.Build(change);
            await OkAsync(session, statement.Sql, new ExecutionOptions { Parameters = statement.Parameters });
        }

        await Apply(new RowChange(ChangeKind.Insert, table));
        await Apply(new RowChange(ChangeKind.Insert, table)
        {
            Values = [new("name", "two"), new("b", 5UL), new("e", "b"), new("s", "p,q"), new("bin", new byte[] { 9, 8 }), CellAssignment.Sql("g", $"{GeomFromText(session)}('POINT(3 4)')")],
        });
        var rows = await RowsAsync(session, "SELECT id, name, b, e, s, bin, g FROM edit_k ORDER BY id");
        rows[0][1].ShouldBe("x", "a row of defaults");
        rows[1][1].ShouldBe("two");
        rows[1][2].ShouldBe(5UL);
        rows[1][3].ShouldBe("b");
        rows[1][4].ShouldBe("p,q");
        rows[1][5].ShouldBe(new byte[] { 9, 8 });
        var point = (byte[])rows[1][6]!;
        await Apply(new RowChange(ChangeKind.Update, table) { Key = [new("id", 2)], Values = [new("g", point), new("name", "deux")] });
        var edited = (await RowsAsync(session, $"SELECT {AsText(session)}(g), name FROM edit_k WHERE id = 2"))[0];
        edited[0].ShouldBe("POINT(3 4)", "spatial values round-trip as they were read");
        edited[1].ShouldBe("deux");
        await Apply(new RowChange(ChangeKind.Delete, table) { Key = [new("id", 1)] });
        (await RowsAsync(session, "SELECT COUNT(*) FROM edit_k"))[0][0].ShouldBe(1L);

        // Without a key, a row is matched by all its values and only one of the duplicates changes.
        await OkAsync(session, "INSERT INTO edit_n VALUES (1, 'a'), (1, 'a'), (2, NULL)");
        var plain = new TableRef("shop", "edit_n");
        await Apply(new RowChange(ChangeKind.Update, plain) { Key = [new("v", 1), new("w", "a")], KeyIsUnique = false, Values = [new("w", "b")] });
        (await RowsAsync(session, "SELECT w FROM edit_n WHERE v = 1 ORDER BY w")).Select(r => r[0]).ShouldBe(["a", (object)"b"]);
        await Apply(new RowChange(ChangeKind.Delete, plain) { Key = [new("v", 2), new("w", null)], KeyIsUnique = false });
        (await RowsAsync(session, "SELECT COUNT(*) FROM edit_n"))[0][0].ShouldBe(2L);
        await OkAsync(session, "DROP TABLE edit_k, edit_n");
    }

    [Fact]
    [Feature("CONN-0236", "CONN-0235", "CONN-0237")]
    public async Task Session_properties_set_sql_mode_ansi_quotes_time_zone_and_an_init_command()
    {
        var settings = server.Settings
            .WithProperty("sql_mode", "STRICT_ALL_TABLES")
            .WithProperty("ansi_quotes", "true")
            .WithProperty("time_zone", "+02:00")
            .WithProperty("init_command", "SET @dude_init = 42")
            .WithProperty("interactive", "true")
            .WithProperty("keepalive", "30")
            .WithProperty("Default Command Timeout", "5");
        await using var session = await server.OpenAsync(settings);
        var row = (await RowsAsync(session, "SELECT @@SESSION.sql_mode, @@SESSION.time_zone, @dude_init"))[0];
        ((string)row[0]!).Split(',').ShouldBe(["STRICT_ALL_TABLES", "ANSI_QUOTES"], ignoreOrder: true);
        row[1].ShouldBe("+02:00");
        row[2].ShouldBe(42L);
        (await RunAsync(session, "SELECT \"x\" FROM DUAL")).OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("1054", "double quotes are identifier quotes now");

        await using var ansiOnly = await server.OpenAsync(server.Settings.WithProperty("ansi_quotes", "true"));
        ((string)(await RowsAsync(ansiOnly, "SELECT @@SESSION.sql_mode"))[0][0]!).ShouldContain("ANSI_QUOTES");
        await using var already = await server.OpenAsync(server.Settings.WithProperty("sql_mode", "ANSI_QUOTES").WithProperty("ansi_quotes", "true"));
        (await RowsAsync(already, "SELECT @@SESSION.sql_mode"))[0][0].ShouldBe("ANSI_QUOTES");
        await using var plain = await server.OpenAsync(server.Settings.WithProperty("ansi_quotes", "false"));
        ((string)(await RowsAsync(plain, "SELECT @@SESSION.sql_mode"))[0][0]!).ShouldNotContain("ANSI_QUOTES");
    }

    [Fact]
    [Feature("CONN-0212", "CONN-0234")]
    public async Task Compression_can_be_switched_on()
    {
        await using var session = await server.OpenAsync(server.Settings.WithProperty("compression", "true"));
        (await RowsAsync(session, "SHOW SESSION STATUS LIKE 'Compression'"))[0][1].ShouldBe("ON");
        await using var plain = await server.OpenAsync();
        (await RowsAsync(plain, "SHOW SESSION STATUS LIKE 'Compression'"))[0][1].ShouldBe("OFF");
    }

    [Fact]
    public async Task Dispose_closes_the_session_once()
    {
        var session = await server.OpenAsync();
        await session.DisposeAsync();
        session.IsOpen.ShouldBeFalse();
        (await session.PingAsync(Ct)).ShouldBeFalse();
        await session.DisposeAsync();
        Should.Throw<ObjectDisposedException>(() => session.ExecuteAsync("SELECT 1", null, Ct).GetAsyncEnumerator(Ct).MoveNextAsync().AsTask().GetAwaiter().GetResult());
    }

    [Fact]
    [Feature("EXEC-0010")]
    public async Task The_token_of_the_call_and_of_the_enumerator_both_reach_the_request()
    {
        await using var session = await server.OpenAsync();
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
        (await RowsAsync(session, "SELECT 1"))[0][0].ShouldNotBeNull("the session is free again");
    }

    [Fact]
    [Feature("CONN-0225")]
    public async Task A_session_whose_connection_is_killed_reports_it_and_fails_the_next_request()
    {
        await using var killer = await server.OpenAsync();
        await using var victim = await server.OpenAsync();
        var run = RunAsync(victim, "SELECT SLEEP(10)");
        await Task.Delay(500, Ct);
        await OkAsync(killer, $"KILL {victim.SessionId}");
        var killed = (await run).OfType<RequestCompleted>().Single();
        killed.Error.ShouldNotBeNull();
        var next = (await RunAsync(victim, "SELECT 1")).OfType<RequestCompleted>().Single();
        next.Error.ShouldNotBeNull("the connection is gone");
        victim.IsOpen.ShouldBeFalse();
        (await victim.PingAsync(Ct)).ShouldBeFalse();

        // An analysis whose connection is killed fails without trying to roll back on it (where the server measures plans).
        if (killer.Server.Supports("explain-analyze"))
        {
            await using var analyzed = await server.OpenAsync();
            var explain = analyzed.ExplainAsync("SELECT SLEEP(10)", new Dude.Sdk.Plans.ExplainOptions { Analyze = true }, Ct);
            await Task.Delay(500, Ct);
            await OkAsync(killer, $"KILL {analyzed.SessionId}");
            await Should.ThrowAsync<MySqlException>(() => explain);
            analyzed.IsOpen.ShouldBeFalse();
        }

        // A request that ends its own connection: the error is reported, and the transaction probe after it finds the connection gone.
        await using var suicidal = await server.OpenAsync();
        var own = (await RunAsync(suicidal, "KILL CONNECTION_ID()")).OfType<RequestCompleted>().Single();
        own.Error.ShouldNotBeNull();
        suicidal.IsOpen.ShouldBeFalse();
    }

    [Fact]
    [Feature("EXEC-0010")]
    public async Task Null_parameters_bind_as_null_and_a_value_the_library_cannot_send_fails_the_request()
    {
        await using var session = await server.OpenAsync();
        var rows = (await OkAsync(session, "SELECT ? IS NULL, @named IS NULL", new ExecutionOptions { Parameters = [new QueryParameter(null, null), new QueryParameter("@named", null)] }))
            .OfType<RowsChunk>().Single().Rows;
        rows[0].Select(L).ShouldBe([1L, 1L]);
        await Should.ThrowAsync<NotSupportedException>(() => RunAsync(session, "SELECT ?", new ExecutionOptions { Parameters = [new QueryParameter(null, new Uri("https://x"))] }));
        (await RowsAsync(session, "SELECT 1"))[0][0].ShouldNotBeNull("the session is free again");
    }

    [Fact]
    [Feature("CONN-0225")]
    public async Task The_probe_reads_null_values_as_empty_and_a_password_changes_through_alter_user_or_set_password()
    {
        await using (var connection = new MySqlConnection(MySqlDriver.ConnectionString(server.Settings).ConnectionString))
        {
            await connection.OpenAsync(Ct);
            (await MySqlServerProbe.RowsAsync(connection, "SELECT NULL, 'x'", Ct)).Single().ShouldBe([string.Empty, "x"]);
        }

        await using var root = await server.OpenAsync();
        await RunAsync(root, "DROP USER 'pw_user'@'%'");
        await OkAsync(root, "CREATE USER 'pw_user'@'%' IDENTIFIED BY 'pw-old-1'");
        try
        {
            var settings = server.Settings with { User = "pw_user", Password = "pw-old-1", Database = null };
            await using (var own = new MySqlConnection(MySqlDriver.ConnectionString(settings).ConnectionString))
            {
                await own.OpenAsync(Ct);
                await MySqlSession.ChangeExpiredPasswordAsync(own, "pw-new-1", Ct);
            }

            await using var changed = await server.OpenAsync(settings with { Password = "pw-new-1" });
            changed.IsOpen.ShouldBeTrue();
        }
        finally
        {
            await OkAsync(root, "DROP USER 'pw_user'@'%'");
        }
    }

    [Fact]
    public async Task Ping_answers_while_a_request_runs()
    {
        await using var session = await server.OpenAsync();
        var run = RunAsync(session, "SELECT SLEEP(1)");
        await Task.Delay(200, Ct);
        (await session.PingAsync(Ct)).ShouldBeTrue("busy means alive");
        await run;
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlSessionTests(MySqlFixture server) : SessionTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbSessionTests(MariaDbFixture server) : SessionTests(server);
