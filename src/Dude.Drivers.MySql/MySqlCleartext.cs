using System.Net;
using System.Net.Sockets;
using Dude.Sdk.Connections;
using Microsoft.Extensions.Logging;

namespace Dude.Drivers.MySql;

/// <summary>When the password may be sent as typed (the mysql_clear_password plugin of PAM and LDAP accounts).</summary>
public enum CleartextPolicy
{
    /// <summary>Never: an account that asks for it cannot sign in.</summary>
    Never,

    /// <summary>Over a connection nobody can read: TLS with a verified certificate, a socket, this computer or an SSH tunnel.</summary>
    Secure,

    /// <summary>Over any connection, an unencrypted one as well (the user confirmed it).</summary>
    Always,
}

/// <summary>
/// The cleartext_password property. MySqlConnector answers mysql_clear_password by itself whenever the connection is a
/// socket, goes to this computer, or is TLS with a verified certificate, and refuses it elsewhere; DUDE adds the two
/// ends: "never" stops the exchange before the password leaves, "always" lets it through an unverified connection.
/// </summary>
public static class MySqlCleartext
{
    public const string Property = "cleartext_password";

    /// <summary>The plugin that sends the password as typed.</summary>
    public const string Plugin = "mysql_clear_password";

    public static CleartextPolicy PolicyOf(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Property(Property)?.Trim().ToLowerInvariant() switch
        {
            null or "" or "never" => CleartextPolicy.Never,
            "secure" => CleartextPolicy.Secure,
            "always" => CleartextPolicy.Always,
            var other => throw new ArgumentException($"cleartext_password is never, secure or always, not '{other}'."),
        };
    }

    /// <summary>
    /// True when MySqlConnector would refuse to send the password in cleartext: TCP to another computer without a TLS
    /// mode that verifies the certificate. "Always" then sends the connection through a relay on this computer.
    /// </summary>
    public static bool NeedsRelay(ConnectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Transport == Transport.Tcp && settings.Tls.Mode is not (TlsMode.VerifyCa or TlsMode.VerifyFull) && !IsLoopback(settings.Host);
    }

    /// <summary>The host is this computer ("localhost" or a loopback address).</summary>
    public static bool IsLoopback(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    /// <summary>The message for an account that signs in with mysql_clear_password while the data source does not allow it.</summary>
    public static string RefusedMessage(string? user) =>
        $"The account {user} signs in with {Plugin} (PAM or LDAP), which sends the password as typed: set the driver property {Property} to \"secure\" or \"always\" to allow it.";

    /// <summary>The message for a refusal of MySqlConnector on a connection that is not secure enough.</summary>
    public static string InsecureMessage(string? user) =>
        $"The account {user} signs in with {Plugin}, which sends the password as typed, and the connection is neither TLS with a verified certificate, a socket nor local: use verify-ca or verify-full, an SSH tunnel, or set {Property} to \"always\".";
}

/// <summary>Thrown before the password is sent when the server asks for it in cleartext and the data source does not allow it.</summary>
public sealed class CleartextRefusedException : Exception
{
    public CleartextRefusedException()
        : this("The server asked for the password in cleartext.")
    {
    }

    public CleartextRefusedException(string message)
        : base(message)
    {
    }

    public CleartextRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Watches MySqlConnector's authentication: it logs the switch to another authentication method before it answers it,
/// so throwing from that log entry stops a cleartext answer before the password leaves this computer.
/// </summary>
internal sealed class MySqlAuthenticationGuard(bool allowCleartext, string? user) : ILoggerFactory, ILogger
{
    /// <summary>MySqlConnector's event for the switch (MySqlConnector.Logging.Log.SwitchingToAuthenticationMethod).</summary>
    internal const string SwitchEvent = "SwitchingToAuthenticationMethod";

    /// <summary>Authentication methods the server asked for, in order.</summary>
    public List<string> Methods { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (eventId.Name != SwitchEvent || state is not IEnumerable<KeyValuePair<string, object?>> values)
        {
            return;
        }

        var method = values.FirstOrDefault(v => v.Key == "AuthenticationMethod").Value as string ?? string.Empty;
        Methods.Add(method);
        if (!allowCleartext && method == MySqlCleartext.Plugin)
        {
            throw new CleartextRefusedException(MySqlCleartext.RefusedMessage(user));
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// A TCP relay on this computer's loopback address to the server: MySqlConnector sees a local connection and sends a
/// cleartext password the user allowed over an unencrypted route. Lives as long as the session.
/// </summary>
internal sealed class MySqlRelay : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _host;
    private readonly int _port;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _pumps = [];
    private readonly Task _accepting;

    private MySqlRelay(string host, int port)
    {
        _host = host;
        _port = port;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _accepting = AcceptAsync();
    }

    /// <summary>The local port to connect to.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public static MySqlRelay Start(string host, int port) => new(host, port);

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                lock (_pumps)
                {
                    _pumps.Add(PumpAsync(client));
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopped.
        }
    }

    private async Task PumpAsync(TcpClient client)
    {
        using var local = client;
        using var server = new TcpClient();
        try
        {
            await server.ConnectAsync(_host, _port, _stop.Token).ConfigureAwait(false);
            var a = local.GetStream();
            var b = server.GetStream();
            using var done = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            await Task.WhenAny(a.CopyToAsync(b, done.Token), b.CopyToAsync(a, done.Token)).ConfigureAwait(false);
            await done.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SocketException or IOException or ObjectDisposedException)
        {
            // The server or the client went away.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        await _accepting.ConfigureAwait(false);
        Task[] pumps;
        lock (_pumps)
        {
            pumps = [.. _pumps];
        }

        await Task.WhenAll(pumps).ConfigureAwait(false);
        _stop.Dispose();
    }
}
