using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Activity Monitor's T-SQL on a live server, and the rates it makes of two samples.</summary>
[Collection(SqlServerToolsCollection.Name)]
public sealed class ActivityMonitorTests(SqlServerTestServer server)
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    [Feature("MONI-0089", "MONI-0090", "MONI-0092", "MONI-0093", "MONI-0094")]
    public async Task The_panes_read_the_server()
    {
        var overview = (await server.RowsAsync(ActivityMonitor.OverviewQuery)).ShouldHaveSingleItem();
        var processes = (await server.RowsAsync(ActivityMonitor.ProcessesQuery)).Select(ActivityMonitor.Process).ToList();
        processes.ShouldContain(p => p.Active && p.Login == "sa" && p.Database == "master");
        var first = ActivityMonitor.Sample(Start, overview, await server.RowsAsync(ActivityMonitor.WaitsQuery), await server.RowsAsync(ActivityMonitor.FilesQuery),
            await server.RowsAsync(ActivityMonitor.QueriesQuery));
        await server.RowsAsync("SELECT COUNT_BIG(*) FROM sys.all_objects a CROSS JOIN sys.all_objects b");
        var second = ActivityMonitor.Sample(Start.AddSeconds(2), (await server.RowsAsync(ActivityMonitor.OverviewQuery))[0], await server.RowsAsync(ActivityMonitor.WaitsQuery),
            await server.RowsAsync(ActivityMonitor.FilesQuery), await server.RowsAsync(ActivityMonitor.QueriesQuery));
        second.BatchRequests.ShouldBeGreaterThan(first.BatchRequests);
        ActivityMonitor.Overview(first, second).BatchesPerSecond.ShouldBeGreaterThan(0);
        ActivityMonitor.Waits(first, second).ShouldNotBeEmpty();
        ActivityMonitor.Files(first, second).ShouldContain(f => f.Database == "master" && f.File.EndsWith("master.mdf", StringComparison.Ordinal));
        var queries = ActivityMonitor.Queries(first, second);
        queries.ShouldNotBeEmpty();
        var plan = (await server.RowsAsync(ActivityMonitor.PlanQuery(queries[0].PlanHandle))).ShouldHaveSingleItem()[0].ShouldBeOfType<string>();
        plan.ShouldContain("ShowPlanXML");

        // A session that runs nothing has no live plan; KILL of an unknown session fails.
        var idle = processes.FirstOrDefault(p => !p.Active);
        if (idle is not null)
        {
            (await server.RowsAsync(ActivityMonitor.LivePlanQuery(idle.Session)))[0][0].ShouldBeOneOf(null, DBNull.Value);
        }

        await Should.ThrowAsync<Microsoft.Data.SqlClient.SqlException>(() => server.ExecuteAsync(ActivityMonitor.Kill(32000)));
    }

    [Fact]
    public void Wait_types_fall_into_categories()
    {
        foreach (var (type, category) in new[]
        {
            ("SOS_SCHEDULER_YIELD", "Cpu"), ("THREADPOOL", "Cpu"), ("CXPACKET", "Parallelism"), ("CXSYNC_PORT", "Parallelism"), ("CXSYNC_CONSUMER", "Parallelism"),
            ("EXCHANGE", "Parallelism"), ("ASYNC_NETWORK_IO", "Network"), ("NET_WAITFOR_PACKET", "Network"), ("WRITELOG", "Logging"), ("LOGBUFFER", "Logging"),
            ("LOG_RATE_GOVERNOR", "Logging"), ("RESOURCE_SEMAPHORE", "Memory"), ("CMEMTHREAD", "Memory"), ("RESOURCE_SEMAPHORE_QUERY_COMPILE", "Memory"),
            ("ASYNC_IO_COMPLETION", "DiskIo"), ("IO_COMPLETION", "DiskIo"), ("BACKUPIO", "DiskIo"), ("LCK_M_S", "Lock"), ("PAGEIOLATCH_SH", "BufferIo"),
            ("PAGELATCH_EX", "BufferLatch"), ("LATCH_EX", "Latch"), ("PREEMPTIVE_OS_WRITEFILE", "Preemptive"), ("HADR_SYNC_COMMIT", "Replication"), ("SLEEP_BPOOL_FLUSH", "Other"),
        })
        {
            ActivityMonitor.WaitCategory(type).ShouldBe(category, type);
        }

        Should.Throw<ArgumentNullException>(() => ActivityMonitor.WaitCategory(null!));
    }

    [Fact]
    public void Rates_come_from_two_samples()
    {
        var before = ActivityMonitor.Sample(Start, [5L, 1L, 1048576L, 100L],
            [["LCK_M_S", 1000L, 0L], ["LCK_M_X", 500L, 1L], ["WRITELOG", 10L, 0L]],
            [["1:1", "master", "/m.mdf", 0L, 0L, 10L, 5L], ["9:1", "gone", "/g.mdf", 0L, 0L, 0L, 0L]],
            [["0x01", "SELECT 1", "shop", 10L, 100L, 4L, 2L, 50L, 1000L, 1L], ["0x01", "SELECT 1 again", "shop", 0L, 0L, 0L, 0L, 0L, 0L, 0L]]);
        var now = ActivityMonitor.Sample(Start.AddSeconds(2), [7L, 3L, 3145728L, 110L],
            [["LCK_M_S", 3000L, 2L], ["SOS_SCHEDULER_YIELD", 40L, DBNull.Value]],
            [["1:1", "master", "/m.mdf", 2097152L, 1048576L, 30L, 15L], ["2:1", "tempdb", "/t.mdf", 2097152L, 0L, 4L, 0L]],
            [["0x01", "SELECT 1", "shop", 40L, 300L, 8L, 6L, 90L, 1600L, 2L], ["0x02", "SELECT 2", DBNull.Value, 0L, 0L, 0L, 0L, 0L, 0L, 1L]]);

        before.Queries.ShouldHaveSingleItem().Value.Query.ShouldBe("SELECT 1"); // a plan listed twice counts once
        ActivityMonitor.Overview(before, now).ShouldBe((7d, 3d, 1d, 5d));
        ActivityMonitor.Overview(now, before).ShouldBe((5d, 1d, 0d, 0d)); // counters that went back (a restart) count as nothing

        var waits = ActivityMonitor.Waits(before, now);
        waits.Select(w => w.Category).ShouldBe(["Lock", "Cpu"]);
        waits[0].ShouldBe(new WaitRow("Lock", 750, 1500, 3000, 2)); // LCK_M_S and LCK_M_X together: 1500 ms more, 3000 since the start, 2 waiting now
        waits[1].ShouldBe(new WaitRow("Cpu", 20, 40, 40, 0));

        var files = ActivityMonitor.Files(before, now);
        files.Select(f => f.Database).ShouldBe(["master", "tempdb"]);
        files[0].ShouldBe(new FileIoRow("master", "/m.mdf", 1, 0.5, 2));
        files[1].ShouldBe(new FileIoRow("tempdb", "/t.mdf", 0, 0, 0)); // new since the first sample, no I/O since
        ActivityMonitor.Files(now, now).Select(f => f.File).ShouldBe(["/m.mdf", "/t.mdf"]);

        var queries = ActivityMonitor.Queries(before, now);
        queries[0].ShouldBe(new ExpensiveRow("SELECT 1", "shop", 900, 100, 2, 2, 20, 40, 2, "0x01"));
        queries[1].ShouldBe(new ExpensiveRow("SELECT 2", string.Empty, 0, 0, 0, 0, 0, 0, 1, "0x02")); // new, and never run to the end
        ActivityMonitor.Queries(before, before).Single().CpuMsPerSecond.ShouldBe(0); // the same moment counts as a millisecond

        // Files and queries whose names the server did not give.
        var bare = ActivityMonitor.Sample(Start, [0L, 0L, 0L, 0L], [], [["4:1", DBNull.Value, DBNull.Value, 0L, 0L, 0L, 0L]], [["0x03", DBNull.Value, DBNull.Value, 0L, 0L, 0L, 0L, 0L, 0L, 0L]]);
        ActivityMonitor.Files(bare, bare).Single().ShouldBe(new FileIoRow(string.Empty, string.Empty, 0, 0, 0));
        ActivityMonitor.Queries(bare, bare).Single().ShouldSatisfyAllConditions(q => q.Query.ShouldBeEmpty(), q => q.Database.ShouldBeEmpty());
    }

    [Fact]
    public void Processes_read_their_row_and_plans_need_a_plan_handle()
    {
        var process = ActivityMonitor.Process([51, "sa", "shop", "suspended", "SELECT", "app", 1200L, "LCK_M_S", "KEY: 5:1", 52, 0, 64L, "box", 1]);
        process.ShouldBe(new ProcessRow(51, "sa", "shop", "suspended", "SELECT", "app")
        {
            WaitMs = 1200,
            WaitType = "LCK_M_S",
            WaitResource = "KEY: 5:1",
            BlockedBy = 52,
            MemoryKb = 64,
            Host = "box",
            Active = true,
        });
        var bare = ActivityMonitor.Process([52, null, null, null, null, null, null, null, null, null, 1, null, null, 0]);
        bare.ShouldBe(new ProcessRow(52, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty) { HeadBlocker = true });

        ActivityMonitor.PlanQuery("0x0A1b").ShouldBe("SELECT query_plan FROM sys.dm_exec_query_plan(0x0A1b)");
        foreach (var bad in new[] { "0A1B", "0x", "0x0A;DROP" })
        {
            Should.Throw<ArgumentException>(() => ActivityMonitor.PlanQuery(bad));
        }

        ActivityMonitor.Kill(53).ShouldBe("KILL 53");
        ActivityMonitor.LivePlanQuery(53).ShouldContain("dm_exec_query_statistics_xml(53)");
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Process(null!));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Sample(Start, null!, [], [], []));
        var sample = ActivityMonitor.Sample(Start, [null, null, null, null], [], [], []);
        sample.ShouldBe(new ActivitySample(Start, 0, 0, 0, 0) { Waits = sample.Waits, Files = sample.Files, Queries = sample.Queries });
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Overview(null!, sample));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Overview(sample, null!));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Waits(null!, sample));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Waits(sample, null!));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Files(null!, sample));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Files(sample, null!));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Queries(null!, sample));
        Should.Throw<ArgumentNullException>(() => ActivityMonitor.Queries(sample, null!));
    }
}
