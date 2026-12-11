using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Core.Connections;

namespace Dude.Core.Tests;

/// <summary>The HTTP tunnel against a script that answers in an order a real web server only sometimes does.</summary>
public class HttpTunnelScriptTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// A stand-in for DUDE's tunnel script (base64 mode): it accepts the target, holds the request that opens a
    /// connection until the relay closes it, and answers the receives as the script does for a database server that
    /// sends three bytes and ends the connection: nothing yet ("wait"), the bytes ("data"), then "closed".
    /// </summary>
    private sealed class ClosingScript : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _receives;

        public ClosingScript()
        {
            Url = $"http://127.0.0.1:{Tunnels.FreePort()}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = ServeAsync();
        }

        public string Url { get; }

        /// <summary>Completes when the relay tells the script to close the connection.</summary>
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = AnswerAsync(context);
            }
        }

        private async Task AnswerAsync(HttpListenerContext context)
        {
            try
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var form = (await reader.ReadToEndAsync()).Split('&').Select(f => f.Split('=', 2)).ToDictionary(f => Uri.UnescapeDataString(f[0]), f => Uri.UnescapeDataString(f[1].Replace('+', ' ')));
                string answer;
                var data = string.Empty;
                switch (form["a"])
                {
                    case "check":
                        answer = "ok 8.3";
                        break;
                    case "open":
                        _opened.TrySetResult();
                        await Closed.Task; // the connection on the web server lasts until the relay closes it
                        answer = "ok";
                        break;
                    case "recv":
                        await _opened.Task;
                        (answer, data) = Interlocked.Increment(ref _receives) switch
                        {
                            1 => ("wait 0", string.Empty),
                            2 => ("data 3", Convert.ToBase64String("abc"u8)),
                            _ => ("closed 3", string.Empty),
                        };
                        break;
                    default:
                        if (form["a"] == "close")
                        {
                            Closed.TrySetResult();
                        }

                        answer = "ok";
                        break;
                }

                var body = Encoding.ASCII.GetBytes($"DUDE {answer}\n{data}");
                await context.Response.OutputStream.WriteAsync(body);
                context.Response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The relay gave up on that request (the open one, cancelled once the connection ended).
            }
        }
    }

    [Fact]
    [Feature("CONN-0204")]
    public async Task A_connection_the_script_reports_closed_ends_while_the_request_that_opened_it_still_runs()
    {
        using var script = new ClosingScript();
        var request = new HttpTunnelRequest { Settings = new HttpTunnelSettings { Enabled = true, Url = script.Url, Base64 = true }, Token = "token" };
        await using var tunnel = await HttpTunnels.OpenAsync(request, "db", 5432, Ct);
        using var client = new TcpClient();
        await client.ConnectAsync(tunnel.Host, tunnel.Port, Ct);

        // The database server's bytes arrive, then it ends the connection: the local one ends, the script is told to
        // close it, and the tunnel stays for the next connection.
        using var received = new MemoryStream();
        await client.GetStream().CopyToAsync(received, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        received.ToArray().ShouldBe("abc"u8.ToArray());
        await script.Closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        tunnel.IsAlive.ShouldBeTrue();
    }
}
