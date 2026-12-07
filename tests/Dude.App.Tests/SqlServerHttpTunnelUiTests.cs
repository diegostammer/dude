using Avalonia.Headless.XUnit;
using Dude.Core.Connections;

namespace Dude.App.Tests;

/// <summary>A SQL Server reached through DUDE's HTTP tunnel script on a PHP web server that is the only one to reach it.</summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerHttpTunnelUiTests(SqlServerUi ms)
{
    private const string Token = "mssql-http-tunnel-token-0123456789";

    [AvaloniaFact]
    [Feature("CONN-0204")]
    public async Task A_sql_server_only_its_web_server_reaches_is_queried_through_the_http_tunnel()
    {
        await using var php = await PhpTunnelServer.StartAsync(HttpTunnels.Script(Token, [HttpTunnels.Allowed(ms.IpAddress, 1433)]), cancellationToken: TestContext.Current.CancellationToken);
        using var h = new Harness();
        var source = ms.Add(h, "Behind the web") with { Host = ms.IpAddress, Port = 1433 };
        await MySqlHttpTunnelUiTests.QueryThroughTunnelAsync(h, php, source, Token,
            "SELECT TOP (50000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS g, REPLICATE('x', 200) AS filler FROM sys.all_objects a CROSS JOIN sys.all_objects b",
            50_000);
    }
}
