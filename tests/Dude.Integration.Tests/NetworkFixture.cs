using System.Diagnostics;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using Testcontainers.PostgreSql;

namespace Dude.Integration.Tests;

/// <summary>
/// A private Docker network with PostgreSQL ("db", not published), an SSH bastion reachable from the host, and an
/// inner SSH server ("inner") reachable only through the bastion. Key pairs are generated with ssh-keygen.
/// </summary>
public sealed class NetworkFixture : IAsyncLifetime
{
    public const string DbPassword = "dude-test";
    public const string SshUser = "tunnel";
    public const string SshPassword = "tunnel-pass";
    public const string KeyPassphrase = "key-pass";

    private readonly string _id = Guid.NewGuid().ToString("N")[..10];
    private INetwork _network = null!;
    private IFutureDockerImage _image = null!;

    public PostgreSqlContainer Db { get; private set; } = null!;

    public IContainer Bastion { get; private set; } = null!;

    public IContainer Inner { get; private set; } = null!;

    /// <summary>Folder that plays the user's home: .ssh/id_ed25519 (no passphrase) and .ssh/id_protected (passphrase).</summary>
    public string Home { get; } = Directory.CreateTempSubdirectory("dude-home").FullName;

    public string PlainKey => Path.Combine(Home, ".ssh", "id_ed25519");

    public string ProtectedKey => Path.Combine(Home, ".ssh", "id_protected");

    public string BastionHost => Bastion.Hostname;

    public int BastionPort => Bastion.GetMappedPublicPort(22);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(Home, ".ssh"));
        Run("ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-C", "plain", "-f", PlainKey);
        Run("ssh-keygen", "-q", "-t", "ed25519", "-N", KeyPassphrase, "-C", "protected", "-f", ProtectedKey);
        var authorized = Encoding.ASCII.GetBytes(File.ReadAllText(PlainKey + ".pub") + File.ReadAllText(ProtectedKey + ".pub"));

        _network = new NetworkBuilder().WithName($"dude-test-net-{_id}").Build();
        await _network.CreateAsync();
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(AppContext.BaseDirectory, "sshd"))
            .WithName("dude-test-sshd:2")
            .WithCleanUp(false)
            .Build();
        await _image.CreateAsync();

        Db = new PostgreSqlBuilder("postgres:18-alpine")
            .WithName($"dude-test-db-{_id}")
            .WithNetwork(_network).WithNetworkAliases("db")
            .WithDatabase("shop").WithUsername("dude").WithPassword(DbPassword)
            .Build();
        Bastion = Sshd("bastion", publish: true, authorized);
        Inner = Sshd("inner", publish: false, authorized);
        await Task.WhenAll(Db.StartAsync(), Bastion.StartAsync(), Inner.StartAsync());
    }

    private IContainer Sshd(string alias, bool publish, byte[] authorized)
    {
        var builder = new ContainerBuilder(_image)
            .WithName($"dude-test-{alias}-{_id}")
            .WithNetwork(_network).WithNetworkAliases(alias)
            .WithResourceMapping(authorized, FilePath.Of("/etc/ssh/authorized_keys"))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Server listening"));
        return (publish ? builder.WithPortBinding(22, true) : builder).Build();
    }

    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Db.DisposeAsync().AsTask(), Bastion.DisposeAsync().AsTask(), Inner.DisposeAsync().AsTask());
        await _network.DisposeAsync();
        Directory.Delete(Home, recursive: true);
    }

    public static string Run(string file, params string[] arguments)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{file} failed: {error}");
        }

        return output;
    }
}

[CollectionDefinition(Name)]
public sealed class NetworkCollection : ICollectionFixture<NetworkFixture>
{
    public const string Name = "network";
}
