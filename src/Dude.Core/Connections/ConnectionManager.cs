using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dude.Core.Platform;
using Dude.Core.Secrets;
using Dude.Sdk;
using Dude.Sdk.Connections;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Connections;

/// <summary>The drivers DUDE knows, by id.</summary>
public sealed class DriverRegistry
{
    private readonly Dictionary<string, IDriver> _drivers = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<IDriver> All => _drivers.Values;

    public DriverRegistry Register(IDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        _drivers[driver.Info.Id] = driver;
        return this;
    }

    public IDriver Get(string id) => _drivers.TryGetValue(id, out var driver) ? driver : throw new ConnectionException($"No driver is installed for '{id}'.");

    /// <summary>The dialect of the driver <paramref name="id"/>: Transact-SQL for SQL Server drivers (see <see cref="Sdk.Dialects.SqlDialects.For"/>).</summary>
    public Sdk.Dialects.SqlDialect DialectOf(string id) => Sdk.Dialects.SqlDialects.For(Get(id));

    /// <summary>The driver whose URL schemes accept <paramref name="url"/> (database type auto-detection).</summary>
    public IDriver? ForUrl(string url) => _drivers.Values.FirstOrDefault(d => d.Info.Accepts(url));
}

/// <summary>An open connection: its session, the tunnels it needs, and when it was last used.</summary>
public sealed class Connection : IAsyncDisposable
{
    private readonly ConnectionManager _owner;

    internal Connection(ConnectionManager owner, DataSource source, IDbSession session, IReadOnlyList<ITunnel> tunnels, DateTimeOffset now, SessionRole role = SessionRole.Console)
    {
        _owner = owner;
        Role = role;
        Source = source;
        Session = session;
        Tunnels = tunnels;
        OpenedAt = now;
        LastUsed = now;
        LastPing = now;
    }

    public DataSource Source { get; }

    /// <summary>What the session is for (a tab's work, or the explorer's metadata).</summary>
    public SessionRole Role { get; }

    /// <summary>How many tabs use this connection (more than one when the data source shares sessions).</summary>
    public int Users { get; internal set; } = 1;

    /// <summary>The key under which the connection is shared, or null for a connection of its own.</summary>
    internal string? SharingKey { get; set; }

    public IDbSession Session { get; }

    public IReadOnlyList<ITunnel> Tunnels { get; }

    public DateTimeOffset OpenedAt { get; }

    public DateTimeOffset LastUsed { get; private set; }

    internal DateTimeOffset LastPing { get; set; }

    /// <summary>Messages from the startup script (notices and errors).</summary>
    public List<ServerMessage> StartupMessages { get; } = [];

    /// <summary>The keep-alive found the session dead; the next use reconnects.</summary>
    public bool IsStale { get; internal set; }

    /// <summary>Marks the connection as used now (resets idle timers).</summary>
    public void Touch(DateTimeOffset? now = null) => LastUsed = now ?? DateTimeOffset.UtcNow;

    public ValueTask DisposeAsync() => _owner.CloseAsync(this);
}

/// <summary>What happened to a connection in the background.</summary>
public sealed record ConnectionEvent(Connection Connection, string Kind, string Message)
{
    public const string Lost = "lost";
    public const string IdleDisconnect = "idle-disconnect";
    public const string IdleTransactionWarning = "idle-transaction-warning";
    public const string IdleTransactionRolledBack = "idle-transaction-rolled-back";
}

/// <summary>An SSH tunnel DUDE holds open, the forward it serves and the connections that use it.</summary>
public sealed record TunnelUse(ITunnel Tunnel, string Target, IReadOnlyList<Connection> Connections);

/// <summary>A proxy to use for a connection, with its password (null: none).</summary>
public sealed record ProxyChoice(ProxySettings Proxy, string? Password);

/// <summary>Result of "Test connection", with text the user can copy into a support request.</summary>
public sealed record ConnectionTestResult(bool Succeeded, string Summary, string Diagnostics)
{
    /// <summary>What to check when the test failed (<see cref="ConnectionAdvice"/> ids).</summary>
    public IReadOnlyList<string> Advice { get; init; } = [];
}

/// <summary>How an external client reaches a data source: resolved settings, with the tunnels they need kept open until disposed.</summary>
public sealed class ClientEndpoint(IDriver driver, ConnectionSettings settings, IReadOnlyList<ITunnel> tunnels) : IAsyncDisposable
{
    public IDriver Driver { get; } = driver;

    public ConnectionSettings Settings { get; } = settings;

    public IReadOnlyList<ITunnel> Tunnels { get; } = tunnels;

    public async ValueTask DisposeAsync()
    {
        foreach (var tunnel in Tunnels)
        {
            await tunnel.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Opens data sources: shared profiles, before-connect hooks, tunnels (command, SSH, proxy), credentials, the driver
/// session, transaction defaults, default schema, startup script and after-connect hooks. Keeps sessions alive,
/// disconnects idle ones and rolls back forgotten transactions.
/// </summary>
public sealed class ConnectionManager(
    DriverRegistry drivers,
    CredentialResolver credentials,
    ICommandRunner commands,
    IPlatform platform,
    ISecretStore secrets,
    IEnumerable<ConnectionType>? customTypes = null) : IAsyncDisposable
{
    private readonly List<Connection> _open = [];
    private readonly object _lock = new();
    private readonly Dictionary<string, Connection> _shared = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SharedTunnel> _sshTunnels = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sharing = new(1, 1);
    private readonly SemaphoreSlim _tunnelGate = new(1, 1);

    /// <summary>Asked when an SSH host key is seen for the first time: (host, fingerprint) → trust.</summary>
    public Func<string, string, bool> TrustNewHostKey { get; init; } = (_, _) => false;

    /// <summary>Reports the SSH host key fingerprint seen for hop <c>index</c> of a data source, so a first-use key can be saved on it.</summary>
    public Action<DataSource, int, string>? HostKeySeen { get; init; }

    /// <summary>Asked before connecting a data source that has <see cref="DataSource.ConfirmScriptConnections"/> set, for scripted connects.</summary>
    public Func<DataSource, bool> ConfirmScriptConnection { get; init; } = _ => false;

    /// <summary>Asked before every connect: false stops it (the PIN lock). Unlocked by default.</summary>
    public Func<DataSource, CancellationToken, Task<bool>> Unlock { get; init; } = (_, _) => Task.FromResult(true);

    public SshAgent? Agent { get; init; }

    public SshConfig? SshConfig { get; init; }

    public string? WorkspaceDirectory { get; init; }

    /// <summary>
    /// The known-hosts file the external ssh program records new host keys in (the user's ~/.ssh/known_hosts is read
    /// too); null leaves it to ssh.
    /// </summary>
    public string? KnownHostsFile { get; init; }

    public TimeSpan HookTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Certificate authority files trusted for every connection (the user's security settings), read at connect time.</summary>
    public Func<IReadOnlyList<string>> TrustedCertificates { get; init; } = () => [];

    /// <summary>Whether the operating system's certificate store may be trusted at all (the user's security setting).</summary>
    public Func<bool> UseSystemCertificates { get; init; } = () => true;

    /// <summary>
    /// The proxy to reach a host through when the data source has no proxy (and no tunnel command) of its own: the
    /// global proxy setting. Given the host DUDE connects to first (the database, or the first SSH hop); null connects
    /// directly.
    /// </summary>
    public Func<string, ProxyChoice?> DefaultProxy { get; init; } = _ => null;

    /// <summary>
    /// Asked when an Azure server's firewall turned a connection away (the data source, the block): true when a rule
    /// now lets the client in and the connection is tried once more. Null reports the failure as it is.
    /// </summary>
    public Func<DataSource, CloudServices.FirewallBlock, CancellationToken, Task<bool>>? FirewallBlocked { get; init; }

    /// <summary>The Azure clouds whose servers' firewall refusals are recognised (built-in and registered ones).</summary>
    public Func<IEnumerable<CloudServices.AzureCloud>> AzureClouds { get; init; } = () => CloudServices.AzureCloud.BuiltIns;

    /// <summary>The server aliases a data source's host can name.</summary>
    public Func<IEnumerable<ServerAlias>> Aliases { get; init; } = () => [];

    public IReadOnlyList<Connection> Open
    {
        get
        {
            lock (_lock)
            {
                return [.. _open];
            }
        }
    }

    public event EventHandler<ConnectionEvent>? Background;

    public event EventHandler? OpenChanged;

    public bool IsConnected(Guid dataSourceId) => Open.Any(c => c.Source.Id == dataSourceId);

    /// <summary>The SSH tunnels open now, each with the connections that use it (the tunnel explorer).</summary>
    public IReadOnlyList<TunnelUse> SshTunnels
    {
        get
        {
            lock (_lock)
            {
                return [.. _sshTunnels.Values.Select(t => new TunnelUse(t, t.Target, [.. _open.Where(c => c.Tunnels.Contains(t))]))];
            }
        }
    }

    /// <summary>
    /// Opens a new connection. <paramref name="trusted"/> is false for data sources from an untrusted workspace: then
    /// no command (hooks, password command, tunnel command) may run. <paramref name="scripted"/> marks connects started
    /// by scripts or the command line, which may require confirmation.
    /// </summary>
    /// <remarks>
    /// Per the data source's <see cref="SessionMode"/>, a tab (or, with <see cref="SessionMode.Shared"/>, the explorer
    /// too) may get the connection other tabs already use; disposing it then only lets go of it.
    /// </remarks>
    public async Task<Connection> OpenAsync(DataSource source, DataSourceStore? store = null, bool trusted = true, bool scripted = false, CancellationToken cancellationToken = default, SessionRole role = SessionRole.Console)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.WithActiveVariant();
        if (scripted && source.ConfirmScriptConnections && !ConfirmScriptConnection(source))
        {
            throw new ConnectionException($"{source.Name}: the connection from a script was not confirmed.");
        }

        if (!await Unlock(source, cancellationToken).ConfigureAwait(false))
        {
            throw new ConnectionException($"{source.Name}: DUDE is locked; the PIN was not given.");
        }

        if (SharingKey(source, role) is not { } key)
        {
            return await OpenNewAsync(source, store, trusted, role, cancellationToken).ConfigureAwait(false);
        }

        await _sharing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (_shared.TryGetValue(key, out var existing) && !existing.IsStale && existing.Session.IsOpen)
                {
                    existing.Users++;
                    existing.Touch();
                    return existing;
                }
            }

            var connection = await OpenNewAsync(source, store, trusted, role, cancellationToken).ConfigureAwait(false);
            connection.SharingKey = key;
            lock (_lock)
            {
                _shared[key] = connection;
            }

            return connection;
        }
        finally
        {
            _sharing.Release();
        }
    }

    /// <summary>The key a session is shared under, or null when it gets its own.</summary>
    private static string? SharingKey(DataSource source, SessionRole role) => source.SessionMode switch
    {
        SessionMode.Shared => $"{source.Id:N}|{source.Database}|{source.User}|{source.SessionTemplateName}|{source.VariantName}|all",
        SessionMode.SharedWithIntrospection when role == SessionRole.Console => $"{source.Id:N}|{source.Database}|{source.User}|{source.SessionTemplateName}|{source.VariantName}|tabs",
        _ => null,
    };

    private async Task<Connection> OpenNewAsync(DataSource source, DataSourceStore? store, bool trusted, SessionRole role, CancellationToken cancellationToken, bool retried = false)
    {
        var driver = drivers.Get(source.DriverId);
        var effective = ServerAliases.Apply(FromUrl(Effective(source, store), driver, platform, WorkspaceDirectory), Aliases());
        var variables = new ConnectionVariables(platform, effective, WorkspaceDirectory);
        RequireTrust(effective, trusted);
        await RunHookAsync(effective.Hooks.BeforeConnect, variables, "before-connect", cancellationToken).ConfigureAwait(false);
        var tunnels = new List<ITunnel>();
        IDbSession? session = null;
        try
        {
            var settings = await ResolveAsync(source, effective, variables, driver, tunnels, cancellationToken).ConfigureAwait(false);
            session = await driver.OpenAsync(settings, cancellationToken).ConfigureAwait(false);
            await session.SetTransactionModeAsync(ConnectionTypes.TransactionModeOf(effective, customTypes), cancellationToken).ConfigureAwait(false);
            if (effective.IsolationLevel != IsolationLevel.Default)
            {
                await session.SetIsolationLevelAsync(effective.IsolationLevel, cancellationToken).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(effective.DefaultSchema))
            {
                await session.SetCurrentSchemaAsync(effective.DefaultSchema, cancellationToken).ConfigureAwait(false);
            }

            var connection = new Connection(this, effective, session, tunnels, DateTimeOffset.UtcNow, role);
            if (!string.IsNullOrWhiteSpace(effective.StartupScript))
            {
                await RunStartupScriptAsync(connection, variables.Expand(effective.StartupScript)!, cancellationToken).ConfigureAwait(false);
            }

            await RunHookAsync(effective.Hooks.AfterConnect, variables, "after-connect", cancellationToken).ConfigureAwait(false);
            lock (_lock)
            {
                _open.Add(connection);
            }

            OpenChanged?.Invoke(this, EventArgs.Empty);
            return connection;
        }
        catch (Exception e)
        {
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            foreach (var tunnel in tunnels)
            {
                await tunnel.DisposeAsync().ConfigureAwait(false);
            }

            // An Azure firewall that refused the client: once a rule lets it in, the connection is tried again.
            if (!retried && e is not OperationCanceledException && FirewallBlocked is { } ask
                && CloudServices.AzureFirewall.Blocked(e, effective.Host, AzureClouds()) is { } block
                && await ask(source, block, cancellationToken).ConfigureAwait(false))
            {
                return await OpenNewAsync(source, store, trusted, role, cancellationToken, retried: true).ConfigureAwait(false);
            }

            // Driver and network failures (unreachable server, refused login) reach callers as one exception type.
            if (e is ConnectionException or OperationCanceledException)
            {
                throw e.Rethrow();
            }

            throw new ConnectionException(e.Message, e);
        }
    }

    /// <summary>
    /// The settings an external client (pg_dump, psql, …) needs to reach the data source: tunnels are opened and the
    /// password resolved as for a connection, but no session is opened. Dispose the endpoint to close the tunnels.
    /// </summary>
    public async Task<ClientEndpoint> OpenEndpointAsync(DataSource source, DataSourceStore? store = null, bool trusted = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.WithActiveVariant();
        var effective = ServerAliases.Apply(Effective(source, store), Aliases());
        var variables = new ConnectionVariables(platform, effective, WorkspaceDirectory);
        RequireTrust(effective, trusted);
        var driver = drivers.Get(effective.DriverId);
        await RunHookAsync(effective.Hooks.BeforeConnect, variables, "before-connect", cancellationToken).ConfigureAwait(false);
        var tunnels = new List<ITunnel>();
        try
        {
            return new ClientEndpoint(driver, await ResolveAsync(source, effective, variables, driver, tunnels, cancellationToken).ConfigureAwait(false), tunnels);
        }
        catch (Exception e)
        {
            foreach (var tunnel in tunnels)
            {
                await tunnel.DisposeAsync().ConfigureAwait(false);
            }

            throw e.Rethrow();
        }
    }

    /// <summary>Opens the data source's tunnels (adding them to <paramref name="tunnels"/>) and resolves its password into driver settings.</summary>
    private async Task<ConnectionSettings> ResolveAsync(DataSource source, DataSource effective, ConnectionVariables variables, IDriver driver, List<ITunnel> tunnels, CancellationToken cancellationToken)
    {
        var host = variables.Expand(effective.Host)!;
        var port = effective.Port ?? driver.Info.DefaultPort;
        if (effective.Tunnel.Enabled)
        {
            var tunnel = await Tunnels.StartCommandAsync(effective.Tunnel, commands, variables, cancellationToken).ConfigureAwait(false);
            tunnels.Add(tunnel);
            (host, port) = (tunnel.Host, tunnel.Port);
        }
        else if (effective.Ssh.Enabled)
        {
            var tunnel = await SshTunnelAsync(source, effective, variables, host, port, cancellationToken).ConfigureAwait(false);
            tunnels.Add(tunnel);
            (host, port) = (tunnel.Host, tunnel.Port);
        }
        else if (effective.HttpTunnel.Enabled)
        {
            var tunnel = await HttpTunnels.OpenAsync(HttpRequest(source, effective, variables), host, port, cancellationToken).ConfigureAwait(false);
            tunnels.Add(tunnel);
            (host, port) = (tunnel.Host, tunnel.Port);
        }
        else if (ProxyFor(source, effective, effective.Transport == Transport.Socket ? null : host) is var proxy && proxy.Proxy.Kind != ProxyKind.None)
        {
            var tunnel = Tunnels.OpenProxy(proxy.Proxy, proxy.Password, host, port);
            tunnels.Add(tunnel);
            (host, port) = (tunnel.Host, tunnel.Port);
        }

        var (probeHost, probePort) = (host, port);
        Func<CancellationToken, Task>? reachable = effective.Transport == Transport.Socket && tunnels.Count == 0
            ? null
            : token => ReachableAsync(probeHost, probePort, effective.ConnectTimeoutSeconds, token);
        var settings = Settings(effective, variables, host, port, null, tunnels.Count > 0);
        if (driver.CannotConnectHere(settings) is { } why)
        {
            throw new ConnectionException($"{source.Name}: {why}");
        }

        var password = await credentials.ResolveAsync(effective, effective.PasswordSource, effective.User, variables, cancellationToken, reachable).ConfigureAwait(false);
        return settings with { Password = password };
    }

    /// <summary>Opens and closes a connection, collecting what happened for the "Test connection" dialog.</summary>
    public async Task<ConnectionTestResult> TestAsync(DataSource source, DataSourceStore? store = null, bool trusted = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.WithActiveVariant();
        var clock = Stopwatch.StartNew();
        var log = new StringBuilder();
        log.AppendLine(CultureInfo.InvariantCulture, $"DUDE connection test, {DateTimeOffset.UtcNow:u}");
        log.AppendLine(CultureInfo.InvariantCulture, $"Data source: {source.Name} ({source.DriverId}) {source.User}@{source.Host}:{source.Port}/{source.Database}");
        log.AppendLine(CultureInfo.InvariantCulture, $"OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}; .NET {Environment.Version}");
        try
        {
            ConnectionTestResult result;
            await using (var connection = await OpenNewAsync(source, store, trusted, SessionRole.Console, cancellationToken).ConfigureAwait(false))
            {
                foreach (var tunnel in connection.Tunnels)
                {
                    log.AppendLine(CultureInfo.InvariantCulture, $"Tunnel: {tunnel.Description}");
                }

                var server = connection.Session.Server;
                log.AppendLine(CultureInfo.InvariantCulture, $"Server: {server.DisplayName}");
                foreach (var (key, value) in server.Settings.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    log.AppendLine(CultureInfo.InvariantCulture, $"  {key} = {value}");
                }

                log.AppendLine(CultureInfo.InvariantCulture, $"Connected in {clock.ElapsedMilliseconds} ms.");
                result = new ConnectionTestResult(true, $"Connected to {server.DisplayName} in {clock.ElapsedMilliseconds} ms.", log.ToString());
            }

            return result;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.AppendLine(CultureInfo.InvariantCulture, $"Failed after {clock.ElapsedMilliseconds} ms: {e.GetType().Name}: {e.Message}");
            for (var inner = e.InnerException; inner is not null; inner = inner.InnerException)
            {
                log.AppendLine(CultureInfo.InvariantCulture, $"  caused by {inner.GetType().Name}: {inner.Message}");
            }

            return new ConnectionTestResult(false, e.Message, log.ToString()) { Advice = ConnectionAdvice.For(e) };
        }
    }

    public async Task DisconnectAsync(Guid dataSourceId)
    {
        foreach (var connection in Open.Where(c => c.Source.Id == dataSourceId))
        {
            await CloseAsync(connection, force: true).ConfigureAwait(false);
        }
    }

    public async Task DisconnectAllAsync()
    {
        foreach (var connection in Open)
        {
            await CloseAsync(connection, force: true).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Background housekeeping, run periodically: keep-alive pings (marking dead sessions stale), idle disconnects,
    /// and rollback of transactions left idle (warning at half the limit first).
    /// </summary>
    public async Task TickAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        foreach (var connection in Open)
        {
            var source = connection.Source;
            var idleLimit = ConnectionTypes.IdleDisconnectMinutesOf(source, customTypes);
            if (idleLimit > 0 && now - connection.LastUsed >= TimeSpan.FromMinutes(idleLimit))
            {
                Background?.Invoke(this, new ConnectionEvent(connection, ConnectionEvent.IdleDisconnect, $"{source.Name} was idle for {idleLimit} minutes and was disconnected."));
                await CloseAsync(connection, force: true).ConfigureAwait(false);
                continue;
            }

            var transactionLimit = ConnectionTypes.IdleTransactionMinutesOf(source, customTypes);
            if (transactionLimit > 0 && connection.Session.TransactionStatus != TransactionStatus.Idle)
            {
                var idle = now - connection.LastUsed;
                if (idle >= TimeSpan.FromMinutes(transactionLimit))
                {
                    await connection.Session.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    Background?.Invoke(this, new ConnectionEvent(connection, ConnectionEvent.IdleTransactionRolledBack, $"{source.Name}: the open transaction was idle for {transactionLimit} minutes and was rolled back."));
                }
                else if (idle >= TimeSpan.FromMinutes(transactionLimit / 2.0))
                {
                    Background?.Invoke(this, new ConnectionEvent(connection, ConnectionEvent.IdleTransactionWarning, $"{source.Name}: the open transaction will be rolled back after {transactionLimit} idle minutes."));
                }
            }

            if (source.KeepAliveSeconds > 0 && now - connection.LastPing >= TimeSpan.FromSeconds(source.KeepAliveSeconds))
            {
                connection.LastPing = now;
                var alive = connection.Tunnels.All(t => t.IsAlive) && await connection.Session.PingAsync(cancellationToken).ConfigureAwait(false);
                if (!alive && !connection.IsStale)
                {
                    connection.IsStale = true;
                    Background?.Invoke(this, new ConnectionEvent(connection, ConnectionEvent.Lost, $"{source.Name}: the connection was lost; it reconnects on next use."));
                }
            }
        }
    }

    /// <summary>Replaces a stale connection with a fresh one to the same data source (invalidate and reconnect).</summary>
    public async Task<Connection> ReconnectAsync(Connection connection, DataSourceStore? store = null, bool trusted = true, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await CloseAsync(connection).ConfigureAwait(false);
        return await OpenAsync(connection.Source, store, trusted, false, cancellationToken, connection.Role).ConfigureAwait(false);
    }

    /// <summary>Lets go of a connection: closes it when nobody else uses it (or always, with <paramref name="force"/>).</summary>
    internal async ValueTask CloseAsync(Connection connection, bool force = false)
    {
        lock (_lock)
        {
            if (!_open.Contains(connection))
            {
                return;
            }

            if (connection.Users > 1 && !force)
            {
                connection.Users--;
                return;
            }

            _open.Remove(connection);
            if (connection.SharingKey is { } key && _shared.TryGetValue(key, out var shared) && shared == connection)
            {
                _shared.Remove(key);
            }
        }

        var variables = new ConnectionVariables(platform, connection.Source, WorkspaceDirectory);
        await RunHookAsync(connection.Source.Hooks.BeforeDisconnect, variables, "before-disconnect", CancellationToken.None, failQuietly: true).ConfigureAwait(false);
        await connection.Session.DisposeAsync().ConfigureAwait(false);
        foreach (var tunnel in connection.Tunnels)
        {
            await tunnel.DisposeAsync().ConfigureAwait(false);
        }

        await RunHookAsync(connection.Source.Hooks.AfterDisconnect, variables, "after-disconnect", CancellationToken.None, failQuietly: true).ConfigureAwait(false);
        OpenChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync() => await DisconnectAllAsync().ConfigureAwait(false);

    /// <summary>
    /// An SSH tunnel to <paramref name="host"/>:<paramref name="port"/>: the one already open with the same SSH settings
    /// and target, or a new one (DUDE's client, or the external ssh/plink program).
    /// </summary>
    private async Task<ITunnel> SshTunnelAsync(DataSource original, DataSource effective, ConnectionVariables variables, string host, int port, CancellationToken cancellationToken)
    {
        var proxy = ProxyFor(original, effective, effective.Ssh.Hops.FirstOrDefault()?.Host ?? host);
        var key = $"{System.Text.Json.JsonSerializer.Serialize(effective.Ssh)}|{System.Text.Json.JsonSerializer.Serialize(proxy.Proxy)}|{host}:{port}";
        await _tunnelGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_lock)
            {
                if (_sshTunnels.TryGetValue(key, out var open) && open.IsAlive)
                {
                    open.Users++;
                    return open;
                }
            }

            var tunnel = effective.Ssh.Client == SshClientKind.BuiltIn
                ? await Tunnels.OpenSshAsync(SshRequest(original, effective, proxy), host, port, cancellationToken).ConfigureAwait(false)
                : await Tunnels.StartCommandAsync(
                    ExternalSsh.Command(effective.Ssh, host, port, i => secrets.Get(original.SshSecretKey(i)), platform.HomeDirectory, KnownHostsFile),
                    commands, variables, cancellationToken, effective.Ssh.LocalPort).ConfigureAwait(false);
            var shared = new SharedTunnel(this, key, tunnel, $"{host}:{port}");
            lock (_lock)
            {
                _sshTunnels[key] = shared;
            }

            return shared;
        }
        finally
        {
            _tunnelGate.Release();
        }
    }

    private async ValueTask ReleaseAsync(SharedTunnel tunnel)
    {
        lock (_lock)
        {
            if (--tunnel.Users > 0)
            {
                return;
            }

            if (_sshTunnels.TryGetValue(tunnel.Key, out var current) && current == tunnel)
            {
                _sshTunnels.Remove(tunnel.Key);
            }
        }

        await tunnel.Inner.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>An SSH tunnel used by several connections; the last one to let go closes it.</summary>
    private sealed class SharedTunnel(ConnectionManager owner, string key, ITunnel inner, string target) : ITunnel
    {
        public string Key => key;

        public ITunnel Inner => inner;

        public string Target => target;

        public int Users { get; set; } = 1;

        public string Host => inner.Host;

        public int Port => inner.Port;

        public bool IsAlive => inner.IsAlive;

        public string Description => inner.Description;

        public ValueTask DisposeAsync() => owner.ReleaseAsync(this);
    }

    /// <summary>
    /// Fails at once when nothing listens on <paramref name="host"/>:<paramref name="port"/> (refused), or when it does not
    /// answer within the connect timeout (15 seconds when none is set).
    /// </summary>
    internal static async Task ReachableAsync(string host, int port, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var seconds = timeoutSeconds > 0 ? timeoutSeconds : 15;
        using var client = new System.Net.Sockets.TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (System.Net.Sockets.SocketException e)
        {
            throw new ConnectionException($"Cannot reach {host}:{port}: {e.Message}", e);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConnectionException($"{host}:{port} did not answer within {seconds} seconds.");
        }
    }

    /// <summary>Key of the proxy password of a data source in the secret store.</summary>
    public static string ProxySecretKey(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return $"{source.SecretPrefix}:proxy";
    }

    /// <summary>
    /// A data source in "URL only" mode with its URL read into the server fields (host, port, database, socket, TLS
    /// and properties; the data source's own properties win). The user comes from the URL when the data source has none.
    /// </summary>
    public static DataSource FromUrl(DataSource source, IDriver driver, IPlatform platform, string? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(driver);
        if (string.IsNullOrWhiteSpace(source.Url))
        {
            return source;
        }

        ConnectionSettings url;
        try
        {
            url = driver.ParseUrl(new ConnectionVariables(platform, source, workspace).Expand(source.Url.Trim())!);
        }
        catch (FormatException e)
        {
            throw new ConnectionException($"{source.Name}: the URL cannot be read: {e.Message}", e);
        }

        var properties = new Dictionary<string, string>(url.Properties.ToDictionary(), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source.Properties)
        {
            properties[key] = value;
        }

        return source with
        {
            Transport = url.Transport,
            Host = url.Host,
            Port = url.Port,
            SocketPath = url.SocketPath,
            Database = url.Database,
            User = source.User ?? url.User,
            Tls = url.Tls,
            ConnectTimeoutSeconds = url.ConnectTimeoutSeconds,
            Properties = properties,
        };
    }

    /// <summary>Key of the token of a data source's HTTP tunnel in the secret store.</summary>
    public static string HttpTunnelTokenKey(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return $"{source.SecretPrefix}:http-tunnel:token";
    }

    /// <summary>Key of the HTTP authentication password of a data source's HTTP tunnel in the secret store.</summary>
    public static string HttpTunnelPasswordKey(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return $"{source.SecretPrefix}:http-tunnel:password";
    }

    /// <summary>
    /// Asks the HTTP tunnel script of a data source whether it can reach the database server (the "Test tunnel"
    /// button): returns the script's PHP version, or throws a <see cref="ConnectionException"/> saying what failed.
    /// </summary>
    public async Task<string> CheckHttpTunnelAsync(DataSource source, DataSourceStore? store = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        source = source.WithActiveVariant();
        var effective = ServerAliases.Apply(Effective(source, store), Aliases());
        var variables = new ConnectionVariables(platform, effective, WorkspaceDirectory);
        var port = effective.Port ?? drivers.Get(effective.DriverId).Info.DefaultPort;
        return await HttpTunnels.CheckAsync(HttpRequest(source, effective, variables), variables.Expand(effective.Host)!, port, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The HTTP tunnel of a data source with its secrets, and the proxy for its requests (its own, else the default for the web server).</summary>
    private HttpTunnelRequest HttpRequest(DataSource original, DataSource effective, ConnectionVariables variables)
    {
        var settings = effective.HttpTunnel with { Url = variables.Expand(effective.HttpTunnel.Url)! };
        var server = Uri.TryCreate(settings.Url.Trim(), UriKind.Absolute, out var url) ? url.Host : settings.Url;
        var proxy = ProxyFor(original, effective, server);
        return new HttpTunnelRequest
        {
            Settings = settings,
            Token = secrets.Get(HttpTunnelTokenKey(original)),
            Password = secrets.Get(HttpTunnelPasswordKey(original)),
            Proxy = proxy.Proxy,
            ProxyPassword = proxy.Password,
            Timeout = TimeSpan.FromSeconds(effective.ConnectTimeoutSeconds > 0 ? effective.ConnectTimeoutSeconds : 15),
        };
    }

    /// <summary>Key of the password of a data source's TLS client key in the secret store.</summary>
    public static string TlsKeySecretKey(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return $"{source.SecretPrefix}:tls-key";
    }

    /// <summary>The data source with its shared network and credential profiles applied.</summary>
    public static DataSource Effective(DataSource source, DataSourceStore? store)
    {
        ArgumentNullException.ThrowIfNull(source);
        var effective = source;
        if (store?.NetworkProfile(source.NetworkProfileId) is { } network)
        {
            // The profile covers the whole route: the data source's own HTTP tunnel is not used with it.
            effective = effective with { Ssh = network.Ssh, Proxy = network.Proxy, Tunnel = network.Tunnel, HttpTunnel = new() };
        }

        if (store?.CredentialProfile(source.CredentialProfileId) is { } credential)
        {
            effective = effective with { User = credential.User ?? effective.User, PasswordSource = credential.PasswordSource };
        }

        return effective;
    }

    private static void RequireTrust(DataSource source, bool trusted)
    {
        var commands = new[] { source.Hooks.BeforeConnect, source.Hooks.AfterConnect, source.Hooks.BeforeDisconnect, source.Hooks.AfterDisconnect }
            .Any(h => !string.IsNullOrWhiteSpace(h)) || source.PasswordSource == PasswordSource.Command || source.Tunnel.Enabled;
        if (!trusted && commands)
        {
            throw new ConnectionException($"{source.Name} runs commands when connecting, and its workspace is not trusted. Trust the workspace to connect.");
        }
    }

    /// <summary>The data source's own proxy, else the default proxy for <paramref name="target"/> (none for a local socket).</summary>
    private ProxyChoice ProxyFor(DataSource original, DataSource effective, string? target) =>
        effective.Proxy.Kind != ProxyKind.None || target is null || DefaultProxy(target) is not { } fallback
            ? new ProxyChoice(effective.Proxy, secrets.Get(ProxySecretKey(original)))
            : fallback;

    private SshTunnelRequest SshRequest(DataSource original, DataSource effective, ProxyChoice proxy) => new()
    {
        Settings = effective.Ssh,
        Secret = (_, index) => secrets.Get(original.SshSecretKey(index)),
        Agent = Agent,
        Config = SshConfig,
        HomeDirectory = platform.HomeDirectory,
        TrustNewHostKey = TrustNewHostKey,
        HostKeySeen = HostKeySeen is null ? null : (index, fingerprint) => HostKeySeen(original, index, fingerprint),
        Proxy = proxy.Proxy,
        ProxyPassword = proxy.Password,
    };

    private ConnectionSettings Settings(DataSource source, ConnectionVariables variables, string host, int port, string? password, bool tunneled)
    {
        string? Path(string? value) => variables.Expand(value) is { } expanded && expanded.StartsWith('~') ? platform.HomeDirectory + expanded[1..] : variables.Expand(value);
        var properties = source.Properties.ToDictionary(p => p.Key, p => variables.Expand(p.Value)!, StringComparer.OrdinalIgnoreCase);
        if (source.PasswordSource == PasswordSource.AzureEntra && source.DriverId == "sqlserver")
        {
            // The token DUDE got is the session's access token, not a SQL login's password.
            properties.TryAdd("authentication", "entra-token");
        }

        return new ConnectionSettings
        {
            DriverId = source.DriverId,
            Transport = tunneled ? Transport.Tcp : source.Transport,
            Host = host,
            Port = port,
            SocketPath = Path(source.SocketPath),
            Database = variables.Expand(source.Database),
            User = variables.Expand(source.User),
            Password = password,
            Tls = source.Tls with
            {
                RootCertificate = Path(source.Tls.RootCertificate),
                ClientCertificate = Path(source.Tls.ClientCertificate),
                ClientKey = Path(source.Tls.ClientKey),
                ClientKeyPassword = source.Tls.ClientKeyPassword ?? secrets.Get(TlsKeySecretKey(source)),
                TrustedCertificates = [.. TrustedCertificates().Select(Path).OfType<string>()],
                UseSystemTrustStore = source.Tls.UseSystemTrustStore && UseSystemCertificates(),
            },
            ConnectTimeoutSeconds = source.ConnectTimeoutSeconds,
            CommandTimeoutSeconds = source.QueryTimeoutSeconds,
            ApplicationName = source.SendApplicationName ? new ConnectionSettings { DriverId = source.DriverId }.ApplicationName : null,
            Properties = properties,
        };
    }

    private static async Task RunStartupScriptAsync(Connection connection, string script, CancellationToken cancellationToken)
    {
        await foreach (var e in connection.Session.ExecuteAsync(script, new ExecutionOptions { MaxRows = 1 }, cancellationToken).ConfigureAwait(false))
        {
            switch (e)
            {
                case MessageEvent m:
                    connection.StartupMessages.Add(m.Message);
                    break;
                case RequestCompleted { Error: { } error }:
                    connection.StartupMessages.Add(error);
                    break;
            }
        }
    }

    private async Task RunHookAsync(string? hook, ConnectionVariables variables, string stage, CancellationToken cancellationToken, bool failQuietly = false)
    {
        if (string.IsNullOrWhiteSpace(hook))
        {
            return;
        }

        var result = await commands.RunAsync(variables.Expand(hook)!, HookTimeout, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && !failQuietly)
        {
            throw new ConnectionException($"The {stage} command failed (exit code {result.ExitCode}): {result.Error}".TrimEnd());
        }
    }
}
