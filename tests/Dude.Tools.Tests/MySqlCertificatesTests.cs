using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Dude.Tools.Admin;
using Shouldly;

namespace Dude.Tools.Tests;

/// <summary>The SSL certificate wizard's files: a CA, a server and a client certificate that chain to it, and the sample options.</summary>
public sealed class MySqlCertificatesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dude-certs", Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static X509Certificate2 Load(string file) => X509Certificate2.CreateFromPem(File.ReadAllText(file));

    [Fact]
    [Feature("CONN-0233")]
    public void Generates_a_ca_with_server_and_client_certificates_that_chain_to_it()
    {
        MySqlCertificates.Existing(_folder).ShouldBeEmpty();
        var files = MySqlCertificates.Generate(_folder, new CertificateRequestOptions
        {
            ServerNames = ["db.example.com", " 10.0.0.5 "],
            ClientName = "app, reader",
            ValidDays = 30,
            KeySize = 2048,
        });
        files.Files.ShouldAllBe(f => File.Exists(f));
        MySqlCertificates.Existing(_folder).Count.ShouldBe(7);

        using var authority = Load(files.AuthorityCertificate);
        using var server = Load(files.ServerCertificate);
        using var client = Load(files.ClientCertificate);
        authority.Subject.ShouldBe("CN=DUDE certificate authority");
        authority.Extensions.OfType<X509BasicConstraintsExtension>().Single().CertificateAuthority.ShouldBeTrue();
        server.Subject.ShouldBe("CN=db.example.com");
        server.Issuer.ShouldBe(authority.Subject);
        server.MatchesHostname("db.example.com").ShouldBeTrue();
        server.MatchesHostname("10.0.0.5").ShouldBeTrue();
        client.Subject.ShouldBe("CN=\"app, reader\"");
        client.Extensions.OfType<X509SubjectAlternativeNameExtension>().ShouldBeEmpty();
        (server.NotAfter - server.NotBefore).TotalDays.ShouldBe(31, 0.01);

        foreach (var issued in new[] { server, client })
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.Build(issued).ShouldBeTrue(string.Join(", ", chain.ChainStatus.Select(s => s.StatusInformation)));
        }

        // The keys are PKCS#1 RSA keys (as mysql_ssl_rsa_setup writes them) that belong to their certificates, readable by the owner only.
        File.ReadAllText(files.ServerKey).ShouldStartWith("-----BEGIN RSA PRIVATE KEY-----");
        using var key = RSA.Create();
        key.ImportFromPem(File.ReadAllText(files.ClientKey));
        using var paired = client.CopyWithPrivateKey(key);
        paired.HasPrivateKey.ShouldBeTrue();
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(files.ServerKey).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(files.AuthorityKey).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var sample = File.ReadAllText(files.OptionsFile);
        sample.ShouldContain("[mysqld]\nssl_ca=" + files.AuthorityCertificate.Replace('\\', '/'));
        sample.ShouldContain("ssl_key=" + files.ServerKey.Replace('\\', '/'));
        sample.ShouldContain("[client]\nssl-ca=");
        sample.ShouldContain("ssl-cert=" + files.ClientCertificate.Replace('\\', '/'));
        sample.ShouldContain("ssl-mode=VERIFY_IDENTITY");
    }

    [Fact]
    [Feature("CONN-0233")]
    public void Keys_keep_the_folder_permissions_where_modes_are_not_set()
    {
        MySqlCertificates.RestrictKeys = false;
        try
        {
            var files = MySqlCertificates.Generate(_folder, new CertificateRequestOptions());
            using var server = Load(files.ServerCertificate);
            server.Subject.ShouldBe("CN=localhost");
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(files.ClientKey).HasFlag(UnixFileMode.GroupRead | UnixFileMode.OtherRead).ShouldBe(
                    File.GetUnixFileMode(files.ClientCertificate).HasFlag(UnixFileMode.GroupRead | UnixFileMode.OtherRead), "a key gets the same mode as other files");
            }
        }
        finally
        {
            MySqlCertificates.RestrictKeys = !OperatingSystem.IsWindows();
        }
    }

    [Fact]
    [Feature("CONN-0233")]
    public void Refuses_requests_without_names_or_with_an_odd_validity()
    {
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { ServerNames = [] }));
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { ServerNames = ["db", " "] }));
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { ClientName = " " }));
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { AuthorityName = "" }));
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { ValidDays = 0 }));
        Should.Throw<ArgumentException>(() => MySqlCertificates.Generate(_folder, new CertificateRequestOptions { ValidDays = 36501 }));
        Should.Throw<ArgumentNullException>(() => MySqlCertificates.Generate(null!, new CertificateRequestOptions()));
        Should.Throw<ArgumentNullException>(() => MySqlCertificates.Generate(_folder, null!));
        Should.Throw<ArgumentNullException>(() => MySqlCertificates.SampleOptions(null!));
        Directory.CreateDirectory(_folder);
    }
}
