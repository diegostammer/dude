using System.Diagnostics;
using System.Globalization;
using Dude.Sdk.Connections;
using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using Microsoft.Data.SqlClient;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Sessions against a live server: profile, results, messages, errors, cancel, timeouts, transactions and edits.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SessionTests(SqlServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("COMPOUNDCURVE ((0 0, 1 1, 2 2), CIRCULARSTRING (2 2, 3 3, 4 2, 5 1, 6 2), (6 2, 7 2, 8 3))")]
    [InlineData("COMPOUNDCURVE (CIRCULARSTRING (0 0, 1 1, 2 0), CIRCULARSTRING (2 0, 3 -1, 4 0))")]
    [InlineData("CURVEPOLYGON (COMPOUNDCURVE (CIRCULARSTRING (0 0, 2 2, 4 0), (4 0, 0 0)))")]
    [InlineData("CURVEPOLYGON (CIRCULARSTRING (0 0, 2 2, 4 0, 2 -2, 0 0))")]
    [InlineData("CURVEPOLYGON ((0 0, 8 0, 8 8, 0 0), CIRCULARSTRING (1 1, 2 2, 3 1, 2 0, 1 1), COMPOUNDCURVE ((4 1, 5 1), CIRCULARSTRING (5 1, 6 2, 5 3), (5 3, 4 1)))")]
    [InlineData("LINESTRING (1 2 NULL 4, 3 4 5 NULL)", "LINESTRING (1 2 NULL 4, 3 4 5 NULL)")]
    [InlineData("LINESTRING (1 2 NULL 3, 4 5 NULL 6)")]
    [InlineData("GEOMETRYCOLLECTION (POINT EMPTY, POINT (1 1))")]
    [InlineData("GEOMETRYCOLLECTION (LINESTRING (0 0, 1 1), POINT EMPTY, POINT (2 2))")]
    [InlineData("GEOMETRYCOLLECTION (LINESTRING EMPTY, POLYGON EMPTY, LINESTRING (0 0, 1 1))")]
    public async Task Curves_measures_and_empty_members_read_as_the_server_writes_them(string wkt, string? written = null)
    {
        // The server's own text is the reference; it leaves a trailing NULL measure out, which DUDE writes to keep each point's numbers in step.
        await using var session = await server.OpenAsync();
        var row = (await session.QueryAsync("DECLARE @g geometry = geometry::Parse(@p0); SELECT CAST(@g AS varbinary(max)), @g.AsTextZM()", Ct, wkt))[0];
        SqlServerClrTypes.Text("geometry", (byte[])row[0]!).ShouldBe(written ?? (string)row[1]!);
    }

    [Fact]
    public async Task Connects_and_profiles_the_server()
    {
        await using var session = await server.OpenAsync();
        session.IsOpen.ShouldBeTrue();
        var profile = session.Server;
        profile.Product.ShouldBe("SQL Server");
        if (Major > 0)
        {
            profile.Version.Major.ShouldBe(Major);
            profile.VersionText.ShouldStartWith(Release.ToString(CultureInfo.InvariantCulture));
        }

        profile.Flavor.ShouldBeNull();
        profile.Edition!.ShouldContain("Developer");
        profile.Settings["engine_edition"].ShouldBe("3");
        profile.Settings["collation"].ShouldNotBeNullOrEmpty();
        profile.Settings["compatibility_level"].ShouldBe((profile.Version.Major * 10).ToString(CultureInfo.InvariantCulture));
        profile.Settings["host_platform"].ShouldBe("Linux");
        profile.Settings["hadr_enabled"].ShouldBe("0");
        profile.Settings["containment"].ShouldBe("NONE");
        profile.Supports("agent").ShouldBeTrue();
        profile.Supports("server-objects").ShouldBeTrue();
        profile.Supports("sequences").ShouldBeTrue();
        profile.Supports("temporal-tables").ShouldBeTrue();
        profile.Supports("graph-tables").ShouldBeTrue();
        profile.Supports("ledger").ShouldBe(profile.AtLeast(16));
        profile.Supports("json-type").ShouldBe(profile.AtLeast(17));
        profile.Supports("sysadmin").ShouldBeTrue();
        profile.Supports("hadr").ShouldBeFalse();
        profile.DisplayName.ShouldStartWith("SQL Server ");
        session.CurrentDatabase.ShouldBe("shop");
        session.CurrentSchema.ShouldBe("dbo");
        int.Parse(session.SessionId, CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        (await session.PingAsync(Ct)).ShouldBeTrue();
        session.Settings.Database.ShouldBe("shop");
        (await RowsAsync(session, "SELECT @@SPID"))[0][0]!.ToString().ShouldBe(session.SessionId);
    }

    [Fact]
    public async Task Wrong_password_fails_with_the_server_error()
    {
        var e = await Should.ThrowAsync<SqlException>(() => server.OpenAsync(server.Settings with { Password = "wrong" }));
        e.Number.ShouldBe(18456);
    }

    [Fact]
    public async Task Streams_messages_and_result_sets_in_the_order_the_server_sends_them()
    {
        await using var session = await server.OpenAsync();
        var events = await OkAsync(session, "PRINT 'first'; SELECT 1 AS a; RAISERROR('note %d', 10, 1, 7); SELECT 2 AS b, N'x' AS c");
        var kinds = events.Select(e => e switch
        {
            MessageEvent m => "message:" + m.Message.Text,
            ResultSetStarted r => "result:" + string.Join(",", r.Columns.Select(c => c.Name)),
            RowsChunk c => "rows:" + c.Rows.Count,
            ResultSetCompleted c => "done:" + c.RowCount,
            RequestCompleted => "completed",
            _ => e.GetType().Name,
        }).ToList();
        kinds.ShouldBe(["message:first", "result:a", "rows:1", "done:1", "message:note 7", "result:b,c", "rows:1", "done:1", "completed"]);
        var print = events.OfType<MessageEvent>().First().Message;
        print.Severity.ShouldBe(MessageSeverity.Info);
        print.Code.ShouldBe("0");
        print.Detail.ShouldBe("Severity 0, state 1, line 1");
        events.OfType<MessageEvent>().Last().Message.Code.ShouldBe("50000");
        var started = events.OfType<ResultSetStarted>().Last();
        started.Index.ShouldBe(1);
        started.Columns[1].TypeName.ShouldBe("nvarchar");
        started.Columns[1].ClrType.ShouldBe(typeof(string));
        started.Columns[0].Source.ShouldBeNull();
    }

    [Fact]
    public async Task Row_counts_of_each_statement_are_reported_unless_NOCOUNT_is_on()
    {
        await using var session = await server.OpenAsync();
        var events = await OkAsync(session,
            "CREATE TABLE #counts (v int); INSERT #counts VALUES (1), (2), (3); UPDATE #counts SET v = v + 1 WHERE v > 1; SELECT * FROM #counts; DELETE #counts WHERE v = 1");
        var counts = events.OfType<RowsAffected>().ToList();
        counts.Select(c => c.Count).ShouldBe([3, 2, 1]);
        counts[0].CommandTag.ShouldBe("(3 rows affected)");
        counts[2].CommandTag.ShouldBe("(1 row affected)");
        events.OfType<ResultSetCompleted>().Single().RowCount.ShouldBe(3);
        var quiet = await OkAsync(session, "SET NOCOUNT ON; INSERT #counts VALUES (9); SET NOCOUNT OFF");
        quiet.OfType<RowsAffected>().ShouldBeEmpty();
        for (var i = 0; i < 20; i++)
        {
            var again = await OkAsync(session, "TRUNCATE TABLE #counts; INSERT #counts VALUES (1), (2); SELECT TOP (2) v FROM #counts; DELETE TOP (1) #counts; UPDATE #counts SET v = v");
            again.OfType<RowsAffected>().Select(c => c.Count).ShouldBe([2, 1, 1], "every DML count arrives, the query's does not");
        }

        // A query run under NOCOUNT sends no count: the next DML count (of another size) is still reported.
        var mixed = await OkAsync(session, "SET NOCOUNT ON; SELECT 1 AS x; SET NOCOUNT OFF; INSERT #counts VALUES (5), (6)");
        mixed.OfType<RowsAffected>().Select(c => c.Count).ShouldBe([2]);
    }

    [Fact]
    public async Task An_error_does_not_stop_the_batch_and_the_first_one_is_the_requests()
    {
        await using var session = await server.OpenAsync();
        const string sql = "SELECT 1 AS a;\nRAISERROR('first failure', 16, 1);\nSELECT 2 AS b;\nSELECT 1/0;\nSELECT 3 AS c";
        var events = await RunAsync(session, sql);
        events.OfType<ResultSetStarted>().Select(r => r.Columns[0].Name).ShouldBe(["a", "b", string.Empty, "c"]);
        var done = events.OfType<RequestCompleted>().Single();
        done.Succeeded.ShouldBeFalse();
        done.Cancelled.ShouldBeFalse();
        done.Error!.Text.ShouldBe("first failure");
        done.Error.Code.ShouldBe("50000");
        done.Error.Detail.ShouldBe("Severity 16, state 1, line 2");
        done.Error.Position.ShouldBe(sql.IndexOf("RAISERROR", StringComparison.Ordinal) + 1);
        var second = events.OfType<MessageEvent>().Single().Message;
        second.Severity.ShouldBe(MessageSeverity.Error);
        second.Code.ShouldBe("8134");
        second.Position.ShouldBe(sql.IndexOf("SELECT 1/0", StringComparison.Ordinal) + 1);
    }

    [Fact]
    public async Task A_compile_error_fails_the_whole_batch_at_its_line()
    {
        await using var session = await server.OpenAsync();
        var events = await RunAsync(session, "SELECT 1;\nSELECT FROM WHERE");
        events.OfType<ResultSetStarted>().ShouldBeEmpty();
        var error = events.OfType<RequestCompleted>().Single().Error!;
        error.Code.ShouldBe("156");
        error.Position.ShouldBe(11);
        error.Detail!.ShouldContain("line 2");
    }

    [Fact]
    public async Task A_severe_error_ends_the_request_with_the_exception()
    {
        await using var session = await server.OpenAsync();
        var events = await RunAsync(session, "PRINT 'before'; RAISERROR('fatal', 20, 1) WITH LOG");
        var error = events.OfType<RequestCompleted>().Single().Error!;
        error.Text.ShouldContain("severity 20");
        events.OfType<MessageEvent>().Select(m => m.Message.Text).Append(error.Text).ShouldContain(t => t.Contains("fatal", StringComparison.Ordinal));
        session.IsOpen.ShouldBeFalse();
        (await session.PingAsync(Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Severe_errors_after_a_survived_one_are_reported_as_messages()
    {
        await using var session = await server.OpenAsync();
        var events = await RunAsync(session, "RAISERROR('survived', 16, 1); RAISERROR('fatal', 20, 1) WITH LOG");
        events.OfType<RequestCompleted>().Single().Error!.Text.ShouldBe("survived");
        events.OfType<MessageEvent>().ShouldContain(m => m.Message.Text.Contains("fatal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Max_rows_truncates_and_chunks_split_the_rows()
    {
        await using var session = await server.OpenAsync();
        var events = await OkAsync(session, "SELECT TOP (25) ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n FROM sys.all_objects; SELECT 1 AS after",
            new ExecutionOptions { MaxRows = 10, ChunkSize = 4 });
        events.OfType<RowsChunk>().Where(c => c.ResultIndex == 0).Select(c => c.Rows.Count).ShouldBe([4, 4, 2]);
        var first = events.OfType<ResultSetCompleted>().First();
        first.RowCount.ShouldBe(10);
        first.Truncated.ShouldBeTrue();
        events.OfType<ResultSetCompleted>().Last().Truncated.ShouldBeFalse();
    }

    [Fact]
    public async Task Long_values_are_cut_to_the_preview_length()
    {
        await using var session = await server.OpenAsync();
        var rows = (await OkAsync(session, "SELECT REPLICATE(N'a', 100) AS t, CAST(REPLICATE('b', 50) AS varbinary(max)) AS b, N'short' AS s",
            new ExecutionOptions { MaxValueLength = 10 })).OfType<RowsChunk>().Single().Rows;
        var text = rows[0][0].ShouldBeOfType<TruncatedValue>();
        text.Length.ShouldBe(100);
        text.Preview.ShouldBe(new string('a', 10));
        rows[0][1].ShouldBeOfType<TruncatedValue>().Length.ShouldBe(50);
        rows[0][2].ShouldBe("short");
    }

    [Fact]
    public async Task Reads_every_value_type()
    {
        await using var session = await server.OpenAsync();
        var spatial = await OkAsync(session,
            "SELECT CAST(1 AS bit) AS b, CAST(2 AS tinyint) AS ti, CAST(3 AS smallint) AS si, CAST(4 AS bigint) AS bi, CAST(1.5 AS decimal(10, 2)) AS d, " +
            "CAST(2.25 AS money) AS m, CAST(1.5 AS real) AS r, CAST(2.5 AS float) AS f, CAST('2024-02-03' AS date) AS dt, CAST('12:34:56.1234567' AS time) AS tm, " +
            "CAST('2024-02-03T04:05:06.1234567' AS datetime2) AS dt2, CAST('2024-02-03T04:05:06+02:00' AS datetimeoffset) AS dto, " +
            "CAST('6F9619FF-8B86-D011-B42D-00C04FC964FF' AS uniqueidentifier) AS g, CAST(0x0102 AS varbinary(2)) AS vb, CAST('<a>1</a>' AS xml) AS x, " +
            "CAST(5 AS sql_variant) AS v, CAST(NULL AS int) AS n, geography::Point(47.6, -122.3, 4326) AS geo, hierarchyid::Parse('/1/2/') AS h, " +
            "CAST(12345678901234567890123456789.123456789 AS decimal(38, 9)) AS huge");
        var columns = spatial.OfType<ResultSetStarted>().Single().Columns;
        var row = spatial.OfType<RowsChunk>().Single().Rows[0];
        object? Value(string name) => row[columns.Single(c => c.Name == name).Ordinal];
        Value("b").ShouldBe(true);
        Value("ti").ShouldBe((byte)2);
        Value("si").ShouldBe((short)3);
        Value("bi").ShouldBe(4L);
        Value("d").ShouldBe(1.50m);
        Value("m").ShouldBe(2.25m);
        Value("r").ShouldBe(1.5f);
        Value("f").ShouldBe(2.5d);
        Value("dt").ShouldBe(new DateTime(2024, 2, 3));
        Value("tm").ShouldBe(new TimeSpan(0, 12, 34, 56) + TimeSpan.FromTicks(1234567));
        Value("dto").ShouldBe(new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.FromHours(2)));
        Value("g").ShouldBe(Guid.Parse("6F9619FF-8B86-D011-B42D-00C04FC964FF"));
        Value("vb").ShouldBe(new byte[] { 1, 2 });
        Value("x").ShouldBe("<a>1</a>");
        Value("v").ShouldBe(5);
        Value("n").ShouldBeNull();
        Value("geo").ShouldBe("POINT (-122.3 47.6)");
        Value("h").ShouldBe("/1/2/");
        columns.Single(c => c.Name == "geo").TypeName.ShouldBe("geography");
        columns.Single(c => c.Name == "h").TypeName.ShouldBe("hierarchyid");
        Value("huge").ShouldBe("12345678901234567890123456789.123456789");
        columns.Single(c => c.Name == "d").Precision.ShouldBe((short)10);
        columns.Single(c => c.Name == "d").Scale.ShouldBe((short)2);
    }

    [Fact]
    public async Task Query_columns_name_their_table_key_identity_and_computed_columns()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS dbo.editable; CREATE TABLE dbo.editable (id int IDENTITY PRIMARY KEY, name nvarchar(20) NOT NULL, " +
            "twice AS LEN(name) * 2, version rowversion, note varchar(10) NULL); INSERT dbo.editable (name) VALUES (N'one'), (N'two')");
        var events = await OkAsync(session, "SELECT name, twice, version, note FROM dbo.editable ORDER BY id");
        var columns = events.OfType<ResultSetStarted>().Single().Columns;
        columns.Select(c => c.Name).ShouldBe(["name", "twice", "version", "note"], "the key the server adds for key information stays hidden");
        columns[0].Source.ShouldBe(new ColumnSource("dbo", "editable", "name"));
        columns[0].IsGenerated.ShouldBeFalse();
        columns[0].IsNullable.ShouldBe(false);
        columns[0].Length.ShouldBe(20);
        columns[1].IsGenerated.ShouldBeTrue();
        columns[2].IsGenerated.ShouldBeTrue();
        columns[2].TypeName.ShouldBe("timestamp");
        events.OfType<RowsChunk>().Single().Rows.Select(r => r.Length).ShouldAllBe(n => n == 4);
        var all = (await OkAsync(session, "SELECT * FROM dbo.editable")).OfType<ResultSetStarted>().Single().Columns;
        all[0].IsKey.ShouldBeTrue();
        all[0].IsAutoIncrement.ShouldBeTrue();
        all[0].IsGenerated.ShouldBeTrue();
        await OkAsync(session, "DROP TABLE dbo.editable");
    }

    [Fact]
    public async Task Binds_positional_and_named_parameters()
    {
        await using var session = await server.OpenAsync();
        var rows = (await OkAsync(session, "SELECT @p1 + 1, @p2, @name",
            new ExecutionOptions { Parameters = [new QueryParameter(null, 41), new QueryParameter(null, null), new QueryParameter("name", "x")] }))
            .OfType<RowsChunk>().Single().Rows;
        rows[0].ShouldBe([42, null, "x"]);
        var named = (await OkAsync(session, "SELECT @v", new ExecutionOptions { Parameters = [new QueryParameter("@v", 7)] })).OfType<RowsChunk>().Single().Rows;
        named[0][0].ShouldBe(7);
    }

    [Fact]
    public async Task Edits_rows_with_the_generated_statements()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS dbo.edits; CREATE TABLE dbo.edits (id int IDENTITY PRIMARY KEY, name nvarchar(20) NOT NULL DEFAULT N'none', v int NULL)");
        var builder = SqlServerDriver.Instance.CreateDmlBuilder();
        var table = new TableRef("dbo", "edits");
        async Task RunAsync(RowChange change)
        {
            var statement = builder.Build(change);
            await OkAsync(session, statement.Sql, new ExecutionOptions { Parameters = statement.Parameters });
        }

        await RunAsync(new RowChange(ChangeKind.Insert, table) { Values = [new("name", "Zoë"), new("v", 1)] });
        await RunAsync(new RowChange(ChangeKind.Insert, table));
        await RunAsync(new RowChange(ChangeKind.Insert, table) { Values = [new("name", "twin"), new("v", 5)] });
        await RunAsync(new RowChange(ChangeKind.Insert, table) { Values = [new("name", "twin"), new("v", 5)] });
        await RunAsync(new RowChange(ChangeKind.Update, table) { Key = [new("id", 1)], Values = [new("v", 2)] });
        await RunAsync(new RowChange(ChangeKind.Update, table) { Key = [new("name", "twin"), new("v", 5)], KeyIsUnique = false, Values = [new("v", 6)] });
        await RunAsync(new RowChange(ChangeKind.Delete, table) { Key = [new("name", "twin"), new("v", 5)], KeyIsUnique = false });
        var rows = await RowsAsync(session, "SELECT id, name, v FROM dbo.edits ORDER BY id");
        rows.Select(r => $"{r[0]}:{r[1]}:{r[2]}").ShouldBe(["1:Zoë:2", "2:none:", "3:twin:6"]);
        await RunAsync(new RowChange(ChangeKind.Delete, table) { Key = [new("v", null), new("name", "none")], KeyIsUnique = false });
        (await RowsAsync(session, "SELECT COUNT(*) FROM dbo.edits"))[0][0].ShouldBe(2);
        await OkAsync(session, "DROP TABLE dbo.edits");
    }

    [Fact]
    public async Task Cancel_stops_the_running_batch_and_the_session_stays_usable()
    {
        await using var session = await server.OpenAsync();
        var events = new List<ExecutionEvent>();
        var run = Task.Run(async () =>
        {
            await foreach (var e in session.ExecuteAsync("SELECT 1 AS started; RAISERROR('flush', 0, 1) WITH NOWAIT; WAITFOR DELAY '00:00:30'; SELECT 2", null, Ct))
            {
                events.Add(e);
            }
        }, Ct);
        await WaitUntilAsync(() => events.OfType<MessageEvent>().Any());
        await session.CancelAsync();
        await run;
        var done = events.OfType<RequestCompleted>().Single();
        done.Cancelled.ShouldBeTrue();
        done.Error!.Code.ShouldBe("cancelled");
        done.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
        (await RowsAsync(session, "SELECT 5"))[0][0].ShouldBe(5);
        await session.CancelAsync(); // nothing running: nothing happens
    }

    [Fact]
    public async Task Cancelling_the_token_or_leaving_early_stops_the_batch()
    {
        await using var session = await server.OpenAsync();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var events = new List<ExecutionEvent>();
        await foreach (var e in session.ExecuteAsync("SELECT 1 AS a; RAISERROR('flush', 0, 1) WITH NOWAIT; WAITFOR DELAY '00:00:30'", null, source.Token))
        {
            events.Add(e);
            if (e is MessageEvent)
            {
                await source.CancelAsync();
            }
        }

        events.OfType<RequestCompleted>().Single().Cancelled.ShouldBeTrue();
        // Leaving while the batch still runs and its next events wait unread: they are drained and the batch stopped.
        var unread = string.Join("; ", Enumerable.Range(1, 12).Select(i => $"SELECT {i} AS a")) + "; RAISERROR('flush', 0, 1) WITH NOWAIT; WAITFOR DELAY '00:00:30'; SELECT 2";
        var left = Stopwatch.StartNew();
        await foreach (var e in session.ExecuteAsync(unread, null, Ct))
        {
            if (e is ResultSetStarted)
            {
                await Task.Delay(500, Ct); // the producer fills the channel meanwhile
                break;
            }
        }

        left.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20), "the rest of the batch is stopped, not waited for");

        (await RowsAsync(session, "SELECT 6"))[0][0].ShouldBe(6);
    }

    [Fact]
    public async Task Closing_stops_a_running_request_before_it_closes_the_connection()
    {
        var session = await server.OpenAsync();
        var run = RunAsync(session, "WAITFOR DELAY '00:00:30'");
        await Task.Delay(700, Ct);
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var events = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        events.OfType<RequestCompleted>().Single().Cancelled.ShouldBeTrue();
        session.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task Closing_does_not_wait_forever_for_a_request_nobody_reads()
    {
        var session = await server.OpenAsync();
        session.CloseTimeout = TimeSpan.FromMilliseconds(200);
        var rows = session.ExecuteAsync("SELECT a.object_id FROM sys.all_columns a CROSS JOIN sys.all_columns b", new ExecutionOptions { ChunkSize = 10 }, Ct).GetAsyncEnumerator(Ct);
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
    public async Task A_timeout_cancels_the_batch_with_a_message()
    {
        await using var session = await server.OpenAsync(server.Settings with { CommandTimeoutSeconds = 1 });
        var done = (await RunAsync(session, "WAITFOR DELAY '00:00:10'")).OfType<RequestCompleted>().Single();
        done.Cancelled.ShouldBeFalse();
        done.Error!.Code.ShouldBe("timeout");
        done.Error.Text.ShouldContain("1 s");
        (await RowsAsync(session, "SELECT 7"))[0][0].ShouldBe(7);

        // The request's own timeout comes before the connection's.
        var own = (await RunAsync(session, "WAITFOR DELAY '00:00:10'", new ExecutionOptions { TimeoutSeconds = 2 })).OfType<RequestCompleted>().Single();
        own.Error!.Text.ShouldContain("2 s");
    }

    [Fact]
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
        (await RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1, "the session is free again");
    }

    [Fact]
    public async Task A_session_whose_connection_is_killed_reports_it_and_fails_what_comes_next()
    {
        await using var killer = await server.OpenAsync();
        await using var victim = await server.OpenAsync();
        var run = RunAsync(victim, "WAITFOR DELAY '00:00:10'");
        await Task.Delay(500, Ct);
        (await killer.TerminateAsync(victim.SessionId, Ct)).ShouldBeTrue();
        (await run).OfType<RequestCompleted>().Single().Error.ShouldNotBeNull();
        var next = (await RunAsync(victim, "SELECT 1")).OfType<RequestCompleted>().Single();
        next.Error!.Text.ShouldContain("open");
        victim.IsOpen.ShouldBeFalse();
        victim.CurrentDatabase.ShouldBeNull();
        await Should.ThrowAsync<InvalidOperationException>(() => victim.InspectAsync(new InspectionScope(), Ct));

        // A session opened without a database fails the same way.
        await using var plain = await server.OpenAsync(server.Settings with { Database = null });
        (await killer.TerminateAsync(plain.SessionId, Ct)).ShouldBeTrue();
        await RunAsync(plain, "SELECT 1");
        await Should.ThrowAsync<InvalidOperationException>(() => plain.InspectAsync(new InspectionScope(), Ct));

        // A plan whose connection is killed reports the server's error, not the switching off of the plan option after it.
        await using (var analyzed = await server.OpenAsync())
        {
            var explain = analyzed.ExplainAsync("WAITFOR DELAY '00:00:10'", new Dude.Sdk.Plans.ExplainOptions { Analyze = true }, Ct);
            await Task.Delay(500, Ct);
            (await killer.TerminateAsync(analyzed.SessionId, Ct)).ShouldBeTrue();
            await Should.ThrowAsync<SqlException>(() => explain);
            analyzed.IsOpen.ShouldBeFalse();
        }

        // A session killed while idle: its first catalog query fails with the server's error.
        await using (var inspected = await server.OpenAsync())
        {
            (await killer.TerminateAsync(inspected.SessionId, Ct)).ShouldBeTrue();
            await Should.ThrowAsync<SqlException>(() => inspected.InspectAsync(new InspectionScope(), Ct));
        }

        // An estimated plan of a session killed while idle: the first command fails.
        await using (var estimated = await server.OpenAsync())
        {
            (await killer.TerminateAsync(estimated.SessionId, Ct)).ShouldBeTrue();
            await Should.ThrowAsync<SqlException>(() => estimated.ExplainAsync("SELECT 1", new Dude.Sdk.Plans.ExplainOptions(), Ct));
        }
    }

    [Fact]
    public async Task A_session_killed_inside_its_transaction_reports_the_next_request_as_failed()
    {
        await using var killer = await server.OpenAsync();
        await using var victim = await server.OpenAsync();
        await victim.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        await OkAsync(victim, "SELECT 1");
        victim.TransactionStatus.ShouldBe(TransactionStatus.Active);
        (await killer.TerminateAsync(victim.SessionId, Ct)).ShouldBeTrue();

        // The client library cannot reconnect a session that had a transaction: the request fails and reports it.
        var next = (await RunAsync(victim, "SELECT 1")).OfType<RequestCompleted>().Single();
        next.Error!.Text.ShouldContain("transport-level error");
        victim.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task A_connection_that_drops_right_after_the_request_is_reported_closed()
    {
        // Only the login is encrypted, so the relay sees the transaction probe that follows the failed request, and drops the connection there.
        await using var relay = new Dude.Testing.TcpRelay(server.Host, server.Port);
        await using var session = await server.OpenAsync(server.Settings.WithProperty(SqlServerDriver.Encrypt, "optional") with { Host = "127.0.0.1", Port = relay.Port });
        relay.CutOnText("@@TRANCOUNT", utf16: true);
        var done = (await RunAsync(session, "SELECT 1 / 0")).OfType<RequestCompleted>().Single();
        done.Error!.Text.ShouldContain("Divide by zero");
        session.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task A_parameter_value_the_library_cannot_send_fails_the_request()
    {
        await using var session = await server.OpenAsync();
        await Should.ThrowAsync<ArgumentException>(() => RunAsync(session, "SELECT @p", new ExecutionOptions { Parameters = [new QueryParameter("@p", new Uri("https://x"))] }));
        (await RowsAsync(session, "SELECT 1"))[0][0].ShouldBe(1, "the session is free again");
        (await session.QueryAsync("SELECT CASE WHEN @p0 IS NULL THEN 1 ELSE 0 END", Ct, (object?)null))[0][0].ShouldBe(1);
    }

    [Fact]
    public async Task Messages_that_come_faster_than_they_are_read_wait_in_order()
    {
        await using var session = await server.OpenAsync();
        var texts = new List<string>();
        await foreach (var e in session.ExecuteAsync("DECLARE @i int = 0; WHILE @i < 40 BEGIN PRINT CONCAT('line ', @i); SET @i += 1; END; SELECT 1", null, Ct))
        {
            if (e is MessageEvent m)
            {
                texts.Add(m.Message.Text);
            }

            await Task.Delay(20, Ct);
        }

        texts.ShouldBe(Enumerable.Range(0, 40).Select(i => $"line {i}"));
    }

    [Fact]
    public async Task Commit_and_rollback_without_a_transaction_do_nothing()
    {
        await using var session = await server.OpenAsync();
        await session.CommitAsync(Ct);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
    }

    [Fact]
    public async Task A_showplan_session_shows_its_statements_without_running_them_and_keeps_its_transaction_state()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "SET SHOWPLAN_XML ON");
        await OkAsync(session, "BEGIN TRANSACTION");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "USE master");
        session.CurrentSchema.ShouldBe("dbo");
        await OkAsync(session, "SET SHOWPLAN_XML OFF");
        (await RowsAsync(session, "SELECT @@TRANCOUNT"))[0][0].ShouldBe(0);
    }

    [Fact]
    public async Task Parse_only_and_no_exec_batches_leave_the_transaction_state_as_it_was()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "SET PARSEONLY ON");
        (await RunAsync(session, "SELECT FROM WHERE")).OfType<RequestCompleted>().Single().Error.ShouldNotBeNull();
        await OkAsync(session, "SELECT 1");
        await OkAsync(session, "SET PARSEONLY OFF");
        await OkAsync(session, "SET NOEXEC ON");
        await OkAsync(session, "SELECT 1");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "SET NOEXEC OFF");
        (await RowsAsync(session, "SELECT 7"))[0][0].ShouldBe(7);
    }

    [Fact]
    public async Task Manual_transactions_begin_with_the_first_statement_and_end_with_commit_or_rollback()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS dbo.tx; CREATE TABLE dbo.tx (v int)");
        await session.SetTransactionModeAsync(TransactionMode.Manual, Ct);
        session.TransactionMode.ShouldBe(TransactionMode.Manual);
        var events = await OkAsync(session, "INSERT dbo.tx VALUES (1)");
        events.OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Active);
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.RollbackAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await RowsAsync(session, "SELECT COUNT(*) FROM dbo.tx"))[0][0].ShouldBe(0);
        await session.RollbackAsync(Ct);
        await OkAsync(session, "INSERT dbo.tx VALUES (2)");
        await OkAsync(session, "BEGIN TRANSACTION; INSERT dbo.tx VALUES (3)");
        await session.CommitAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct);
        (await RowsAsync(session, "SELECT COUNT(*) FROM dbo.tx"))[0][0].ShouldBe(2);
        await OkAsync(session, "DROP TABLE dbo.tx");
    }

    [Fact]
    public async Task Smart_mode_opens_a_transaction_for_changes_only_and_auto_mode_commits_it()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "DROP TABLE IF EXISTS dbo.smart; CREATE TABLE dbo.smart (v int)");
        await session.SetTransactionModeAsync(TransactionMode.Smart, Ct);
        await OkAsync(session, "SELECT 1");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "USE shop");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "INSERT dbo.smart VALUES (1)");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.SetTransactionModeAsync(TransactionMode.Auto, Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        (await RowsAsync(session, "SELECT COUNT(*) FROM dbo.smart"))[0][0].ShouldBe(1);
        await OkAsync(session, "DROP TABLE dbo.smart");
    }

    [Fact]
    public async Task User_transactions_and_doomed_ones_are_tracked()
    {
        await using var session = await server.OpenAsync();
        var begin = await OkAsync(session, "BEGIN TRAN");
        begin.OfType<TransactionChanged>().Single().Status.ShouldBe(TransactionStatus.Active);
        var failed = await RunAsync(session, "SET XACT_ABORT ON; SELECT CAST('x' AS int)");
        failed.OfType<RequestCompleted>().Single().Succeeded.ShouldBeFalse();
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle, "XACT_ABORT rolls the whole transaction back");
        (await RunAsync(session, "SET XACT_ABORT OFF; BEGIN TRAN; SELECT 1 / 0")).OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("8134");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active, "a statement error leaves the transaction open");
        await session.RollbackAsync(Ct);
        await OkAsync(session, "BEGIN TRAN");
        var doomed = await RunAsync(session, "BEGIN TRY SELECT CAST('x' AS int); END TRY BEGIN CATCH SELECT XACT_STATE() AS state; END CATCH");
        doomed.OfType<RowsChunk>().Single().Rows[0][0].ShouldBe((short)-1);
        doomed.OfType<RequestCompleted>().Single().Error!.Code.ShouldBe("3998", "a doomed transaction is rolled back when the batch ends");
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
    }

    [Fact]
    public async Task Implicit_transactions_are_followed_after_the_option_is_set()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "SET IMPLICIT_TRANSACTIONS ON");
        await OkAsync(session, "SELECT * FROM sys.objects WHERE 1 = 0");
        session.TransactionStatus.ShouldBe(TransactionStatus.Active);
        await session.CommitAsync(Ct);
        session.TransactionStatus.ShouldBe(TransactionStatus.Idle);
        await OkAsync(session, "SET IMPLICIT_TRANSACTIONS OFF");
    }

    [Fact]
    public async Task Isolation_levels_are_set_for_the_session()
    {
        await using var session = await server.OpenAsync();
        async Task<string> LevelAsync() => (string)(await RowsAsync(session, "SELECT CASE transaction_isolation_level WHEN 1 THEN 'RU' WHEN 2 THEN 'RC' WHEN 3 THEN 'RR' " +
            "WHEN 4 THEN 'S' WHEN 5 THEN 'SN' END FROM sys.dm_exec_sessions WHERE session_id = @@SPID"))[0][0]!;
        await session.SetIsolationLevelAsync(Sdk.Sessions.IsolationLevel.ReadUncommitted, Ct);
        (await LevelAsync()).ShouldBe("RU");
        await session.SetIsolationLevelAsync(Sdk.Sessions.IsolationLevel.RepeatableRead, Ct);
        (await LevelAsync()).ShouldBe("RR");
        await session.SetIsolationLevelAsync(Sdk.Sessions.IsolationLevel.Serializable, Ct);
        (await LevelAsync()).ShouldBe("S");
        await session.SetIsolationLevelAsync(Sdk.Sessions.IsolationLevel.Snapshot, Ct);
        (await LevelAsync()).ShouldBe("SN");
        await session.SetIsolationLevelAsync(Sdk.Sessions.IsolationLevel.Default, Ct);
        (await LevelAsync()).ShouldBe("RC");
    }

    [Fact]
    public async Task The_database_follows_USE_and_the_schema_is_chosen_for_DUDE()
    {
        await server.AdminAsync("IF SCHEMA_ID('sales') IS NULL EXEC('CREATE SCHEMA sales')", "shop");
        await using var session = await server.OpenAsync();
        await OkAsync(session, "USE master");
        session.CurrentDatabase.ShouldBe("master");
        session.CurrentSchema.ShouldBe("dbo");
        await OkAsync(session, "USE shop");
        await session.SetCurrentSchemaAsync("sales", Ct);
        session.CurrentSchema.ShouldBe("sales");
        await Should.ThrowAsync<ArgumentException>(() => session.SetCurrentSchemaAsync("nope", Ct));
        await OkAsync(session, "SELECT 1");
        session.CurrentSchema.ShouldBe("sales");
    }

    [Fact]
    public async Task Server_messages_outside_a_request_are_raised_as_events()
    {
        await using var session = await server.OpenAsync();
        await session.RunSilentAsync("PRINT 'nobody listens'", Ct);
        var messages = new List<ServerMessage>();
        session.MessageReceived += (_, m) => messages.Add(m);
        await session.RunSilentAsync("PRINT 'outside'", Ct);
        messages.ShouldContain(m => m.Text == "outside");
    }

    [Fact]
    public async Task Ping_reports_a_busy_session_as_alive_and_a_disposed_one_as_closed()
    {
        var session = await server.OpenAsync();
        var running = Task.Run(async () => await RunAsync(session, "WAITFOR DELAY '00:00:02'"), Ct);
        await Task.Delay(500, Ct);
        (await session.PingAsync(Ct)).ShouldBeTrue();
        await running;
        await session.DisposeAsync();
        await session.DisposeAsync();
        session.IsOpen.ShouldBeFalse();
        session.CurrentDatabase.ShouldBeNull();
        (await session.PingAsync(Ct)).ShouldBeFalse();
        await Should.ThrowAsync<ObjectDisposedException>(async () => await RunAsync(session, "SELECT 1"));
    }

    [Fact]
    public async Task Session_setup_properties_run_after_connecting()
    {
        var settings = server.Settings.WithProperty(SqlServerDriver.LockTimeout, "1500").WithProperty(SqlServerDriver.InitCommand, "SET DATEFIRST 3");
        await using var session = await server.OpenAsync(settings);
        var row = (await RowsAsync(session, "SELECT @@LOCK_TIMEOUT, @@DATEFIRST"))[0];
        row[0].ShouldBe(1500);
        row[1].ShouldBe((byte)3);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50, Ct);
        }

        condition().ShouldBeTrue();
    }
}
