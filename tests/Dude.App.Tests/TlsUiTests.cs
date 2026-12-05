using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Avalonia.Headless.XUnit;
using DotNet.Testcontainers.Builders;
using Dude.App.ViewModels;
using Dude.Sdk.Connections;
using Testcontainers.PostgreSql;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// A PostgreSQL server that only accepts TLS with a client certificate (cert authentication), its certificates issued by
/// a test authority with elliptic-curve (non-RSA) keys.
/// </summary>
public sealed class TlsServer : IAsyncLifetime
{
    private PostgreSqlContainer _container = null!;

    public string Folder { get; } = Directory.CreateTempSubdirectory("dude-tls-ui").FullName;

    public string AuthorityFile => Path.Combine(Folder, "ca.pem");

    public string ClientCertificateFile => Path.Combine(Folder, "client.crt");

    public string ClientKeyFile => Path.Combine(Folder, "client.key");

    public int Port => _container.GetMappedPublicPort(5432);

    public async ValueTask InitializeAsync()
    {
        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=DUDE UI test CA", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        using var authority = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        await File.WriteAllTextAsync(AuthorityFile, authority.ExportCertificatePem());
        var (serverCert, serverKey) = Issue(authority, "localhost", server: true);
        var (clientCert, clientKey) = Issue(authority, "dude", server: false);
        await File.WriteAllTextAsync(ClientCertificateFile, clientCert);
        await File.WriteAllTextAsync(ClientKeyFile, clientKey);

        var script = "cp /tls/* /var/lib/postgresql/ && chown postgres /var/lib/postgresql/server.* /var/lib/postgresql/ca.pem /var/lib/postgresql/pg_hba.conf "
            + "&& chmod 600 /var/lib/postgresql/server.key && exec docker-entrypoint.sh postgres -c ssl=on "
            + "-c ssl_cert_file=/var/lib/postgresql/server.crt -c ssl_key_file=/var/lib/postgresql/server.key "
            + "-c ssl_ca_file=/var/lib/postgresql/ca.pem -c hba_file=/var/lib/postgresql/pg_hba.conf";
        _container = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-uitls-{Guid.NewGuid():N}"[..24])
            .WithDatabase("shop").WithUsername("dude").WithPassword("unused")
            .WithResourceMapping(Encoding.UTF8.GetBytes(serverCert), FilePath.Of("/tls/server.crt"))
            .WithResourceMapping(Encoding.UTF8.GetBytes(serverKey), FilePath.Of("/tls/server.key"))
            .WithResourceMapping(Encoding.UTF8.GetBytes(authority.ExportCertificatePem()), FilePath.Of("/tls/ca.pem"))
            .WithResourceMapping(Encoding.UTF8.GetBytes("local all all trust\nhostssl all all all cert\n"), FilePath.Of("/tls/pg_hba.conf"))
            .WithEntrypoint("sh", "-c", script)
            .Build();
        await _container.StartAsync();
    }

    private static (string Certificate, string Key) Issue(X509Certificate2 authority, string name, bool server)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        if (server)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(name);
            request.CertificateExtensions.Add(names.Build());
        }

        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], false));
        using var certificate = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), RandomNumberGenerator.GetBytes(8));
        return (certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        Directory.Delete(Folder, recursive: true);
    }
}

[CollectionDefinition(Name)]
public sealed class TlsServerCollection : ICollectionFixture<TlsServer>
{
    public const string Name = "tls-ui";
}

/// <summary>TLS from the data source editor against a server that verifies client certificates.</summary>
[Collection(TlsServerCollection.Name)]
public class TlsUiTests(TlsServer server)
{
    [AvaloniaFact]
    [Feature("CONN-0317", "CONN-0116", "CONN-0069", "CONN-0217", "CONN-0177")]
    public async Task Verify_full_with_an_elliptic_curve_client_certificate_connects_and_wrong_identities_fail()
    {
        using var h = new Harness();
        var u = new User(h);
        var editor = u.NewDataSource(h);
        u.FillField(T("DataSource.Name"), "Certified");
        u.FillField(T("DataSource.Host"), "localhost");
        u.FillField(T("DataSource.Port"), server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        u.FillField(T("DataSource.Database"), "shop");
        u.FillField(T("DataSource.User"), "dude");
        u.Pick(T("DataSource.PasswordSource"), T("PasswordSource.None"));
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.VerifyFull));
        u.FillField(T("DataSource.RootCertificate"), server.AuthorityFile);
        u.FillField(T("DataSource.ClientCertificate"), server.ClientCertificateFile);
        u.FillField(T("DataSource.ClientKey"), server.ClientKeyFile);
        u.Check(T("DataSource.SystemTrust"), false);

        async Task Test()
        {
            u.Click(T("DataSource.Test"));
            await Until(() => !editor.IsBusy && editor.Status != T("DataSource.Testing"), "the connection test");
        }

        await Test();
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // The server's name is part of verify-full: an address the certificate does not name is refused; verify-ca accepts it.
        u.Tab("DataSource.TabGeneral");
        u.FillField(T("DataSource.Host"), "127.0.0.1");
        await Test();
        editor.StatusIsError.ShouldBeTrue();
        u.Tab("DataSource.TabTls");
        u.Pick(T("DataSource.Ssl"), nameof(TlsMode.VerifyCa));
        await Test();
        editor.StatusIsError.ShouldBeFalse(editor.Status);

        // Without its client certificate the user is not let in.
        u.FillField(T("DataSource.ClientCertificate"), string.Empty);
        u.FillField(T("DataSource.ClientKey"), string.Empty);
        await Test();
        editor.StatusIsError.ShouldBeTrue();
    }
}
