using Dude.App.Services;
using Dude.Core.CloudServices;
using Dude.Testing.Azure;

namespace Dude.App.Tests;

/// <summary>The Azure, Fabric and GitHub end-to-end tests' world: the local stub of the services and its cloud.</summary>
internal static class AzureUi
{
    /// <summary>A custom cloud whose endpoints are the stub's (the stub's router answers them).</summary>
    public static readonly AzureCloud StubCloud = new()
    {
        Name = "Stub",
        Authority = AzureStub.Authority,
        ResourceManager = AzureStub.ArmUrl,
        Graph = AzureStub.Graph,
        Fabric = AzureStub.FabricUrl,
        PowerBi = AzureStub.PowerBiUrl,
        Portal = AzureStub.Portal,
        FabricPortal = AzureStub.FabricPortal,
        SqlSuffix = "database.windows.net",
        OpenSourceSuffix = "database.azure.com",
    };

    /// <summary>
    /// Points the services at the stub: its router for every cloud request, its browser for every page DUDE opens, no
    /// waits between polls. With <paramref name="registered"/>, the stub's cloud and DUDE's applications are already set up.
    /// </summary>
    public static void UseStub(this AppServices s, AzureStub stub, bool registered = true)
    {
        s.CloudHandler = stub.Router;
        s.Launch = url => stub.Browse(url);
        s.CloudDelay = (_, _) => Task.CompletedTask;
        if (registered)
        {
            var accounts = s.Settings.Current.Connectivity.Accounts;
            accounts.Clouds.Add(StubCloud);
            accounts.EntraClientId = AzureStub.ClientId;
            accounts.GitHubClientId = "gh-client";
        }
    }

    /// <summary>Links the stub's next user (setup for tests about something else than signing in).</summary>
    public static Task<LinkedAccount> LinkAsync(this AppServices s) =>
        s.Azure.AddMicrosoftAsync(StubCloud.Name, SignInMethod.DeviceCode, (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);
}

/// <summary>
/// A database server in Azure, standing in for a driver of the same id: its firewall turns clients away (as Azure SQL's
/// error 40615 or PostgreSQL's pg_hba message says) until the stub holds a firewall rule for it; it records the
/// settings each connection was opened with (the token as the password).
/// </summary>
internal sealed class AzureServerDriver(string id, Func<bool> blocked, string address = "203.0.113.7") : Dude.Sdk.Drivers.IDriver
{
    public List<Dude.Sdk.Connections.ConnectionSettings> Opened { get; } = [];

    public Dude.Sdk.Drivers.DriverInfo Info { get; } = new() { Id = id, Name = id switch { "postgresql" => "PostgreSQL", "mysql" => "MySQL", _ => "SQL Server" }, DefaultPort = id == "postgresql" ? 5432 : id == "mysql" ? 3306 : 1433, UrlSchemes = [id] };

    public Dude.Sdk.Dialects.SqlDialect Dialect { get; } = new() { Name = id };

    public Dude.Sdk.Connections.ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

    public string BuildUrl(Dude.Sdk.Connections.ConnectionSettings settings) => id + "://";

    public Task<Dude.Sdk.Sessions.IDbSession> OpenAsync(Dude.Sdk.Connections.ConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        Opened.Add(settings);
        if (blocked())
        {
            throw new Dude.Core.Connections.ConnectionException(id == "postgresql"
                ? $"no pg_hba.conf entry for host \"{address}\", user \"ada@contoso.com\", database \"postgres\", SSL encryption"
                : $"Cannot open server '{settings.Host.Split('.')[0]}' requested by the login. Client with IP address '{address}' is not allowed to access the server.");
        }

        return Task.FromResult<Dude.Sdk.Sessions.IDbSession>(new Session());
    }

    private sealed class Session : Dude.Sdk.Sessions.IDbSession
    {
        public Dude.Sdk.Servers.ServerProfile Server { get; } = new() { Product = "Azure", Version = new Version(12, 0) };

        public string SessionId => "1";

        public bool IsOpen => true;

        public string? CurrentDatabase => "master";

        public string? CurrentSchema => null;

        public Dude.Sdk.Sessions.TransactionMode TransactionMode => Dude.Sdk.Sessions.TransactionMode.Auto;

        public Dude.Sdk.Sessions.TransactionStatus TransactionStatus => Dude.Sdk.Sessions.TransactionStatus.Idle;

        public event EventHandler<Dude.Sdk.Sessions.ServerMessage>? MessageReceived
        {
            add { }
            remove { }
        }

        public async IAsyncEnumerable<Dude.Sdk.Sessions.ExecutionEvent> ExecuteAsync(string sql, Dude.Sdk.Sessions.ExecutionOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new Dude.Sdk.Sessions.RowsAffected(1, "SELECT");
            yield return new Dude.Sdk.Sessions.RequestCompleted(TimeSpan.FromMilliseconds(1), null, false);
        }

        public Task CancelAsync() => Task.CompletedTask;

        public Task<bool> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task SetTransactionModeAsync(Dude.Sdk.Sessions.TransactionMode mode, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetIsolationLevelAsync(Dude.Sdk.Sessions.IsolationLevel level, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task SetCurrentSchemaAsync(string schema, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
