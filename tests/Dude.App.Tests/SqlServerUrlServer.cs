using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Dude.Core.CloudServices;

namespace Dude.App.Tests;

/// <summary>
/// A SQL Server that backs up to URL: on a Docker network with Azurite (Azure Blob Storage, at the production host name
/// devstoreaccount1.blob.core.windows.net over HTTPS) and MinIO (S3, at minio.dude.test:9000 over HTTPS), both with
/// certificates of a test authority the server trusts. DUDE reaches them through <see cref="Handler"/>, which sends
/// those host names to the containers' mapped ports and trusts the same authority.
/// </summary>
public sealed class SqlServerUrlServer : SqlServerTestServer
{
    public const string Account = "devstoreaccount1";
    public const string AccountKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";
    public const string AzureHost = "devstoreaccount1.blob.core.windows.net";
    public const string S3Host = "minio.dude.test";
    public const string S3Endpoint = "https://minio.dude.test:9000";
    public const string S3User = "dudeminio";
    public const string S3Secret = "Dude-minio-2026";

    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private INetwork? _network;
    private IContainer? _azurite;
    private IContainer? _minio;
    private X509Certificate2? _authority;

    /// <summary>The handler DUDE's cloud clients use in the tests: the storage host names go to the containers.</summary>
    public HttpMessageHandler Handler(HttpMessageHandler? others = null) => new Redirect(this, others);

    /// <summary>A client of the store, signed in as the tests' account (to make and check what a test needs).</summary>
    public ObjectStorage Azure() => new(Handler(), new StorageEndpoint { Kind = StorageKind.AzureBlob, Account = Account, AccountKey = AccountKey });

    public ObjectStorage S3() => new(Handler(), new StorageEndpoint { Kind = StorageKind.S3, Endpoint = S3Endpoint, AccessKey = S3User, SecretKey = S3Secret });

    protected override async Task<ContainerBuilder> ConfigureAsync(ContainerBuilder builder)
    {
        var (authority, authorityKey) = Authority();
        _authority = authority;
        var (azureCert, azureKey) = Issue(authority, authorityKey, AzureHost);
        var (s3Cert, s3Key) = Issue(authority, authorityKey, S3Host);
        var ca = Encoding.ASCII.GetBytes(authority.ExportCertificatePem());

        _network = new NetworkBuilder().WithName($"dude-test-net-{_suffix}").Build();
        await _network.CreateAsync();
        _azurite = new ContainerBuilder("mcr.microsoft.com/azure-storage/azurite:latest")
            .WithName($"dude-test-azurite-{_suffix}")
            .WithNetwork(_network)
            .WithNetworkAliases(AzureHost)
            .WithResourceMapping(Encoding.ASCII.GetBytes(azureCert), FilePath.Of("/certs/blob.crt"))
            .WithResourceMapping(Encoding.ASCII.GetBytes(azureKey), FilePath.Of("/certs/blob.key"))
            .WithCommand("azurite-blob", "--blobHost", "0.0.0.0", "--blobPort", "443", "--cert", "/certs/blob.crt", "--key", "/certs/blob.key", "--skipApiVersionCheck", "--loose")
            .WithPortBinding(443, true)
            .Build();
        _minio = new ContainerBuilder("pgsty/minio:latest")
            .WithName($"dude-test-minio-{_suffix}")
            .WithNetwork(_network)
            .WithNetworkAliases(S3Host)
            .WithEnvironment("MINIO_ROOT_USER", S3User)
            .WithEnvironment("MINIO_ROOT_PASSWORD", S3Secret)
            .WithResourceMapping(Encoding.ASCII.GetBytes(s3Cert), FilePath.Of("/certs/public.crt"))
            .WithResourceMapping(Encoding.ASCII.GetBytes(s3Key), FilePath.Of("/certs/private.key"))
            .WithCommand("server", "/data", "--certs-dir", "/certs")
            .WithPortBinding(9000, true)
            .Build();
        await Task.WhenAll(_azurite.StartAsync(), _minio.StartAsync());
        await ReadyAsync(() => Azure().ContainersAsync());
        await ReadyAsync(() => S3().ContainersAsync());
        return builder.WithNetwork(_network).WithResourceMapping(ca, FilePath.Of("/var/opt/mssql/security/ca-certificates/ca.crt"));
    }

    protected override async ValueTask StoppedAsync()
    {
        foreach (var container in new[] { _azurite, _minio })
        {
            if (container is not null)
            {
                await container.DisposeAsync();
            }
        }

        if (_network is not null)
        {
            await _network.DeleteAsync();
            await _network.DisposeAsync();
        }

        _authority?.Dispose();
    }

    private static async Task ReadyAsync(Func<Task> probe)
    {
        var deadline = DateTime.UtcNow.AddMinutes(1);
        while (true)
        {
            try
            {
                await probe();
                return;
            }
            catch (Exception e) when (e is HttpRequestException or CloudServiceException or IOException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(1000);
            }
        }
    }

    private static (X509Certificate2 Certificate, RSA Key) Authority()
    {
        var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=DUDE storage test CA", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return (request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1)), key);
    }

    private static (string Certificate, string Key) Issue(X509Certificate2 authority, RSA authorityKey, string host)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));
        using var certificate = request.Create(authority.SubjectName, X509SignatureGenerator.CreateForRSA(authorityKey, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddMonths(6), RandomNumberGenerator.GetBytes(8));
        return (certificate.ExportCertificatePem(), key.ExportRSAPrivateKeyPem());
    }

    /// <summary>Sends the storage hosts to the containers (trusting the test authority) and the rest to <paramref name="others"/>.</summary>
    private sealed class Redirect(SqlServerUrlServer server, HttpMessageHandler? others) : DelegatingHandler(new SocketsHttpHandler
    {
        ConnectCallback = async (context, cancellationToken) =>
        {
            var port = context.DnsEndPoint.Host switch
            {
                AzureHost => server._azurite!.GetMappedPublicPort(443),
                S3Host => server._minio!.GetMappedPublicPort(9000),
                _ => context.DnsEndPoint.Port,
            };
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(port == context.DnsEndPoint.Port ? context.DnsEndPoint : new DnsEndPoint("127.0.0.1", port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                {
                    return true;
                }

                if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
                {
                    return false;
                }

                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.CustomTrustStore.Add(server._authority!);
                return chain.Build(new X509Certificate2(certificate));
            },
        },
    })
    {
        private readonly HttpMessageInvoker? _others = others is null ? null : new HttpMessageInvoker(others, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _others is not null && request.RequestUri!.Host is not (AzureHost or S3Host)
                ? _others.SendAsync(request, cancellationToken)
                : base.SendAsync(request, cancellationToken);
    }
}

[CollectionDefinition(nameof(SqlServerUrlCollection))]
public sealed class SqlServerUrlCollection : ICollectionFixture<SqlServerUrlServer>;
