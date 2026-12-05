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
    public static string Versions(string? minimum) => minimum?.Trim() switch
    {
        "1.0" => "TLS 1.0, TLS 1.1, TLS 1.2, TLS 1.3",
        "1.1" => "TLS 1.1, TLS 1.2, TLS 1.3",
        "1.2" => "TLS 1.2, TLS 1.3",
        "1.3" => "TLS 1.3",
        _ => string.Empty,
    };
}
