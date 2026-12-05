using Dude.Sdk.Monitoring;
using Dude.Sdk.Sessions;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Sessions, blocking, locks, KILL, counters and configuration from a live server.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MonitorTests(SqlServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lists_sessions_with_their_state_query_blocker_and_transaction()
    {
        await server.AdminAsync("DROP TABLE IF EXISTS dbo.mon_lock; CREATE TABLE dbo.mon_lock (id int PRIMARY KEY, v int); INSERT dbo.mon_lock VALUES (1, 0)", "shop");
        await using var monitor = await server.OpenAsync(server.Settings with { ApplicationName = "dude-monitor" });
        await using var holder = await server.OpenAsync(server.Settings with { ApplicationName = "dude-holder" });
        await using var waiter = await server.OpenAsync(server.Settings with { ApplicationName = "dude-waiter" });
        await OkAsync(holder, "BEGIN TRANSACTION; UPDATE dbo.mon_lock SET v = 1 WHERE id = 1");
        var blocked = Task.Run(async () => await RunAsync(waiter, "UPDATE dbo.mon_lock SET v = 2 WHERE id = 1"), Ct);
        IReadOnlyList<ServerSession> sessions = [];
        for (var i = 0; i < 100 && !sessions.Any(s => s.Id == waiter.SessionId && s.BlockedBy.Count > 0); i++)
        {
            await Task.Delay(100, Ct);
            sessions = await monitor.ListSessionsAsync(Ct);
        }

        var me = sessions.Single(s => s.IsCurrent);
        me.Id.ShouldBe(monitor.SessionId);
        me.Application.ShouldBe("dude-monitor");
        me.State.ShouldBe("active");
        me.User.ShouldBe("sa");
        var holding = sessions.Single(s => s.Id == holder.SessionId);
        holding.State.ShouldBe("idle in transaction");
        holding.TransactionStart.ShouldNotBeNull();
        holding.Query.ShouldNotBeNull("an idle session shows its last statement (here the driver's transaction probe)");
        holding.Database.ShouldBe("shop");
        var waiting = sessions.Single(s => s.Id == waiter.SessionId);
        waiting.State.ShouldBe("active");
        waiting.BlockedBy.ShouldBe([holder.SessionId]);
        waiting.WaitEvent!.ShouldStartWith("LCK_M_X: ");
        waiting.Query!.ShouldContain("mon_lock");
        waiting.QueryStart.ShouldNotBeNull();
        waiting.ClientAddress.ShouldNotBeNullOrEmpty();
        waiting.BackendStart.ShouldNotBeNull();

        var locks = await monitor.ListLocksAsync(Ct);
        var wait = locks.Single(l => l.SessionId == waiter.SessionId && !l.Granted);
        wait.LockType.ShouldBe("key");
        wait.Mode.ShouldBe("X");
        wait.Database.ShouldBe("shop");
        wait.Relation.ShouldBe("dbo.mon_lock");
        locks.ShouldContain(l => l.SessionId == holder.SessionId && l.Granted && l.LockType == "key" && l.Mode == "X");
        locks.ShouldContain(l => l.SessionId == holder.SessionId && l.LockType == "object" && l.Relation == "dbo.mon_lock");
        locks.ShouldNotContain(l => l.SessionId == monitor.SessionId);

        await holder.RollbackAsync(Ct);
        (await blocked).OfType<RequestCompleted>().Single().Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task Kill_ends_another_session_and_cancel_is_not_supported()
    {
        await using var monitor = await server.OpenAsync();
        await using var victim = await server.OpenAsync();
        await Should.ThrowAsync<NotSupportedException>(() => monitor.CancelQueryAsync(victim.SessionId, Ct));
        (await monitor.TerminateAsync(victim.SessionId, Ct)).ShouldBeTrue();
        (await victim.PingAsync(Ct)).ShouldBeFalse();
        (await monitor.TerminateAsync("32000", Ct)).ShouldBeFalse();
    }

    [Fact]
    public async Task Reads_the_dashboard_counters()
    {
        await using var monitor = await server.OpenAsync();
        var metrics = (await monitor.ReadMetricsAsync(Ct)).ToDictionary(m => m.Name);
        metrics["Server connections"].Value.ShouldBeGreaterThanOrEqualTo(1);
        metrics["Max connections"].Value.ShouldBe(32767);
        metrics["Uptime"].Unit.ShouldBe("s");
        metrics["Database size"].Value.ShouldBeGreaterThan(1024 * 1024);
        metrics["Buffer cache hit ratio"].Value.ShouldBeInRange(0, 100);
        metrics["Server memory"].Value.ShouldBeGreaterThan(0);
        metrics["Batch requests"].Group.ShouldBe("Statements");
    }

    [Fact]
    public async Task Lists_configuration_database_scoped_settings_session_options_and_counters()
    {
        await using var monitor = await server.OpenAsync();
        var settings = await monitor.ListVariablesAsync(VariableKind.Settings, Ct);
        var memory = settings.Single(v => v.Name == "max server memory (MB)");
        memory.Scope.ShouldBe("global");
        memory.Category.ShouldBe("advanced");
        memory.Description.ShouldNotBeNullOrEmpty();
        settings.Single(v => v.Name == "remote access").Description!.ShouldEndWith("Needs a restart.");
        settings.Single(v => v.Name == "MAXDOP" && v.Scope == "database").Category.ShouldBe("database scoped configuration");
        settings.Single(v => v.Name == "ansi_nulls" && v.Scope == "session").Value.ShouldBe("SET");
        settings.Single(v => v.Name == "isolation level").Value.ShouldBe("read committed");
        var status = await monitor.ListVariablesAsync(VariableKind.Status, Ct);
        status.ShouldContain(v => v.Name == "User Connections" && v.Category == "General Statistics");
        status.ShouldContain(v => v.Name.StartsWith("Data File(s) Size (KB) [", StringComparison.Ordinal));
    }
}
