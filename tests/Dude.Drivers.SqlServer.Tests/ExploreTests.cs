using Dude.Sdk.Sessions;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

[Collection(SqlServerCollection.Name)]
public sealed class ExploreTests(SqlServerFixture server)
{
    [Fact]
    public async Task Explore()
    {
        await using var session = await server.OpenAsync();
        TestContext.Current.TestOutputHelper!.WriteLine(session.Server.DisplayName + " | " + string.Join(",", session.Server.Features.Order()));
        foreach (var sql in new[]
        {
            "PRINT 'hello'; SELECT 1 AS a; RAISERROR('warn', 10, 1); SELECT 2 AS b; RAISERROR('err', 16, 1); SELECT 3 AS c",
            "CREATE TABLE #t (id int identity primary key, v int, c AS v * 2, rv rowversion); INSERT #t (v) VALUES (1),(2); UPDATE #t SET v = 3; SELECT * FROM #t",
            "SELECT 1/0 AS x",
            "SELEC 1",
            "SELECT * FROM nosuchtable",
            "WAITFOR DELAY '00:00:02'; SELECT 1",
        })
        {
            var events = await RunAsync(session, sql, new ExecutionOptions { TimeoutSeconds = 1 });
            TestContext.Current.TestOutputHelper!.WriteLine("== " + sql);
            foreach (var e in events)
            {
                TestContext.Current.TestOutputHelper!.WriteLine("  " + (e is ResultSetStarted r ? "Result " + string.Join(",", r.Columns.Select(c => $"{c.Name}:{c.TypeName}:{c.Source}:{c.IsKey}:{c.IsGenerated}:{c.IsAutoIncrement}")) : e is RowsChunk ch ? "rows " + string.Join(" | ", ch.Rows.Select(x => string.Join(",", x))) : e.ToString()));
            }
        }
    }
}
