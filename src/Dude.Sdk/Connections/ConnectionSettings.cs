namespace Dude.Sdk.Connections;

/// <summary>How a client reaches the server.</summary>
public enum Transport
{
    /// <summary>TCP to <see cref="ConnectionSettings.Host"/> and <see cref="ConnectionSettings.Port"/>.</summary>
    Tcp,

    /// <summary>A local socket (Unix domain socket or named pipe) at <see cref="ConnectionSettings.SocketPath"/>.</summary>
    Socket,
}

/// <summary>TLS requirement, in increasing strictness (the libpq names are the reference).</summary>
public enum TlsMode
{
    Disable,
    Allow,
    Prefer,
    Require,
    VerifyCa,
    VerifyFull,
}

/// <summary>TLS material and checks. Paths may start with <c>~</c>; callers expand them before connecting.</summary>
public sealed record TlsSettings
{
    public TlsMode Mode { get; init; } = TlsMode.Prefer;

    /// <summary>Certificate authority file used to verify the server (PEM).</summary>
    public string? RootCertificate { get; init; }

    /// <summary>Client certificate (PEM or PFX) for certificate authentication.</summary>
    public string? ClientCertificate { get; init; }

    /// <summary>Private key of the client certificate (PEM), when it is not inside the certificate file.</summary>
    public string? ClientKey { get; init; }

    /// <summary>Password of the client key or PFX, resolved at connect time.</summary>
    public string? ClientKeyPassword { get; init; }

    /// <summary>Use the operating system's certificate store in addition to <see cref="RootCertificate"/>.</summary>
    public bool UseSystemTrustStore { get; init; } = true;

    /// <summary>Lowest accepted protocol version, e.g. "1.2".</summary>
    public string? MinimumProtocol { get; init; }

    /// <summary>
    /// More certificate authority files (PEM) trusted to verify the server besides <see cref="RootCertificate"/>:
    /// the user's globally trusted certificates. Paths are already expanded.
    /// </summary>
    public IReadOnlyList<string> TrustedCertificates { get; init; } = [];
}

/// <summary>
/// Everything a driver needs to open one session. Secrets are already resolved (from the vault, a prompt,
/// a pgpass file or a command) and are never persisted from this type.
/// </summary>
public sealed record ConnectionSettings
{
    public required string DriverId { get; init; }

    public Transport Transport { get; init; } = Transport.Tcp;

    public string Host { get; init; } = "localhost";

    /// <summary>Port, or null for the driver's default.</summary>
    public int? Port { get; init; }

    public string? SocketPath { get; init; }

    public string? Database { get; init; }

    public string? User { get; init; }

    public string? Password { get; init; }

    /// <summary>
    /// A replacement for an expired password: when the server demands a change on login, the driver sets this one and
    /// carries on; without it the driver throws <see cref="PasswordExpiredException"/>.
    /// </summary>
    public string? NewPassword { get; init; }

    public TlsSettings Tls { get; init; } = new();

    /// <summary>Seconds to wait for the connection to open (0 = driver default).</summary>
    public int ConnectTimeoutSeconds { get; init; } = 15;

    /// <summary>Default seconds a statement may run (0 = no limit).</summary>
    public int CommandTimeoutSeconds { get; init; }

    /// <summary>Name the server shows for this client (e.g. PostgreSQL's application_name).</summary>
    public string? ApplicationName { get; init; } = "DUDE";

    /// <summary>Driver-specific properties, by the names in <see cref="Drivers.DriverInfo.Properties"/>.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the effective port: the configured one, or <paramref name="defaultPort"/>.</summary>
    public int PortOr(int defaultPort) => Port is > 0 ? Port.Value : defaultPort;

    /// <summary>A property value, or <paramref name="fallback"/> when it is not set.</summary>
    public string? Property(string name, string? fallback = null) =>
        Properties.TryGetValue(name, out var value) ? value : fallback;

    /// <summary>A copy with <paramref name="name"/> set to <paramref name="value"/> (or removed when null).</summary>
    public ConnectionSettings WithProperty(string name, string? value)
    {
        var copy = new Dictionary<string, string>(Properties, StringComparer.OrdinalIgnoreCase);
        if (value is null)
        {
            copy.Remove(name);
        }
        else
        {
            copy[name] = value;
        }

        return this with { Properties = copy };
    }

    /// <summary>A description safe for logs and diagnostics: no password, no key password.</summary>
    public override string ToString() =>
        $"{DriverId}://{(User is null ? "" : User + "@")}{(Transport == Transport.Socket ? SocketPath : Host + (Port is null ? "" : ":" + Port))}/{Database}";
}

/// <summary>The server accepted the login but demands a new password before anything else can run.</summary>
public sealed class PasswordExpiredException : Exception
{
    public PasswordExpiredException()
        : this("The password has expired and must be changed.")
    {
    }

    public PasswordExpiredException(string message)
        : base(message)
    {
    }

    public PasswordExpiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
