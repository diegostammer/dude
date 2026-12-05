using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Extended Events' T-SQL on a live server: sessions from every template, events read from a ring buffer and from .xel files, traces saved and replayed.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ExtendedEventsTests(SqlServerTestServer server)
{
    private static string Unique(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..8];

    private async Task<IReadOnlyList<XeEvent>> RingAsync(string session) =>
        ExtendedEvents.Parse((string?)(await server.ScalarAsync(ExtendedEvents.RingBufferQuery(session))));

    private async Task<IReadOnlyList<XeEvent>> UntilAsync(Func<Task<IReadOnlyList<XeEvent>>> read, Func<IReadOnlyList<XeEvent>, bool> done)
    {
        for (var i = 0; ; i++)
        {
            var events = await read();
            if (done(events) || i == 60)
            {
                return events;
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [Feature("DBUG-0003", "DBUG-0031", "DBUG-0033")]
    public async Task Every_template_makes_a_session_that_starts_and_stops()
    {
        foreach (var template in ExtendedEvents.Templates)
        {
            var name = Unique("dude_xt_" + template.Key);
            await server.ExecuteAsync(ExtendedEvents.Create(ExtendedEvents.FromTemplate(name, template) with { StartWithServer = true, TrackCausality = true }));
            try
            {
                var row = (await server.RowsAsync(ExtendedEvents.SessionsQuery)).Select(ExtendedEvents.Session).Single(s => s.Name == name);
                row.ShouldBe(new XeSessionRow(name, false, true, template.Events.Count, "ring_buffer"));
                await server.ExecuteAsync(ExtendedEvents.Start(name));
                (await server.RowsAsync(ExtendedEvents.SessionsQuery)).Select(ExtendedEvents.Session).Single(s => s.Name == name).Running.ShouldBeTrue();
                await server.ExecuteAsync(ExtendedEvents.Stop(name));
            }
            finally
            {
                await server.ExecuteAsync(ExtendedEvents.Drop(name));
            }
        }

        (await server.RowsAsync(ExtendedEvents.CatalogQuery("event"))).ShouldContain(r => (string)r[0]! == "sqlserver.sql_batch_completed");
        (await server.RowsAsync(ExtendedEvents.CatalogQuery("action"))).ShouldContain(r => (string)r[0]! == "sqlserver.client_app_name");
    }

    [Fact]
    [Feature("DBUG-0002", "DBUG-0034", "DBUG-0041", "DBUG-0042", "DBUG-0043", "DBUG-0044")]
    public async Task A_trace_reads_live_and_from_files_then_is_saved_and_replayed()
    {
        var db = await server.NewDatabaseAsync("xe", "CREATE TABLE dbo.log (v int)");
        var name = Unique("dude_xe");
        var app = Unique("dude_xe_app");
        var file = $"/var/opt/mssql/log/{name}";
        var spec = ExtendedEvents.Trace(name, ExtendedEvents.Templates.Single(t => t.Key == "Standard"), new TraceFilters { Database = db, Application = app }) with { FilePath = file, MaxFileMb = 5 };
        await server.ExecuteAsync(ExtendedEvents.Create(spec));
        try
        {
            await server.ExecuteAsync(ExtendedEvents.Start(name));
            var before = ExtendedEvents.Sample(await server.RowsAsync(ExtendedEvents.CountersQuery));
            await using (var connection = new Microsoft.Data.SqlClient.SqlConnection(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server.ConnectionString(db)) { ApplicationName = app }.ConnectionString))
            {
                await connection.OpenAsync(TestContext.Current.CancellationToken);
                foreach (var sql in new[] { "INSERT dbo.log VALUES (1)", "INSERT dbo.log VALUES (2)" })
                {
                    await using var command = new Microsoft.Data.SqlClient.SqlCommand(sql, connection);
                    await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
                }
            }

            await server.ExecuteAsync("INSERT dbo.log VALUES (99)", db); // another application: filtered out

            // Live, from the ring buffer.
            var live = await UntilAsync(() => RingAsync(name), e => e.Count(x => x.Name == "sql_batch_completed") >= 2);
            var batches = live.Where(e => e.Name == "sql_batch_completed").ToList();
            batches.Select(e => e["batch_text"]).ShouldBe(["INSERT dbo.log VALUES (1)", "INSERT dbo.log VALUES (2)"]);
            batches.ShouldAllBe(e => e["client_app_name"] == app && e["database_name"] == db && e.Sequence > 0 && e.Timestamp > DateTimeOffset.UtcNow.AddMinutes(-5));
            batches[0]["result"].ShouldBe("OK"); // a map shows its text
            batches[0][ExtendedEvents.NameColumn].ShouldBe("sql_batch_completed");
            batches[0][ExtendedEvents.TimestampColumn].ShouldStartWith(batches[0].Timestamp.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            batches[0]["no_such_field"].ShouldBeEmpty();
            live.ShouldContain(e => e.Name == "login" || e.Name == "logout");

            // From the session's .xel files: all, then only what came after.
            var pattern = ExtendedEvents.FilePattern((string)(await server.ScalarAsync(ExtendedEvents.FileTargetQuery(name)))!);
            pattern.ShouldBe(file + "*.xel");
            var rows = await server.RowsAsync(ExtendedEvents.FileQuery(pattern));
            rows.SelectMany(r => ExtendedEvents.Parse((string)r[0]!)).Count(e => e.Name == "sql_batch_completed").ShouldBe(2);
            (await server.RowsAsync(ExtendedEvents.FileQuery(pattern, (string)rows[^1][1]!, (long)rows[^1][2]!))).ShouldBeEmpty();

            // Performance counters at the time of the trace.
            var rates = ExtendedEvents.Rates(before, ExtendedEvents.Sample(await server.RowsAsync(ExtendedEvents.CountersQuery)), TimeSpan.FromSeconds(1));
            rates.Keys.ShouldBe(ExtendedEvents.Counters, ignoreOrder: true);
            rates["Batch Requests/sec"].ShouldBeGreaterThan(0);
            rates["User Connections"].ShouldBeGreaterThan(0);

            // Saved to a table, then replayed.
            string[] columns = ["name", "timestamp", "batch_text"];
            foreach (var statement in ExtendedEvents.SaveToTable($"{db}.dbo.trace", columns, batches.Select(e => columns.Select(c => e[c]).ToList())))
            {
                await server.ExecuteAsync(statement);
            }

            (await server.RowsAsync("SELECT batch_text FROM dbo.trace ORDER BY timestamp", db)).Select(r => (string)r[0]!).ShouldBe(batches.Select(b => b["batch_text"]));
            foreach (var sql in ExtendedEvents.Replayable(live))
            {
                await server.ExecuteAsync(sql, db);
            }

            (await server.ScalarAsync("SELECT COUNT(*) FROM dbo.log WHERE v IN (1, 2)", db)).ShouldBe(4);
        }
        finally
        {
            await server.ExecuteAsync(ExtendedEvents.Drop(name));
            await server.DropDatabaseAsync(db);
        }
    }

    [Fact]
    [Feature("DBUG-0039")]
    public async Task A_query_plan_event_carries_its_showplan()
    {
        var name = Unique("dude_xp");
        var marker = Unique("xp_marker");
        await server.ExecuteAsync(ExtendedEvents.Create(new XeSessionSpec(name,
            [new XeEventSpec("sqlserver.query_post_execution_showplan", ["sqlserver.sql_text"], $"sqlserver.like_i_sql_unicode_string(sqlserver.sql_text, N'%{marker}%')")])));
        try
        {
            await server.ExecuteAsync(ExtendedEvents.Start(name));
            await server.RowsAsync($"SELECT COUNT(*) /* {marker} */ FROM sys.objects");
            var events = await UntilAsync(() => RingAsync(name), e => e.Count > 0);
            events.First()["showplan_xml"].ShouldStartWith("<ShowPlanXML");
        }
        finally
        {
            await server.ExecuteAsync(ExtendedEvents.Drop(name));
        }
    }

    [Fact]
    public void Odd_sessions_and_events_are_refused_or_read_as_nothing()
    {
        Should.Throw<ArgumentException>(() => ExtendedEvents.Create(new XeSessionSpec("s", [])));
        Should.Throw<ArgumentException>(() => ExtendedEvents.Create(new XeSessionSpec("s", [new XeEventSpec("sqlserver.login", [])]) { RingBuffer = false }));
        Should.Throw<ArgumentException>(() => ExtendedEvents.Create(new XeSessionSpec("s", [new XeEventSpec("login; DROP TABLE x", [])])));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Create(null!));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.FromTemplate("s", null!));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Trace("s", null!, new TraceFilters()));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Trace("s", ExtendedEvents.Templates[0], null!));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Session(null!));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.FilePattern(null!));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.SaveToTable(null!, [], []));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.SaveToTable("t", null!, []));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Rates(null!, new Dictionary<string, (long, bool)>(), TimeSpan.Zero));
        Should.Throw<ArgumentNullException>(() => ExtendedEvents.Rates(new Dictionary<string, (long, bool)>(), null!, TimeSpan.Zero));

        // A file-only session with a predicate; a trace filtered on duration keeps the filter off events without one.
        var script = ExtendedEvents.Create(new XeSessionSpec("s", [new XeEventSpec("sqlserver.login", ["sqlserver.session_id"], " x = 1 ")]) { RingBuffer = false, FilePath = "/f" });
        script.ShouldContain("ADD EVENT sqlserver.login (ACTION (package0.event_sequence, sqlserver.session_id) WHERE (x = 1))");
        script.ShouldContain("\nADD TARGET package0.event_file (SET filename = N'/f', max_file_size = 100)");
        script.ShouldNotContain("ring_buffer");
        var trace = ExtendedEvents.Trace("t", ExtendedEvents.Templates[0], new TraceFilters { Login = "sa", MinDurationMs = 5 });
        trace.Events.Single(e => e.Name == "sqlserver.sql_batch_completed").Predicate.ShouldBe("sqlserver.server_principal_name = N'sa' AND duration >= 5000");
        trace.Events.Single(e => e.Name == "sqlserver.login").Predicate.ShouldBe("sqlserver.server_principal_name = N'sa'");
        ExtendedEvents.QuickSessionName("TSQL").ShouldBe("DUDE_QuickSessionTSQL");

        ExtendedEvents.Session([null, null, null, null, null]).ShouldBe(new XeSessionRow(string.Empty, false, false, 0, string.Empty));
        ExtendedEvents.FilePattern("/a/b.xel").ShouldBe("/a/b*.xel");
        ExtendedEvents.FilePattern("/a/b_0_1*").ShouldBe("/a/b_0_1*.xel");
        ExtendedEvents.FileQuery("/a*.xel").ShouldContain("(N'/a*.xel', NULL, NULL, NULL)");
        ExtendedEvents.Parse(null).ShouldBeEmpty();
        ExtendedEvents.Parse(" ").ShouldBeEmpty();
        var odd = ExtendedEvents.Parse("<RingBufferTarget><event><data><value /></data><action name=\"a\"><text></text></action><other /></event></RingBufferTarget>").ShouldHaveSingleItem();
        (odd.Name, odd.Timestamp, odd.Sequence).ShouldBe((string.Empty, default(DateTimeOffset), 0L));
        odd.Fields.ShouldBe(new Dictionary<string, string> { [string.Empty] = string.Empty, ["a"] = string.Empty });
        ExtendedEvents.Parse("<event name=\"e\"><action name=\"event_sequence\"><value>x</value></action><data name=\"d\" /></event>").Single().Sequence.ShouldBe(0);
        ExtendedEvents.Replayable(ExtendedEvents.Parse("""
            <RingBufferTarget>
              <event name="rpc_completed" timestamp="2026-01-01T00:00:02Z"><data name="statement"><value>exec p</value></data></event>
              <event name="sql_batch_starting" timestamp="2026-01-01T00:00:01Z"><data name="batch_text"><value>select 1</value></data></event>
              <event name="sql_batch_completed" timestamp="2026-01-01T00:00:03Z"><data name="batch_text"><value> </value></data></event>
              <event name="rpc_starting" timestamp="2026-01-01T00:00:04Z"><data name="statement"><value>exec q</value></data></event>
              <event name="login" timestamp="2026-01-01T00:00:00Z" />
            </RingBufferTarget>
            """)).ShouldBe(["select 1", "exec p", "exec q"]);
        ExtendedEvents.SaveToTable("db.dbo.t", ["a"], [["x'y"]]).ShouldBe(["CREATE TABLE [db].[dbo].[t] ([a] nvarchar(max) NULL)", "INSERT INTO [db].[dbo].[t] ([a]) VALUES\n(N'x''y')"]);
        ExtendedEvents.SaveToTable("t", ["a"], []).ShouldHaveSingleItem();
        var sample = ExtendedEvents.Sample([["c", 10L, 272696576], ["v", 5L, 65792], [null, null, null]]);
        ExtendedEvents.Rates(sample, ExtendedEvents.Sample([["c", 30L, 272696576], ["v", 7L, 65792], ["n", 9L, 272696576]]), TimeSpan.FromSeconds(2))
            .ShouldBe(new Dictionary<string, double> { ["c"] = 10, ["v"] = 7, ["n"] = 0 });
        ExtendedEvents.Rates(sample, ExtendedEvents.Sample([["c", 3L, 272696576]]), TimeSpan.Zero)["c"].ShouldBe(0); // counters that went back
    }
}
