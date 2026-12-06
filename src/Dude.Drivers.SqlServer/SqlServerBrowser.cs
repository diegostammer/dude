using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// Finds SQL Server instances through the SQL Server Browser service (SSRP, MC-SQLR): a request to every browser on
/// the local network (a broadcast) and to this machine, and the instances each one lists with their version and TCP port.
/// </summary>
public static class SqlServerBrowser
{
    /// <summary>CLNT_BCAST_EX: asks a browser for every instance it knows.</summary>
    private const byte Request = 0x02;

    /// <summary>SVR_RESP: the start of an answer.</summary>
    private const byte Response = 0x05;

    /// <summary>The browser's UDP port (1434); another one for browsers moved elsewhere.</summary>
    public static int Port { get; set; } = 1434;

    /// <summary>Where requests go: the local network (broadcast) and this machine.</summary>
    public static IReadOnlyList<IPAddress> Targets { get; set; } = [IPAddress.Broadcast, IPAddress.Loopback];

    /// <summary>The instances that answer within <paramref name="wait"/>, each once.</summary>
    public static async Task<IReadOnlyList<DiscoveredServer>> FindAsync(TimeSpan wait, CancellationToken cancellationToken = default)
    {
        var answers = await Task.WhenAll(Targets.Select(t => AskAsync(t, wait, cancellationToken))).ConfigureAwait(false);
        return [.. answers.SelectMany(a => a).DistinctBy(s => (s.Host, s.Name))];
    }

    /// <summary>
    /// Asks one address and reads the answers until <paramref name="wait"/> is over. A single machine is asked on a
    /// connected socket, so nothing listening there ends its wait at once (the refusal comes back as an error).
    /// </summary>
    private static async Task<IReadOnlyList<DiscoveredServer>> AskAsync(IPAddress target, TimeSpan wait, CancellationToken cancellationToken)
    {
        var found = new List<DiscoveredServer>();
        using var udp = new UdpClient(target.AddressFamily);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(wait);
        try
        {
            if (target.Equals(IPAddress.Broadcast))
            {
                udp.EnableBroadcast = true;
                await udp.SendAsync(new[] { Request }, new IPEndPoint(target, Port), timeout.Token).ConfigureAwait(false);
            }
            else
            {
                udp.Connect(target, Port);
                await udp.SendAsync(new[] { Request }, timeout.Token).ConfigureAwait(false);
            }

            while (true)
            {
                var answer = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                found.AddRange(Parse(answer.Buffer, answer.RemoteEndPoint.Address.ToString()));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The wait is over.
        }
        catch (SocketException)
        {
            // Nobody listens there, or the network takes no broadcasts.
        }

        return found;
    }

    /// <summary>
    /// The instances of a browser's answer: "ServerName;X;InstanceName;Y;IsClustered;No;Version;16.0.1000.6;tcp;1433;;"
    /// for each, after the answer's type and length. Anything else is no answer.
    /// </summary>
    public static IReadOnlyList<DiscoveredServer> Parse(byte[] answer, string host)
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (answer.Length < 3 || answer[0] != Response)
        {
            return [];
        }

        var text = Encoding.ASCII.GetString(answer, 3, Math.Min(answer[1] | (answer[2] << 8), answer.Length - 3));
        var servers = new List<DiscoveredServer>();
        foreach (var entry in text.Split(";;", StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(';');
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i + 1 < parts.Length; i += 2)
            {
                values[parts[i]] = parts[i + 1];
            }

            if (!values.TryGetValue("ServerName", out var server))
            {
                continue;
            }

            var instance = values.GetValueOrDefault("InstanceName") ?? string.Empty;
            var named = instance.Length > 0 && !instance.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase);
            int? port = values.TryGetValue("tcp", out var tcp) && int.TryParse(tcp, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
            servers.Add(new DiscoveredServer(host, port, named ? $@"{server}\{instance}" : server, $"SQL Server {values.GetValueOrDefault("Version")}".TrimEnd())
            {
                Properties = named && port is null ? new Dictionary<string, string> { [SqlServerDriver.InstanceName] = instance } : new Dictionary<string, string>(),
            });
        }

        return servers;
    }
}
