using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Dude.Tools.Admin;

/// <summary>What the SSL certificate wizard makes: names, validity and key size.</summary>
public sealed record CertificateRequestOptions
{
    /// <summary>Host names and addresses the server certificate is valid for (the first is its common name).</summary>
    public IReadOnlyList<string> ServerNames { get; init; } = ["localhost"];

    /// <summary>The client certificate's common name (usually the account it signs in as).</summary>
    public string ClientName { get; init; } = "client";

    /// <summary>The certificate authority's common name.</summary>
    public string AuthorityName { get; init; } = "DUDE certificate authority";

    public int ValidDays { get; init; } = 3650;

    public int KeySize { get; init; } = 2048;
}

/// <summary>The files the wizard wrote.</summary>
public sealed record GeneratedCertificates(string Folder)
{
    public string AuthorityCertificate => Path.Combine(Folder, MySqlCertificates.AuthorityFile);

    public string AuthorityKey => Path.Combine(Folder, MySqlCertificates.AuthorityKeyFile);

    public string ServerCertificate => Path.Combine(Folder, MySqlCertificates.ServerFile);

    public string ServerKey => Path.Combine(Folder, MySqlCertificates.ServerKeyFile);

    public string ClientCertificate => Path.Combine(Folder, MySqlCertificates.ClientFile);

    public string ClientKey => Path.Combine(Folder, MySqlCertificates.ClientKeyFile);

    public string OptionsFile => Path.Combine(Folder, MySqlCertificates.OptionsFileName);

    public IReadOnlyList<string> Files => [AuthorityCertificate, AuthorityKey, ServerCertificate, ServerKey, ClientCertificate, ClientKey, OptionsFile];
}

/// <summary>
/// The SSL certificate wizard: a self-signed certificate authority, a server certificate and a client certificate
/// signed by it (RSA keys, PEM files named as mysql_ssl_rsa_setup names them), and a sample options file whose
/// [mysqld] and [client] groups use them. Made with .NET's own cryptography: no OpenSSL is needed.
/// </summary>
public static class MySqlCertificates
{
    public const string AuthorityFile = "ca.pem";
    public const string AuthorityKeyFile = "ca-key.pem";
    public const string ServerFile = "server-cert.pem";
    public const string ServerKeyFile = "server-key.pem";
    public const string ClientFile = "client-cert.pem";
    public const string ClientKeyFile = "client-key.pem";
    public const string OptionsFileName = "my-ssl.cnf";

    /// <summary>The files of a folder the wizard would overwrite.</summary>
    public static IReadOnlyList<string> Existing(string folder) =>
        [.. new GeneratedCertificates(folder).Files.Where(File.Exists)];

    /// <summary>Makes the certificates and keys and writes them, with the sample options file, to <paramref name="folder"/>.</summary>
    public static GeneratedCertificates Generate(string folder, CertificateRequestOptions options)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ServerNames.Count == 0 || options.ServerNames.Any(n => n.Trim().Length == 0))
        {
            throw new ArgumentException("The server certificate needs at least one host name.", nameof(options));
        }

        if (options.ClientName.Trim().Length == 0 || options.AuthorityName.Trim().Length == 0)
        {
            throw new ArgumentException("The certificate authority and the client certificate need a name.", nameof(options));
        }

        if (options.ValidDays is < 1 or > 36500)
        {
            throw new ArgumentException("A certificate is valid for 1 to 36500 days.", nameof(options));
        }

        Directory.CreateDirectory(folder);
        var files = new GeneratedCertificates(folder);
        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = notBefore.AddDays(options.ValidDays + 1);

        using var authorityKey = RSA.Create(options.KeySize);
        var authorityRequest = new CertificateRequest(Name(options.AuthorityName), authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        authorityRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        authorityRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(authorityRequest.PublicKey, false));
        using var authority = authorityRequest.CreateSelfSigned(notBefore, notAfter);
        Write(files.AuthorityCertificate, authority.ExportCertificatePem());
        Write(files.AuthorityKey, authorityKey.ExportRSAPrivateKeyPem(), secret: true);

        Issue(authority, authorityKey, options.ServerNames[0].Trim(), options.ServerNames, server: true, options, notBefore, notAfter, files.ServerCertificate, files.ServerKey);
        Issue(authority, authorityKey, options.ClientName.Trim(), [], server: false, options, notBefore, notAfter, files.ClientCertificate, files.ClientKey);
        Write(files.OptionsFile, SampleOptions(files));
        return files;
    }

    /// <summary>The sample options file: the server's certificate files under [mysqld], the client's under [client].</summary>
    public static string SampleOptions(GeneratedCertificates files)
    {
        ArgumentNullException.ThrowIfNull(files);
        static string Path(string file) => file.Replace('\\', '/');
        var text = new StringBuilder();
        text.AppendLine("# TLS settings made by DUDE's SSL certificate wizard. Copy the server files to the server's host and");
        text.AppendLine("# adjust the paths; require_secure_transport refuses connections without TLS.");
        text.AppendLine("[mysqld]");
        text.Append(CultureInfo.InvariantCulture, $"ssl_ca={Path(files.AuthorityCertificate)}\n");
        text.Append(CultureInfo.InvariantCulture, $"ssl_cert={Path(files.ServerCertificate)}\n");
        text.Append(CultureInfo.InvariantCulture, $"ssl_key={Path(files.ServerKey)}\n");
        text.AppendLine("require_secure_transport=ON");
        text.AppendLine();
        text.AppendLine("[client]");
        text.Append(CultureInfo.InvariantCulture, $"ssl-ca={Path(files.AuthorityCertificate)}\n");
        text.Append(CultureInfo.InvariantCulture, $"ssl-cert={Path(files.ClientCertificate)}\n");
        text.Append(CultureInfo.InvariantCulture, $"ssl-key={Path(files.ClientKey)}\n");
        text.AppendLine("ssl-mode=VERIFY_IDENTITY");
        return text.ToString().ReplaceLineEndings("\n");
    }

    private static void Issue(X509Certificate2 authority, RSA authorityKey, string commonName, IReadOnlyList<string> names, bool server,
        CertificateRequestOptions options, DateTimeOffset notBefore, DateTimeOffset notAfter, string certificateFile, string keyFile)
    {
        using var key = RSA.Create(options.KeySize);
        var request = new CertificateRequest(Name(commonName), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));
        if (names.Count > 0)
        {
            var alternatives = new SubjectAlternativeNameBuilder();
            foreach (var name in names.Select(n => n.Trim()))
            {
                if (IPAddress.TryParse(name, out var address))
                {
                    alternatives.AddIpAddress(address);
                }
                else
                {
                    alternatives.AddDnsName(name);
                }
            }

            request.CertificateExtensions.Add(alternatives.Build());
        }

        using var certificate = request.Create(authority.SubjectName, X509SignatureGenerator.CreateForRSA(authorityKey, RSASignaturePadding.Pkcs1), notBefore, notAfter,
            RandomNumberGenerator.GetBytes(16));
        Write(certificateFile, certificate.ExportCertificatePem());
        Write(keyFile, key.ExportRSAPrivateKeyPem(), secret: true);
    }

    /// <summary>A distinguished name with one common name (commas and other special characters quoted by X500DistinguishedNameBuilder).</summary>
    private static X500DistinguishedName Name(string commonName)
    {
        var builder = new X500DistinguishedNameBuilder();
        builder.AddCommonName(commonName.Trim());
        return builder.Build();
    }

    /// <summary>Keys are made readable by their owner only (Unix file modes; Windows keeps the folder's permissions).</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatformGuard("windows")]
    internal static bool RestrictKeys { get; set; } = !OperatingSystem.IsWindows();

    /// <summary>Writes a file; keys are readable by the owner only where <see cref="RestrictKeys"/>.</summary>
    private static void Write(string path, string text, bool secret = false)
    {
        File.WriteAllText(path, text.EndsWith('\n') ? text : text + "\n");
        if (secret && RestrictKeys)
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
