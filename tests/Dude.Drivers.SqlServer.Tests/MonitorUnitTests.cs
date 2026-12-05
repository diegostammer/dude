using Dude.Sdk.Sessions;
using S = Dude.Drivers.SqlServer.SqlServerSession;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>DMV rows into sessions, locks, metrics and variables; message severities and transaction states.</summary>
public sealed class MonitorUnitTests
{
    /// <summary>A row of ListSessionsAsync (17 values).</summary>
    private static object?[] SessionRow(int id, string sessionStatus, string? requestStatus, Action<object?[]>? set = null)
    {
        var r = new object?[17];
        r[0] = (short)id;
        r[1] = "ana";
        r[5] = sessionStatus;
        r[6] = requestStatus;
        r[15] = 0;
        set?.Invoke(r);
        return r;
    }

    [Fact]
    public void Session_states_waits_and_blockers()
    {
        S.SessionFrom(SessionRow(51, "running", "background"), 1).State.ShouldBe("background");
        S.SessionFrom(SessionRow(52, "dormant", null), 1).State.ShouldBe("dormant");
        S.SessionFrom(SessionRow(53, "sleeping", null), 1).State.ShouldBe("idle");
        S.SessionFrom(SessionRow(54, "sleeping", null, r => r[15] = 2), 1).State.ShouldBe("idle in transaction");
        var waiting = S.SessionFrom(SessionRow(55, "running", "suspended", r =>
        {
            r[3] = "box";
            r[9] = new DateTime(2026, 1, 2, 3, 4, 5);
            r[11] = "PAGEIOLATCH_SH";
            r[13] = (short)0;
        }), 55);
        waiting.State.ShouldBe("active");
        waiting.WaitEvent.ShouldBe("PAGEIOLATCH_SH");
        waiting.BlockedBy.ShouldBeEmpty();
        waiting.ClientAddress.ShouldBe("box", "the host name stands in where no network address is known");
        waiting.QueryStart.ShouldBe(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        waiting.IsCurrent.ShouldBeTrue();
        S.SessionFrom(SessionRow(56, "running", "runnable", r => r[11] = string.Empty), 1).WaitEvent.ShouldBeNull();
    }

    [Fact]
    public void Lock_rows()
    {
        var l = S.LockFrom([(short)60, "PAGE", "IX", "WAIT", "shop", null, null]);
        l.SessionId.ShouldBe("60");
        l.LockType.ShouldBe("page");
        l.Mode.ShouldBe("IX");
        l.Granted.ShouldBeFalse();
        l.Relation.ShouldBeNull();
    }

    [Fact]
    public void Metrics_from_counters()
    {
        var empty = S.Metrics(new Dictionary<string, double>(), 100, null, 0, null).ToDictionary(m => m.Name);
        empty["Buffer cache hit ratio"].Value.ShouldBe(100, "no reads yet: nothing missed");
        empty.ShouldNotContainKey("Uptime");
        empty.ShouldNotContainKey("Database size");
        var counters = new Dictionary<string, double> { ["Buffer cache hit ratio"] = 45, ["Buffer cache hit ratio base"] = 50, ["Total Server Memory (KB)"] = 2 };
        var full = S.Metrics(counters, 100, 8192, 3, 60).ToDictionary(m => m.Name);
        full["Buffer cache hit ratio"].Value.ShouldBe(90);
        full["Server memory"].Value.ShouldBe(2048);
        full["Active sessions"].Value.ShouldBe(3);
        full["Uptime"].Value.ShouldBe(60);
        full["Database size"].Value.ShouldBe(8192);
    }

    [Fact]
    public void Counters_and_configuration_as_variables()
    {
        var counter = S.CounterVariable(["SQLServer:Buffer Manager", "Page life expectancy", "", 300L]);
        counter.Name.ShouldBe("Page life expectancy");
        counter.Value.ShouldBe("300");
        counter.Category.ShouldBe("Buffer Manager");
        var named = S.CounterVariable(["Custom", "Data File(s) Size (KB)", "shop", 1024L]);
        named.Name.ShouldBe("Data File(s) Size (KB) [shop]");
        named.Category.ShouldBe("Custom");
        S.CounterVariable(["X:Y", "c", null, 1L]).Name.ShouldBe("c");

        var variables = S.Variables(
            [["max degree of parallelism", "0", "Maximum parallelism", true, true, "4"], ["remote access", "1", "Remote access", false, false, "1"], ["odd", null, null, false, true, null]],
            [["MAXDOP", "0", "1"], ["LEGACY_CARDINALITY_ESTIMATION", "0", null], ["IDENTITY_CACHE", null, null]],
            [["textsize", "2147483647"], ["isolation level", null]]);
        var maxdop = variables.Single(v => v.Name == "max degree of parallelism");
        maxdop.Description.ShouldBe("Maximum parallelism (configured 4, applies after RECONFIGURE or a restart)");
        maxdop.Category.ShouldBe("advanced");
        variables.Single(v => v.Name == "remote access").Description.ShouldBe("Remote access Needs a restart.");
        variables.Single(v => v.Name == "odd").Value.ShouldBeEmpty();
        variables.Single(v => v.Name == "MAXDOP").Description.ShouldBe("On secondary replicas: 1");
        variables.Single(v => v.Name == "LEGACY_CARDINALITY_ESTIMATION").Description.ShouldBeNull();
        variables.Single(v => v.Name == "isolation level").Value.ShouldBeEmpty();
        variables.Single(v => v.Name == "IDENTITY_CACHE").Value.ShouldBeEmpty();
        variables.Select(v => v.Name).ShouldBe(["IDENTITY_CACHE", "isolation level", "LEGACY_CARDINALITY_ESTIMATION", "max degree of parallelism", "MAXDOP", "odd", "remote access", "textsize"]);
    }

    [Fact]
    public void Message_severities_details_and_transaction_states()
    {
        S.Severity(0).ShouldBe(MessageSeverity.Info);
        S.Severity(5).ShouldBe(MessageSeverity.Notice);
        S.Severity(10).ShouldBe(MessageSeverity.Notice);
        S.Severity(11).ShouldBe(MessageSeverity.Error);
        S.Detail(16, 1, 3, null).ShouldBe("Severity 16, state 1, line 3");
        S.Detail(16, 2, 7, "dbo.p").ShouldBe("Severity 16, state 2, line 7, procedure dbo.p");
        S.Status(0, 0).ShouldBe(TransactionStatus.Idle);
        S.Status(1, 1).ShouldBe(TransactionStatus.Active);
        S.Status(2, -1).ShouldBe(TransactionStatus.Failed);
        S.IsolationName(IsolationLevel.ReadCommitted).ShouldBe("READ COMMITTED");
        S.IsolationName(IsolationLevel.Snapshot).ShouldBe("SNAPSHOT");
    }
}
