using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Dude.Sdk.Connections;
using Shouldly;

namespace Dude.Testing;

/// <summary>
/// A MariaDB server with the PAM and GSSAPI authentication plugins (tests/Dude.Testing/Docker/mariadb-auth, on
/// DUDE_TEST_MARIADB_IMAGE or mariadb:11) and the MIT Kerberos KDC of its realm (tests/Dude.Testing/Docker/kdc).
/// </summary>
public sealed class AuthServers : IAsyncLifetime
{
    public const string PamUser = "dudepam";
    public const string PamPassword = "pam-secret";
    public const string KerberosUser = "dude";
    public const string KerberosPassword = "dude-kerberos";
    public const string ServicePrincipal = "mariadb/localhost@DUDE.TEST";
    public const string RootPassword = "dude-test";

    public static string BaseImage => Environment.GetEnvironmentVariable("DUDE_TEST_MARIADB_IMAGE") is { Length: > 0 } image ? image : "mariadb:11";

    private IContainer? _kdc;
    private IContainer? _server;

    /// <summary>A folder shared with the KDC container at the same path (its kinit writes ticket caches here).</summary>
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "dude-krb", Guid.NewGuid().ToString("N"));

    /// <summary>The Kerberos configuration for this computer: the realm's KDC at its mapped port.</summary>
    public string Krb5Conf => Path.Combine(Folder, "krb5.conf");

    /// <summary>A kinit program for this computer: the KDC container's own kinit, run as the current user.</summary>
    public string Kinit => Path.Combine(Folder, "kinit");

    public IContainer Kdc => _kdc!;

    public int Port => _server!.GetMappedPublicPort(3306);

    /// <summary>The server on loopback, as <paramref name="user"/>.</summary>
    public ConnectionSettings Settings(string user, string? password) => new()
    {
        DriverId = "mysql",
        Host = "127.0.0.1",
        Port = Port,
        User = user,
        Password = password,
        Tls = new TlsSettings { Mode = TlsMode.Disable },
    };

    /// <summary>
    /// An address of this computer that is not loopback (MySqlConnector treats it as a remote server), or null when the
    /// machine has none that reaches the mapped port.
    /// </summary>
    public string? OutsideAddress()
    {
        foreach (var address in NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)))
        {
            try
            {
                using var probe = new TcpClient();
                if (probe.ConnectAsync(address, Port).Wait(TimeSpan.FromSeconds(2)))
                {
                    return address.ToString();
                }
            }
            catch (AggregateException)
            {
                // Not reachable from here: try the next one.
            }
        }

        return null;
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Folder);
        var docker = Path.Combine(RepoRoot, "tests", "Dude.Testing", "Docker");
        var kdcImage = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(docker, "kdc"))
            .WithName("dude-test-kdc:2")
            .WithCleanUp(false)
            .Build();
        var baseImage = BaseImage;
        var serverImage = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(docker, "mariadb-auth"))
            .WithBuildArgument("BASE", baseImage)
            .WithName("dude-test-mariadb-auth:" + baseImage[(baseImage.IndexOf(':', StringComparison.Ordinal) + 1)..])
            .WithCleanUp(false)
            .Build();
        await kdcImage.CreateAsync();
        await serverImage.CreateAsync();

        _kdc = await Containers.StartAsync(() => new ContainerBuilder(kdcImage)
            .WithName($"dude-test-kdc-{Guid.NewGuid():N}"[..24])
            .WithPortBinding(88, true)
            .WithBindMount(Folder, Folder)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("commencing operation"))
            .Build());
        var keytab = await _kdc.ReadFileAsync("/keytab/mariadb.keytab");

        await File.WriteAllTextAsync(Krb5Conf, $$"""
            [libdefaults]
              default_realm = DUDE.TEST
              dns_lookup_kdc = false
              dns_lookup_realm = false
              dns_canonicalize_hostname = false
              rdns = false
              udp_preference_limit = 1
            [realms]
              DUDE.TEST = {
                kdc = 127.0.0.1:{{_kdc.GetMappedPublicPort(88).ToString(CultureInfo.InvariantCulture)}}
              }
            """);
        await File.WriteAllTextAsync(Kinit, $"#!/bin/sh\nexec docker exec -i -e KRB5CCNAME -u {Id("-u")}:{Id("-g")} {_kdc.Name.TrimStart('/')} kinit \"$@\"\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Kinit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _server = await Containers.StartAsync(() => new ContainerBuilder(serverImage)
            .WithName($"dude-test-my-auth-{Guid.NewGuid():N}"[..24])
            .WithEnvironment("MARIADB_ROOT_PASSWORD", RootPassword)
            .WithEnvironment("MARIADB_DATABASE", "shop")
            .WithPortBinding(3306, true)
            .WithCommand("--skip-name-resolve")
            .WithResourceMapping(keytab, FilePath.Of("/keytab/mariadb.keytab"))
            .WithWaitStrategy(Wait.ForUnixContainer().AddCustomWaitStrategy(new LoginWorks(), o => o.WithTimeout(Containers.ReadyTimeout)))
            .Build());
    }

    private static string Id(string option)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("id", option) { RedirectStandardOutput = true })!;
        var text = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return text;
    }

    /// <summary>Gets a ticket for the Kerberos user into <paramref name="cache"/> with the KDC's kinit.</summary>
    public async Task TicketAsync(string cache)
    {
        var result = await Kdc.ExecAsync(["sh", "-c", $"echo {KerberosPassword} | kinit -c FILE:{cache} {KerberosUser} && chmod 644 {cache}"]);
        result.ExitCode.ShouldBe(0, result.Stderr);
    }

    /// <summary>Ready when root can log in over TCP (after the entrypoint created the accounts).</summary>
    private sealed class LoginWorks : DotNet.Testcontainers.Configurations.IWaitUntil
    {
        public async Task<bool> UntilAsync(IContainer container)
        {
            try
            {
                await using var db = new MySqlConnector.MySqlConnection($"Server={container.Hostname};Port={container.GetMappedPublicPort(3306)};User ID=root;" +
                    $"Password={RootPassword};Pooling=false;Connection Timeout=3;SSL Mode=None;Allow Public Key Retrieval=true");
                await db.OpenAsync();
                return true;
            }
            catch (Exception e) when (e is MySqlConnector.MySqlException or SocketException or TimeoutException or InvalidOperationException or IOException)
            {
                await Task.Delay(500);
                return false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }

        if (_kdc is not null)
        {
            await _kdc.DisposeAsync();
        }

        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }

    /// <summary>Where the repository is, for the test images' Dockerfiles.</summary>
    private static string RepoRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Dude.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Dude.slnx not found above the test binaries.");
        }
    }
}
