using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Sdk.Drivers;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>SQL Server Browser (SSRP) answers read into instances, and a browser on this machine asked over UDP.</summary>
[Collection(BrowserCollection.Name)]
public sealed class BrowserTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static byte[] Answer(string text)
    {
        var body = Encoding.ASCII.GetBytes(text);
        return [0x05, (byte)(body.Length & 0xFF), (byte)(body.Length >> 8), .. body];
    }

    [Fact]
    [Feature("CONN-0285")]
    public void Answers_list_instances_with_their_port_and_version()
    {
        var servers = SqlServerBrowser.Parse(
            Answer("ServerName;DB1;InstanceName;MSSQLSERVER;IsClustered;No;Version;16.0.1000.6;tcp;1433;;ServerName;DB1;InstanceName;EXPRESS;IsClustered;No;Version;15.0.2000.5;np;\\\\DB1\\pipe\\x;;"
                + "ServerName;DB2;tcp;bad;Odd;;IsClustered;No;;"),
            "10.0.0.5");
        servers.Count.ShouldBe(3);
        servers[0].ShouldBe(servers[0] with { Host = "10.0.0.5", Port = 1433, Name = "DB1", Detail = "SQL Server 16.0.1000.6" });
        servers[0].Properties.ShouldBeEmpty();
        servers[1].Name.ShouldBe(@"DB1\EXPRESS");
        servers[1].Port.ShouldBeNull();
        servers[1].Properties[SqlServerDriver.InstanceName].ShouldBe("EXPRESS", "without a TCP port the instance name finds it");
        servers[2].ShouldBe(servers[2] with { Name = "DB2", Port = null, Detail = "SQL Server" });

        SqlServerBrowser.Parse([0x05, 1], "h").ShouldBeEmpty("too short");
        SqlServerBrowser.Parse([0x04, 0, 0], "h").ShouldBeEmpty("not an answer");
        SqlServerBrowser.Parse([0x05, 200, 0, (byte)'x'], "h").ShouldBeEmpty("the length is cut to what came");
        Should.Throw<ArgumentNullException>(() => SqlServerBrowser.Parse(null!, "h"));
    }

    [Fact]
    [Feature("CONN-0285")]
    public async Task A_browser_on_this_machine_is_asked_and_nothing_listening_ends_the_wait()
    {
        var targets = SqlServerBrowser.Targets;
        var port = SqlServerBrowser.Port;
        try
        {
            // Nobody listens: the broadcast waits its time, this machine refuses at once.
            using (var probe = new UdpClient(0, AddressFamily.InterNetwork))
            {
                SqlServerBrowser.Port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            }

            (await SqlServerBrowser.FindAsync(TimeSpan.FromMilliseconds(300), Ct)).ShouldBeEmpty();

            // A browser answers twice; the instance is listed once.
            using var browser = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            SqlServerBrowser.Port = ((IPEndPoint)browser.Client.LocalEndPoint!).Port;
            SqlServerBrowser.Targets = [IPAddress.Loopback];
            var answering = Task.Run(
                async () =>
                {
                    var request = await browser.ReceiveAsync(Ct);
                    request.Buffer.ShouldBe(new byte[] { 0x02 });
                    var answer = Answer("ServerName;HERE;InstanceName;MSSQLSERVER;Version;17.0.1;tcp;14330;;");
                    await browser.SendAsync(answer, request.RemoteEndPoint, Ct);
                    await browser.SendAsync(answer, request.RemoteEndPoint, Ct);
                },
                Ct);
            IDriver driver = new SqlServerDriver();
            var found = await driver.DiscoverAsync(TimeSpan.FromMilliseconds(800), Ct);
            await answering;
            found.ShouldHaveSingleItem().ShouldBe(found[0] with { Host = "127.0.0.1", Port = 14330, Name = "HERE" });

            // Cancelled by the caller: the cancellation is the caller's.
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(() => SqlServerBrowser.FindAsync(TimeSpan.FromSeconds(5), cancelled.Token));
        }
        finally
        {
            SqlServerBrowser.Targets = targets;
            SqlServerBrowser.Port = port;
        }
    }
}

/// <summary>The browser's port and targets are shared: its tests do not run side by side.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BrowserCollection
{
    public const string Name = "SQL Server Browser";
}
