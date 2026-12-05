using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Sdk.Connections;
using Dude.Sdk.Dialects;
using Dude.Sdk.Drivers;
using Dude.Sdk.Sessions;

namespace Dude.Core.Tests;

/// <summary>Whatever a driver throws while connecting reaches callers as a <see cref="ConnectionException"/>.</summary>
public class ConnectionFailureTests
{
    private sealed class FailingDriver(Exception failure) : IDriver
    {
        public DriverInfo Info { get; } = new() { Id = "fail", Name = "Failing", DefaultPort = 1 };

        public SqlDialect Dialect { get; } = new() { Name = "fail" };

        public ConnectionSettings ParseUrl(string url) => new() { DriverId = "fail" };

        public string BuildUrl(ConnectionSettings settings) => "fail://";

        public Task<IDbSession> OpenAsync(ConnectionSettings settings, CancellationToken cancellationToken = default) => Task.FromException<IDbSession>(failure);
    }

    private static async Task<Exception> Open(Exception failure)
    {
        var platform = new FakePlatform();
        var runner = new ShellCommandRunner(platform);
        await using var manager = new ConnectionManager(new DriverRegistry().Register(new FailingDriver(failure)),
            new CredentialResolver(new SessionSecretStore(), new SessionSecretStore(), platform, runner), runner, platform, new SessionSecretStore());
        var source = new DataSource { Name = "s", DriverId = "fail", Host = "h", PasswordSource = PasswordSource.None };
        return await Should.ThrowAsync<Exception>(() => manager.OpenAsync(source, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    [Feature("CONN-0121")]
    public async Task Driver_failures_become_connection_exceptions()
    {
        var refused = new IOException("Connection refused");
        var wrapped = (await Open(refused)).ShouldBeOfType<ConnectionException>();
        (wrapped.Message, wrapped.InnerException).ShouldBe(("Connection refused", refused));

        var own = new ConnectionException("already explained");
        (await Open(own)).ShouldBeSameAs(own);
        (await Open(new OperationCanceledException())).ShouldBeAssignableTo<OperationCanceledException>();
    }
}
