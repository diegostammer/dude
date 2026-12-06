using System.Globalization;
using Dude.Sdk.Monitoring;
using Dude.Sdk.Sessions;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

/// <summary>Monitoring a live server: sessions, transactions, lock waits, kills, counters and variables.</summary>
public abstract class MonitorTests(ServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        for (var i = 0; ; i++)
        {
            var value = await read();
            if (done(value) || i == 50)
            {
                return value;
            }

            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    [Feature("ADMN-0048")]
    public async Task Lists_sessions_with_their_state_query_and_transaction()
    {
        await using var monitor = await server.OpenAsync(server.Settings with { ApplicationName = "dude-monitor" });
        await using var busy = await server.OpenAsync();
        await using var idle = await server.OpenAsync();
        await OkAsync(idle, "DROP TABLE IF EXISTS mon; CREATE TABLE mon (id int PRIMARY KEY) ENGINE=InnoDB");
        await OkAsync(idle, "START TRANSACTION");
        await OkAsync(idle, "INSERT INTO mon VALUES (1)");
        var sleeping = RunAsync(busy, "SELECT SLEEP(3) AS dude_sleep");
        // InnoDB's transaction table is a cache refreshed at most every 0.1 s, so the open transaction can take a moment to show.
        var sessions = await EventuallyAsync(() => monitor.ListSessionsAsync(Ct), s => s.Any(x => x.Id == busy.SessionId && x.State == "active")
            && s.Any(x => x.Id == idle.SessionId && x.State == "idle in transaction"));
        var self = sessions.Single(s => s.IsCurrent);
        self.Id.ShouldBe(monitor.SessionId);
        self.User.ShouldBe("root");
        self.Database.ShouldBe("shop");
        if (monitor.Server.Supports("performance-schema"))
        {
            self.Application.ShouldBe("dude-monitor");
        }

        var running = sessions.Single(s => s.Id == busy.SessionId);
        running.State.ShouldBe("active");
        running.Query!.ShouldContain("dude_sleep");
        running.QueryStart.ShouldNotBeNull();
        running.WaitEvent.ShouldNotBeNull();
        running.IsCurrent.ShouldBeFalse();
        var waiting = sessions.Single(s => s.Id == idle.SessionId);
        waiting.State.ShouldBe("idle in transaction");
        waiting.TransactionStart.ShouldNotBeNull();
        waiting.QueryStart.ShouldBeNull();
        sessions.ShouldNotContain(s => s.State == "daemon");
        await sleeping;
        await OkAsync(idle, "ROLLBACK");
        await OkAsync(idle, "DROP TABLE mon");
        // InnoDB's information_schema tables are a snapshot refreshed every 0.1 s.
        (await EventuallyAsync(() => monitor.ListSessionsAsync(Ct), s => s.Single(x => x.Id == idle.SessionId).State == "idle"))
            .Single(s => s.Id == idle.SessionId).State.ShouldBe("idle");
    }

    [Fact]
    [Feature("ADMN-0049")]
    public async Task Shows_lock_waits_and_cancels_the_waiting_statement()
    {
        await using var monitor = await server.OpenAsync();
        await using var holder = await server.OpenAsync();
        await using var waiter = await server.OpenAsync();
        await OkAsync(holder, "DROP TABLE IF EXISTS lk; CREATE TABLE lk (id int PRIMARY KEY, v int) ENGINE=InnoDB; INSERT INTO lk VALUES (1, 0)");
        await OkAsync(holder, "START TRANSACTION");
        await OkAsync(holder, "UPDATE lk SET v = 1 WHERE id = 1");
        await OkAsync(waiter, "SET SESSION innodb_lock_wait_timeout = 30");
        var blocked = RunAsync(waiter, "UPDATE lk SET v = 2 WHERE id = 1");
        var sessions = await EventuallyAsync(() => monitor.ListSessionsAsync(Ct), s => s.Single(x => x.Id == waiter.SessionId).BlockedBy.Count > 0);
        sessions.Single(s => s.Id == waiter.SessionId).BlockedBy.ShouldBe([holder.SessionId]);
        var locks = await monitor.ListLocksAsync(Ct);
        var wait = locks.First(l => !l.Granted);
        wait.SessionId.ShouldBe(waiter.SessionId);
        wait.Relation.ShouldBe("shop.lk");
        wait.Database.ShouldBe("shop");
        wait.LockType.ShouldBe("record");
        wait.Mode.ShouldContain("X");
        if (monitor.Server.Supports("data-locks"))
        {
            locks.ShouldContain(l => l.Granted && l.SessionId == holder.SessionId && l.LockType == "table");
        }

        locks.ShouldNotContain(l => l.SessionId == monitor.SessionId);

        (await monitor.CancelQueryAsync(waiter.SessionId, Ct)).ShouldBeTrue();
        var done = (await blocked).OfType<RequestCompleted>().Single();
        done.Succeeded.ShouldBeFalse();
        done.Error!.Code.ShouldBe("1317");
        await OkAsync(holder, "ROLLBACK");
        (await EventuallyAsync(() => monitor.ListLocksAsync(Ct), l => l.All(x => x.SessionId != holder.SessionId))).ShouldNotContain(l => l.SessionId == holder.SessionId);
        await OkAsync(holder, "DROP TABLE lk");
    }

    [Fact]
    [Feature("ADMN-0049")]
    public async Task Terminates_other_sessions()
    {
        await using var monitor = await server.OpenAsync();
        await using var victim = await server.OpenAsync();
        (await monitor.TerminateAsync(victim.SessionId, Ct)).ShouldBeTrue();
        (await RunAsync(victim, "SELECT 1")).OfType<RequestCompleted>().Single().Succeeded.ShouldBeFalse();
        (await monitor.TerminateAsync("999999", Ct)).ShouldBeFalse("no such thread");
        (await monitor.CancelQueryAsync("999999", Ct)).ShouldBeFalse();
    }

    [Fact]
    [Feature("MONI-0040", "ADMN-0063")]
    public async Task Reads_status_counters_and_variables()
    {
        await using var session = await server.OpenAsync();
        await OkAsync(session, "CREATE TABLE IF NOT EXISTS sized (id int) ENGINE=InnoDB");
        var metrics = await session.ReadMetricsAsync(Ct);
        metrics.Single(m => m.Name == "Server connections").Value.ShouldBeGreaterThanOrEqualTo(1);
        metrics.Single(m => m.Name == "Max connections").Value.ShouldBe(60);
        metrics.Single(m => m.Name == "Uptime").Unit.ShouldBe("s");
        metrics.Single(m => m.Name == "Database size").Value.ShouldBeGreaterThan(0);
        await using var nowhere = await server.OpenAsync(server.Settings with { Database = null });
        (await nowhere.ReadMetricsAsync(Ct)).ShouldNotContain(m => m.Name == "Database size");

        await OkAsync(session, "SET SESSION sql_mode = 'ANSI_QUOTES'");
        var settings = await session.ListVariablesAsync(VariableKind.Settings, Ct);
        settings.Single(v => v.Name == "max_connections").Value.ShouldBe("60");
        settings.Single(v => v.Name == "max_connections").Category.ShouldBe("max");
        settings.Single(v => v.Name == "sql_mode" && v.Scope == "session").Value.ShouldBe("ANSI_QUOTES");
        settings.Single(v => v.Name == "sql_mode" && v.Scope == "global").Value.ShouldNotBe("ANSI_QUOTES");
        settings.ShouldNotContain(v => v.Name == "max_connections" && v.Scope == "session", "the same in both scopes");
        var status = await session.ListVariablesAsync(VariableKind.Status, Ct);
        long.Parse(status.First(v => v.Name == "Uptime").Value, CultureInfo.InvariantCulture).ShouldBeGreaterThan(0);
        await OkAsync(session, "DROP TABLE sized");
    }
}

[Collection(MySqlCollection.Name)]
public sealed class MySqlMonitorTests(MySqlFixture server) : MonitorTests(server);

[Collection(MariaDbCollection.Name)]
public sealed class MariaDbMonitorTests(MariaDbFixture server) : MonitorTests(server);

/// <summary>The monitor's row mapping, for the shapes every version returns (no server needed).</summary>
public sealed class MonitorMappingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Maps_process_list_rows_to_sessions()
    {
        var transactions = new Dictionary<long, object?> { [7] = new DateTime(2026, 12, 1, 11, 0, 0), [8] = "not a date", [13] = new MySqlConnector.MySqlDateTime(2026, 12, 1, 10, 0, 0, 0), [14] = new MySqlConnector.MySqlDateTime() };
        object?[][] waits = [[9L, 7L], [9L, 7L], [9L, "3"]];
        var programs = new Dictionary<long, string?> { [9] = "app" };
        var sleeping = MySqlSession.SessionFrom([7L, "u", "h:1", "db", "Sleep", 5L, string.Empty, null], Now, 1, transactions, [], programs);
        sleeping.State.ShouldBe("idle in transaction");
        sleeping.TransactionStart.ShouldBe(new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero));
        sleeping.QueryStart.ShouldBeNull();
        sleeping.WaitEvent.ShouldBeNull();
        sleeping.Application.ShouldBeNull();
        MySqlSession.SessionFrom([8L, "u", "h", null, "Sleep", null, null, null], Now, 1, transactions, [], programs).TransactionStart.ShouldBeNull();
        var query = MySqlSession.SessionFrom([9L, "u", "h", "db", "Query", 3L, "updating", "UPDATE t"], Now, 9, transactions, waits, programs);
        query.State.ShouldBe("active");
        query.QueryStart.ShouldBe(Now.AddSeconds(-3));
        query.WaitEvent.ShouldBe("updating");
        query.BlockedBy.ShouldBe(["7", "3"]);
        query.Application.ShouldBe("app");
        query.IsCurrent.ShouldBeTrue();
        MySqlSession.SessionFrom([10L, "u", "h", null, "Execute", 0L, string.Empty, null], Now, 1, transactions, [], programs).WaitEvent.ShouldBeNull();
        var replication = MySqlSession.SessionFrom(["11", "system user", null, null, "Binlog Dump", "x", null, null], Now, 1, transactions, [], programs);
        replication.State.ShouldBe("binlog dump");
        replication.QueryStart.ShouldBeNull();
        MySqlSession.SessionFrom([12L, null, null, null, null, 0L, null, null], Now, 1, transactions, [], programs).State.ShouldBeEmpty();
        MySqlSession.SessionFrom([13L, "u", "h", null, "Sleep", 0L, null, null], Now, 1, transactions, [], programs).TransactionStart.ShouldBe(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        MySqlSession.SessionFrom([14L, "u", "h", null, "Sleep", 0L, null, null], Now, 1, transactions, [], programs).TransactionStart.ShouldBeNull("a zero date");
    }

    [Fact]
    public void Maps_lock_rows_of_both_generations()
    {
        var modern = MySqlSession.LockFrom([5L, "RECORD", "X,REC_NOT_GAP", "WAITING", "shop", "lk", "UPDATE lk"]);
        modern.ShouldBe(new ServerLock("5", "record", "X,REC_NOT_GAP", false) { Database = "shop", Relation = "shop.lk", Query = "UPDATE lk" });
        var old = MySqlSession.LockFrom([6L, "RECORD", "X", "GRANTED", null, "`shop`.`lk`", null]);
        old.Granted.ShouldBeTrue();
        old.Database.ShouldBe("shop");
        old.Relation.ShouldBe("shop.lk");
        var bare = MySqlSession.LockFrom([6L, "TABLE", "IX", "GRANTED", null, "`lk`", null]);
        bare.Database.ShouldBeNull();
        bare.Relation.ShouldBe("lk");
        MySqlSession.LockFrom([6L, "TABLE", "IX", "GRANTED", null, null, null]).Relation.ShouldBeNull();
    }

    [Fact]
    public void Computes_metrics_from_status_counters()
    {
        MySqlSession.Status([["Uptime", "5"], ["Rpl_status", null], ["uptime", "6"]]).ShouldBe(new Dictionary<string, string> { ["Uptime"] = "6", ["Rpl_status"] = string.Empty });
        var empty = MySqlSession.Metrics(new Dictionary<string, string>(), 151, null);
        empty.Single(m => m.Name == "Buffer pool hit ratio").Value.ShouldBe(100);
        empty.Single(m => m.Name == "Max connections").Value.ShouldBe(151);
        empty.ShouldNotContain(m => m.Name == "Database size");
        var status = new Dictionary<string, string> { ["Innodb_buffer_pool_read_requests"] = "200", ["Innodb_buffer_pool_reads"] = "50", ["Threads_connected"] = "x" };
        var metrics = MySqlSession.Metrics(status, 10, 4096);
        metrics.Single(m => m.Name == "Buffer pool hit ratio").ShouldBe(new ServerMetric("Buffer pool hit ratio", 75, "%") { Group = "I/O" });
        metrics.Single(m => m.Name == "Server connections").Value.ShouldBe(0);
        metrics.Single(m => m.Name == "Database size").Value.ShouldBe(4096);
    }

    [Fact]
    public void Merges_global_and_session_variables()
    {
        var variables = MySqlSession.Variables(
            [["sql_mode", "STRICT"], ["autocommit", "ON"], ["version", null]],
            [["sql_mode", "ANSI"], ["autocommit", "ON"], ["warning_count", "0"]]);
        variables.Select(v => (v.Name, v.Value, v.Scope)).ShouldBe([
            ("autocommit", "ON", "global"), ("sql_mode", "STRICT", "global"), ("sql_mode", "ANSI", "session"), ("version", string.Empty, "global"),
            ("warning_count", "0", "session"),
        ]);
        variables.Single(v => v.Name == "version").Category.ShouldBe("version");
        variables.First(v => v.Name == "sql_mode").Category.ShouldBe("sql");
        MySqlSession.Variables([], [["_odd", null]]).Single().Category.ShouldBe("_odd");
    }
}
