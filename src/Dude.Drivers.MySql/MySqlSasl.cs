using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Dude.Sdk.Connections;

namespace Dude.Drivers.MySql;

/// <summary>A Kerberos security context of the operating system's library (GSSAPI on Linux and macOS, SSPI on Windows).</summary>
internal interface IGssContext : IDisposable
{
    /// <summary>
    /// The next token for the server's (null at the start), or null when there is none; <paramref name="complete"/> when
    /// the context is established.
    /// </summary>
    byte[]? Step(byte[]? server, out bool complete);

    byte[] Unwrap(byte[] data);

    /// <summary>Wraps with integrity only (no encryption).</summary>
    byte[] Wrap(byte[] data);
}

/// <summary>A Kerberos context through .NET's NegotiateAuthentication, with the current ticket cache.</summary>
internal sealed class NegotiateGssContext(string target) : IGssContext
{
    private readonly NegotiateAuthentication _context = new(new NegotiateAuthenticationClientOptions
    {
        Package = "Kerberos",
        TargetName = target,
        Credential = CredentialCache.DefaultNetworkCredentials,
        RequiredProtectionLevel = ProtectionLevel.Sign,
    });

    public byte[]? Step(byte[]? server, out bool complete)
    {
        var token = _context.GetOutgoingBlob(server, out var status);
        Check(status, $"no Kerberos ticket for {target}");
        complete = status == NegotiateAuthenticationStatusCode.Completed;
        return token;
    }

    public byte[] Unwrap(byte[] data)
    {
        var output = new ArrayBufferWriter<byte>();
        Check(_context.Unwrap(data, output, out _), "the server's security layer message could not be read");
        return output.WrittenSpan.ToArray();
    }

    public byte[] Wrap(byte[] data)
    {
        var output = new ArrayBufferWriter<byte>();
        Check(_context.Wrap(data, output, requestEncryption: false, out _), "the security layer answer could not be signed");
        return output.WrittenSpan.ToArray();
    }

    private static void Check(NegotiateAuthenticationStatusCode status, string what)
    {
        if (status is not (NegotiateAuthenticationStatusCode.Completed or NegotiateAuthenticationStatusCode.ContinueNeeded))
        {
            throw new AuthenticationException($"Kerberos sign-in failed ({status}): {what}. Check the ticket (kinit), the Kerberos configuration and server_spn.");
        }
    }

    public void Dispose() => _context.Dispose();
}

/// <summary>
/// The client side of MySQL Enterprise's Kerberos plugin (authentication_kerberos_client): the server sends its
/// service principal and realm, the client answers with Kerberos tokens until the context is established.
/// </summary>
internal sealed class MySqlKerberosExchange(ConnectionSettings settings, Func<string, IGssContext> context) : IMySqlAuthExchange
{
    public const string ClientPlugin = "authentication_kerberos_client";

    private IGssContext? _context;

    public string Plugin => ClientPlugin;

    /// <summary>The server's principal and realm: each a 2-byte length and its text.</summary>
    internal static (string Principal, string Realm) Parse(byte[] data)
    {
        var length = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var principal = Encoding.UTF8.GetString(data, 2, length);
        var realmLength = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2 + length));
        return (principal, Encoding.UTF8.GetString(data, 4 + length, realmLength));
    }

    public byte[]? Next(byte[] server)
    {
        if (_context is null)
        {
            var principal = settings.Property("server_spn") is { Length: > 0 } spn ? spn : Parse(server).Principal;
            _context = context(MySqlKerberos.ServicePrincipal(principal));
            return _context.Step(null, out _) ?? [];
        }

        return _context.Step(server, out _) is { Length: > 0 } token ? token : null;
    }

    public void Dispose() => _context?.Dispose();
}

/// <summary>
/// The client side of MySQL Enterprise's LDAP SASL plugin (authentication_ldap_sasl_client): the server names the
/// mechanism, then passes the SASL messages to and from its LDAP server. SCRAM-SHA-1 and SCRAM-SHA-256 sign in with the
/// password (which never leaves this computer), GSSAPI with a Kerberos ticket for the LDAP server.
/// </summary>
internal sealed class MySqlLdapSaslExchange(ConnectionSettings settings, Func<string, IGssContext> context) : IMySqlAuthExchange
{
    public const string ClientPlugin = "authentication_ldap_sasl_client";

    private Func<byte[], byte[]?>? _step;
    private IDisposable? _owned;

    public string Plugin => ClientPlugin;

    /// <summary>The mechanism the server named (its text up to the first NUL), and what follows it.</summary>
    internal static (string Mechanism, string Host) Parse(byte[] data)
    {
        var text = Encoding.UTF8.GetString(data).TrimEnd('\0');
        var end = text.IndexOf('\0', StringComparison.Ordinal);
        return end < 0 ? (text.Trim(), string.Empty) : (text[..end].Trim(), text[(end + 1)..].Trim('\0', ' '));
    }

    public byte[]? Next(byte[] server)
    {
        if (_step is not null)
        {
            return _step(server);
        }

        var (mechanism, host) = Parse(server);
        switch (mechanism.ToUpperInvariant())
        {
            case "SCRAM-SHA-1":
            case "SCRAM-SHA-256":
                {
                    var scram = new ScramClient(mechanism.EndsWith("256", StringComparison.Ordinal) ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1,
                        settings.User ?? string.Empty, settings.Password ?? string.Empty);
                    _step = scram.Next;
                    return scram.First();
                }

            case "GSSAPI":
                {
                    var spn = settings.Property("server_spn") is { Length: > 0 } configured ? configured
                        : host.Length > 0 ? "ldap/" + host
                        : throw new AuthenticationException("LDAP SASL GSSAPI needs the LDAP server's Kerberos principal: set server_spn, e.g. ldap/ldap.example.com.");
                    var gss = new SaslGssapi(context(MySqlKerberos.ServicePrincipal(spn)));
                    _owned = gss;
                    _step = gss.Next;
                    return gss.First();
                }

            default:
                throw new AuthenticationException($"The server's LDAP SASL mechanism {mechanism} is not supported: DUDE signs in with SCRAM-SHA-1, SCRAM-SHA-256 or GSSAPI.");
        }
    }

    public void Dispose() => _owned?.Dispose();
}

/// <summary>The client side of SCRAM (RFC 5802) without channel binding.</summary>
internal sealed class ScramClient(HashAlgorithmName hash, string user, string password)
{
    private string _firstBare = string.Empty;
    private byte[]? _serverSignature;

    /// <summary>The client nonce (random unless a test sets it).</summary>
    internal string Nonce { get; init; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));

    public byte[] First()
    {
        _firstBare = $"n={user.Replace("=", "=3D", StringComparison.Ordinal).Replace(",", "=2C", StringComparison.Ordinal)},r={Nonce}";
        return Encoding.UTF8.GetBytes("n,," + _firstBare);
    }

    /// <summary>The client's final message for the server's first one; null after the server's final message checked out.</summary>
    public byte[]? Next(byte[] server)
    {
        var message = Encoding.UTF8.GetString(server);
        var fields = message.Split(',').Where(f => f.Length > 1 && f[1] == '=').ToDictionary(f => f[0], f => f[2..]);
        if (fields.TryGetValue('e', out var error))
        {
            throw new AuthenticationException($"The LDAP server refused the SCRAM sign-in: {error}.");
        }

        if (_serverSignature is not null)
        {
            if (!fields.TryGetValue('v', out var verifier) || !CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(verifier), _serverSignature))
            {
                throw new AuthenticationException("The server's SCRAM signature does not match: it does not know the password, or the exchange was tampered with.");
            }

            return null;
        }

        var nonce = fields['r'];
        if (!nonce.StartsWith(Nonce, StringComparison.Ordinal))
        {
            throw new AuthenticationException("The server's SCRAM nonce does not continue the client's.");
        }

        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Convert.FromBase64String(fields['s']),
            int.Parse(fields['i'], System.Globalization.CultureInfo.InvariantCulture), hash, HashLength);
        var withoutProof = $"c=biws,r={nonce}";
        var auth = Encoding.UTF8.GetBytes($"{_firstBare},{message},{withoutProof}");
        var clientKey = Hmac(salted, "Client Key"u8.ToArray());
        var signature = Hmac(Hash(clientKey), auth);
        var proof = clientKey.Zip(signature, (a, b) => (byte)(a ^ b)).ToArray();
        _serverSignature = Hmac(Hmac(salted, "Server Key"u8.ToArray()), auth);
        return Encoding.UTF8.GetBytes($"{withoutProof},p={Convert.ToBase64String(proof)}");
    }

    private int HashLength => hash == HashAlgorithmName.SHA256 ? 32 : 20;

    private byte[] Hmac(byte[] key, byte[] data) => hash == HashAlgorithmName.SHA256 ? HMACSHA256.HashData(key, data) : HMACSHA1.HashData(key, data);

    private byte[] Hash(byte[] data) => hash == HashAlgorithmName.SHA256 ? SHA256.HashData(data) : SHA1.HashData(data);
}

/// <summary>
/// The client side of SASL GSSAPI (RFC 4752): Kerberos tokens until the context is established, then the security
/// layer negotiation, where the client takes no security layer (TLS protects the connection).
/// </summary>
internal sealed class SaslGssapi(IGssContext context) : IDisposable
{
    private bool _established;
    private bool _layerChosen;

    public byte[] First() => context.Step(null, out _established) ?? [];

    public byte[]? Next(byte[] server)
    {
        if (!_established)
        {
            // The answer to the last token may be empty: SASL still expects a (then empty) response.
            return context.Step(server, out _established) ?? [];
        }

        if (_layerChosen)
        {
            // The server's last (empty) message of the bind: nothing answers it, the outcome follows.
            return null;
        }

        var offer = context.Unwrap(server);
        if (offer.Length < 4 || (offer[0] & 0x01) == 0)
        {
            throw new AuthenticationException("The LDAP server's GSSAPI sign-in requires a security layer, which DUDE does not use: allow \"no security layer\" on the LDAP server.");
        }

        _layerChosen = true;
        return context.Wrap([0x01, 0x00, 0x00, 0x00]);
    }

    public void Dispose() => context.Dispose();
}
