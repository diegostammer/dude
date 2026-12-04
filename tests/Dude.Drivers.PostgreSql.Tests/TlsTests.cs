using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Dude.Sdk.Connections;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Dude.Drivers.PostgreSql.Tests;

/// <summary>A certificate authority and the certificates it issues, written as PEM files.</summary>
public sealed class TestPki : IDisposable
{
    public TestPki(string name = "DUDE test CA")
    {
        Directory.CreateDirectory(Folder);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        Authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        AuthorityFile = Path.Combine(Folder, "ca.pem");
        File.WriteAllText(AuthorityFile, Authority.ExportCertificatePem());
    }

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "dude-pki", Guid.NewGuid().ToString("N"));

    public X509Certificate2 Authority { get; }

    public string AuthorityFile { get; }

    /// <summary>A server certificate for <paramref name="host"/>, with its PEM certificate and key.</summary>
    public (X509Certificate2 Certificate, string CertificatePem, string KeyPem) Issue(string host)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var certificate = request.Create(Authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), RandomNumberGenerator.GetBytes(8));
        return (certificate.CopyWithPrivateKey(key), certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    public void Dispose()
    {
        Authority.Dispose();
        Directory.Delete(Folder, recursive: true);
    }
}

public class TlsTests
{
    private static TlsSettings Verify(TlsMode mode = TlsMode.VerifyFull) => new() { Mode = mode };

    [Fact]
    [Feature("CONN-0069", "CONN-0070", "CONN-0140")]
    public void Own_verification_is_needed_only_when_more_or_less_than_the_system_store_is_trusted()
    {
        PostgresTls.NeedsOwnVerification(Verify()).ShouldBeFalse();
        PostgresTls.NeedsOwnVerification(Verify() with { RootCertificate = "/ca.pem" }).ShouldBeTrue();
        PostgresTls.NeedsOwnVerification(Verify(TlsMode.VerifyCa) with { TrustedCertificates = ["/corp.pem"] }).ShouldBeTrue();
        PostgresTls.NeedsOwnVerification(Verify() with { UseSystemTrustStore = false }).ShouldBeTrue();
        PostgresTls.NeedsOwnVerification(new TlsSettings { Mode = TlsMode.Require, RootCertificate = "/ca.pem" }).ShouldBeFalse();

        PostgresTls.Protocols(null).ShouldBeNull();
        PostgresTls.Protocols("1.1").ShouldBeNull();
        PostgresTls.Protocols(" 1.2 ").ShouldBe(SslProtocols.Tls12 | SslProtocols.Tls13);
        PostgresTls.Protocols("1.3").ShouldBe(SslProtocols.Tls13);
    }

    [Fact]
    [Feature("CONN-0069", "CONN-0070", "CONN-0140")]
    public void Verifies_against_the_root_the_trusted_authorities_and_the_system_store()
    {
        using var pki = new TestPki();
        using var other = new TestPki("Other CA");
        using var server = pki.Issue("db.example.com").Certificate;

        var ours = Verify(TlsMode.VerifyCa) with { RootCertificate = other.AuthorityFile, TrustedCertificates = [pki.AuthorityFile] };
        var roots = PostgresTls.Roots(ours);
        roots.Count.ShouldBe(2);
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, ours, roots).ShouldBeTrue("an extra trusted authority issued it");

        var onlyOther = PostgresTls.Roots(Verify() with { RootCertificate = other.AuthorityFile });
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, Verify(), onlyOther).ShouldBeFalse("no trusted authority issued it");
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateChainErrors, Verify(), []).ShouldBeFalse("nothing is trusted");

        // verify-full also needs the name; verify-ca does not.
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors, ours, roots).ShouldBeTrue();
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateNameMismatch, Verify(), roots).ShouldBeFalse();

        // A certificate the system accepts passes unless the system store is off.
        PostgresTls.Verify(server, SslPolicyErrors.None, Verify(), []).ShouldBeTrue();
        PostgresTls.Verify(server, SslPolicyErrors.None, Verify() with { UseSystemTrustStore = false }, []).ShouldBeFalse();
        PostgresTls.Verify(null, SslPolicyErrors.None, Verify(), roots).ShouldBeFalse();
        PostgresTls.Verify(server, SslPolicyErrors.RemoteCertificateNotAvailable, Verify(), roots).ShouldBeFalse();
    }

    [Fact]
    [Feature("CONN-0069", "CONN-0139")]
    public void Configures_npgsql_only_when_needed()
    {
        using var pki = new TestPki();
        var settings = new ConnectionSettings { DriverId = "postgresql", Host = "db", Tls = Verify() with { RootCertificate = pki.AuthorityFile, MinimumProtocol = "1.3" } };

        var plain = new NpgsqlDataSourceBuilder(PostgresDriver.ConnectionString(settings with { Tls = Verify() }).ConnectionString);
        PostgresTls.Apply(plain, Verify());
        plain.ConnectionStringBuilder.SslMode.ShouldBe(SslMode.VerifyFull);

        var builder = new NpgsqlDataSourceBuilder(PostgresDriver.ConnectionString(settings).ConnectionString);
        PostgresTls.Apply(builder, settings.Tls);
        builder.ConnectionStringBuilder.SslMode.ShouldBe(SslMode.Require, "DUDE verifies the certificate itself");
        builder.ConnectionStringBuilder.RootCertificate.ShouldBeNull();

        var protocolOnly = new NpgsqlDataSourceBuilder(PostgresDriver.ConnectionString(settings with { Tls = Verify() with { MinimumProtocol = "1.2" } }).ConnectionString);
        PostgresTls.Apply(protocolOnly, Verify() with { MinimumProtocol = "1.2" });
        protocolOnly.ConnectionStringBuilder.SslMode.ShouldBe(SslMode.VerifyFull);

        var options = new SslClientAuthenticationOptions();
        PostgresTls.Configure(options, settings.Tls, SslProtocols.Tls13, PostgresTls.Roots(settings.Tls));
        options.EnabledSslProtocols.ShouldBe(SslProtocols.Tls13);
        options.RemoteCertificateValidationCallback.ShouldNotBeNull()(this, null, null, SslPolicyErrors.None).ShouldBeFalse();
        var untouched = new SslClientAuthenticationOptions();
        PostgresTls.Configure(untouched, Verify(), null, null);
        untouched.EnabledSslProtocols.ShouldBe(SslProtocols.None);
        untouched.RemoteCertificateValidationCallback.ShouldBeNull();
    }

    [Fact]
    [Feature("CONN-0069", "CONN-0140", "CONN-0177")]
    public async Task Connects_to_a_tls_server_trusting_an_extra_certificate_authority()
    {
        using var pki = new TestPki();
        var (server, certificate, key) = pki.Issue("localhost");
        server.Dispose();
        var script = "cp /tls/server.crt /tls/server.key /var/lib/postgresql/ && chown postgres /var/lib/postgresql/server.* "
            + "&& chmod 600 /var/lib/postgresql/server.key && exec docker-entrypoint.sh postgres -c ssl=on "
            + "-c ssl_cert_file=/var/lib/postgresql/server.crt -c ssl_key_file=/var/lib/postgresql/server.key";
        await using var container = new PostgreSqlBuilder(PostgresFixture.Image)
            .WithName($"dude-test-tls-{Guid.NewGuid():N}"[..24])
            .WithDatabase("shop")
            .WithUsername("dude")
            .WithPassword("tls-pass")
            .WithResourceMapping(Encoding.UTF8.GetBytes(certificate), DotNet.Testcontainers.Builders.FilePath.Of("/tls/server.crt"))
            .WithResourceMapping(Encoding.UTF8.GetBytes(key), DotNet.Testcontainers.Builders.FilePath.Of("/tls/server.key"))
            .WithEntrypoint("sh", "-c", script)
            .Build();
        await container.StartAsync(TestContext.Current.CancellationToken);
        var settings = new ConnectionSettings
        {
            DriverId = "postgresql",
            Host = "localhost",
            Port = container.GetMappedPublicPort(5432),
            Database = "shop",
            User = "dude",
            Password = "tls-pass",
            Tls = new TlsSettings { Mode = TlsMode.VerifyFull, UseSystemTrustStore = false, TrustedCertificates = [pki.AuthorityFile], MinimumProtocol = "1.2" },
        };

        await using (var session = await PostgresDriver.Instance.OpenAsync(settings, TestContext.Current.CancellationToken))
        {
            session.IsOpen.ShouldBeTrue();
        }

        // Without the authority the server is not trusted.
        await Should.ThrowAsync<Exception>(() => PostgresDriver.Instance.OpenAsync(settings with { Tls = settings.Tls with { TrustedCertificates = [] } }, TestContext.Current.CancellationToken));
    }
}
