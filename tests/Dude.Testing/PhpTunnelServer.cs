using System.Security.Cryptography;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;

namespace Dude.Testing;

/// <summary>
/// A web server with PHP (php:8-apache, or DUDE_TEST_PHP_IMAGE) for DUDE's HTTP tunnel script: the script given is
/// served at /dude-tunnel.php, and again at /secure/dude-tunnel.php behind HTTP basic authentication
/// (<see cref="User"/>, <see cref="Password"/>). The container (dude-test-php-*) is on Docker's default network, or on
/// <c>network</c> with the alias "php", so it reaches the database containers there.
/// </summary>
public sealed class PhpTunnelServer : IAsyncDisposable
{
    public const string User = "webuser";
    public const string Password = "web-pass";

    private readonly IContainer _container;

    private PhpTunnelServer(IContainer container) => _container = container;

    public static string Image => Environment.GetEnvironmentVariable("DUDE_TEST_PHP_IMAGE") is { Length: > 0 } image ? image : "php:8-apache";

    public IContainer Container => _container;

    /// <summary>The script's address, as DUDE reaches it.</summary>
    public string Url => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(80)}/dude-tunnel.php";

    /// <summary>The address of the copy behind basic authentication.</summary>
    public string SecureUrl => $"http://{_container.Hostname}:{_container.GetMappedPublicPort(80)}/secure/dude-tunnel.php";

    public string Host => _container.Hostname;

    public int Port => _container.GetMappedPublicPort(80);

    /// <summary>Starts the web server with <paramref name="script"/> (the tunnel script, token and allow-list filled in).</summary>
    public static async Task<PhpTunnelServer> StartAsync(string script, INetwork? network = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        var bytes = Encoding.UTF8.GetBytes(script);
        var hash = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(Password)));
        var builder = new ContainerBuilder(Image)
            .WithName($"dude-test-php-{Guid.NewGuid():N}"[..22])
            .WithPortBinding(80, true)
            .WithResourceMapping(bytes, FilePath.Of("/var/www/html/dude-tunnel.php"))
            .WithResourceMapping(bytes, FilePath.Of("/var/www/html/secure/dude-tunnel.php"))
            .WithResourceMapping(Encoding.ASCII.GetBytes($"{User}:{{SHA}}{hash}\n"), FilePath.Of("/etc/apache2/dude.htpasswd"))
            .WithResourceMapping(Encoding.ASCII.GetBytes("""
                <Directory /var/www/html/secure>
                  AuthType Basic
                  AuthName "DUDE tunnel test"
                  AuthUserFile /etc/apache2/dude.htpasswd
                  Require valid-user
                </Directory>
                """), FilePath.Of("/etc/apache2/conf-enabled/dude-secure.conf"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("resuming normal operations"));
        if (network is not null)
        {
            builder = builder.WithNetwork(network).WithNetworkAliases("php");
        }

        var container = builder.Build();
        await container.StartAsync(cancellationToken);
        return new PhpTunnelServer(container);
    }

    /// <summary>Puts a file on the web server (a script the user saved, served at its path under /var/www/html).</summary>
    public Task CopyAsync(byte[] content, string path, CancellationToken cancellationToken = default) =>
        _container.CopyAsync(content, path, fileMode: Unix.FileMode644, ct: cancellationToken);

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}
