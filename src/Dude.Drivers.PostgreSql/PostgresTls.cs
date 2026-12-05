using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Dude.Sdk.Connections;
using Npgsql;

namespace Dude.Drivers.PostgreSql;

/// <summary>
/// TLS options the Npgsql connection string cannot express: several trusted certificate authorities (the data
/// source's root certificate plus the user's globally trusted ones), the system store in addition to them or not at
/// all, and the lowest protocol version.
/// </summary>
internal static class PostgresTls
{
    /// <summary>Configures <paramref name="builder"/> (whose connection string already holds the basic TLS options).</summary>
    public static void Apply(NpgsqlDataSourceBuilder builder, TlsSettings tls)
    {
        var protocols = Protocols(tls.MinimumProtocol);
        var own = NeedsOwnVerification(tls);

        // Npgsql verifies against one set of roots only, so DUDE verifies itself: TLS is required and the callback
        // checks the chain (and, for verify-full, the host name) against every trusted authority.
        var roots = own ? Roots(tls) : null;
        if (roots is not null)
        {
            builder.ConnectionStringBuilder.SslMode = SslMode.Require;
            builder.ConnectionStringBuilder.RootCertificate = null;
        }

        builder.UseSslClientAuthenticationOptionsCallback(options => Configure(options, tls, protocols, roots));
    }

    /// <summary>Sets the cipher suites, the protocol floor and, when DUDE verifies itself, the certificate check.</summary>
    public static void Configure(SslClientAuthenticationOptions options, TlsSettings tls, SslProtocols? protocols, X509Certificate2Collection? roots)
    {
        Ciphers(options, OperatingSystem.IsLinux());
        if (protocols is { } floor)
        {
            options.EnabledSslProtocols = floor;
        }

        if (roots is not null)
        {
            options.RemoteCertificateValidationCallback = (_, certificate, _, errors) => Verify(certificate, errors, tls, roots);
        }
    }

    /// <summary>
    /// The suites offered on Linux: .NET's own default list there (ECDHE key exchange only) plus DHE-RSA with AES-GCM, which
    /// PostgreSQL before 9.4 needs because it sets up no ECDH curve. Elsewhere the operating system's TLS offers DHE already.
    /// </summary>
    internal static readonly TlsCipherSuite[] Suites =
    [
        TlsCipherSuite.TLS_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_DHE_RSA_WITH_AES_128_GCM_SHA256,
    ];

    /// <summary>Offers <see cref="Suites"/> where .NET lets the application choose them (Linux).</summary>
    internal static void Ciphers(SslClientAuthenticationOptions options, bool linux)
    {
        if (linux)
        {
#pragma warning disable CA1416 // only reached on Linux (the caller passes OperatingSystem.IsLinux())
            options.CipherSuitesPolicy = new CipherSuitesPolicy(Suites);
#pragma warning restore CA1416
        }
    }

    /// <summary>Verify modes need DUDE's own check when more than the system store is (or the system store is not) trusted.</summary>
    public static bool NeedsOwnVerification(TlsSettings tls) =>
        tls.Mode is TlsMode.VerifyCa or TlsMode.VerifyFull
        && (tls.RootCertificate is not null || tls.TrustedCertificates.Count > 0 || !tls.UseSystemTrustStore);

    /// <summary>The certificate authorities from the root certificate file and the trusted certificate files (PEM).</summary>
    public static X509Certificate2Collection Roots(TlsSettings tls)
    {
        var roots = new X509Certificate2Collection();
        foreach (var file in tls.TrustedCertificates.Prepend(tls.RootCertificate).OfType<string>())
        {
            roots.ImportFromPemFile(file);
        }

        return roots;
    }

    /// <summary>
    /// Accepts the server certificate when it chains to the system store (if allowed) or to one of <paramref name="roots"/>;
    /// for verify-full the name must match as well. <paramref name="errors"/> is what the system check found.
    /// </summary>
    public static bool Verify(X509Certificate? certificate, SslPolicyErrors errors, TlsSettings tls, X509Certificate2Collection roots)
    {
        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
        {
            return false;
        }

        var nameMatters = tls.Mode == TlsMode.VerifyFull;
        if (nameMatters && errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return false;
        }

        if (tls.UseSystemTrustStore && !errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            return true;
        }

        if (roots.Count == 0)
        {
            return false;
        }

        using var server = new X509Certificate2(certificate);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(server);
    }

    /// <summary>The protocols allowed from a minimum version ("1.2", "1.3"); null leaves the operating system's choice.</summary>
    public static SslProtocols? Protocols(string? minimum) => minimum?.Trim() switch
    {
        "1.2" => SslProtocols.Tls12 | SslProtocols.Tls13,
        "1.3" => SslProtocols.Tls13,
        _ => null,
    };
}
