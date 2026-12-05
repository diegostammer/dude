using System.Security.Authentication;
using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

[CollectionDefinition(Name)]
public sealed class AuthCollection : ICollectionFixture<AuthServers>
{
    public const string Name = "mysql-auth";
}

/// <summary>
/// Signing in to MariaDB with the cleartext plugin (PAM) under the cleartext_password policy, and with Kerberos
/// (GSSAPI): a ticket cache made beforehand, or a ticket DUDE gets with kinit.
/// </summary>
[Collection(AuthCollection.Name)]
public sealed class AuthenticationTests(AuthServers servers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> UserAsync(ConnectionSettings settings)
    {
        await using var session = await MySqlDriver.Instance.OpenAsync(settings, Ct);
        return (string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!;
    }

    private ConnectionSettings Pam(string? policy, string password = AuthServers.PamPassword) =>
        servers.Settings(AuthServers.PamUser, password).WithProperty(MySqlCleartext.Property, policy);

    private ConnectionSettings Kerberos(string? cache) => servers.Settings(AuthServers.KerberosUser, null)
        .WithProperty("server_spn", AuthServers.ServicePrincipal)
        .WithProperty(MySqlKerberos.ConfigProperty, servers.Krb5Conf)
        .WithProperty(MySqlKerberos.CacheProperty, cache);

    [Fact]
    [Feature("CONN-0221")]
    public async Task A_pam_account_is_refused_before_the_password_leaves_unless_cleartext_is_allowed()
    {
        // The default: the server's switch to mysql_clear_password stops the sign-in.
        var refused = await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(Pam(null)));
        refused.Message.ShouldContain(MySqlCleartext.Property);
        await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(Pam("never")));

        // Allowed on a secure route: this computer is one (so is an SSH tunnel, which ends here).
        (await UserAsync(Pam("secure"))).ShouldStartWith("dudepam@");
        (await UserAsync(Pam("always"))).ShouldStartWith("dudepam@", customMessage: "a local connection needs no relay");
        var wrong = await Should.ThrowAsync<MySqlException>(() => UserAsync(Pam("secure", "not-it")));
        wrong.ErrorCode.ShouldBe(MySqlErrorCode.AccessDenied);
    }

    [Fact]
    [Feature("CONN-0221")]
    public async Task Over_a_network_address_secure_refuses_an_unencrypted_route_and_always_sends_it_anyway()
    {
        if (servers.OutsideAddress() is not { } address)
        {
            Assert.Skip("This computer has no address besides loopback that reaches the container.");
            return;
        }

        var remote = Pam("secure") with { Host = address };
        var insecure = await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(remote));
        insecure.Message.ShouldContain("\"always\"");
        insecure.InnerException.ShouldBeOfType<MySqlException>();

        // Confirmed by the user: through a relay on this computer, which closes with the session.
        await using (var session = await MySqlDriver.Instance.OpenAsync(remote.WithProperty(MySqlCleartext.Property, "always"), Ct))
        {
            ((string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!).ShouldStartWith("dudepam@");
            (await RowsAsync(session, "SELECT 1 + 1"))[0][0].ShouldBe(2L);
        }

        // A refused login through the relay is reported like any other.
        await Should.ThrowAsync<MySqlException>(() => UserAsync(remote.WithProperty(MySqlCleartext.Property, "always") with { Password = "not-it" }));
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task A_kerberos_ticket_from_an_existing_cache_signs_in_to_mariadb_gssapi()
    {
        var cache = Path.Combine(servers.Folder, "existing.cc");
        await servers.TicketAsync(cache);
        var before = Environment.GetEnvironmentVariable("KRB5CCNAME");
        (await UserAsync(Kerberos(cache))).ShouldStartWith("dude@");
        (await UserAsync(Kerberos("FILE:" + cache))).ShouldStartWith("dude@", customMessage: "a cache type prefix is kept");
        Environment.GetEnvironmentVariable("KRB5CCNAME").ShouldBe(before, "the sign-in puts the variables back");

        // A cache without a ticket: the sign-in fails and says where to look.
        var failed = await Should.ThrowAsync<AuthenticationException>(() => UserAsync(Kerberos(Path.Combine(servers.Folder, "empty.cc"))));
        failed.Message.ShouldContain("server_spn");
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task Dude_gets_a_kerberos_ticket_with_kinit_before_signing_in()
    {
        var cache = Path.Combine(servers.Folder, "kinit.cc");
        var settings = (Kerberos(cache) with { Password = AuthServers.KerberosPassword })
            .WithProperty(MySqlKerberos.KinitProperty, "true")
            .WithProperty(MySqlKerberos.KinitProgramProperty, servers.Kinit);
        (await UserAsync(settings)).ShouldStartWith("dude@");
        File.Exists(cache).ShouldBeTrue("kinit wrote the ticket into the data source's cache");

        // A wrong password, a missing program, and no password at all are each reported.
        var wrong = await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { Password = "not-it" }));
        wrong.Message.ShouldContain("kinit failed");
        var missing = await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings.WithProperty(MySqlKerberos.KinitProgramProperty, Path.Combine(servers.Folder, "no-kinit"))));
        missing.Message.ShouldContain("could not start");
        await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { Password = null }));
        await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { User = null }));

        // Without a cache of its own, kinit and the sign-in use the default one (KRB5CCNAME).
        var previous = Environment.GetEnvironmentVariable("KRB5CCNAME");
        MySqlKerberos.SetVariable("KRB5CCNAME", "FILE:" + Path.Combine(servers.Folder, "default.cc"));
        try
        {
            (await UserAsync(settings.WithProperty(MySqlKerberos.CacheProperty, null))).ShouldStartWith("dude@");
        }
        finally
        {
            MySqlKerberos.SetVariable("KRB5CCNAME", previous);
        }
    }
}
