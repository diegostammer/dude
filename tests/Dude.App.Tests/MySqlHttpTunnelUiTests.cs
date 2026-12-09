using Dude.App.ViewModels;
using Dude.Core.Connections;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>A MySQL server reached through DUDE's HTTP tunnel script on a PHP web server that is the only one to reach it.</summary>
[Collection(MySqlUiCollection.Name)]
public class MySqlHttpTunnelUiTests(MySqlUi my)
{
    private const string Token = "mysql-http-tunnel-token-0123456789";

    /// <summary>
    /// Connects, queries and streams rows through the tunnel (the server's address on Docker's bridge is not reachable
    /// from here, so only the tunnel gets there): <paramref name="source"/> is saved with the tunnel, a
    /// console runs <paramref name="query"/> and writes its <paramref name="rows"/> rows to a file.
    /// </summary>
    internal static async Task QueryThroughTunnelAsync(Harness h, PhpTunnelServer php, DataSource source, string token, string query, int rows)
    {
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var u = new User(h);
        var tunnelled = h.Services.DataSources.Save(source with { HttpTunnel = new HttpTunnelSettings { Enabled = true, Url = php.Url } });
        h.Services.Secrets.Set(ConnectionManager.HttpTunnelTokenKey(tunnelled), token);
        var console = h.ViewModel.OpenConsole(tunnelled);
        var answer = await u.RunInConsole(h, "SELECT 40 + 2 AS answer;");
        answer.Results.ShouldNotBeEmpty(string.Join('\n', answer.Output));
        Convert.ToInt32(answer.Results.Last().Rows.Single()[0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(42);
        u.Write(h, console, query);
        var file = Path.Combine(h.Root, "rows.csv");
        dialogs.SaveAs.Enqueue(file);
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunToFile"));
        await Until(() => !console.IsRunning && console.Output.Any(o => o == Dude.App.Localization.Loc.Instance.Format("Console.WrittenToFile", rows, file)), "the rows in the file", 240);
        File.ReadAllLines(file).Length.ShouldBe(rows + 1);
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    [Feature("CONN-0204")]
    public async Task A_mysql_server_only_its_web_server_reaches_is_queried_through_the_http_tunnel()
    {
        await using var php = await PhpTunnelServer.StartAsync(HttpTunnels.Script(Token, [HttpTunnels.Allowed(my.IpAddress, 3306)]), cancellationToken: TestContext.Current.CancellationToken);
        using var h = new Harness();
        var source = my.Add(h, "Behind the web") with { Host = my.IpAddress, Port = 3306 };
        const string Digits = "(SELECT 0 AS n UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9)";
        await QueryThroughTunnelAsync(h, php, source, Token,
            $"SELECT a.n + 10 * b.n + 100 * c.n + 1000 * d.n + 10000 * e.n AS g, REPEAT('x', 200) AS filler FROM {Digits} a, {Digits} b, {Digits} c, {Digits} d, (SELECT 0 AS n UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4) e",
            50_000);
    }
}
