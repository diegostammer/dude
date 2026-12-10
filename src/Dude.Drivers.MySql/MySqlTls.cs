using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>
/// TLS checks MySqlConnector's connection string cannot express: several trusted certificate authorities (the data
/// source's root certificate plus the user's globally trusted ones), and the system store in addition to them or not at all.
/// </summary>
internal static class MySqlTls
{
    /// <summary>
    /// The cipher suites offered when the data source names none: .NET's own list on Linux has only ECDHE key exchange,
    /// which servers built with OpenSSL 1.0 (MySQL 5.7's images) do not offer, so the finite-field DHE suites with AES-GCM
    /// of the common "intermediate" server profile are added.
    /// </summary>
    public const string DefaultCipherSuites =
        "TLS_AES_128_GCM_SHA256,TLS_AES_256_GCM_SHA384,TLS_CHACHA20_POLY1305_SHA256," +
        "TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384," +
        "TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256,TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256," +
        "TLS_DHE_RSA_WITH_AES_128_GCM_SHA256,TLS_DHE_RSA_WITH_AES_256_GCM_SHA384";

    /// <summary>A cipher suite list can be set (.NET supports a cipher suite policy on Linux only; elsewhere the system's list applies).</summary>
    internal static bool CipherPolicySupported { get; set; } = OperatingSystem.IsLinux();

    /// <summary>Verify modes need DUDE's own check when more than the system store is (or the system store is not) trusted.</summary>
    public static bool NeedsOwnVerification(TlsSettings tls) =>
        tls.Mode is TlsMode.VerifyCa or TlsMode.VerifyFull && (tls.TrustedCertificates.Count > 0 || !tls.UseSystemTrustStore);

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

        if (tls.Mode == TlsMode.VerifyFull && errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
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

    /// <summary>MySqlConnector's TLS version list from a minimum version ("1.2", "1.3"); empty leaves the operating system's choice.</summary>
    /// <summary>The TLS 1.3 cipher suites (any other suite is for TLS 1.2 and older).</summary>
    private static readonly HashSet<string> Tls13Suites = new(StringComparer.OrdinalIgnoreCase)
    {
        "TLS_AES_128_GCM_SHA256", "TLS_AES_256_GCM_SHA384", "TLS_CHACHA20_POLY1305_SHA256", "TLS_AES_128_CCM_SHA256", "TLS_AES_128_CCM_8_SHA256",
    };

    /// <summary>
    /// The protocol versions for a cipher suite list: a list without TLS 1.3 suites leaves TLS 1.3 out (.NET cannot
    /// offer TLS 1.3 without a suite for it and refuses the whole connection instead).
    /// </summary>
    public static string VersionsFor(string versions, string cipherSuites) =>
        cipherSuites.Split(',', StringSplitOptions.TrimEntries).Any(Tls13Suites.Contains) || versions == "TLS 1.3" ? versions
        : versions.Length == 0 ? "TLS 1.0, TLS 1.1, TLS 1.2"
        : versions.Replace(", TLS 1.3", string.Empty, StringComparison.Ordinal);

    public static string Versions(string? minimum) => minimum?.Trim() switch
    {
        "1.0" => "TLS 1.0, TLS 1.1, TLS 1.2, TLS 1.3",
        "1.1" => "TLS 1.1, TLS 1.2, TLS 1.3",
        "1.2" => "TLS 1.2, TLS 1.3",
        "1.3" => "TLS 1.3",
        _ => string.Empty,
    };
}
