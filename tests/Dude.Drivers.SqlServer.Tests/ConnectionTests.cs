using Dude.Sdk.Connections;
using Microsoft.Data.SqlClient;
using static Dude.Drivers.SqlServer.Tests.SqlServerFixture;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Connecting to a live server: TLS modes and certificate pinning, URLs, password changes, connection properties.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ConnectionTests(SqlServerFixture server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConnectionSettings Tls(TlsMode mode) => server.Settings with { Tls = new TlsSettings { Mode = mode } };

    private static async Task<bool> EncryptedAsync(SqlServerSession session) =>
        (string)(await RowsAsync(session, "SELECT encrypt_option FROM sys.dm_exec_connections WHERE session_id = @@SPID"))[0][0]! == "TRUE";

    [Fact]
    [Feature("CONN-0004")]
    [Feature("CONN-0290")]
    public async Task Encryption_modes_decide_whether_the_session_is_encrypted_and_the_certificate_checked()
    {
        await using (var optional = await server.OpenAsync(Tls(TlsMode.Prefer)))
        {
            (await EncryptedAsync(optional)).ShouldBeFalse("optional encryption protects the login only");
        }

        await using (var disabled = await server.OpenAsync(Tls(TlsMode.Disable)))
        {
            (await EncryptedAsync(disabled)).ShouldBeFalse();
        }

        await using (var trusted = await server.OpenAsync(Tls(TlsMode.Require)))
        {
            (await EncryptedAsync(trusted)).ShouldBeTrue("mandatory encryption, trusting the server certificate");
        }

        await using (var forced = await server.OpenAsync(Tls(TlsMode.Prefer).WithProperty(SqlServerDriver.Encrypt, "mandatory")))
        {
            (await EncryptedAsync(forced)).ShouldBeTrue("the encrypt property overrides the mode");
        }

        // Verifying the certificate fails: the test CA is not trusted by the system.
        var e = await Should.ThrowAsync<SqlException>(() => server.OpenAsync(Tls(TlsMode.VerifyFull)));
        (e.InnerException?.Message ?? e.Message).ShouldContain("certificate", Case.Insensitive);
        await Should.ThrowAsync<SqlException>(() => server.OpenAsync(Tls(TlsMode.VerifyFull).WithProperty(SqlServerDriver.HostNameInCertificate, CertificateHost)));
    }

    [Fact]
    [Feature("CONN-0004")]
    public async Task A_pinned_server_certificate_is_verified_instead_of_the_chain()
    {
        if (server.ServerCertificateFile is not { } pinned)
        {
            Assert.Skip("The external server's certificate is not known (set DUDE_TEST_MSSQL_CERT).");
            return;
        }

        await using (var session = await server.OpenAsync(Tls(TlsMode.VerifyFull).WithProperty(SqlServerDriver.ServerCertificate, pinned)))
        {
            (await EncryptedAsync(session)).ShouldBeTrue();
        }

        var other = Path.Combine(Path.GetDirectoryName(pinned)!, "other.pem");
        using (var pki = new TestPki("Other CA"))
        {
            await File.WriteAllTextAsync(other, pki.Issue(CertificateHost).CertificatePem, Ct);
        }

        var e = await Should.ThrowAsync<SqlException>(() => server.OpenAsync(Tls(TlsMode.VerifyFull).WithProperty(SqlServerDriver.ServerCertificate, other)));
        (e.InnerException?.Message ?? e.Message).ShouldContain("ServerCertificate");
        File.Delete(other);
    }

    [Fact]
    [Feature("CONN-0011")]
    public async Task A_login_that_must_change_its_password_changes_it_while_connecting()
    {
        await server.AdminAsync(
            "IF SUSER_ID('dude_expiring') IS NOT NULL DROP LOGIN dude_expiring; " +
            "CREATE LOGIN dude_expiring WITH PASSWORD = 'Old-pass-2026x' MUST_CHANGE, CHECK_POLICY = ON, CHECK_EXPIRATION = ON, DEFAULT_DATABASE = master");
        var settings = server.Settings with { User = "dude_expiring", Password = "Old-pass-2026x", Database = "master" };
        var expired = await Should.ThrowAsync<PasswordExpiredException>(() => server.OpenAsync(settings));
        expired.Message.ShouldContain("dude_expiring");
        await using (var session = await server.OpenAsync(settings with { NewPassword = "New-pass-2026y" }))
        {
            (await RowsAsync(session, "SELECT SUSER_NAME()"))[0][0].ShouldBe("dude_expiring");
        }

        await using (var again = await server.OpenAsync(settings with { Password = "New-pass-2026y" }))
        {
            again.IsOpen.ShouldBeTrue();
        }

        await Should.ThrowAsync<SqlException>(() => server.OpenAsync(settings));
        await server.AdminAsync("DROP LOGIN dude_expiring");
    }

    [Fact]
    public async Task Connects_from_a_parsed_url_and_ado_net_string()
    {
        var driver = SqlServerDriver.Instance;
        var fromUrl = driver.ParseUrl($"sqlserver://sa@{server.Host}:{server.Port}/shop?tls=require&application-name=from-url") with { Password = SaPassword };
        await using (var session = await server.OpenAsync(fromUrl))
        {
            (await RowsAsync(session, "SELECT DB_NAME(), APP_NAME()"))[0].ShouldBe(["shop", "from-url"]);
        }

        var fromJdbc = driver.ParseUrl($"jdbc:sqlserver://{server.Host}:{server.Port};databaseName=master;user=sa;password={{{SaPassword}}};encrypt=true;trustServerCertificate=true");
        await using (var session = await server.OpenAsync(fromJdbc))
        {
            (await RowsAsync(session, "SELECT DB_NAME()"))[0][0].ShouldBe("master");
            (await EncryptedAsync(session)).ShouldBeTrue();
        }

        var fromAdo = driver.ParseUrl($"Server=tcp:{server.Host},{server.Port};Initial Catalog=shop;User ID=sa;Password={SaPassword};Encrypt=False;Workstation ID=dude-box");
        await using (var session = await server.OpenAsync(fromAdo))
        {
            (await RowsAsync(session, "SELECT HOST_NAME()"))[0][0].ShouldBe("dude-box");
        }
    }

    [Fact]
    [Feature("CONN-0293")]
    public async Task Connection_properties_reach_the_session()
    {
        var settings = server.Settings
            .WithProperty(SqlServerDriver.Language, "Deutsch")
            .WithProperty(SqlServerDriver.PacketSize, "16384")
            .WithProperty(SqlServerDriver.ApplicationIntent, "read-only")
            .WithProperty(SqlServerDriver.MultiSubnetFailover, "true")
            .WithProperty("Workstation ID", "passthrough-box");
        await using var session = await server.OpenAsync(settings);
        var row = (await RowsAsync(session,
            "SELECT @@LANGUAGE, HOST_NAME(), (SELECT net_packet_size FROM sys.dm_exec_connections WHERE session_id = @@SPID)"))[0];
        row[0].ShouldBe("Deutsch");
        row[1].ShouldBe("passthrough-box", "keywords DUDE does not know go to the client library as they are");
        ((int)row[2]!).ShouldBeGreaterThan(16000, "the server may trim the packet size for TLS framing");
    }

    [Fact]
    [Feature("CONN-0292")]
    public async Task A_missing_database_or_server_fails_within_the_connect_timeout()
    {
        var missing = await Should.ThrowAsync<SqlException>(() => server.OpenAsync(server.Settings with { Database = "no_such_database" }));
        missing.Number.ShouldBe(4060);
        var started = DateTime.UtcNow;
        await Should.ThrowAsync<SqlException>(() => server.OpenAsync(server.Settings with { Host = "127.0.0.1", Port = 9, ConnectTimeoutSeconds = 2 }));
        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }
}
