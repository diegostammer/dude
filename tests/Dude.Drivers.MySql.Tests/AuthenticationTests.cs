using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Dude.Sdk.Connections;
using MySqlConnector;
using static Dude.Drivers.MySql.Tests.ServerFixture;

namespace Dude.Drivers.MySql.Tests;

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
        var docker = Path.Combine(MySqlTestPaths.RepoRoot, "tests", "Dude.Testing", "Docker");
        var kdcImage = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(docker, "kdc"))
            .WithName("dude-test-kdc:1")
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

        _kdc = new ContainerBuilder(kdcImage)
            .WithName($"dude-test-kdc-{Guid.NewGuid():N}"[..24])
            .WithPortBinding(88, true)
            .WithBindMount(Folder, Folder)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("commencing operation"))
            .Build();
        await _kdc.StartAsync();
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

        _server = Configure(new ContainerBuilder(serverImage), baseImage, "dude-test-my-auth")
            .WithResourceMapping(keytab, FilePath.Of("/keytab/mariadb.keytab"))
            .Build();
        await _server.StartAsync();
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
}

[CollectionDefinition(Name)]
public sealed class AuthCollection : ICollectionFixture<AuthServers>
{
    public const string Name = "mysql-auth";
}

/// <summary>Where the repository is, for the test images' Dockerfiles.</summary>
internal static class MySqlTestPaths
{
    public static string RepoRoot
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

/// <summary>
/// Signing in to MariaDB with the cleartext plugin (PAM) under the cleartext_password policy, and with Kerberos
/// (GSSAPI): a ticket cache made beforehand, or a ticket DUDE gets with kinit.
/// </summary>
[Collection(AuthCollection.Name)]
public sealed class AuthenticationTests(AuthServers servers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> UserAsync(ConnectionSettings settings)
    {
        await using var session = await MySqlDriver.Instance.OpenAsync(settings, Ct);
        return (string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!;
    }

    private ConnectionSettings Pam(string? policy, string password = AuthServers.PamPassword) =>
        servers.Settings(AuthServers.PamUser, password).WithProperty(MySqlCleartext.Property, policy);

    private ConnectionSettings Kerberos(string? cache) => servers.Settings(AuthServers.KerberosUser, null)
        .WithProperty("server_spn", AuthServers.ServicePrincipal)
        .WithProperty(MySqlKerberos.ConfigProperty, servers.Krb5Conf)
        .WithProperty(MySqlKerberos.CacheProperty, cache);

    [Fact]
    [Feature("CONN-0221")]
    public async Task A_pam_account_is_refused_before_the_password_leaves_unless_cleartext_is_allowed()
    {
        // The default: the server's switch to mysql_clear_password stops the sign-in.
        var refused = await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(Pam(null)));
        refused.Message.ShouldContain(MySqlCleartext.Property);
        await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(Pam("never")));

        // Allowed on a secure route: this computer is one (so is an SSH tunnel, which ends here).
        (await UserAsync(Pam("secure"))).ShouldStartWith("dudepam@");
        (await UserAsync(Pam("always"))).ShouldStartWith("dudepam@", customMessage: "a local connection needs no relay");
        var wrong = await Should.ThrowAsync<MySqlException>(() => UserAsync(Pam("secure", "not-it")));
        wrong.ErrorCode.ShouldBe(MySqlErrorCode.AccessDenied);
    }

    [Fact]
    [Feature("CONN-0221")]
    public async Task Over_a_network_address_secure_refuses_an_unencrypted_route_and_always_sends_it_anyway()
    {
        if (servers.OutsideAddress() is not { } address)
        {
            Assert.Skip("This computer has no address besides loopback that reaches the container.");
            return;
        }

        var remote = Pam("secure") with { Host = address };
        var insecure = await Should.ThrowAsync<CleartextRefusedException>(() => UserAsync(remote));
        insecure.Message.ShouldContain("\"always\"");
        insecure.InnerException.ShouldBeOfType<MySqlException>();

        // Confirmed by the user: through a relay on this computer, which closes with the session.
        await using (var session = await MySqlDriver.Instance.OpenAsync(remote.WithProperty(MySqlCleartext.Property, "always"), Ct))
        {
            ((string)(await RowsAsync(session, "SELECT CURRENT_USER()"))[0][0]!).ShouldStartWith("dudepam@");
            (await RowsAsync(session, "SELECT 1 + 1"))[0][0].ShouldBe(2L);
        }

        // A refused login through the relay is reported like any other.
        await Should.ThrowAsync<MySqlException>(() => UserAsync(remote.WithProperty(MySqlCleartext.Property, "always") with { Password = "not-it" }));
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task A_kerberos_ticket_from_an_existing_cache_signs_in_to_mariadb_gssapi()
    {
        var cache = Path.Combine(servers.Folder, "existing.cc");
        await servers.TicketAsync(cache);
        var before = Environment.GetEnvironmentVariable("KRB5CCNAME");
        (await UserAsync(Kerberos(cache))).ShouldStartWith("dude@");
        (await UserAsync(Kerberos("FILE:" + cache))).ShouldStartWith("dude@", customMessage: "a cache type prefix is kept");
        Environment.GetEnvironmentVariable("KRB5CCNAME").ShouldBe(before, "the sign-in puts the variables back");

        // A cache without a ticket: the sign-in fails and says where to look.
        var failed = await Should.ThrowAsync<AuthenticationException>(() => UserAsync(Kerberos(Path.Combine(servers.Folder, "empty.cc"))));
        failed.Message.ShouldContain("server_spn");
    }

    [Fact]
    [Feature("CONN-0007")]
    public async Task Dude_gets_a_kerberos_ticket_with_kinit_before_signing_in()
    {
        var cache = Path.Combine(servers.Folder, "kinit.cc");
        var settings = (Kerberos(cache) with { Password = AuthServers.KerberosPassword })
            .WithProperty(MySqlKerberos.KinitProperty, "true")
            .WithProperty(MySqlKerberos.KinitProgramProperty, servers.Kinit);
        (await UserAsync(settings)).ShouldStartWith("dude@");
        File.Exists(cache).ShouldBeTrue("kinit wrote the ticket into the data source's cache");

        // A wrong password, a missing program, and no password at all are each reported.
        var wrong = await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { Password = "not-it" }));
        wrong.Message.ShouldContain("kinit failed");
        var missing = await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings.WithProperty(MySqlKerberos.KinitProgramProperty, Path.Combine(servers.Folder, "no-kinit"))));
        missing.Message.ShouldContain("could not start");
        await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { Password = null }));
        await Should.ThrowAsync<InvalidOperationException>(() => UserAsync(settings with { User = null }));

        // Without a cache of its own, kinit and the sign-in use the default one (KRB5CCNAME).
        var previous = Environment.GetEnvironmentVariable("KRB5CCNAME");
        MySqlKerberos.SetVariable("KRB5CCNAME", "FILE:" + Path.Combine(servers.Folder, "default.cc"));
        try
        {
            (await UserAsync(settings.WithProperty(MySqlKerberos.CacheProperty, null))).ShouldStartWith("dude@");
        }
        finally
        {
            MySqlKerberos.SetVariable("KRB5CCNAME", previous);
        }
    }
}
