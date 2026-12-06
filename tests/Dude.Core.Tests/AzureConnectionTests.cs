using Azure.Core;
using Dude.Core.CloudServices;
using Dude.Core.Connections;
using Dude.Core.Connections.Cloud;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

/// <summary>Connections that sign in with a linked account, and the firewall prompt when an Azure server turns the client away.</summary>
public class AzureConnectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NoCommands : ICommandRunner
    {
        public Task<CommandResult> RunAsync(string command, TimeSpan timeout, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IRunningCommand Start(string command, Action<string> onOutput) => throw new NotSupportedException();
    }

    private sealed class Credential : TokenCredential
    {
        public List<string> Scopes { get; } = [];

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Scopes.AddRange(requestContext.Scopes);
            return ValueTask.FromResult(new AccessToken("chain", DateTimeOffset.UtcNow.AddHours(1)));
        }
    }

    [Fact]
    [Feature("CONN-0008", "CONN-0299")]
    public async Task Data_sources_sign_in_with_their_linked_account_or_azures_chain()
    {
        var credential = new Credential();
        var tokens = new CloudTokens(new FakePlatform(), new NoCommands()) { AzureCredential = _ => credential };
        var asked = new List<(Guid, string?, string)>();
        var account = Guid.NewGuid();
        var source = new DataSource { Name = "s", DriverId = "sqlserver", Host = "a.database.windows.net", Cloud = new CloudSignIn { AzureAccountId = account, AzureTenantId = "t1" } };

        // No linked accounts yet: Azure's chain, with Azure SQL's scope for SQL Server.
        (await tokens.TokenAsync(source, PasswordSource.AzureEntra, null, _ => null, (_, _) => Task.FromResult<string?>(null), Ct)).ShouldBe("chain");
        credential.Scopes.ShouldBe([CloudTokens.AzureSqlScope]);
        await tokens.TokenAsync(source with { DriverId = "postgresql", Cloud = new CloudSignIn() }, PasswordSource.AzureEntra, null, _ => null, (_, _) => Task.FromResult<string?>(null), Ct);
        credential.Scopes[^1].ShouldBe(CloudTokens.AzureScope);

        // With them: the account named by the data source, in its tenant.
        tokens.AccountToken = (id, tenant, driver, _) =>
        {
            asked.Add((id, tenant, driver));
            return id == account ? Task.FromResult("linked") : throw new CloudServiceException("not linked");
        };
        (await tokens.TokenAsync(source, PasswordSource.AzureEntra, null, _ => null, (_, _) => Task.FromResult<string?>(null), Ct)).ShouldBe("linked");
        asked.ShouldBe([(account, "t1", "sqlserver")]);
        var failure = await Should.ThrowAsync<ConnectionException>(() => tokens.TokenAsync(source with { Cloud = new CloudSignIn { AzureAccountId = Guid.NewGuid() } },
            PasswordSource.AzureEntra, null, _ => null, (_, _) => Task.FromResult<string?>(null), Ct));
        failure.Message.ShouldBe("s: not linked");
        (await tokens.TokenAsync(source with { Cloud = new CloudSignIn() }, PasswordSource.AzureEntra, null, _ => null, (_, _) => Task.FromResult<string?>(null), Ct)).ShouldBe("chain");
    }

    private sealed class CapturingDriver(string id) : IDriver
    {
        public List<ConnectionSettings> Opened { get; } = [];

        public DriverInfo Info { get; } = new() { Id = id, Name = id, DefaultPort = 1433 };

        public SqlDialect Dialect { get; } = new() { Name = id };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = id };

        public string BuildUrl(ConnectionSettings settings) => id + "://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default)
        {
            Opened.Add(settings);
            return Task.FromResult<IDbSession>(new FakeSession());
        }
    }

    [Fact]
    [Feature("CONN-0286")]
    public async Task Sql_server_signs_in_with_the_token_as_its_access_token_other_engines_as_the_password()
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        var tokens = new CloudTokens(platform, new NoCommands()) { AccountToken = (_, _, driver, _) => Task.FromResult("token-for-" + driver) };
        var sqlServer = new CapturingDriver("sqlserver");
        var postgres = new CapturingDriver("postgresql");
        await using var manager = new ConnectionManager(new DriverRegistry().Register(sqlServer).Register(postgres),
            new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner, null, tokens), runner, platform, new SessionSecretStore());
        var source = new DataSource
        {
            Name = "az",
            DriverId = "sqlserver",
            Host = "contoso-sql.database.windows.net",
            PasswordSource = PasswordSource.AzureEntra,
            Cloud = new CloudSignIn { AzureAccountId = Guid.NewGuid() },
        };

        await (await manager.OpenAsync(source, cancellationToken: Ct)).DisposeAsync();
        sqlServer.Opened.Single().ShouldSatisfyAllConditions(s => s.Password.ShouldBe("token-for-sqlserver"), s => s.Properties["authentication"].ShouldBe("entra-token"));

        // A method chosen in the data source stays; other engines take the token as the password.
        await (await manager.OpenAsync(source with { Id = Guid.NewGuid(), Properties = new Dictionary<string, string> { ["authentication"] = "entra-default" } }, cancellationToken: Ct)).DisposeAsync();
        sqlServer.Opened[^1].Properties["authentication"].ShouldBe("entra-default");
        await (await manager.OpenAsync(source with { Id = Guid.NewGuid(), DriverId = "postgresql", User = "ada@contoso.com" }, cancellationToken: Ct)).DisposeAsync();
        postgres.Opened.Single().ShouldSatisfyAllConditions(s => s.Password.ShouldBe("token-for-postgresql"), s => s.Properties.ShouldNotContainKey("authentication"));
    }

    [Fact]
    [Feature("XFER-0049")]
    public async Task Tool_endpoints_reach_the_server_an_alias_names()
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        await using var manager = new ConnectionManager(new DriverRegistry().Register(new CapturingDriver("sqlserver")),
            new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore())
        {
            Aliases = () => [new ServerAlias { Name = "contoso-sql.database.windows.net", Host = "127.0.0.1", Port = 14333 }],
        };
        var source = new DataSource { Name = "az", DriverId = "sqlserver", Host = "contoso-sql.database.windows.net", PasswordSource = PasswordSource.None };
        await using var endpoint = await manager.OpenEndpointAsync(source, cancellationToken: Ct);
        (endpoint.Settings.Host, endpoint.Settings.Port).ShouldBe(("127.0.0.1", 14333));
    }

    private sealed class FirewalledDriver(int failures, Exception failure) : IDriver
    {
        public int Attempts { get; private set; }

        public DriverInfo Info { get; } = new() { Id = "fw", Name = "Firewalled", DefaultPort = 1433 };

        public SqlDialect Dialect { get; } = new() { Name = "fw" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "fw" };

        public string BuildUrl(ConnectionSettings settings) => "fw://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) =>
            ++Attempts <= failures ? Task.FromException<IDbSession>(failure) : Task.FromResult<IDbSession>(new FakeSession());
    }

    private static readonly Exception Blocked = new InvalidOperationException("Client with IP address '203.0.113.7' is not allowed to access the server.");

    private static ConnectionManager Manager(IDriver driver, Func<DataSource, FirewallBlock, CancellationToken, Task<bool>>? blocked)
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        return new ConnectionManager(new DriverRegistry().Register(driver), new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform,
            new SessionSecretStore())
        {
            FirewallBlocked = blocked,
            AzureClouds = () => AzureCloud.BuiltIns,
        };
    }

    private static DataSource Source(string host) => new() { Name = "az", DriverId = "fw", Host = host, PasswordSource = PasswordSource.None };

    [Fact]
    [Feature("CONN-0010", "CONN-0297")]
    public async Task A_firewall_refusal_asks_for_a_rule_and_connects_again_once()
    {
        // The user adds a rule: the second attempt connects.
        var seen = new List<FirewallBlock>();
        var driver = new FirewalledDriver(1, Blocked);
        await using (var manager = Manager(driver, (_, block, _) => { seen.Add(block); return Task.FromResult(true); }))
        {
            await using var connection = await manager.OpenAsync(Source("contoso.database.windows.net"), cancellationToken: Ct);
            driver.Attempts.ShouldBe(2);
            seen.ShouldBe([new FirewallBlock("contoso.database.windows.net", "203.0.113.7")]);
        }

        // Still refused after the rule: asked once only, the refusal is reported.
        var stubborn = new FirewalledDriver(5, Blocked);
        var asks = 0;
        await using (var manager = Manager(stubborn, (_, _, _) => { asks++; return Task.FromResult(true); }))
        {
            (await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source("contoso.database.windows.net"), cancellationToken: Ct))).Message.ShouldContain("203.0.113.7");
            (stubborn.Attempts, asks).ShouldBe((2, 1));
        }

        // The user declines; other hosts, other errors, cancellation and no prompt at all leave the error as it is.
        await using (var manager = Manager(new FirewalledDriver(1, Blocked), (_, _, _) => Task.FromResult(false)))
        {
            await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source("contoso.database.windows.net"), cancellationToken: Ct));
        }

        await using (var manager = Manager(new FirewalledDriver(1, Blocked), (_, _, _) => throw new InvalidOperationException("not asked")))
        {
            await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source("box.local"), cancellationToken: Ct));
        }

        await using (var manager = Manager(new FirewalledDriver(1, new OperationCanceledException()), (_, _, _) => throw new InvalidOperationException("not asked")))
        {
            await Should.ThrowAsync<OperationCanceledException>(() => manager.OpenAsync(Source("x.database.windows.net"), cancellationToken: Ct));
        }

        await using (var manager = Manager(new FirewalledDriver(1, Blocked), null))
        {
            await Should.ThrowAsync<ConnectionException>(() => manager.OpenAsync(Source("contoso.database.windows.net"), cancellationToken: Ct));
        }

        // Without a hook of its own, a manager recognises the built-in clouds' servers.
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        var plain = new ConnectionManager(new DriverRegistry(), new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore());
        plain.AzureClouds().ShouldBe(AzureCloud.BuiltIns);
        await plain.DisposeAsync();
    }
}
