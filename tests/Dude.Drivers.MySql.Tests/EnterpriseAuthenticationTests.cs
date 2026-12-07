using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

[CollectionDefinition(Name)]
public sealed class EnterpriseCollection : ICollectionFixture<EnterpriseServers>
{
    public const string Name = "mysql-enterprise";
}

/// <summary>
/// Signing in to MySQL Enterprise Server with its LDAP and Kerberos plugins: LDAP simple over TLS only, LDAP SASL with
/// SCRAM-SHA-1, SCRAM-SHA-256 and GSSAPI, and MySQL's own Kerberos plugin with a ticket from kinit or a ticket cache.
/// </summary>
[Collection(EnterpriseCollection.Name)]
public sealed class EnterpriseAuthenticationTests(EnterpriseServers servers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void RequireImage() => Assert.SkipWhen(servers.Missing is not null, servers.Missing ?? string.Empty);

    private static async Task<string> UserAsync(ConnectionSettings settings)
    {
        await using var session = await MySqlDriver.Instance.OpenAsync(settings, Ct);
        return (string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!;
    }

    private ConnectionSettings Kerberos(string user, string method, string? cache) => servers.Settings(user, EnterpriseServers.KerberosPassword, TlsMode.Prefer)
        .WithProperty(MySqlAuthentication.Property, method)
        .WithProperty(MySqlKerberos.ConfigProperty, servers.Krb5Conf)
        .WithProperty(MySqlKerberos.CacheProperty, cache);

    [Fact]
    [Feature("CONN-0229")]
    public async Task Ldap_simple_sends_the_password_over_tls_only()
    {
        RequireImage();
        var plain = servers.Settings(EnterpriseServers.LdapUser, EnterpriseServers.LdapPassword).WithProperty(MySqlAuthentication.Property, "ldap_simple");
        var refused = await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(plain));
        refused.Message.ShouldContain("TLS");
        (await UserAsync(plain with { Tls = new TlsSettings { Mode = TlsMode.Require } })).ShouldStartWith(EnterpriseServers.LdapUser + "@");
        var wrong = await Should.ThrowAsync<MySqlException>(() => UserAsync(plain with { Password = "not-it", Tls = new TlsSettings { Mode = TlsMode.Require } }));
        wrong.ErrorCode.ShouldBe(MySqlErrorCode.AccessDenied);
    }

    [Theory]
    [InlineData("SCRAM-SHA-256")]
    [InlineData("SCRAM-SHA-1")]
    [Feature("CONN-0230")]
    public async Task Ldap_sasl_signs_in_with_scram_without_sending_the_password(string mechanism)
    {
        RequireImage();
        await servers.SqlAsync($"SET GLOBAL authentication_ldap_sasl_auth_method_name = '{mechanism}'");
        var sasl = servers.Settings(EnterpriseServers.SaslUser, EnterpriseServers.SaslPassword, TlsMode.Require).WithProperty(MySqlAuthentication.Property, "ldap_sasl");
        await using (var session = await MySqlDriver.Instance.OpenAsync(sasl, Ct))
        {
            ((string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!).ShouldStartWith(EnterpriseServers.SaslUser + "@");
            (await RowsAsync(session, "SHOW SESSION STATUS LIKE 'Ssl_cipher'"))[0][1].ShouldNotBe(string.Empty, "the proxy talks TLS to the server");
            Convert.ToInt64((await RowsAsync(session, "SELECT COUNT(*) FROM shop.orders"))[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(3);
        }

        // Without TLS too: SCRAM never sends the password.
        (await UserAsync(sasl with { Tls = new TlsSettings { Mode = TlsMode.Disable } })).ShouldStartWith(EnterpriseServers.SaslUser + "@");
        var wrong = await Should.ThrowAsync<MySqlException>(() => UserAsync(sasl with { Password = "not-it" }));
        wrong.Message.ShouldNotBeEmpty();
    }

    [Fact]
    [Feature("CONN-0230")]
    public async Task Ldap_sasl_signs_in_with_gssapi_and_a_kerberos_ticket()
    {
        RequireImage();
        await servers.SqlAsync("SET GLOBAL authentication_ldap_sasl_auth_method_name = 'GSSAPI'");
        try
        {
            var cache = Path.Combine(servers.Folder, "gss.cc");
            var gss = Kerberos(EnterpriseServers.GssUser, "ldap_sasl", cache)
                .WithProperty("server_spn", EnterpriseServers.LdapPrincipal)
                .WithProperty(MySqlKerberos.KinitProperty, "true")
                .WithProperty(MySqlKerberos.KinitProgramProperty, servers.Kinit);
            (await UserAsync(gss)).ShouldStartWith(EnterpriseServers.GssUser + "@");
            File.Exists(cache).ShouldBeTrue("DUDE ran kinit into the data source's ticket cache");
        }
        finally
        {
            await servers.SqlAsync("SET GLOBAL authentication_ldap_sasl_auth_method_name = 'SCRAM-SHA-256'");
        }
    }

    [Fact]
    [Feature("CONN-0231")]
    public async Task Native_kerberos_signs_in_with_a_ticket_from_kinit_or_a_cache_and_a_cancel_signs_in_again()
    {
        RequireImage();
        var kinit = Path.Combine(servers.Folder, "kinit.cc");
        var settings = Kerberos(EnterpriseServers.KerberosUser, "kerberos", kinit)
            .WithProperty(MySqlKerberos.KinitProperty, "true")
            .WithProperty(MySqlKerberos.KinitProgramProperty, servers.Kinit);
        await using (var session = await MySqlDriver.Instance.OpenAsync(settings, Ct))
        {
            ((string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!).ShouldStartWith(EnterpriseServers.KerberosUser);

            // A cancel opens its own connection through the proxy, which signs in again with the ticket (KILL QUERY).
            var run = RunAsync(session, "SELECT SLEEP(30)");
            await Task.Delay(700, Ct);
            await session.CancelAsync();
            var done = (await run).OfType<Dude.Sdk.Sessions.RequestCompleted>().Single();
            done.Cancelled.ShouldBeTrue();
            done.Error!.Code.ShouldBe("1317");
            Convert.ToInt64((await RowsAsync(session, "SELECT 1"))[0][0], System.Globalization.CultureInfo.InvariantCulture).ShouldBe(1);
        }

        // A ticket got beforehand; then a cache without a ticket, which the server's refusal names.
        var existing = Path.Combine(servers.Folder, "existing.cc");
        await servers.TicketAsync(EnterpriseServers.KerberosUser, existing);
        (await UserAsync(Kerberos(EnterpriseServers.KerberosUser, "kerberos", existing))).ShouldStartWith(EnterpriseServers.KerberosUser);
        var none = await Should.ThrowAsync<MySqlException>(() => UserAsync(Kerberos(EnterpriseServers.KerberosUser, "kerberos", Path.Combine(servers.Folder, "none.cc"))));
        none.Message.ShouldContain("Kerberos");

        // The wrong method for the account says which one it uses.
        var mismatch = await Should.ThrowAsync<MySqlException>(() => UserAsync(Kerberos(EnterpriseServers.KerberosUser, "ldap_sasl", existing)));
        mismatch.Message.ShouldContain("authentication_kerberos_client");
    }
}
